using System.Diagnostics;
using CotaFlow.Application;
using CotaFlow.Observability;
using Npgsql;
using NpgsqlTypes;

namespace CotaFlow.Infrastructure;

public sealed class PostgresProposalEventDelivery(NpgsqlDataSource dataSource, IProposalEventTransport? transport = null)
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
        ProposalEventMessage message;
        int attempt;
        await using (var select = new NpgsqlCommand($"""
            SELECT event_id, proposal_id, proposal_version, event_type, schema_version, occurred_at, trace_parent, attempts
            FROM cotaflow.{table}
            WHERE {completedAt} IS NULL AND dead_at IS NULL AND available_at <= statement_timestamp()
            ORDER BY available_at, occurred_at, event_id
            LIMIT 1 FOR UPDATE SKIP LOCKED
            """, connection, transaction))
        await using (var reader = await select.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct))
                return null;
            message = new(reader.GetGuid(0), reader.GetGuid(1), reader.GetInt64(2), reader.GetString(3),
                reader.GetInt16(4), reader.GetFieldValue<DateTimeOffset>(5), reader.IsDBNull(6) ? null : reader.GetString(6));
            attempt = reader.GetInt32(7) + 1;
        }

        var id = message.EventId;
        var messagingSystem = publish && transport is not null ? "aws_sns" : "postgresql";
        ActivityContext.TryParse(message.TraceParent, null, true, out var parent);
        using var span = AppTelemetry.Activities.StartActivity($"outbox.{stage}", activityKind, parent);
        span?.SetTag("messaging.system", messagingSystem);
        span?.SetTag("messaging.message.id", id.ToString());
        span?.SetTag("cotaflow.delivery.attempt", attempt);
        var started = Stopwatch.GetTimestamp();
        await transaction.SaveAsync(Savepoint, ct);
        DeliveryResult result;
        try
        {
            var outcome = publish
                ? await PublishAsync(connection, transaction, message with { TraceParent = span?.Id ?? message.TraceParent }, ct)
                : await PostgresProposalEventInbox.ApplyAsync(connection, transaction, message, ct);
            await using var complete = EventCommand($"""
                UPDATE cotaflow.{table}
                SET {completedAt} = statement_timestamp(), attempts = @attempt, last_error = NULL
                WHERE event_id = @id
                """, connection, transaction, id);
            complete.Parameters.AddWithValue("attempt", attempt);
            await complete.ExecuteNonQueryAsync(ct);
            result = new(id, outcome, attempt);
        }
        catch (Exception error) when (!ct.IsCancellationRequested && error is PostgresException or BrokerOperationException)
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
            var code = error is PostgresException pg ? pg.SqlState : ((BrokerOperationException)error).Code;
            reschedule.Parameters.AddWithValue("error", code);
            reschedule.Parameters.AddWithValue("delay", NpgsqlDbType.Interval, retry.DelayAfter(attempt));
            reschedule.Parameters.AddWithValue("exhausted", exhausted);
            await reschedule.ExecuteNonQueryAsync(ct);
            span?.SetStatus(ActivityStatusCode.Error);
            span?.SetTag("error.type", code);
            result = new(id, exhausted ? DeliveryOutcome.DeadLettered : DeliveryOutcome.RetryScheduled,
                attempt, code);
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
        AppTelemetry.RecordOutboxDelivery(stage, outcomeTag, Stopwatch.GetElapsedTime(started).TotalMilliseconds, messagingSystem);
        return result;
    }

    private async Task<DeliveryOutcome> PublishAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        ProposalEventMessage message, CancellationToken ct)
    {
        if (transport is not null)
        {
            await transport.PublishAsync(message, ct);
            return DeliveryOutcome.Published;
        }
        await using var enqueue = EventCommand("""
            INSERT INTO cotaflow.proposal_event_queue
                (event_id, proposal_id, proposal_version, event_type, schema_version, occurred_at, trace_parent)
            SELECT event_id, proposal_id, proposal_version, event_type, schema_version, occurred_at, @trace
            FROM cotaflow.proposal_outbox WHERE event_id = @id
            ON CONFLICT (event_id) DO NOTHING
            """, connection, tx, message.EventId);
        enqueue.Parameters.AddWithValue("trace", NpgsqlDbType.Varchar, (object?)message.TraceParent ?? DBNull.Value);
        return await enqueue.ExecuteNonQueryAsync(ct) == 0 ? DeliveryOutcome.Duplicate : DeliveryOutcome.Published;
    }

    private static NpgsqlCommand EventCommand(string sql, NpgsqlConnection connection, NpgsqlTransaction tx, Guid id)
    {
        var command = new NpgsqlCommand(sql, connection, tx);
        command.Parameters.AddWithValue("id", id);
        return command;
    }
}
