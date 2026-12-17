using CotaFlow.Application;
using Npgsql;

namespace CotaFlow.Infrastructure;

public sealed class PostgresProposalAttachments(NpgsqlDataSource source) : IProposalAttachmentRepository
{
    private const string Columns = "id, proposal_id, file_name, size_bytes, sha256, completed_at";

    public async Task<AttachmentRecord> ReserveAsync(AttachmentRecord request, string subject, Guid key, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT INTO cotaflow.proposal_attachments
                    (id, proposal_id, actor_subject, idempotency_key, file_name, size_bytes, sha256)
                VALUES (@id, @proposal, @subject, @key, @name, @size, @hash)
                ON CONFLICT (proposal_id, actor_subject, idempotency_key) DO NOTHING
                """;
            insert.Parameters.AddWithValue("id", request.Id);
            insert.Parameters.AddWithValue("proposal", request.ProposalId);
            insert.Parameters.AddWithValue("subject", subject);
            insert.Parameters.AddWithValue("key", key);
            insert.Parameters.AddWithValue("name", request.FileName);
            insert.Parameters.AddWithValue("size", request.SizeBytes);
            insert.Parameters.AddWithValue("hash", request.Sha256);
            await insert.ExecuteNonQueryAsync(ct);
        }
        await using var query = connection.CreateCommand();
        query.CommandText = $"""
            SELECT {Columns} FROM cotaflow.proposal_attachments
            WHERE proposal_id = @proposal AND actor_subject = @subject AND idempotency_key = @key
            """;
        query.Parameters.AddWithValue("proposal", request.ProposalId);
        query.Parameters.AddWithValue("subject", subject);
        query.Parameters.AddWithValue("key", key);
        return await ReadOneAsync(query, ct) ?? throw new InvalidOperationException("Reserva de anexo ausente.");
    }

    public async Task<(AttachmentRecord Record, bool CompletedNow)> CompleteAsync(AttachmentRecord attachment,
        OperationActor actor, CancellationToken ct)
    {
        await using var connection = await source.OpenConnectionAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        await using var update = new NpgsqlCommand($"""
            UPDATE cotaflow.proposal_attachments SET completed_at = statement_timestamp()
            WHERE id = @id AND completed_at IS NULL RETURNING {Columns}
            """, connection, tx);
        update.Parameters.AddWithValue("id", attachment.Id);
        var row = await ReadOneAsync(update, ct);
        if (row is null)
        {
            await using var query = new NpgsqlCommand($"""
                SELECT {Columns} FROM cotaflow.proposal_attachments
                WHERE id = @id AND completed_at IS NOT NULL
                """, connection, tx);
            query.Parameters.AddWithValue("id", attachment.Id);
            var completed = await ReadOneAsync(query, ct) ??
                throw new InvalidOperationException("Anexo concluído ausente.");
            await tx.CommitAsync(ct);
            return (completed, false);
        }
        await using var audit = new NpgsqlCommand(AuditInsert, connection, tx);
        BindAudit(audit, attachment.Id, actor, "Uploaded");
        await audit.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return (row, true);
    }

    public async Task<AttachmentRecord?> FindAsync(Guid proposalId, Guid id, CancellationToken ct)
    {
        await using var query = source.CreateCommand($"""
            SELECT {Columns} FROM cotaflow.proposal_attachments
            WHERE id = @id AND proposal_id = @proposal AND completed_at IS NOT NULL
            """);
        query.Parameters.AddWithValue("id", id);
        query.Parameters.AddWithValue("proposal", proposalId);
        return await ReadOneAsync(query, ct);
    }

    public async Task<IReadOnlyList<AttachmentMetadata>> ListAsync(Guid proposalId, int offset, int size, CancellationToken ct)
    {
        await using var query = source.CreateCommand("""
            SELECT id, file_name, size_bytes, completed_at FROM cotaflow.proposal_attachments
            WHERE proposal_id = @proposal AND completed_at IS NOT NULL
            ORDER BY completed_at, id LIMIT @size OFFSET @offset
            """);
        BindPage(query, proposalId, offset, size);
        await using var reader = await query.ExecuteReaderAsync(ct);
        var items = new List<AttachmentMetadata>();
        while (await reader.ReadAsync(ct))
            items.Add(new(reader.GetGuid(0), reader.GetString(1), reader.GetInt32(2), reader.GetFieldValue<DateTimeOffset>(3)));
        return items;
    }

    public async Task<IReadOnlyList<AttachmentAudit>> ReadAuditAsync(Guid proposalId, int offset, int size, CancellationToken ct)
    {
        await using var query = source.CreateCommand("""
            SELECT e.id, e.attachment_id, e.action, e.actor_subject, e.actor_role, e.occurred_at
            FROM cotaflow.proposal_attachment_audit e
            JOIN cotaflow.proposal_attachments a ON a.id = e.attachment_id
            WHERE a.proposal_id = @proposal ORDER BY e.id LIMIT @size OFFSET @offset
            """);
        BindPage(query, proposalId, offset, size);
        await using var reader = await query.ExecuteReaderAsync(ct);
        var items = new List<AttachmentAudit>();
        while (await reader.ReadAsync(ct))
            items.Add(new(reader.GetInt64(0), reader.GetGuid(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5)));
        return items;
    }

    public async Task RecordDownloadAsync(Guid attachmentId, OperationActor actor, CancellationToken ct)
    {
        await using var command = source.CreateCommand(AuditInsert);
        BindAudit(command, attachmentId, actor, "Downloaded");
        await command.ExecuteNonQueryAsync(ct);
    }

    private const string AuditInsert = """
        INSERT INTO cotaflow.proposal_attachment_audit (attachment_id, actor_subject, actor_role, action)
        VALUES (@id, @subject, @role, @action)
        """;

    private static void BindAudit(NpgsqlCommand command, Guid id, OperationActor actor, string action)
    {
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("subject", actor.Subject);
        command.Parameters.AddWithValue("role", actor.Role.ToString());
        command.Parameters.AddWithValue("action", action);
    }

    private static void BindPage(NpgsqlCommand command, Guid proposalId, int offset, int size)
    {
        command.Parameters.AddWithValue("proposal", proposalId);
        command.Parameters.AddWithValue("offset", offset);
        command.Parameters.AddWithValue("size", size);
    }

    private static async Task<AttachmentRecord?> ReadOneAsync(NpgsqlCommand command, CancellationToken ct)
    {
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct)
            ? new(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), reader.GetInt32(3),
                reader.GetFieldValue<byte[]>(4), reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5))
            : null;
    }
}
