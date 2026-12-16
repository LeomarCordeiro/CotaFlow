using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using CotaFlow.Observability;
using Xunit;

namespace CotaFlow.Tests;

public sealed class TelemetryMetricsTests
{
    [Fact]
    public void Http_metric_uses_route_template_not_resource_identifier()
    {
        var observed = new ConcurrentQueue<(string Name, KeyValuePair<string, object?>[] Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == AppTelemetry.Name) l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            if (value == 1) observed.Enqueue((instrument.Name, tags.ToArray()));
        });
        listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) =>
            observed.Enqueue((instrument.Name, tags.ToArray())));
        listener.Start();

        AppTelemetry.RecordHttp("GET", "/api/v1/proposals/{id:guid}", 200, "success", 7.5);

        var snapshots = observed.ToArray();
        Assert.Contains(snapshots, x => x.Name == "cotaflow.http.requests" &&
            x.Tags.Any(t => t.Key == "http.route" && Equals(t.Value, "/api/v1/proposals/{id:guid}")));
        Assert.Contains(snapshots, x => x.Name == "cotaflow.http.duration");
        var allowed = new[] { "http.request.method", "http.route", "http.response.status_code", "outcome" };
        Assert.All(snapshots.Where(x => x.Name.StartsWith("cotaflow.http.", StringComparison.Ordinal)),
            item => Assert.All(item.Tags, tag => Assert.Contains(tag.Key, allowed)));
    }
}
