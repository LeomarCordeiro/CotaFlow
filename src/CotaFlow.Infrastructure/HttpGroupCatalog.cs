using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using CotaFlow.Application;
using CotaFlow.Observability;

namespace CotaFlow.Infrastructure;

public sealed record CatalogPolicy(TimeSpan AttemptTimeout, TimeSpan TotalTimeout,
    int MaxRetries, TimeSpan InitialBackoff)
{
    public static CatalogPolicy Default { get; } =
        new(TimeSpan.FromMilliseconds(750), TimeSpan.FromSeconds(3), 2, TimeSpan.FromMilliseconds(100));
}

/// <summary>Safe, read-only HTTP GET; no automatic retry of external write operations.</summary>
public sealed class HttpGroupCatalog(HttpClient client, CatalogPolicy policy) : IGroupCatalog
{
    private sealed record CatalogResponse(string? Code, bool? AcceptsProposals);

    public async Task<GroupCatalogEntry?> FindAsync(string groupCode, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(policy.TotalTimeout);
        var elapsed = Stopwatch.StartNew();
        var lastFailure = CatalogFailure.Unavailable;

        try
        {
            for (var attempt = 0; attempt <= policy.MaxRetries; attempt++)
            {
                TimeSpan? retryAfter = null;
                using (var perAttempt = CancellationTokenSource.CreateLinkedTokenSource(budget.Token))
                using (var span = AppTelemetry.Activities.StartActivity("catalog.http_attempt", ActivityKind.Internal))
                {
                    perAttempt.CancelAfter(policy.AttemptTimeout);
                    span?.SetTag("dependency", "group-catalog");
                    span?.SetTag("attempt.number", attempt + 1);
                    var start = Stopwatch.GetTimestamp();
                    var outcome = "error";
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Get,
                            "api/v1/groups/" + Uri.EscapeDataString(groupCode));
                        using var response = await client.SendAsync(request,
                            HttpCompletionOption.ResponseContentRead, perAttempt.Token);
                        span?.SetTag("http.response.status_code", (int)response.StatusCode);
                        if (response.StatusCode == HttpStatusCode.NotFound)
                        { outcome = "not_found"; return null; }
                        if (response.IsSuccessStatusCode)
                        {
                            var body = await response.Content.ReadFromJsonAsync<CatalogResponse>(
                                cancellationToken: perAttempt.Token);
                            if (body is null || body.Code != groupCode || body.AcceptsProposals is null)
                                throw new CatalogException(CatalogFailure.BadResponse);
                            outcome = "success";
                            return new GroupCatalogEntry(groupCode, body.AcceptsProposals.Value);
                        }
                        if (!IsTransient(response.StatusCode))
                            throw new CatalogException(CatalogFailure.BadResponse);
                        outcome = "transient_status";
                        lastFailure = CatalogFailure.Unavailable;
                        var retry = response.Headers.RetryAfter;
                        retryAfter = retry?.Delta ??
                            (retry?.Date is { } date ? date - DateTimeOffset.UtcNow : (TimeSpan?)null);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    { outcome = "cancelled"; throw; }
                    catch (OperationCanceledException) when (!budget.IsCancellationRequested && perAttempt.IsCancellationRequested)
                    { outcome = "timeout"; lastFailure = CatalogFailure.Timeout; }
                    catch (OperationCanceledException) when (budget.IsCancellationRequested)
                    { outcome = "timeout"; throw; }
                    catch (HttpRequestException ex) when (ex.HttpRequestError is
                        HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError or HttpRequestError.ResponseEnded
                        or HttpRequestError.Unknown)
                    { outcome = "network_error"; lastFailure = CatalogFailure.Unavailable; }
                    catch (HttpRequestException) { outcome = "bad_response"; throw new CatalogException(CatalogFailure.BadResponse); }
                    catch (JsonException) { outcome = "bad_response"; throw new CatalogException(CatalogFailure.BadResponse); }
                    catch (NotSupportedException) { outcome = "bad_response"; throw new CatalogException(CatalogFailure.BadResponse); }
                    catch (CatalogException) { outcome = "bad_response"; throw; }
                    finally
                    {
                        span?.SetTag("outcome", outcome);
                        if (outcome is not ("success" or "not_found" or "cancelled"))
                            span?.SetStatus(ActivityStatusCode.Error);
                        AppTelemetry.RecordCatalogAttempt(outcome, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                    }
                }

                if (attempt == policy.MaxRetries) break;
                var backoff = TimeSpan.FromMilliseconds(policy.InitialBackoff.TotalMilliseconds * Math.Pow(2, attempt));
                var delay = retryAfter is { } requested && requested > backoff ? requested : backoff;
                if (delay >= policy.TotalTimeout - elapsed.Elapsed)
                    throw new CatalogException(lastFailure);
                // Count scheduled retries, including a cancelled retry wait; attempts are separate.
                AppTelemetry.RecordCatalogRetry(lastFailure == CatalogFailure.Timeout ? "timeout" : "transient");
                await Task.Delay(delay, budget.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && budget.IsCancellationRequested)
        { throw new CatalogException(CatalogFailure.Timeout); }
        ct.ThrowIfCancellationRequested();
        if (budget.IsCancellationRequested) throw new CatalogException(CatalogFailure.Timeout);
        throw new CatalogException(lastFailure);
    }

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests or
            HttpStatusCode.InternalServerError or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or
            HttpStatusCode.GatewayTimeout;
}
