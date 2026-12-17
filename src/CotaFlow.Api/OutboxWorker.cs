using CotaFlow.Application;
using CotaFlow.Infrastructure;
using Microsoft.Extensions.Options;
using Npgsql;

namespace CotaFlow.Api;

public sealed class OutboxSettings
{
    public int PollMilliseconds { get; init; } = 500;
    public int MaxAttempts { get; init; } = 5;
    public int InitialDelaySeconds { get; init; } = 1;
    public int MaxDelaySeconds { get; init; } = 30;

    public bool IsValid() => PollMilliseconds is >= 100 and <= 60_000 &&
        MaxAttempts is >= 1 and <= 20 && InitialDelaySeconds >= 1 &&
        MaxDelaySeconds >= InitialDelaySeconds && MaxDelaySeconds <= 3600;
}

public sealed class OutboxWorker(IProposalEventPublisher publisher, IProposalEventConsumer consumer,
    IOptions<OutboxSettings> settings, TimeProvider timeProvider, ILogger<OutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var publish = RunAsync("publish", publisher.PublishNextAsync, lifetime.Token);
        var consume = RunAsync("consume", consumer.ConsumeNextAsync, lifetime.Token);
        await Task.WhenAny(publish, consume);
        await lifetime.CancelAsync();
        await Task.WhenAll(publish, consume);
    }

    private async Task RunAsync(string stage, Func<DeliveryRetryPolicy, CancellationToken, Task<DeliveryResult?>> next,
        CancellationToken ct)
    {
        var config = settings.Value;
        var poll = TimeSpan.FromMilliseconds(config.PollMilliseconds);
        var retry = new DeliveryRetryPolicy(config.MaxAttempts, TimeSpan.FromSeconds(config.InitialDelaySeconds),
            TimeSpan.FromSeconds(config.MaxDelaySeconds));
        var consecutiveErrors = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                DeliveryResult? result;
                try
                {
                    result = await next(retry, ct);
                    consecutiveErrors = 0;
                }
                catch (Exception error) when (!ct.IsCancellationRequested && error is NpgsqlException or BrokerOperationException)
                {
                    // A failure outside the delivery transaction cannot be recorded against the event.
                    consecutiveErrors = Math.Min(consecutiveErrors + 1, 20);
                    var code = error is NpgsqlException pg ? pg.SqlState : ((BrokerOperationException)error).Code;
                    logger.LogWarning("Outbox {Stage} dependency unavailable, consecutive failures {Failures}, code {Code}",
                        stage, consecutiveErrors, code);
                    await Task.Delay(retry.DelayAfter(consecutiveErrors), timeProvider, ct);
                    continue;
                }

                if (result is null)
                    await Task.Delay(poll, timeProvider, ct);
                else if (result.Outcome == DeliveryOutcome.DeadLettered)
                    logger.LogError("Outbox {Stage} moved event {EventId} to dead letter after {Attempt} attempts, code {Code}",
                        stage, result.EventId, result.Attempt, result.ErrorCode);
                else if (result.Outcome == DeliveryOutcome.RetryScheduled)
                    logger.LogWarning("Outbox {Stage} scheduled retry for event {EventId} after attempt {Attempt}, code {Code}",
                        stage, result.EventId, result.Attempt, result.ErrorCode);
                else
                    logger.LogDebug("Outbox {Stage} handled event {EventId} on attempt {Attempt} with {Outcome}",
                        stage, result.EventId, result.Attempt, result.Outcome);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The interrupted transaction rolls back and leaves the delivery available for another worker.
        }
    }
}
