using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using CotaFlow.Api;
using CotaFlow.Application;
using CotaFlow.Infrastructure;
using CotaFlow.Observability;
using CotaFlow.Observability.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CotaFlow.Api.Tests;

public sealed class ObservabilityTests
{
    [Fact]
    public async Task Repository_decorator_creates_trace_and_metric_without_id_labels()
    {
        var spans = new ConcurrentQueue<Activity>();
        using var activityListener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == AppTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = span => spans.Enqueue(span)
        };
        ActivitySource.AddActivityListener(activityListener);

        var measures = new ConcurrentQueue<KeyValuePair<string, object?>[]>();
        using var meterListener = new MeterListener();
        meterListener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == AppTelemetry.Name &&
                instrument.Name == "cotaflow.repository.operations") l.EnableMeasurementEvents(instrument);
        };
        meterListener.SetMeasurementEventCallback<long>((_, _, tags, _) => measures.Enqueue(tags.ToArray()));
        meterListener.Start();

        var repo = new ObservedProposalRepository(new InMemoryProposalRepository(), "memory",
            NullLogger<ObservedProposalRepository>.Instance);
        var missing = Guid.NewGuid();
        Assert.Null(await repo.FindAsync(missing, CancellationToken.None));
        Assert.Contains(spans, span => span.OperationName == "repository.find" &&
            Equals(span.GetTagItem("storage.provider"), "memory"));
        Assert.Contains(measures, tags => tags.Any(x => x.Key == "operation" && Equals(x.Value, "find")));
        Assert.All(measures, tags => Assert.All(tags, tag =>
        {
            Assert.Contains(tag.Key, new[] { "storage.provider", "operation", "outcome" });
            Assert.NotEqual(missing.ToString(), tag.Value?.ToString());
        }));
    }

    [Fact]
    public void Trace_processor_removes_raw_url_and_sensitive_attributes()
    {
        using var activity = new Activity("test").Start();
        activity.SetTag("url.full", "https://example.invalid/?secret=synthetic");
        activity.SetTag("http.request.header.authorization", "synthetic");
        activity.SetTag("db.statement", "synthetic");
        activity.SetTag("http.route", "/api/v1/proposals/{id}");
        using var sanitizer = new TraceAttributeSanitizer();
        sanitizer.OnEnd(activity);
        Assert.Null(activity.GetTagItem("url.full"));
        Assert.Null(activity.GetTagItem("http.request.header.authorization"));
        Assert.Null(activity.GetTagItem("db.statement"));
        Assert.Equal("/api/v1/proposals/{id}", activity.GetTagItem("http.route"));
    }
}
