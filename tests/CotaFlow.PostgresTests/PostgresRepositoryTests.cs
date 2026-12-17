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
            Assert.Equal([(1L, "proposal.created"), (2L, "proposal.submitted"), (3L, "proposal.approved")],
                (await ReadOutboxAsync(source, id)).Select(e => (e.Version, e.Type)));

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
            Assert.Equal([(1L, "proposal.created"), (2L, "proposal.submitted"), (3L, "proposal.rejected")],
                (await ReadOutboxAsync(source, id)).Select(e => (e.Version, e.Type)));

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
            Assert.Equal("proposal.created", Assert.Single(await ReadOutboxAsync(source, p.Id)).Type);
        }
        finally { await DeleteOwnRowAsync(source, p.Id); }
    }

    [Fact]
    public async Task Outbox_insert_failure_rolls_back_proposal_audit_and_idempotency()
    {
        await using var source = NpgsqlDataSource.Create(RequireDedicatedTestDatabase());
        var repo = new PostgresProposalRepository(source);
        var service = new ProposalService(repo, TimeProvider.System, new OpenCatalog());
        var result = await service.CreateAsync(Operator, Guid.NewGuid(), "G1", "CAND-OUTBOX", Ct);
        var proposal = result.Proposal;
        try
        {
            var createdId = Assert.Single(await ReadOutboxAsync(source, proposal.Id)).Id;
            var next = proposal.Submit(DateTimeOffset.UtcNow);
            var blockerId = Guid.NewGuid();
            await using var insert = source.CreateCommand("""
                INSERT INTO cotaflow.proposal_outbox
                    (event_id, proposal_id, proposal_version, event_type, occurred_at)
                VALUES (@event, @id, 2, 'proposal.submitted', now())
                """);
            insert.Parameters.AddWithValue("event", NpgsqlDbType.Uuid, blockerId);
            insert.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, proposal.Id);
            await insert.ExecuteNonQueryAsync(Ct);

            var command = CommandIdentity.Create(Operator, Guid.NewGuid(), "submit", proposal.Id.ToString());
            var audit = ProposalAuditEntry.For(Operator, proposal, next);
            var error = await Assert.ThrowsAsync<PostgresException>(() =>
                repo.CommitAsync(command, proposal, next, audit, Ct));
            Assert.Equal(PostgresErrorCodes.UniqueViolation, error.SqlState);
            Assert.Equal("proposal_outbox_version_unique", error.ConstraintName);
            Assert.Equal(ProposalStatus.Draft, (await repo.FindAsync(proposal.Id, Ct))?.Status);
            Assert.Single(await repo.ReadAuditAsync(proposal.Id, Ct));
            Assert.Null(await repo.FindReplayAsync(command, Ct));
            Assert.Equal([createdId, blockerId],
                (await ReadOutboxAsync(source, proposal.Id)).Select(e => e.Id));

            await using var delete = source.CreateCommand("DELETE FROM cotaflow.proposal_outbox WHERE event_id = @event");
            delete.Parameters.AddWithValue("event", NpgsqlDbType.Uuid, blockerId);
            Assert.Equal(1, await delete.ExecuteNonQueryAsync(Ct));
            await repo.CommitAsync(command, proposal, next, audit, Ct);
            Assert.NotNull(await repo.FindReplayAsync(command, Ct));
            Assert.Equal([createdId, next.Change!.Id],
                (await ReadOutboxAsync(source, proposal.Id)).Select(e => e.Id));
        }
        finally { await DeleteOwnRowAsync(source, proposal.Id); }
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
            Assert.Equal([(1L, "proposal.created"), (2L, "proposal.submitted")],
                (await ReadOutboxAsync(source, id)).Select(e => (e.Version, e.Type)));
        }
        finally { await DeleteOwnRowAsync(source, id); }
    }

    private static async Task<List<(Guid Id, long Version, string Type)>> ReadOutboxAsync(
        NpgsqlDataSource source, Guid id)
    {
        await using var query = source.CreateCommand("""
            SELECT event_id, proposal_version, event_type, schema_version, published_at
            FROM cotaflow.proposal_outbox WHERE proposal_id = @id ORDER BY proposal_version
            """);
        query.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
        await using var reader = await query.ExecuteReaderAsync(Ct);
        var events = new List<(Guid Id, long Version, string Type)>();
        while (await reader.ReadAsync(Ct))
        {
            Assert.Equal((short)1, reader.GetInt16(3));
            Assert.True(reader.IsDBNull(4));
            events.Add((reader.GetGuid(0), reader.GetInt64(1), reader.GetString(2)));
        }
        return events;
    }

    [Fact]
    public async Task Concurrent_delivery_is_idempotent_and_projection_keeps_latest_version()
    {
        var cs = RequireDedicatedTestDatabase();
        await using var source = NpgsqlDataSource.Create(cs);
        await using var secondSource = NpgsqlDataSource.Create(cs);
        await RequireEmptyDeliveryQueuesAsync(source);
        var publisher = new PostgresProposalEventDelivery(source);
        var secondWorker = new PostgresProposalEventDelivery(secondSource);
        var service = new ProposalService(new PostgresProposalRepository(source), TimeProvider.System, new OpenCatalog());
        var retry = new DeliveryRetryPolicy(3, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2));
        var id = (await service.CreateAsync(Operator, Guid.NewGuid(), "G1", "CAND-DELIVERY", Ct)).Snapshot.Id;
        try
        {
            await service.SubmitAsync(Operator, Guid.NewGuid(), id, Ct);
            var events = await ReadOutboxAsync(source, id);
            var created = events[0].Id;
            var submitted = events[1].Id;
            await RunSqlAsync(source, """
                UPDATE cotaflow.proposal_outbox SET available_at = statement_timestamp() + interval '1 hour'
                WHERE event_id = @id
                """, created);

            var published = Assert.Single((await Task.WhenAll(
                publisher.PublishNextAsync(retry, Ct), secondWorker.PublishNextAsync(retry, Ct))).OfType<DeliveryResult>());
            Assert.Equal(new DeliveryResult(submitted, DeliveryOutcome.Published, 1), published);
            var consumed = Assert.Single((await Task.WhenAll(
                publisher.ConsumeNextAsync(retry, Ct), secondWorker.ConsumeNextAsync(retry, Ct))).OfType<DeliveryResult>());
            Assert.Equal(new DeliveryResult(submitted, DeliveryOutcome.Consumed, 1), consumed);

            await RunSqlAsync(source, "UPDATE cotaflow.proposal_outbox SET published_at = NULL WHERE event_id = @id", submitted);
            Assert.Equal(DeliveryOutcome.Duplicate, (await secondWorker.PublishNextAsync(retry, Ct))?.Outcome);
            await RunSqlAsync(source, "UPDATE cotaflow.proposal_event_queue SET consumed_at = NULL WHERE event_id = @id", submitted);
            Assert.Equal(DeliveryOutcome.Duplicate, (await secondWorker.ConsumeNextAsync(retry, Ct))?.Outcome);

            await RunSqlAsync(source, "UPDATE cotaflow.proposal_outbox SET available_at = now() WHERE event_id = @id", created);
            Assert.Equal(created, (await publisher.PublishNextAsync(retry, Ct))?.EventId);
            Assert.Equal(created, (await secondWorker.ConsumeNextAsync(retry, Ct))?.EventId);
            Assert.True((bool)(await RunSqlAsync(source, """
                SELECT projection.event_id = @id AND projection.proposal_version = 2
                    AND (SELECT count(*) FROM cotaflow.proposal_event_queue q
                         JOIN cotaflow.proposal_event_inbox i USING (event_id)
                         WHERE q.proposal_id = projection.proposal_id) = 2
                FROM cotaflow.proposal_event_projection projection WHERE projection.event_id = @id
                """, submitted))!);
        }
        finally { await DeleteOwnRowAsync(source, id); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Failed_delivery_rolls_back_effect_and_retries_then_can_be_requeued(bool publish)
    {
        await using var source = NpgsqlDataSource.Create(RequireDedicatedTestDatabase());
        await RequireEmptyDeliveryQueuesAsync(source);
        var adapter = new PostgresProposalEventDelivery(source);
        var service = new ProposalService(new PostgresProposalRepository(source), TimeProvider.System, new OpenCatalog());
        var retry = new DeliveryRetryPolicy(3, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(90));
        var id = (await service.CreateAsync(Operator, Guid.NewGuid(), "G1", "CAND-RETRY", Ct)).Snapshot.Id;
        var (state, effect) = publish
            ? ("proposal_outbox", "proposal_event_queue")
            : ("proposal_event_queue", "proposal_event_projection");
        Func<DeliveryRetryPolicy, CancellationToken, Task<DeliveryResult?>> deliver = publish
            ? adapter.PublishNextAsync : adapter.ConsumeNextAsync;
        try
        {
            var eventId = Assert.Single(await ReadOutboxAsync(source, id)).Id;
            if (!publish)
                Assert.Equal(DeliveryOutcome.Published, (await adapter.PublishNextAsync(retry, Ct))?.Outcome);
            await RunSqlAsync(source, $"""
                ALTER TABLE cotaflow.{effect} ADD CONSTRAINT reject_test_delivery
                CHECK (event_id <> '{eventId:D}'::uuid) NOT VALID
                """, eventId);
            try
            {
                for (var attempt = 1; attempt <= 3; attempt++)
                {
                    var expected = attempt < 3 ? DeliveryOutcome.RetryScheduled : DeliveryOutcome.DeadLettered;
                    Assert.Equal(new DeliveryResult(eventId, expected, attempt, PostgresErrorCodes.CheckViolation),
                        await deliver(retry, Ct));
                    Assert.Null(await deliver(retry, Ct));
                    Assert.True((bool)(await RunSqlAsync(source, $"""
                        SELECT NOT EXISTS (SELECT 1 FROM cotaflow.{effect} WHERE event_id = @id)
                           AND NOT EXISTS (SELECT 1 FROM cotaflow.proposal_event_inbox WHERE event_id = @id)
                        """, eventId))!);
                    if (attempt < 3)
                    {
                        var delaySeconds = (double)(await RunSqlAsync(source, $"""
                            SELECT extract(epoch FROM available_at - statement_timestamp())::double precision
                            FROM cotaflow.{state} WHERE event_id = @id
                            """, eventId))!;
                        Assert.InRange(delaySeconds, attempt == 1 ? 50 : 80, attempt == 1 ? 60 : 90);
                        await RunSqlAsync(source, $"UPDATE cotaflow.{state} SET available_at = now() WHERE event_id = @id", eventId);
                    }
                }
            }
            finally
            {
                await RunSqlAsync(source, $"ALTER TABLE cotaflow.{effect} DROP CONSTRAINT reject_test_delivery", eventId);
            }
            Assert.Null(await deliver(retry, Ct));
            await RunSqlAsync(source, $"""
                UPDATE cotaflow.{state}
                SET dead_at = NULL, attempts = 0, available_at = now(), last_error = NULL
                WHERE event_id = @id AND dead_at IS NOT NULL
                """, eventId);
            var recovered = publish ? DeliveryOutcome.Published : DeliveryOutcome.Consumed;
            Assert.Equal(new DeliveryResult(eventId, recovered, 1), await deliver(retry, Ct));
        }
        finally { await DeleteOwnRowAsync(source, id); }
    }

    private static async Task RequireEmptyDeliveryQueuesAsync(NpgsqlDataSource source)
    {
        await using var command = source.CreateCommand("""
            SELECT NOT EXISTS (SELECT 1 FROM cotaflow.proposal_outbox WHERE published_at IS NULL AND dead_at IS NULL)
               AND NOT EXISTS (SELECT 1 FROM cotaflow.proposal_event_queue WHERE consumed_at IS NULL AND dead_at IS NULL)
            """);
        Assert.True((bool)(await command.ExecuteScalarAsync(Ct))!, "Use um banco isolado sem eventos pendentes.");
    }

    private static async Task<object?> RunSqlAsync(NpgsqlDataSource source, string sql, Guid id)
    {
        await using var command = source.CreateCommand(sql);
        command.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
        return await command.ExecuteScalarAsync(Ct);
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
        await using var delivery = new NpgsqlCommand("""
            DELETE FROM cotaflow.proposal_event_inbox
            WHERE event_id IN (SELECT event_id FROM cotaflow.proposal_event_queue WHERE proposal_id = @id);
            DELETE FROM cotaflow.proposal_event_queue WHERE proposal_id = @id;
            DELETE FROM cotaflow.proposal_event_projection WHERE proposal_id = @id
            """, connection, tx);
        delivery.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
        await delivery.ExecuteNonQueryAsync(Ct);
        await using var outbox = new NpgsqlCommand("DELETE FROM cotaflow.proposal_outbox WHERE proposal_id = @id", connection, tx);
        outbox.Parameters.AddWithValue("id", NpgsqlDbType.Uuid, id);
        await outbox.ExecuteNonQueryAsync(Ct);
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
