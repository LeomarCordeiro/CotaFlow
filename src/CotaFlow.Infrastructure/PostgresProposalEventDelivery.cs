using System.Diagnostics;
using CotaFlow.Application;
using CotaFlow.Observability;
using Npgsql;
using NpgsqlTypes;

namespace CotaFlow.Infrastructure;

public sealed class PostgresProposalEventDelivery(NpgsqlDataSource dataSource)
    : IProposalEventPublisher, IProposalEventConsumer
{
    private const string Savepoint = "event_delivery";

    public Task<DeliveryResult?> PublishNextAsync(DeliveryRetryPolicy retry, CancellationToken ct) =>
        DeliverNextAsync(publish: true, retry, ct);

    public Task<DeliveryResult?> ConsumeNextAsync(DeliveryRetryPolicy retry, CancellationToken ct) =>
        DeliverNextAsync(publish: false, retry, ct);

    private async Task<DeliveryResult?> DeliverNextAsync(bool publish, DeliveryRetryPolicy retry, CancellationToken ct)
    {
        // SQL identifiers are fixed here. Event values and scheduling parameters are bound separately.
        var (table, completedAt, stage, activityKind) = publish
            ? ("proposal_outbox", "published_at", "publish", ActivityKind.Producer)
            : ("proposal_event_queue", "consumed_at", "consume", ActivityKind.Consumer);
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        Guid id;
        int attempt;
        string? traceParent;
        await using (var select = new NpgsqlCommand($"""
            SELECT event_id, attempts, trace_parent
            FROM cotaflow.{table}
            WHERE {completedAt} IS NULL AND dead_at IS NULL AND available_at <= statement_timestamp()
            ORDER BY available_at, occurred_at, event_id
            LIMIT 1 FOR UPDATE SKIP LOCKED
            """, connection, transaction))
        await using (var reader = await select.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
                return null;
            id = reader.GetGuid(0);
            attempt = reader.GetInt32(1) + 1;
            traceParent = reader.IsDBNull(2) ? null : reader.GetString(2);
        }

        ActivityContext.TryParse(traceParent, null, true, out var parent);
        using var span = AppTelemetry.Activities.StartActivity($"outbox.{stage}", activityKind, parent);
        span?.SetTag("messaging.system", "postgresql");
        span?.SetTag("messaging.message.id", id.ToString());
        span?.SetTag("cotaflow.delivery.attempt", attempt);
        var started = Stopwatch.GetTimestamp();
        await transaction.SaveAsync(Savepoint, ct);
        DeliveryResult result;
        try
        {
            var outcome = publish
                ? await PublishAsync(connection, transaction, id, span?.Id ?? traceParent, ct)
                : await ConsumeAsync(connection, transaction, id, ct);
            await using var complete = EventCommand($"""
                UPDATE cotaflow.{table}
                SET {completedAt} = statement_timestamp(), attempts = @attempt, last_error = NULL
                WHERE event_id = @id
                """, connection, transaction, id);
            complete.Parameters.AddWithValue("attempt", attempt);
            await complete.ExecuteNonQueryAsync(ct);
            result = new(id, outcome, attempt);
        }
        catch (PostgresException error) when (!ct.IsCancellationRequested)
        {
            // Keep the claim lock and discard every partial effect of this attempt.
            await transaction.RollbackAsync(Savepoint, ct);
            var exhausted = attempt >= retry.MaxAttempts;
            await using var reschedule = EventCommand($"""
                UPDATE cotaflow.{table}
                SET attempts = @attempt, last_error = @error,
                    available_at = statement_timestamp() + @delay,
                    dead_at = CASE WHEN @exhausted THEN statement_timestamp() END
                WHERE event_id = @id
                """, connection, transaction, id);
            reschedule.Parameters.AddWithValue("attempt", attempt);
            reschedule.Parameters.AddWithValue("error", error.SqlState);
            reschedule.Parameters.AddWithValue("delay", NpgsqlDbType.Interval, retry.DelayAfter(attempt));
            reschedule.Parameters.AddWithValue("exhausted", exhausted);
            await reschedule.ExecuteNonQueryAsync(ct);
            span?.SetStatus(ActivityStatusCode.Error);
            span?.SetTag("error.type", error.SqlState);
            result = new(id, exhausted ? DeliveryOutcome.DeadLettered : DeliveryOutcome.RetryScheduled,
                attempt, error.SqlState);
        }

        await transaction.CommitAsync(ct);
        var outcomeTag = result.Outcome switch
        {
            DeliveryOutcome.Published => "published",
            DeliveryOutcome.Consumed => "consumed",
            DeliveryOutcome.Duplicate => "duplicate",
            DeliveryOutcome.RetryScheduled => "retry",
            DeliveryOutcome.DeadLettered => "dead_lettered",
            _ => throw new InvalidOperationException()
        };
        span?.SetTag("cotaflow.delivery.outcome", outcomeTag);
        AppTelemetry.RecordOutboxDelivery(stage, outcomeTag, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        return result;
    }

    private static async Task<DeliveryOutcome> PublishAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        Guid id, string? traceParent, CancellationToken ct)
    {
        await using var enqueue = EventCommand("""
            INSERT INTO cotaflow.proposal_event_queue
                (event_id, proposal_id, proposal_version, event_type, schema_version, occurred_at, trace_parent)
            SELECT event_id, proposal_id, proposal_version, event_type, schema_version, occurred_at, @trace
            FROM cotaflow.proposal_outbox WHERE event_id = @id
            ON CONFLICT (event_id) DO NOTHING
            """, connection, tx, id);
        enqueue.Parameters.AddWithValue("trace", NpgsqlDbType.Varchar, (object?)traceParent ?? DBNull.Value);
        return await enqueue.ExecuteNonQueryAsync(ct) == 0 ? DeliveryOutcome.Duplicate : DeliveryOutcome.Published;
    }

    private static async Task<DeliveryOutcome> ConsumeAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        Guid id, CancellationToken ct)
    {
        await using var inbox = EventCommand("""
            INSERT INTO cotaflow.proposal_event_inbox (event_id) VALUES (@id)
            ON CONFLICT (event_id) DO NOTHING
            """, connection, tx, id);
        if (await inbox.ExecuteNonQueryAsync(ct) == 0)
            return DeliveryOutcome.Duplicate;

        await using var project = EventCommand("""
            INSERT INTO cotaflow.proposal_event_projection AS projection
                (proposal_id, proposal_version, event_id, event_type, occurred_at)
            SELECT proposal_id, proposal_version, event_id, event_type, occurred_at
            FROM cotaflow.proposal_event_queue WHERE event_id = @id
            ON CONFLICT (proposal_id) DO UPDATE
            SET proposal_version = EXCLUDED.proposal_version, event_id = EXCLUDED.event_id,
                event_type = EXCLUDED.event_type, occurred_at = EXCLUDED.occurred_at
            WHERE projection.proposal_version < EXCLUDED.proposal_version
            """, connection, tx, id);
        await project.ExecuteNonQueryAsync(ct);
        return DeliveryOutcome.Consumed;
    }

    private static NpgsqlCommand EventCommand(string sql, NpgsqlConnection connection, NpgsqlTransaction tx, Guid id)
    {
        var command = new NpgsqlCommand(sql, connection, tx);
        command.Parameters.AddWithValue("id", id);
        return command;
    }
}
