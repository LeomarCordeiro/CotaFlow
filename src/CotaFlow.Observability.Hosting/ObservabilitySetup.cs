using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace CotaFlow.Observability.Hosting;

public static class ObservabilitySetup
{
    public static void AddCotaFlowObservability(this WebApplicationBuilder builder, string serviceName,
        bool includePostgres)
    {
        builder.Logging.ClearProviders();
        builder.Logging.AddJsonConsole(options =>
        {
            options.IncludeScopes = false; // Explicit trace fields; avoid arbitrary framework scopes.
            options.UseUtcTimestamp = true;
            options.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
        });
        // Replace noisy/raw-path framework request logs with our bounded, structured middleware.
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", LogLevel.None);
        builder.Logging.AddFilter("Microsoft.AspNetCore.Authentication.JwtBearer", LogLevel.None);
        builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);
        builder.Logging.AddFilter("Npgsql", LogLevel.None);

        var exporter = (builder.Configuration["Telemetry:Exporter"] ?? "none").Trim().ToLowerInvariant();
        if (exporter is not ("none" or "console" or "otlp"))
            throw new InvalidOperationException("Telemetry:Exporter deve ser none, console ou otlp.");

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(resource => resource.AddService(serviceName, serviceVersion: AppTelemetry.Version))
            .WithTracing(tracing =>
            {
                tracing.AddSource(AppTelemetry.Name)
                    .AddAspNetCoreInstrumentation(options => options.RecordException = false)
                    .AddHttpClientInstrumentation()
                    .AddProcessor(new TraceAttributeSanitizer());
                // Processing order: sanitize before either exporter is added.
                if (exporter == "console") tracing.AddConsoleExporter();
                else if (exporter == "otlp") tracing.AddOtlpExporter();
            })
            .WithMetrics(metrics =>
            {
                metrics.AddMeter(AppTelemetry.Name, "System.Runtime")
                    .AddView("cotaflow.http.duration", new ExplicitBucketHistogramConfiguration
                    { Boundaries = [1, 5, 10, 25, 50, 100, 250, 500, 1000, 3000, 10000] })
                    .AddView("cotaflow.repository.duration", new ExplicitBucketHistogramConfiguration
                    { Boundaries = [1, 5, 10, 25, 50, 100, 250, 500, 1000, 3000, 10000] })
                    .AddView("cotaflow.catalog.attempt.duration", new ExplicitBucketHistogramConfiguration
                    { Boundaries = [1, 10, 50, 100, 250, 500, 750, 1000, 3000] });
                if (includePostgres) metrics.AddMeter("Npgsql");
                if (exporter == "console") metrics.AddConsoleExporter();
                else if (exporter == "otlp") metrics.AddOtlpExporter();
            });
    }
}

/// <summary>Defense-in-depth: do not export URL fragments, raw SQL, header attributes or client addresses.</summary>
public sealed class TraceAttributeSanitizer : BaseProcessor<Activity>
{
    public override void OnEnd(Activity activity)
    {
        foreach (var tag in activity.TagObjects.ToArray())
        {
            var key = tag.Key;
            if (key.StartsWith("url.", StringComparison.Ordinal) ||
                key.StartsWith("http.request.header.", StringComparison.Ordinal) ||
                key.StartsWith("http.response.header.", StringComparison.Ordinal) ||
                key.StartsWith("client.address", StringComparison.Ordinal) ||
                key.StartsWith("network.peer.address", StringComparison.Ordinal) ||
                key is "http.url" or "http.target" or "http.client_ip" or "http.user_agent" or "user_agent.original" or
                    "db.statement" or "db.query.text" or "db.connection_string" or "exception.message" or "exception.stacktrace")
                activity.SetTag(key, null);
        }
    }
}
