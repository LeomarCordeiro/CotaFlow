using CotaFlow.Application;
using CotaFlow.Observability;

namespace CotaFlow.Api;

public static class IdempotencyHttp
{
    public static Guid ReadKey(HttpContext context)
    {
        var values = context.Request.Headers["Idempotency-Key"];
        if (values.Count != 1 || !Guid.TryParseExact(values[0], "D", out var key) || key == Guid.Empty)
            throw new ApplicationValidationException("Envie um Idempotency-Key UUID não vazio.");
        return key;
    }

    public static IResult Respond(HttpContext context, CommandResult result, string operation, bool created = false)
    {
        AppTelemetry.RecordIdempotency(operation, result.Replayed ? "replayed" : "committed");
        context.Response.Headers["Idempotency-Replayed"] = result.Replayed ? "true" : "false";
        var response = ProposalResponse.From(result.Proposal);
        return created ? Results.Created($"/api/v1/proposals/{response.Id}", response) : Results.Ok(response);
    }
}
