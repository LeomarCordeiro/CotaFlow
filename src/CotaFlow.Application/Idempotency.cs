using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CotaFlow.Domain;

namespace CotaFlow.Application;

public sealed class IdempotencyConflictException()
    : Exception("Idempotency-Key já foi utilizada com outra operação ou conteúdo.") { }

public sealed record CommandIdentity(string Subject, Guid Key, string Fingerprint)
{
    public static CommandIdentity Create(OperationActor actor, Guid key, string action,
        params string?[] values)
    {
        if (key == Guid.Empty)
            throw new ApplicationValidationException("Informe Idempotency-Key no formato UUID não vazio.");
        // Serialize typed fields as an ordered JSON array: no ambiguity from delimiters.
        // The fingerprint identifies action and logical request, not identity or secrets.
        var canonical = JsonSerializer.Serialize(new string?[] { action }.Concat(values));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
        return new(actor.Subject, key, hash);
    }
}

public sealed record ProposalSnapshot(Guid Id, string GroupCode, string ApplicantCode,
    ProposalStatus Status, string? RejectionReason, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, long Version)
{
    public static ProposalSnapshot From(Proposal p) => new(p.Id, p.GroupCode, p.ApplicantCode,
        p.Status, p.RejectionReason, p.CreatedAt, p.UpdatedAt, p.Version);
    public Proposal Restore() => Proposal.Rehydrate(Id, GroupCode, ApplicantCode,
        Status, RejectionReason, CreatedAt, UpdatedAt, Version);
}

public sealed record CommandResult(ProposalSnapshot Snapshot, bool Replayed)
{
    public Proposal Proposal => Snapshot.Restore();
}

public sealed record StoredCommand(string Fingerprint, ProposalSnapshot Snapshot)
{
    public CommandResult Replay(CommandIdentity command)
    {
        if (!string.Equals(Fingerprint, command.Fingerprint, StringComparison.Ordinal))
            throw new IdempotencyConflictException();
        return new CommandResult(Snapshot, true);
    }
}
