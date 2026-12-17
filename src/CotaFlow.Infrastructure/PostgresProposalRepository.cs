using System.Data;
using System.Diagnostics;
using System.Text.Json;
using CotaFlow.Application;
using CotaFlow.Domain;
using Npgsql;
using NpgsqlTypes;

namespace CotaFlow.Infrastructure;

/// <summary>
/// PostgreSQL outbound adapter. Domain and Application do not reference Npgsql.
/// All user-supplied values are SQL parameters, never interpolated into commands.
/// </summary>
public sealed class PostgresProposalRepository(NpgsqlDataSource dataSource) : IProposalRepository
{
    private const string Columns =
        "id, group_code, applicant_code, status, rejection_reason, created_at, updated_at, version";

    public async Task<CommandResult?> FindReplayAsync(CommandIdentity command, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        return await FindReplayCoreAsync(connection, null, command, ct);
    }

    public async Task<CommandResult> CommitAsync(CommandIdentity command, Proposal? expected, Proposal next,
        ProposalAuditEntry audit, CancellationToken ct)
    {
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // Serialize only requests sharing the same actor/key. Hash collisions serialize
        // unrelated requests but cannot merge them (lookup uses the exact primary key).
        await using (var advisory = new NpgsqlCommand("""
            SELECT pg_advisory_xact_lock(hashtextextended(@actor || ':' || CAST(@key AS text), 0))
            """, connection, transaction))
        {
            AddCommandKey(advisory, command);
            await advisory.ExecuteNonQueryAsync(ct);
        }

        if (await FindReplayCoreAsync(connection, transaction, command, ct) is { } replay)
        {
            await transaction.CommitAsync(ct);
            return replay;
        }

        audit.ValidateFor(expected, next);
        if (audit.ActorSubject != command.Subject) throw new ArgumentException("Ator incompatível.");
        var change = next.Change ?? throw new ArgumentException("Proposta sem evento de alteração.", nameof(next));
        if (expected is null)
            await InsertProposalAsync(connection, transaction, next, ct);
        else if (!await UpdateProposalAsync(connection, transaction, expected, next, ct))
            throw new ProposalConflictException();

        await InsertAuditAsync(connection, transaction, audit, ct);
        var snapshot = ProposalSnapshot.From(next);
        await using (var record = new NpgsqlCommand("""
            INSERT INTO cotaflow.idempotency_records
                (actor_subject, idempotency_key, fingerprint, proposal_id, result_json)
            VALUES (@actor, @key, @fingerprint, @proposal_id, @result)
            """, connection, transaction))
        {
            AddCommandKey(record, command);
            record.Parameters.AddWithValue("fingerprint", NpgsqlDbType.Varchar, command.Fingerprint);
            record.Parameters.AddWithValue("proposal_id", NpgsqlDbType.Uuid, next.Id);
            record.Parameters.AddWithValue("result", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(snapshot));
            await record.ExecuteNonQueryAsync(ct);
        }
        await InsertOutboxEventAsync(connection, transaction, change, ct);
        await transaction.CommitAsync(ct);
        return new CommandResult(snapshot, false);
    }

