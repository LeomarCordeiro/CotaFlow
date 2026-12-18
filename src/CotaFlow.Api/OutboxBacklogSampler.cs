using CotaFlow.Observability;
using Npgsql;

namespace CotaFlow.Api;

internal sealed class OutboxBacklogSampler(NpgsqlDataSource dataSource, TimeProvider timeProvider,
    ILogger<OutboxBacklogSampler> logger) : BackgroundService
{
    private const string Query = """
        SELECT count(*), greatest(0, extract(epoch FROM statement_timestamp() - min(occurred_at)))::double precision
        FROM cotaflow.proposal_outbox
        WHERE published_at IS NULL AND dead_at IS NULL;
        """;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5), timeProvider);
        try
        {
            do
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    await using var command = dataSource.CreateCommand(Query);
                    await using var reader = await command.ExecuteReaderAsync(timeout.Token);
                    await reader.ReadAsync(timeout.Token);
                    AppTelemetry.RecordOutboxBacklog(reader.GetInt64(0), reader.GetDouble(1),
                        timeProvider.GetUtcNow().ToUnixTimeSeconds());
                }
                catch (Exception error) when (!stoppingToken.IsCancellationRequested &&
                    error is NpgsqlException or OperationCanceledException)
                {
                    logger.LogWarning("Não foi possível medir o acúmulo da outbox PostgreSQL.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
