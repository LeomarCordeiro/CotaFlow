using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace CotaFlow.Application;

public sealed record AttachmentMetadata(Guid Id, string FileName, int SizeBytes, DateTimeOffset UploadedAt);
public sealed record AttachmentAudit(long Id, Guid AttachmentId, string Action, string ActorSubject,
    string ActorRole, DateTimeOffset OccurredAt);
public sealed record AttachmentRecord(Guid Id, Guid ProposalId, string FileName, int SizeBytes,
    byte[] Sha256, DateTimeOffset? CompletedAt)
{
    public AttachmentMetadata Metadata() => new(Id, FileName, SizeBytes, CompletedAt!.Value);
}

public interface IProposalAttachmentRepository
{
    Task<AttachmentRecord> ReserveAsync(AttachmentRecord request, string subject, Guid key, CancellationToken ct);
    Task<(AttachmentRecord Record, bool CompletedNow)> CompleteAsync(AttachmentRecord attachment, OperationActor actor, CancellationToken ct);
    Task<AttachmentRecord?> FindAsync(Guid proposalId, Guid id, CancellationToken ct);
    Task<IReadOnlyList<AttachmentMetadata>> ListAsync(Guid proposalId, int offset, int size, CancellationToken ct);
    Task<IReadOnlyList<AttachmentAudit>> ReadAuditAsync(Guid proposalId, int offset, int size, CancellationToken ct);
    Task RecordDownloadAsync(Guid attachmentId, OperationActor actor, CancellationToken ct);
}

public interface IAttachmentObjectStore
{
    Task PutAsync(AttachmentRecord attachment, byte[] content, CancellationToken ct);
    Task<byte[]> GetAsync(AttachmentRecord attachment, CancellationToken ct);
}

public sealed class AttachmentNotFoundException() : Exception("Anexo não encontrado.");
public sealed class AttachmentStorageException() : Exception("Armazenamento de anexos temporariamente indisponível.");

public sealed class ProposalAttachmentService(IProposalRepository proposals, IProposalAttachmentRepository repository,
    IAttachmentObjectStore objects)
{
    public const int MaxBytes = 5 * 1024 * 1024;
    public const string ContentType = "application/pdf";

    public async Task<(AttachmentMetadata Attachment, bool Replayed)> UploadAsync(OperationActor actor, Guid proposalId,
        Guid key, string? fileName, string? contentType, Stream body, CancellationToken ct)
    {
        RequireRole(actor, ActorRole.Operator);
        if (key == Guid.Empty || fileName is null ||
            !Regex.IsMatch(fileName, @"\A[A-Za-z0-9][A-Za-z0-9._ -]{0,123}\.pdf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) ||
            !string.Equals(contentType, ContentType, StringComparison.OrdinalIgnoreCase))
            throw new ApplicationValidationException("Envie um PDF com nome válido e chave de idempotência.");
        await RequireProposalAsync(proposalId, ct);
        var content = await ReadBoundedAsync(body, ct);
        if (!content.AsSpan().StartsWith("%PDF-"u8))
            throw new ApplicationValidationException("O conteúdo precisa ter assinatura PDF.");
        var request = new AttachmentRecord(Guid.NewGuid(), proposalId, fileName, content.Length, SHA256.HashData(content), null);
        var current = await repository.ReserveAsync(request, actor.Subject, key, ct);
        if (current.FileName != fileName || current.SizeBytes != request.SizeBytes ||
            !current.Sha256.AsSpan().SequenceEqual(request.Sha256))
            throw new IdempotencyConflictException();
        if (current.CompletedAt is not null)
            return (current.Metadata(), true);
        await objects.PutAsync(current, content, ct);
        var completed = await repository.CompleteAsync(current, actor, ct);
        return (completed.Record.Metadata(), !completed.CompletedNow);
    }

    public async Task<(AttachmentMetadata Attachment, byte[] Content)> DownloadAsync(OperationActor actor, Guid proposalId,
        Guid id, CancellationToken ct)
    {
        RequireRole(actor, ActorRole.Operator, ActorRole.Reviewer);
        var attachment = await repository.FindAsync(proposalId, id, ct) ?? throw new AttachmentNotFoundException();
        var content = await objects.GetAsync(attachment, ct);
        if (content.Length != attachment.SizeBytes || !SHA256.HashData(content).AsSpan().SequenceEqual(attachment.Sha256))
            throw new AttachmentStorageException();
        await repository.RecordDownloadAsync(id, actor, ct);
        return (attachment.Metadata(), content);
    }

    public async Task<IReadOnlyList<AttachmentMetadata>> ListAsync(OperationActor actor, Guid proposalId,
        int page, int size, CancellationToken ct)
    {
        RequireRole(actor, ActorRole.Operator, ActorRole.Reviewer, ActorRole.Auditor);
        var offset = Offset(page, size);
        await RequireProposalAsync(proposalId, ct);
        return await repository.ListAsync(proposalId, offset, size, ct);
    }

    public async Task<IReadOnlyList<AttachmentAudit>> AuditAsync(OperationActor actor, Guid proposalId,
        int page, int size, CancellationToken ct)
    {
        RequireRole(actor, ActorRole.Auditor);
        var offset = Offset(page, size);
        await RequireProposalAsync(proposalId, ct);
        return await repository.ReadAuditAsync(proposalId, offset, size, ct);
    }

    private async Task RequireProposalAsync(Guid id, CancellationToken ct)
    {
        if (await proposals.FindAsync(id, ct) is null)
            throw new ProposalNotFoundException();
    }

    private static void RequireRole(OperationActor actor, params ActorRole[] roles)
    {
        if (!roles.Contains(actor.Role))
            throw new ApplicationForbiddenException();
    }

    private static int Offset(int page, int size) => page is >= 1 and <= 10_000 && size is >= 1 and <= 100
        ? (page - 1) * size : throw new ApplicationValidationException("Paginação inválida.");

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) != 0)
        {
            if (buffer.Length + read > MaxBytes)
                throw new ApplicationValidationException("O anexo excede o limite de 5 MiB.");
            buffer.Write(chunk, 0, read);
        }
        return buffer.ToArray();
    }
}
