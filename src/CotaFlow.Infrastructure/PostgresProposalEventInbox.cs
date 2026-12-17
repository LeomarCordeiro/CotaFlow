using CotaFlow.Application;
using Npgsql;

namespace CotaFlow.Infrastructure;

public sealed class PostgresProposalEventInbox(NpgsqlDataSource dataSource)
{
    public async Task<DeliveryOutcome?> ApplyExternalAsync(ProposalEventMessage message, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        // The externally delivered envelope must match a fact already committed by this application.
        await using var verify = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM cotaflow.proposal_outbox
                WHERE event_id = @id AND proposal_id = @proposal AND proposal_version = @version
                  AND event_type = @type AND schema_version = @schema AND occurred_at = @occurred)
            """, connection, tx);
        BindEvent(verify, message);
        verify.Parameters.AddWithValue("schema", message.SchemaVersion);
        if (await verify.ExecuteScalarAsync(ct) is not true)
            return null;

        var outcome = await ApplyAsync(connection, tx, message, ct);
        await tx.CommitAsync(ct);
        return outcome;
    }

    internal static async Task<DeliveryOutcome> ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction tx,
        ProposalEventMessage message, CancellationToken ct)
    {
        await using var inbox = new NpgsqlCommand("""
            INSERT INTO cotaflow.proposal_event_inbox (event_id) VALUES (@id)
            ON CONFLICT (event_id) DO NOTHING
            """, connection, tx);
        inbox.Parameters.AddWithValue("id", message.EventId);
        if (await inbox.ExecuteNonQueryAsync(ct) == 0)
            return DeliveryOutcome.Duplicate;

        await using var project = new NpgsqlCommand("""
            INSERT INTO cotaflow.proposal_event_projection AS projection
                (proposal_id, proposal_version, event_id, event_type, occurred_at)
            VALUES (@proposal, @version, @id, @type, @occurred)
            ON CONFLICT (proposal_id) DO UPDATE
            SET proposal_version = EXCLUDED.proposal_version, event_id = EXCLUDED.event_id,
                event_type = EXCLUDED.event_type, occurred_at = EXCLUDED.occurred_at
            WHERE projection.proposal_version < EXCLUDED.proposal_version
            """, connection, tx);
        BindEvent(project, message);
        await project.ExecuteNonQueryAsync(ct);
        return DeliveryOutcome.Consumed;
    }

    private static void BindEvent(NpgsqlCommand command, ProposalEventMessage message)
    {
        command.Parameters.AddWithValue("id", message.EventId);
        command.Parameters.AddWithValue("proposal", message.ProposalId);
        command.Parameters.AddWithValue("version", message.ProposalVersion);
        command.Parameters.AddWithValue("type", message.EventType);
        command.Parameters.AddWithValue("occurred", message.OccurredAt.ToUniversalTime());
    }
}
