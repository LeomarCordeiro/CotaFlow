using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace CotaFlow.Observability.Hosting;

public static class TraceContext
{
    private const string ItemKey = "cotaflow.trace-id";
    public static string Get(HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var value) && value is string id
            ? id
            : Activity.Current?.TraceId.ToHexString() ?? context.TraceIdentifier;

    public static string Capture(HttpContext context)
    {
        var id = Get(context);
        context.Items[ItemKey] = id;
        return id;
    }
}

/// <summary>Runs after routing and before exception/auth middleware.</summary>
public sealed class RequestTelemetryMiddleware(RequestDelegate next, ILogger<RequestTelemetryMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        var traceId = TraceContext.Capture(context);
        var spanId = Activity.Current?.SpanId.ToHexString();
        var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
        var method = context.Request.Method switch
        {
            "GET" or "POST" or "PUT" or "PATCH" or "DELETE" or "HEAD" or "OPTIONS" => context.Request.Method,
            _ => "OTHER"
        };
        context.Response.OnStarting(() =>
        {
            context.Response.Headers["X-Trace-Id"] = traceId;
            return Task.CompletedTask;
        });
        var start = Stopwatch.GetTimestamp();
        var outcome = "completed";
        var status = 500;
        try
        {
            await next(context);
            status = context.Response.StatusCode;
            outcome = status >= 500 ? "server_error" : status >= 400 ? "client_error" : "success";
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            status = 499; // telemetry classification only; not a claim that a response was delivered
            outcome = "cancelled";
            throw;
        }
        catch
        {
            outcome = "server_error";
            throw;
        }
        finally
        {
            if (context.RequestAborted.IsCancellationRequested && (status == 499 || !context.Response.HasStarted))
            {
                status = 499;
                outcome = "cancelled";
            }
            var duration = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            AppTelemetry.RecordHttp(method, route, status, outcome, duration);
            var level = status >= 500 ? LogLevel.Warning : LogLevel.Information;
            logger.Log(level, "HTTP {Method} {Route} {StatusCode} {Outcome} em {ElapsedMs} ms TraceId={TraceId} SpanId={SpanId}",
                method, route, status, outcome, Math.Round(duration, 2), traceId, spanId);
        }
    }
}
