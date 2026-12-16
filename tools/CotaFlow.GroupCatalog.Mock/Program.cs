using CotaFlow.Observability.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.AddCotaFlowObservability("cotaflow-group-catalog", includePostgres: false);
var app = builder.Build();
app.UseRouting();
app.UseMiddleware<RequestTelemetryMiddleware>();
var flakyCalls = 0;
app.MapGet("/health", () => Results.Ok(new { status = "ok", service = "fictitious-group-catalog" }));
app.MapGet("/api/v1/groups/{code}", async (string code, CancellationToken ct) =>
{
    if (code == "GRP-SLOW")
        await Task.Delay(TimeSpan.FromSeconds(10), ct);
    if (code == "GRP-FLAKY" && Interlocked.Increment(ref flakyCalls) == 1)
        return Results.StatusCode(503);
    return code switch
    {
        "GRP-DEMO" or "GRP-PERSIST" or "GRP-TEST" or "GRP-FLAKY" or "GRP-SLOW"
            => Results.Ok(new { code, acceptsProposals = true }),
        "GRP-CLOSED" => Results.Ok(new { code, acceptsProposals = false }),
        _ => Results.NotFound()
    };
});
app.Run();
