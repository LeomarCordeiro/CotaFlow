using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using CotaFlow.Observability;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using CotaFlow.Application;
using CotaFlow.Infrastructure;
using Xunit;

namespace CotaFlow.Tests;

public sealed class HttpGroupCatalogTests
{
    private sealed class Handler(Func<int, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            respond(++Calls, request, ct);
    }

    private static HttpClient Client(Handler handler) =>
        new(handler) { BaseAddress = new Uri("http://127.0.0.1:5081/"), Timeout = Timeout.InfiniteTimeSpan };

    private static readonly CatalogPolicy Policy = new(TimeSpan.FromMilliseconds(100),
        TimeSpan.FromSeconds(2), 2, TimeSpan.FromMilliseconds(1));

    private static HttpResponseMessage Open() => new(HttpStatusCode.OK)
    {
        Content = new StringContent("""{"code":"GRP-DEMO","acceptsProposals":true}""", Encoding.UTF8, "application/json")
    };

    [Fact]
    public async Task Transient_503_retries_safe_get_and_succeeds()
    {
        var retryMeasures = new ConcurrentQueue<long>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == AppTelemetry.Name &&
                instrument.Name == "cotaflow.catalog.retries") l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => retryMeasures.Enqueue(value));
        listener.Start();
        var handler = new Handler((attempt, req, _) =>
        {
            Assert.Equal(HttpMethod.Get, req.Method);
            Assert.Equal("/api/v1/groups/GRP-DEMO", req.RequestUri!.AbsolutePath);
            return Task.FromResult(attempt == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Open());
        });
        using var client = Client(handler);
        var entry = await new HttpGroupCatalog(client, Policy).FindAsync("GRP-DEMO", CancellationToken.None);
        Assert.NotNull(entry);
        Assert.True(entry.AcceptsProposals);
        Assert.Equal(2, handler.Calls);
        Assert.Contains(1L, retryMeasures);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Permanent_errors_are_not_retried(HttpStatusCode status)
    {
        var handler = new Handler((_, _, _) => Task.FromResult(new HttpResponseMessage(status)));
        using var client = Client(handler);
        var ex = await Assert.ThrowsAsync<CatalogException>(() =>
            new HttpGroupCatalog(client, Policy).FindAsync("GRP-DEMO", CancellationToken.None));
        Assert.Equal(CatalogFailure.BadResponse, ex.Failure);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Not_found_returns_null_without_retry()
    {
        var handler = new Handler((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));
        using var client = Client(handler);
        Assert.Null(await new HttpGroupCatalog(client, Policy).FindAsync("GRP-DEMO", CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Retry_after_beyond_budget_is_not_ignored()
    {
        var handler = new Handler((_, _, _) =>
        {
            var reply = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            reply.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return Task.FromResult(reply);
        });
        using var client = Client(handler);
        var ex = await Assert.ThrowsAsync<CatalogException>(() =>
            new HttpGroupCatalog(client, Policy).FindAsync("GRP-DEMO", CancellationToken.None));
        Assert.Equal(CatalogFailure.Unavailable, ex.Failure);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Attempt_timeout_is_bounded_and_caller_cancellation_propagates()
    {
        var handler = new Handler(async (_, _, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return Open();
        });
        using var client = Client(handler);
        var ex = await Assert.ThrowsAsync<CatalogException>(() =>
            new HttpGroupCatalog(client, Policy).FindAsync("GRP-DEMO", CancellationToken.None));
        Assert.Equal(CatalogFailure.Timeout, ex.Failure);
        Assert.InRange(handler.Calls, 1, 3);
        using var caller = new CancellationTokenSource();
        caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new HttpGroupCatalog(client, Policy).FindAsync("GRP-DEMO", caller.Token));
    }

    [Fact]
    public async Task Malformed_success_is_bad_response_not_retry()
    {
        var handler = new Handler((_, _, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent("""{"code":"OTHER","acceptsProposals":true}""", Encoding.UTF8, "application/json") }));
        using var client = Client(handler);
        var ex = await Assert.ThrowsAsync<CatalogException>(() =>
            new HttpGroupCatalog(client, Policy).FindAsync("GRP-DEMO", CancellationToken.None));
        Assert.Equal(CatalogFailure.BadResponse, ex.Failure);
        Assert.Equal(1, handler.Calls);
    }
}
