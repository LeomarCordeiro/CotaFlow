namespace CotaFlow.Application;

public enum DeliveryOutcome { Published, Consumed, Duplicate, RetryScheduled, DeadLettered }

public sealed record DeliveryResult(Guid EventId, DeliveryOutcome Outcome, int Attempt, string? ErrorCode = null);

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
