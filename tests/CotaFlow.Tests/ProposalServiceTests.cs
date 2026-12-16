using CotaFlow.Application;
using CotaFlow.Domain;
using CotaFlow.Infrastructure;
using Xunit;

namespace CotaFlow.Tests;

public sealed class ProposalServiceTests
{
    private static readonly OperationActor Operator = new("operator", ActorRole.Operator);
    private static readonly OperationActor Reviewer = new("reviewer", ActorRole.Reviewer);
    private static readonly OperationActor Auditor = new("auditor", ActorRole.Auditor);
    private static readonly CancellationToken Ct = CancellationToken.None;

    private sealed class FakeCatalog : IGroupCatalog
    {
        public int Calls { get; private set; }
        public bool Open { get; set; } = true;
        public Task<GroupCatalogEntry?> FindAsync(string code, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Calls++;
            return Task.FromResult<GroupCatalogEntry?>(new GroupCatalogEntry(code, Open));
        }
    }

    [Fact]
    public async Task Replay_returns_original_snapshot_without_external_call_or_duplicate_audit()
    {
        var repo = new InMemoryProposalRepository();
        var catalog = new FakeCatalog();
        var service = new ProposalService(repo, TimeProvider.System, catalog);
        var createKey = Guid.NewGuid();
        var original = await service.CreateAsync(Operator, createKey, "G1", "A1", Ct);
        var id = original.Snapshot.Id;
        var submitKey = Guid.NewGuid();
        var sent = await service.SubmitAsync(Operator, submitKey, id, Ct);
        var approved = await service.ApproveAsync(Reviewer, Guid.NewGuid(), id, Ct);
        Assert.Equal(ProposalStatus.Approved, approved.Snapshot.Status);

        catalog.Open = false;
        var replay = await service.CreateAsync(Operator, createKey, " g1 ", "a1", Ct);
        Assert.True(replay.Replayed);
        Assert.Equal(original.Snapshot, replay.Snapshot);
        Assert.Equal(ProposalStatus.Draft, replay.Snapshot.Status);
        Assert.Equal(1, catalog.Calls);
        var submitReplay = await service.SubmitAsync(Operator, submitKey, id, Ct);
        Assert.True(submitReplay.Replayed);
        Assert.Equal(sent.Snapshot, submitReplay.Snapshot);
        await Assert.ThrowsAsync<IdempotencyConflictException>(() =>
            service.CreateAsync(Operator, createKey, "G1", "A2", Ct));
        await Assert.ThrowsAsync<IdempotencyConflictException>(() =>
            service.SubmitAsync(Operator, createKey, id, Ct));
        Assert.Collection(await service.GetAuditAsync(Auditor, id, Ct),
            e => Assert.Equal(AuditAction.Created, e.Action),
            e => Assert.Equal(AuditAction.Submitted, e.Action),
            e => Assert.Equal(AuditAction.Approved, e.Action));
        Assert.Equal(1, (await service.ListAsync(Auditor, null, 1, 20, Ct)).Total);
    }

    [Fact]
    public async Task Failed_catalog_validation_does_not_commit_a_key()
    {
        var repo = new InMemoryProposalRepository();
        var catalog = new FakeCatalog { Open = false };
        var service = new ProposalService(repo, TimeProvider.System, catalog);
        var key = Guid.NewGuid();
        await Assert.ThrowsAsync<GroupUnavailableException>(() =>
            service.CreateAsync(Operator, key, "G1", "A1", Ct));
        Assert.Empty((await service.ListAsync(Auditor, null, 1, 20, Ct)).Items);
        catalog.Open = true;
        var result = await service.CreateAsync(Operator, key, "G1", "A1", Ct);
        Assert.False(result.Replayed);
        Assert.Equal(2, catalog.Calls);
    }

    [Fact]
    public async Task Role_is_enforced_and_failed_commands_have_no_audit()
    {
        var repo = new InMemoryProposalRepository();
        var service = new ProposalService(repo, TimeProvider.System, new FakeCatalog());
        var result = await service.CreateAsync(Operator, Guid.NewGuid(), "G1", "A1", Ct);
        var id = result.Snapshot.Id;
        await Assert.ThrowsAsync<ApplicationForbiddenException>(() => service.ApproveAsync(Operator, Guid.NewGuid(), id, Ct));
        await Assert.ThrowsAsync<ApplicationForbiddenException>(() => service.CreateAsync(Reviewer, Guid.NewGuid(), "G1", "A2", Ct));
        await service.SubmitAsync(Operator, Guid.NewGuid(), id, Ct);
        await service.ApproveAsync(Reviewer, Guid.NewGuid(), id, Ct);
        var history = await service.GetAuditAsync(Auditor, id, Ct);
        Assert.Collection(history,
            e => { Assert.Equal(AuditAction.Created, e.Action); Assert.Equal("operator", e.ActorSubject); },
            e => Assert.Equal(AuditAction.Submitted, e.Action),
            e => { Assert.Equal(AuditAction.Approved, e.Action); Assert.Equal("reviewer", e.ActorSubject); });
        await Assert.ThrowsAsync<ApplicationForbiddenException>(() => service.GetAuditAsync(Operator, id, Ct));
    }

    [Fact]
    public async Task Missing_proposal_and_invalid_page_rejected()
    {
        var service = new ProposalService(new InMemoryProposalRepository(), TimeProvider.System, new FakeCatalog());
        await Assert.ThrowsAsync<ProposalNotFoundException>(() => service.GetAsync(Operator, Guid.NewGuid(), Ct));
        await Assert.ThrowsAsync<ApplicationValidationException>(() => service.ListAsync(Operator, null, 1, 101, Ct));
    }

    [Fact]
    public async Task Repository_distinct_keys_cannot_update_same_version_twice()
    {
        var repo = new InMemoryProposalRepository();
        var service = new ProposalService(repo, TimeProvider.System, new FakeCatalog());
        var id = (await service.CreateAsync(Operator, Guid.NewGuid(), "G1", "A1", Ct)).Snapshot.Id;
        var p = await repo.FindAsync(id, Ct);
        Assert.NotNull(p);
        var next = p.Submit(DateTimeOffset.UtcNow);
        var a = CommandIdentity.Create(Operator, Guid.NewGuid(), "submit", id.ToString());
        var b = CommandIdentity.Create(Operator, Guid.NewGuid(), "submit", id.ToString());
        await repo.CommitAsync(a, p, next, ProposalAuditEntry.For(Operator, p, next), Ct);
        await Assert.ThrowsAsync<ProposalConflictException>(() => repo.CommitAsync(b, p, next,
            ProposalAuditEntry.For(Operator, p, next), Ct));
        Assert.Null(await repo.FindReplayAsync(b, Ct));
    }
}
