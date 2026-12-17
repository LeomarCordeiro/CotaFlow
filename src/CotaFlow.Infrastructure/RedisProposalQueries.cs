using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using CotaFlow.Application;
using CotaFlow.Domain;
using CotaFlow.Observability;
using Npgsql;
using StackExchange.Redis;

namespace CotaFlow.Infrastructure;

public sealed class ProposalCacheSettings
{
    public int TtlSeconds { get; init; } = 60;
}

public sealed class RedisProposalQueries(IProposalRepository repository, NpgsqlDataSource source,
    IConnectionMultiplexer redis, ProposalCacheSettings settings) : IProposalQueries
{
    private const int MaxCachedPage = 20;
    private const int MaxPayloadLength = 128 * 1024;
    private static readonly TimeSpan RedisDeadline = TimeSpan.FromMilliseconds(750);

    public Task<Proposal?> FindAsync(Guid id, CancellationToken ct) =>
        QueryAsync<Proposal?, ProposalSnapshot>("detail", $"detail:{id:N}", token => repository.FindAsync(id, token),
            proposal => proposal is null ? null : ProposalSnapshot.From(proposal), snapshot => snapshot.Restore(), ct);

    public Task<ProposalPage> ListAsync(ProposalStatus? status, int page, int size, CancellationToken ct)
    {
        if (page > MaxCachedPage)
            return repository.ListAsync(status, page, size, ct);
        var key = FormattableString.Invariant($"list:{status?.ToString() ?? "all"}:{page}:{size}");
        return QueryAsync<ProposalPage, CachedPage>("list", key, token => repository.ListAsync(status, page, size, token),
            result => new(result.Items.Select(ProposalSnapshot.From).ToArray(), result.Page, result.Size, result.Total),
            result => new(result.Items.Select(item => item.Restore()).ToArray(), result.Page, result.Size, result.Total), ct);
    }

    private async Task<TResult> QueryAsync<TResult, TSnapshot>(string operation, string suffix,
        Func<CancellationToken, Task<TResult>> load, Func<TResult, TSnapshot?> encode,
        Func<TSnapshot, TResult> decode, CancellationToken ct) where TSnapshot : class
    {
        var started = Stopwatch.GetTimestamp();
        using var activity = AppTelemetry.Activities.StartActivity("proposal.cache.read");
        activity?.SetTag("operation", operation);
        string? key = null;
        var outcome = "unavailable";
        if (redis.IsConnected)
        {
            // The revision is read first. A concurrent commit makes any delayed fill address an obsolete key.
            key = await ReadKeyAsync(suffix, ct);
            try
            {
                var value = await redis.GetDatabase().StringGetAsync(key).WaitAsync(RedisDeadline, ct);
                if (value.HasValue)
                {
                    var json = (byte[]?)value;
                    if (json is { Length: > 0 and <= MaxPayloadLength } &&
                        JsonSerializer.Deserialize<TSnapshot>(json) is { } snapshot)
                    {
                        var result = decode(snapshot);
                        Record("hit");
                        return result;
                    }
                    outcome = "invalid";
                }
                else
                    outcome = "miss";
            }
            catch (Exception error) when (error is RedisException or TimeoutException) { key = null; }
            catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentNullException)
            {
                outcome = "invalid";
            }
        }

        var fresh = await load(ct);
        if (key is not null && encode(fresh) is { } stored)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(stored);
            if (json.Length <= MaxPayloadLength)
            {
                try
                {
                    await redis.GetDatabase().StringSetAsync(key, json, TimeSpan.FromSeconds(settings.TtlSeconds))
                        .WaitAsync(RedisDeadline, ct);
                }
                catch (Exception error) when (error is RedisException or TimeoutException) { outcome = "unavailable"; }
            }
        }
        Record(outcome);
        return fresh;

        void Record(string state)
        {
            activity?.SetTag("cache.outcome", state);
            AppTelemetry.RecordProposalCache(operation, state, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private async Task<string> ReadKeyAsync(string suffix, CancellationToken ct)
    {
        await using var command = source.CreateCommand("""
            SELECT namespace_id, revision FROM cotaflow.proposal_cache_revision WHERE singleton
            """);
        await using var reader = await command.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
            throw new InvalidOperationException("Revisão do cache de propostas ausente.");
        return $"cotaflow:proposals:v1:{reader.GetGuid(0):N}:{reader.GetInt64(1).ToString(CultureInfo.InvariantCulture)}:{suffix}";
    }

    private sealed record CachedPage(ProposalSnapshot[] Items, int Page, int Size, int Total);
}
