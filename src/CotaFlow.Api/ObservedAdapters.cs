using System.Diagnostics;
using CotaFlow.Application;
using CotaFlow.Domain;
using CotaFlow.Observability;
using Npgsql;

namespace CotaFlow.Api;

/// <summary>Observes outbound calls without changing their contract, result or transaction.</summary>
public sealed class ObservedProposalRepository(IProposalRepository inner, string provider,
    ILogger<ObservedProposalRepository> logger) : IProposalRepository
{
    public Task<CommandResult?> FindReplayAsync(CommandIdentity command, CancellationToken ct) =>
        Observe("find_replay", () => inner.FindReplayAsync(command, ct));

    public Task<CommandResult> CommitAsync(CommandIdentity command, Proposal? expected, Proposal next,
        ProposalAuditEntry audit, CancellationToken ct) =>
        Observe("commit", () => inner.CommitAsync(command, expected, next, audit, ct));

    public Task<Proposal?> FindAsync(Guid id, CancellationToken ct) =>
        Observe("find", () => inner.FindAsync(id, ct));

    public Task<ProposalPage> ListAsync(ProposalStatus? status, int page, int size, CancellationToken ct) =>
        Observe("list", () => inner.ListAsync(status, page, size, ct));

    public Task<IReadOnlyList<ProposalAuditEntry>> ReadAuditAsync(Guid id, CancellationToken ct) =>
        Observe("read_audit", () => inner.ReadAuditAsync(id, ct));

    private async Task<T> Observe<T>(string operation, Func<Task<T>> run)
    {
        using var span = AppTelemetry.Activities.StartActivity("repository." + operation, ActivityKind.Internal);
        span?.SetTag("storage.provider", provider);
        var start = Stopwatch.GetTimestamp();
        var outcome = "success";
        try { return await run(); }
        catch (ProposalConflictException) { outcome = "conflict"; throw; }
        catch (IdempotencyConflictException) { outcome = "conflict"; throw; }
        catch (OperationCanceledException) { outcome = "cancelled"; throw; }
        catch (NpgsqlException) { outcome = "database_error"; span?.SetStatus(ActivityStatusCode.Error); throw; }
        catch { outcome = "error"; span?.SetStatus(ActivityStatusCode.Error); throw; }
        finally
        {
            var duration = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            span?.SetTag("outcome", outcome);
            AppTelemetry.RecordRepository(provider, operation, outcome, duration);
            logger.Log(outcome is "database_error" or "error" ? LogLevel.Warning : LogLevel.Debug,
                "Repository {Provider} {Operation} {Outcome} em {ElapsedMs} ms TraceId={TraceId}",
                provider, operation, outcome, Math.Round(duration, 2), Activity.Current?.TraceId.ToHexString());
        }
    }
}

public sealed class ObservedGroupCatalog(IGroupCatalog inner, ILogger<ObservedGroupCatalog> logger)
    : IGroupCatalog
{
    public async Task<GroupCatalogEntry?> FindAsync(string groupCode, CancellationToken ct)
    {
        using var span = AppTelemetry.Activities.StartActivity("catalog.lookup", ActivityKind.Internal);
        span?.SetTag("dependency", "group-catalog");
        var start = Stopwatch.GetTimestamp();
        var outcome = "success";
        try
        {
            var entry = await inner.FindAsync(groupCode, ct);
            outcome = entry is null ? "not_found" : entry.AcceptsProposals ? "open" : "closed";
            return entry;
        }
        catch (CatalogException ex)
        {
            outcome = ex.Failure switch
            {
                CatalogFailure.Timeout => "timeout",
                CatalogFailure.BadResponse => "bad_response",
                _ => "unavailable"
            };
            span?.SetStatus(ActivityStatusCode.Error);
            throw;
        }
        catch (OperationCanceledException) { outcome = "cancelled"; throw; }
        catch { outcome = "error"; span?.SetStatus(ActivityStatusCode.Error); throw; }
        finally
        {
            var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            span?.SetTag("outcome", outcome);
            AppTelemetry.RecordCatalog(outcome, elapsed);
            logger.Log(outcome is "timeout" or "bad_response" or "unavailable" or "error" ? LogLevel.Warning : LogLevel.Information,
                "Catalog {Dependency} {Outcome} em {ElapsedMs} ms TraceId={TraceId}",
                "group-catalog", outcome, Math.Round(elapsed, 2), Activity.Current?.TraceId.ToHexString());
        }
    }
}
