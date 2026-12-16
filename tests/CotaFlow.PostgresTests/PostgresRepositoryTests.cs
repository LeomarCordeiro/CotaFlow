using CotaFlow.Application;
using CotaFlow.Domain;
using CotaFlow.Infrastructure;
using Npgsql;
using NpgsqlTypes;
using Xunit;

namespace CotaFlow.PostgresTests;

public sealed class PostgresRepositoryTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly OperationActor Operator = new("operator", ActorRole.Operator);
    private static readonly OperationActor Reviewer = new("reviewer", ActorRole.Reviewer);

    private sealed class OpenCatalog : IGroupCatalog
    {
        public Task<GroupCatalogEntry?> FindAsync(string code, CancellationToken ct) =>
            Task.FromResult<GroupCatalogEntry?>(new GroupCatalogEntry(code, true));
    }

    [Fact]
    public async Task Concurrent_same_key_replays_across_connections_and_after_state_changes()
    {
        var cs = RequireDedicatedTestDatabase();
        var id = Guid.Empty;
        await using var source = NpgsqlDataSource.Create(cs);
        try
        {
            var repo = new PostgresProposalRepository(source);
            var service = new ProposalService(repo, TimeProvider.System, new OpenCatalog());
            await using var secondSource = NpgsqlDataSource.Create(cs);
            var second = new PostgresProposalRepository(secondSource);
            var other = new ProposalService(second, TimeProvider.System, new OpenCatalog());
            var key = Guid.NewGuid();
            var creates = await Task.WhenAll(
                service.CreateAsync(Operator, key, "GRP-TEST", "CAND-TEST", Ct),
                other.CreateAsync(Operator, key, "GRP-TEST", "CAND-TEST", Ct));
            id = creates[0].Snapshot.Id;
            Assert.Equal(creates[0].Snapshot, creates[1].Snapshot);
            Assert.Single(creates, x => x.Replayed);
            var submitKey = Guid.NewGuid();
            var submissions = await Task.WhenAll(
                service.SubmitAsync(Operator, submitKey, id, Ct),
                other.SubmitAsync(Operator, submitKey, id, Ct));
            Assert.Equal(submissions[0].Snapshot, submissions[1].Snapshot);
            Assert.Single(submissions, x => x.Replayed);
            var approved = await service.ApproveAsync(Reviewer, Guid.NewGuid(), id, Ct);
            Assert.Equal(3L, approved.Snapshot.Version);
            var replay = await other.CreateAsync(Operator, key, "GRP-TEST", "CAND-TEST", Ct);
            Assert.True(replay.Replayed);
            Assert.Equal(ProposalStatus.Draft, replay.Snapshot.Status);
            await Assert.ThrowsAsync<IdempotencyConflictException>(() =>
                other.CreateAsync(Operator, key, "GRP-TEST", "CAND-OTHER", Ct));
            var reread = await second.FindAsync(id, Ct);
            Assert.NotNull(reread);
            Assert.Equal(ProposalStatus.Approved, reread.Status);
            Assert.Equal(3L, reread.Version);
            var history = await second.ReadAuditAsync(id, Ct);
            Assert.Collection(history,
                e => Assert.Equal(AuditAction.Created, e.Action),
                e => Assert.Equal(AuditAction.Submitted, e.Action),
                e => { Assert.Equal(AuditAction.Approved, e.Action); Assert.Equal("reviewer", e.ActorSubject); });

            var page = await repo.ListAsync(ProposalStatus.Approved, 1, 100, Ct);
            Assert.True(page.Total >= 1);
            Assert.All(page.Items, x => Assert.Equal(ProposalStatus.Approved, x.Status));
            Assert.InRange(page.Items.Count, 0, 100);
        }
        finally
        {
            if (id != Guid.Empty) await DeleteOwnRowAsync(source, id);
        }
    }

    [Fact]
    public async Task Rejection_reason_round_trips_and_database_enforces_constraint()
    {
        var cs = RequireDedicatedTestDatabase();
        var id = Guid.Empty;
        await using var source = NpgsqlDataSource.Create(cs);
        try
        {
            var repo = new PostgresProposalRepository(source);
            var service = new ProposalService(repo, TimeProvider.System, new OpenCatalog());
            var p = await service.CreateAsync(Operator, Guid.NewGuid(), "GRP-TEST", "CAND-REJECT", Ct);
            id = p.Snapshot.Id;
            await service.SubmitAsync(Operator, Guid.NewGuid(), id, Ct);
            await service.RejectAsync(Reviewer, Guid.NewGuid(), id, "Documento fictício pendente", Ct);
            var read = await repo.FindAsync(id, Ct);
            Assert.NotNull(read);
            Assert.Equal(ProposalStatus.Rejected, read.Status);
            Assert.Equal("Documento fictício pendente", read.RejectionReason);

            // The database must reject inconsistent state even if SQL bypasses the domain.
            await using var invalid = source.CreateCommand(
                "UPDATE cotaflow.proposals SET version = 99 WHERE id = @id");
            invalid.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
            var ex = await Assert.ThrowsAsync<PostgresException>(
                async () => { await invalid.ExecuteNonQueryAsync(Ct); });
            Assert.Equal(PostgresErrorCodes.CheckViolation, ex.SqlState);
        }
        finally
        {
            if (id != Guid.Empty) await DeleteOwnRowAsync(source, id);
        }
    }

    [Fact]
    public async Task Audit_insert_failure_rolls_back_proposal_update()
    {
        await using var source = NpgsqlDataSource.Create(RequireDedicatedTestDatabase());
        var repo = new PostgresProposalRepository(source);
        var service = new ProposalService(repo, TimeProvider.System, new OpenCatalog());
        var result = await service.CreateAsync(Operator, Guid.NewGuid(), "G1", "CAND-ROLLBACK", Ct);
        var p = result.Proposal;
        try
        {
            var created = Assert.Single(await repo.ReadAuditAsync(p.Id, Ct));
            var next = p.Submit(DateTimeOffset.UtcNow);
            var duplicateId = ProposalAuditEntry.For(Operator, p, next) with { Id = created.Id };
            var command = CommandIdentity.Create(Operator, Guid.NewGuid(), "submit", p.Id.ToString());
            await Assert.ThrowsAsync<PostgresException>(() => repo.CommitAsync(command, p, next, duplicateId, Ct));
            Assert.Null(await repo.FindReplayAsync(command, Ct));
            var read = await repo.FindAsync(p.Id, Ct);
            Assert.NotNull(read);
            Assert.Equal(ProposalStatus.Draft, read.Status);
            Assert.Equal(1L, read.Version);
            Assert.Single(await repo.ReadAuditAsync(p.Id, Ct));
        }
        finally { await DeleteOwnRowAsync(source, p.Id); }
    }

    [Fact]
    public async Task Different_keys_competing_for_same_version_only_one_commits()
    {
        var cs = RequireDedicatedTestDatabase();
        await using var source = NpgsqlDataSource.Create(cs);
        await using var otherSource = NpgsqlDataSource.Create(cs);
        var repo = new PostgresProposalRepository(source);
        var other = new PostgresProposalRepository(otherSource);
        var service = new ProposalService(repo, TimeProvider.System, new OpenCatalog());
        var id = (await service.CreateAsync(Operator, Guid.NewGuid(), "GRP-TEST", "CAND-STALE", Ct)).Snapshot.Id;
        try
        {
            var current = await repo.FindAsync(id, Ct) ?? throw new InvalidOperationException("Proposta ausente.");
            var next = current.Submit(DateTimeOffset.UtcNow);
            var a = CommandIdentity.Create(Operator, Guid.NewGuid(), "submit", id.ToString());
            var b = CommandIdentity.Create(Operator, Guid.NewGuid(), "submit", id.ToString());
            async Task<bool> TryCommit(IProposalRepository target, CommandIdentity command)
            {
                try
                {
                    await target.CommitAsync(command, current, next,
                        ProposalAuditEntry.For(Operator, current, next), Ct);
                    return true;
                }
                catch (ProposalConflictException) { return false; }
            }
            var results = await Task.WhenAll(TryCommit(repo, a), TryCommit(other, b));
            Assert.Single(results, x => x);
            Assert.Collection(await repo.ReadAuditAsync(id, Ct),
                e => Assert.Equal(AuditAction.Created, e.Action),
                e => Assert.Equal(AuditAction.Submitted, e.Action));
            var replayA = await repo.FindReplayAsync(a, Ct);
            var replayB = await repo.FindReplayAsync(b, Ct);
            Assert.True((replayA is null) != (replayB is null));
        }
        finally { await DeleteOwnRowAsync(source, id); }
    }

    private static string RequireDedicatedTestDatabase()
    {
        var value = Environment.GetEnvironmentVariable("COTAFLOW_TEST_DATABASE_URL");
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("Configure COTAFLOW_TEST_DATABASE_URL para executar contra PostgreSQL real.");
        var builder = new NpgsqlConnectionStringBuilder(value);
        if (builder.Database is null ||
            !(builder.Database == "cotaflow_test" || builder.Database.StartsWith("cotaflow_test_", StringComparison.Ordinal)))
            throw new InvalidOperationException("Use somente um banco dedicado cotaflow_test ou cotaflow_test_*.");
        return value;
    }

    private static async Task DeleteOwnRowAsync(NpgsqlDataSource source, Guid id)
    {
        // Only rows created by this test run are deleted. Never truncate the database.
        await using var connection = await source.OpenConnectionAsync(Ct);
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using var idempotency = new NpgsqlCommand("DELETE FROM cotaflow.idempotency_records WHERE proposal_id = @id", connection, tx);
        idempotency.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
        await idempotency.ExecuteNonQueryAsync(Ct);
        await using var audit = new NpgsqlCommand("DELETE FROM cotaflow.proposal_audit WHERE proposal_id = @id", connection, tx);
        audit.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
        await audit.ExecuteNonQueryAsync(Ct);
        await using var cmd = new NpgsqlCommand("DELETE FROM cotaflow.proposals WHERE id = @id", connection, tx);
        cmd.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
        await cmd.ExecuteNonQueryAsync(Ct);
        await tx.CommitAsync(Ct);
    }
}