    private static async Task InsertOutboxEventAsync(NpgsqlConnection connection, NpgsqlTransaction transaction,
        ProposalEvent change, CancellationToken ct)
    {
        var eventType = change.Kind switch
        {
            ProposalEventKind.Created => "proposal.created",
            ProposalEventKind.Submitted => "proposal.submitted",
            ProposalEventKind.Approved => "proposal.approved",
            ProposalEventKind.Rejected => "proposal.rejected",
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        await using var insert = new NpgsqlCommand("""
            INSERT INTO cotaflow.proposal_outbox
                (event_id, proposal_id, proposal_version, event_type, occurred_at, trace_parent)
            VALUES (@event_id, @proposal_id, @version, @type, @occurred_at, @trace_parent)
            """, connection, transaction);
        insert.Parameters.AddWithValue("event_id", NpgsqlDbType.Uuid, change.Id);
        insert.Parameters.AddWithValue("proposal_id", NpgsqlDbType.Uuid, change.ProposalId);
        insert.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, change.ProposalVersion);
        insert.Parameters.AddWithValue("type", NpgsqlDbType.Text, eventType);
        insert.Parameters.AddWithValue("occurred_at", NpgsqlDbType.TimestampTz, change.OccurredAt.ToUniversalTime());
        var traceParent = Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;
        insert.Parameters.AddWithValue("trace_parent", NpgsqlDbType.Varchar, (object?)traceParent ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync(ct);
    }

    private static async Task<CommandResult?> FindReplayCoreAsync(NpgsqlConnection connection,
        NpgsqlTransaction? transaction, CommandIdentity command, CancellationToken ct)
    {
        await using var query = new NpgsqlCommand("""
            SELECT fingerprint, result_json
            FROM cotaflow.idempotency_records
            WHERE actor_subject = @actor AND idempotency_key = @key
            """, connection, transaction);
        AddCommandKey(query, command);
        await using var reader = await query.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        var stored = new StoredCommand(reader.GetString(0).TrimEnd(),
            JsonSerializer.Deserialize<ProposalSnapshot>(reader.GetString(1))
            ?? throw new InvalidOperationException("Snapshot de idempotência ausente."));
        return stored.Replay(command);
    }

    private static void AddCommandKey(NpgsqlCommand command, CommandIdentity identity)
    {
        command.Parameters.AddWithValue("actor", NpgsqlDbType.Varchar, identity.Subject);
        command.Parameters.AddWithValue("key", NpgsqlDbType.Uuid, identity.Key);
    }

    private static async Task InsertProposalAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, Proposal proposal, CancellationToken ct)
    {
        const string sql = """
            INSERT INTO cotaflow.proposals
                (id, group_code, applicant_code, status, rejection_reason, created_at, updated_at, version)
            VALUES
                (@id, @group_code, @applicant_code, @status, @reason, @created_at, @updated_at, @version)
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, proposal.Id);
        command.Parameters.AddWithValue("group_code", NpgsqlDbType.Varchar, proposal.GroupCode);
        command.Parameters.AddWithValue("applicant_code", NpgsqlDbType.Varchar, proposal.ApplicantCode);
        AddStateParameters(command, proposal);
        command.Parameters.AddWithValue("created_at", NpgsqlDbType.TimestampTz, proposal.CreatedAt.ToUniversalTime());
        try { await command.ExecuteNonQueryAsync(ct); }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation &&
                                           ex.ConstraintName == "proposals_pkey")
        { throw new ProposalConflictException(); }
    }

    public async Task<Proposal?> FindAsync(Guid id, CancellationToken ct)
    {
        // Columns is a compile-time constant, not input.
        await using var command = dataSource.CreateCommand(
            $"SELECT {Columns} FROM cotaflow.proposals WHERE id = @id");
        command.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadProposal(reader) : null;
    }

    public async Task<ProposalPage> ListAsync(ProposalStatus? status, int page, int size,
        CancellationToken ct)
    {
        // Use two fixed SQL variants instead of concatenating user input.
        var where = status is null ? "" : " WHERE status = @filter_status";
        await using var connection = await dataSource.OpenConnectionAsync(ct);
        // Count and page share a consistent snapshot, even during concurrent writes.
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        await using var count = new NpgsqlCommand(
            "SELECT count(*) FROM cotaflow.proposals" + where, connection, transaction);
        if (status is not null)
            count.Parameters.AddWithValue("filter_status", NpgsqlDbType.Varchar, status.Value.ToString());
        var total = checked((int)(long)(await count.ExecuteScalarAsync(ct)
            ?? throw new InvalidOperationException("Contagem ausente.")));

        await using var select = new NpgsqlCommand(
            $"SELECT {Columns} FROM cotaflow.proposals" + where +
            " ORDER BY created_at DESC, id ASC LIMIT @limit OFFSET @offset", connection, transaction);
        if (status is not null)
            select.Parameters.AddWithValue("filter_status", NpgsqlDbType.Varchar, status.Value.ToString());
        select.Parameters.AddWithValue("limit", NpgsqlDbType.Integer, size);
        select.Parameters.AddWithValue("offset", NpgsqlDbType.Integer, checked((page - 1) * size));

        var items = new List<Proposal>();
        await using (var reader = await select.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                items.Add(ReadProposal(reader));
        }
        await transaction.CommitAsync(ct);
        return new ProposalPage(items, page, size, total);
    }

    private static async Task<bool> UpdateProposalAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, Proposal expected, Proposal updated, CancellationToken ct)
    {
        if (updated.Id != expected.Id || updated.Version != expected.Version + 1 ||
            updated.GroupCode != expected.GroupCode || updated.ApplicantCode != expected.ApplicantCode ||
            updated.CreatedAt != expected.CreatedAt)
            throw new ArgumentException("Snapshot incompatível.", nameof(updated));

        const string sql = """
            UPDATE cotaflow.proposals
                SET status = @status, rejection_reason = @reason,
                    updated_at = @updated_at, version = @version
                WHERE id = @id AND version = @expected_version AND status = @expected_status
            """;
        await using var command = new NpgsqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, expected.Id);
        command.Parameters.AddWithValue("expected_version", NpgsqlDbType.Bigint, expected.Version);
        command.Parameters.AddWithValue("expected_status", NpgsqlDbType.Varchar, expected.Status.ToString());
        AddStateParameters(command, updated);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<IReadOnlyList<ProposalAuditEntry>> ReadAuditAsync(Guid id, CancellationToken ct)
    {
        await using var command = dataSource.CreateCommand("""
            SELECT id, proposal_id, actor_subject, actor_role, action,
                   from_status, to_status, proposal_version, occurred_at
            FROM cotaflow.proposal_audit
            WHERE proposal_id = @id
            ORDER BY proposal_version
            """);
        command.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var entries = new List<ProposalAuditEntry>();
        while (await reader.ReadAsync(ct))
        {
            entries.Add(new ProposalAuditEntry(reader.GetGuid(0), reader.GetGuid(1),
                reader.GetString(2), Enum.Parse<ActorRole>(reader.GetString(3)),
                Enum.Parse<AuditAction>(reader.GetString(4)),
                reader.IsDBNull(5) ? null : Enum.Parse<ProposalStatus>(reader.GetString(5)),
                Enum.Parse<ProposalStatus>(reader.GetString(6)), reader.GetInt64(7),
                reader.GetFieldValue<DateTimeOffset>(8)));
        }
        return entries;
    }

    private static async Task InsertAuditAsync(NpgsqlConnection connection,
        NpgsqlTransaction transaction, ProposalAuditEntry audit, CancellationToken ct)
    {
        await using var command = new NpgsqlCommand("""
            INSERT INTO cotaflow.proposal_audit
                (id, proposal_id, actor_subject, actor_role, action, from_status,
                 to_status, proposal_version, occurred_at)
            VALUES (@id, @proposal_id, @actor, @role, @action, @from_status,
                    @to_status, @version, @occurred_at)
            """, connection, transaction);
        command.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, audit.Id);
        command.Parameters.AddWithValue("proposal_id", NpgsqlDbType.Uuid, audit.ProposalId);
        command.Parameters.AddWithValue("actor", NpgsqlDbType.Varchar, audit.ActorSubject);
        command.Parameters.AddWithValue("role", NpgsqlDbType.Varchar, audit.ActorRole.ToString());
        command.Parameters.AddWithValue("action", NpgsqlDbType.Varchar, audit.Action.ToString());
        command.Parameters.AddWithValue("from_status", NpgsqlDbType.Varchar, (object?)audit.FromStatus?.ToString() ?? DBNull.Value);
        command.Parameters.AddWithValue("to_status", NpgsqlDbType.Varchar, audit.ToStatus.ToString());
        command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, audit.ProposalVersion);
        command.Parameters.AddWithValue("occurred_at", NpgsqlDbType.TimestampTz, audit.OccurredAt.ToUniversalTime());
        await command.ExecuteNonQueryAsync(ct);
    }

    private static void AddStateParameters(NpgsqlCommand command, Proposal proposal)
    {
        command.Parameters.AddWithValue("status", NpgsqlDbType.Varchar, proposal.Status.ToString());
        command.Parameters.AddWithValue("reason", NpgsqlDbType.Varchar,
            (object?)proposal.RejectionReason ?? DBNull.Value);
        command.Parameters.AddWithValue("updated_at", NpgsqlDbType.TimestampTz, proposal.UpdatedAt.ToUniversalTime());
        command.Parameters.AddWithValue("version", NpgsqlDbType.Bigint, proposal.Version);
    }

    private static Proposal ReadProposal(NpgsqlDataReader reader) =>
        Proposal.Rehydrate(
            reader.GetGuid(0), reader.GetString(1), reader.GetString(2),
            Enum.Parse<ProposalStatus>(reader.GetString(3), ignoreCase: false),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetFieldValue<DateTimeOffset>(5), reader.GetFieldValue<DateTimeOffset>(6),
            reader.GetInt64(7));
}
