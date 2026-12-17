namespace CotaFlow.Domain;

public enum ProposalStatus { Draft, Submitted, Approved, Rejected }

public enum DomainError { Validation, InvalidTransition }

public sealed class DomainException(DomainError error, string message) : Exception(message)
{
    public DomainError Error { get; } = error;
}

/// <summary>
/// Aggregate for an educational proposal workflow. Immutable snapshots prevent
/// bypassing domain transitions and permit optimistic concurrency in adapters.
/// </summary>
public sealed class Proposal
{
    public Guid Id { get; }
    public string GroupCode { get; }
    public string ApplicantCode { get; }
    public ProposalStatus Status { get; }
    public string? RejectionReason { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset UpdatedAt { get; }
    public long Version { get; }
    public ProposalEvent? Change { get; }

    private Proposal(Guid id, string groupCode, string applicantCode,
        ProposalStatus status, string? rejectionReason,
        DateTimeOffset createdAt, DateTimeOffset updatedAt, long version, ProposalEventKind? eventKind = null)
    {
        Id = id;
        GroupCode = groupCode;
        ApplicantCode = applicantCode;
        Status = status;
        RejectionReason = rejectionReason;
        CreatedAt = createdAt;
        UpdatedAt = updatedAt;
        Version = version;
        Change = eventKind is { } kind
            ? new ProposalEvent(Guid.NewGuid(), id, version, kind, updatedAt)
            : null;
    }

    public static Proposal Create(string? groupCode, string? applicantCode,
        DateTimeOffset now) =>
        new(Guid.NewGuid(), NormalizeCode(groupCode, "groupCode"),
            NormalizeCode(applicantCode, "applicantCode"),
            ProposalStatus.Draft, null, now, now, 1, ProposalEventKind.Created);

    // Reconstitute an existing aggregate; never create a new identity when reading storage.
    public static Proposal Rehydrate(Guid id, string groupCode, string applicantCode,
        ProposalStatus status, string? reason, DateTimeOffset createdAt,
        DateTimeOffset updatedAt, long version)
    {
        var expectedVersion = status switch
        {
            ProposalStatus.Draft => 1L,
            ProposalStatus.Submitted => 2L,
            ProposalStatus.Approved or ProposalStatus.Rejected => 3L,
            _ => 0L
        };
        if (id == Guid.Empty || expectedVersion == 0 || version != expectedVersion ||
            updatedAt < createdAt ||
            !IsCanonicalCode(groupCode) || !IsCanonicalCode(applicantCode) ||
            (status == ProposalStatus.Rejected
                ? string.IsNullOrWhiteSpace(reason) || reason.Length > 240 || reason != reason.Trim()
                : reason is not null))
            throw new InvalidOperationException("Snapshot de proposta inconsistente.");
        return new(id, groupCode, applicantCode, status, reason, createdAt, updatedAt, version);
    }

    public Proposal Submit(DateTimeOffset now) =>
        Transition(ProposalStatus.Draft, ProposalStatus.Submitted, null, now, ProposalEventKind.Submitted);

    public Proposal Approve(DateTimeOffset now) =>
        Transition(ProposalStatus.Submitted, ProposalStatus.Approved, null, now, ProposalEventKind.Approved);

    public Proposal Reject(string? reason, DateTimeOffset now)
    {
        reason = reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 240)
            throw new DomainException(DomainError.Validation,
                "Informe um motivo de rejeição com 1 a 240 caracteres.");

        return Transition(ProposalStatus.Submitted, ProposalStatus.Rejected, reason, now, ProposalEventKind.Rejected);
    }

    private Proposal Transition(ProposalStatus expected, ProposalStatus next,
        string? reason, DateTimeOffset now, ProposalEventKind eventKind)
    {
        if (Status != expected)
            throw new DomainException(DomainError.InvalidTransition,
                $"Não é possível passar de {Status} para {next}.");

        return new(Id, GroupCode, ApplicantCode, next, reason, CreatedAt,
            now < UpdatedAt ? UpdatedAt : now, checked(Version + 1), eventKind);
    }

    private static bool IsCanonicalCode(string? value) =>
        !string.IsNullOrEmpty(value) && value.Length <= 64 &&
        value.All(c => c is >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_');

    private static string NormalizeCode(string? value, string field)
    {
        value = value?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 64 ||
            !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new DomainException(DomainError.Validation,
                $"{field}: use de 1 a 64 caracteres alfanuméricos ASCII, - ou _.");

        return value.ToUpperInvariant();
    }
}
