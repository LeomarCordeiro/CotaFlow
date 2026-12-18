using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace CotaFlow.Observability;

/// <summary>BCL-only telemetry primitives; Domain and Application do not reference this project.</summary>
public static class AppTelemetry
{
    public const string Name = "CotaFlow";
    public const string Version = "1.9.0";
    public static readonly ActivitySource Activities = new(Name, Version);
    private static readonly Meter Meter = new(Name, Version);
    private static readonly Counter<long> ProposalCacheReads =
        Meter.CreateCounter<long>("cotaflow.proposal.cache.reads", "{read}");
    private static readonly Histogram<double> ProposalCacheDuration =
        Meter.CreateHistogram<double>("cotaflow.proposal.cache.duration", "ms");

    private static readonly Counter<long> HttpRequests =
        Meter.CreateCounter<long>("cotaflow.http.requests", "{request}");
    private static readonly Histogram<double> HttpDuration =
        Meter.CreateHistogram<double>("cotaflow.http.duration", "ms");
    private static readonly Counter<long> RepositoryOperations =
        Meter.CreateCounter<long>("cotaflow.repository.operations", "{operation}");
    private static readonly Histogram<double> RepositoryDuration =
        Meter.CreateHistogram<double>("cotaflow.repository.duration", "ms");
    private static readonly Counter<long> CatalogCalls =
        Meter.CreateCounter<long>("cotaflow.catalog.calls", "{call}");
    private static readonly Histogram<double> CatalogDuration =
        Meter.CreateHistogram<double>("cotaflow.catalog.duration", "ms");
    private static readonly Counter<long> CatalogAttempts =
        Meter.CreateCounter<long>("cotaflow.catalog.attempts", "{attempt}");
    private static readonly Histogram<double> CatalogAttemptDuration =
        Meter.CreateHistogram<double>("cotaflow.catalog.attempt.duration", "ms");
    private static readonly Counter<long> CatalogRetries =
        Meter.CreateCounter<long>("cotaflow.catalog.retries", "{retry}");
    private static readonly Counter<long> IdempotencyResults =
        Meter.CreateCounter<long>("cotaflow.idempotency.results", "{command}");
    private static readonly Counter<long> ApiFailures =
        Meter.CreateCounter<long>("cotaflow.api.failures", "{failure}");
    private static readonly Counter<long> OutboxDeliveries =
        Meter.CreateCounter<long>("cotaflow.outbox.deliveries", "{delivery}");
    private static readonly Histogram<double> OutboxDeliveryDuration =
        Meter.CreateHistogram<double>("cotaflow.outbox.delivery.duration", "ms");
    private static readonly Gauge<long> OutboxPending =
        Meter.CreateGauge<long>("cotaflow.outbox.pending");
    private static readonly Gauge<double> OutboxOldest =
        Meter.CreateGauge<double>("cotaflow.outbox.oldest.age", "s");
    private static readonly Gauge<long> OutboxSampleTime =
        Meter.CreateGauge<long>("cotaflow.outbox.sample.timestamp", "s");

    // All values must come from fixed operation names, bounded HTTP statuses and route templates.
    // Never use proposal ids, actor names, query text, keys or credential data as metric attributes.
    public static void RecordHttp(string method, string route, int status, string outcome, double elapsedMs)
    {
        TagList tags = new() { { "http.request.method", method }, { "http.route", route },
            { "http.response.status_code", status }, { "outcome", outcome } };
        HttpRequests.Add(1, tags);
        HttpDuration.Record(elapsedMs, tags);
    }

    public static void RecordRepository(string provider, string operation, string outcome, double elapsedMs)
    {
        TagList tags = new() { { "storage.provider", provider }, { "operation", operation }, { "outcome", outcome } };
        RepositoryOperations.Add(1, tags);
        RepositoryDuration.Record(elapsedMs, tags);
    }

    public static void RecordCatalog(string outcome, double elapsedMs)
    {
        TagList tags = new() { { "dependency", "group-catalog" }, { "outcome", outcome } };
        CatalogCalls.Add(1, tags);
        CatalogDuration.Record(elapsedMs, tags);
    }

    public static void RecordCatalogAttempt(string outcome, double elapsedMs)
    {
        TagList tags = new() { { "dependency", "group-catalog" }, { "outcome", outcome } };
        CatalogAttempts.Add(1, tags);
        CatalogAttemptDuration.Record(elapsedMs, tags);
    }

    public static void RecordCatalogRetry(string reason) =>
        CatalogRetries.Add(1, new KeyValuePair<string, object?>("reason", reason));

    public static void RecordIdempotency(string operation, string outcome) =>
        IdempotencyResults.Add(1, new KeyValuePair<string, object?>("operation", operation),
            new KeyValuePair<string, object?>("outcome", outcome));

    public static void RecordFailure(int status, string category) =>
        ApiFailures.Add(1, new KeyValuePair<string, object?>("http.response.status_code", status),
            new KeyValuePair<string, object?>("error.category", category));

    public static void RecordOutboxDelivery(string stage, string outcome, double elapsedMs, string transport)
    {
        TagList tags = new() { { "stage", stage }, { "outcome", outcome }, { "transport", transport } };
        OutboxDeliveries.Add(1, tags);
        OutboxDeliveryDuration.Record(elapsedMs, tags);
    }

    public static void RecordProposalCache(string operation, string outcome, double elapsedMs)
    {
        TagList tags = new() { { "operation", operation }, { "outcome", outcome } };
        ProposalCacheReads.Add(1, tags);
        ProposalCacheDuration.Record(elapsedMs, tags);
    }

    public static void RecordOutboxBacklog(long pending, double oldestAgeSeconds, long sampledAtUnixSeconds)
    {
        OutboxPending.Record(pending);
        OutboxOldest.Record(oldestAgeSeconds);
        OutboxSampleTime.Record(sampledAtUnixSeconds);
    }
}
