namespace CotaFlow.Application;

public enum DeliveryOutcome { Published, Consumed, Duplicate, RetryScheduled, DeadLettered }

public sealed record DeliveryResult(Guid EventId, DeliveryOutcome Outcome, int Attempt, string? ErrorCode = null);

public sealed record ProposalEventMessage(Guid EventId, Guid ProposalId, long ProposalVersion,
    string EventType, short SchemaVersion, DateTimeOffset OccurredAt, string? TraceParent)
{
    public bool IsValid() => EventId != Guid.Empty && ProposalId != Guid.Empty && SchemaVersion == 1 &&
        OccurredAt != default && (ProposalVersion, EventType) is
            (1, "proposal.created") or (2, "proposal.submitted") or (3, "proposal.approved" or "proposal.rejected");
}

public interface IProposalEventTransport
{
    Task PublishAsync(ProposalEventMessage message, CancellationToken ct);
}

public sealed record DeliveryRetryPolicy(int MaxAttempts, TimeSpan InitialDelay, TimeSpan MaxDelay)
{
    public TimeSpan DelayAfter(int attempt) =>
        TimeSpan.FromMilliseconds(Math.Min(MaxDelay.TotalMilliseconds,
            InitialDelay.TotalMilliseconds * Math.Pow(2, attempt - 1)));
}

public interface IProposalEventPublisher
{
    Task<DeliveryResult?> PublishNextAsync(DeliveryRetryPolicy retry, CancellationToken ct);
}

public interface IProposalEventConsumer
{
    Task<DeliveryResult?> ConsumeNextAsync(DeliveryRetryPolicy retry, CancellationToken ct);
}
