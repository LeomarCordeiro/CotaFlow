using CotaFlow.Application;

namespace CotaFlow.Api;

public static class AttachmentEndpoints
{
    public static void MapProposalAttachments(this RouteGroupBuilder proposals)
    {
        var attachments = proposals.MapGroup("/{proposalId:guid}/attachments");
        attachments.MapPost("", async (Guid proposalId, string? fileName, HttpContext http,
            ProposalAttachmentService service, CancellationToken ct) =>
        {
            if (http.Request.ContentLength > ProposalAttachmentService.MaxBytes)
                throw new ApplicationValidationException("O anexo excede o limite de 5 MiB.");
            var result = await service.UploadAsync(AuthenticatedActor.From(http.User), proposalId,
                IdempotencyHttp.ReadKey(http), fileName, http.Request.ContentType, http.Request.Body, ct);
            if (result.Replayed)
                http.Response.Headers["Idempotency-Replayed"] = "true";
            return Results.Created($"/api/v1/proposals/{proposalId}/attachments/{result.Attachment.Id}/content", result.Attachment);
        }).RequireAuthorization("Operate");

        attachments.MapGet("", async (Guid proposalId, int? page, int? size, HttpContext http,
            ProposalAttachmentService service, CancellationToken ct) =>
            Results.Ok(await service.ListAsync(AuthenticatedActor.From(http.User), proposalId, page ?? 1, size ?? 20, ct)))
            .RequireAuthorization("ReadProposals");

        attachments.MapGet("/audit", async (Guid proposalId, int? page, int? size, HttpContext http,
            ProposalAttachmentService service, CancellationToken ct) =>
            Results.Ok(await service.AuditAsync(AuthenticatedActor.From(http.User), proposalId, page ?? 1, size ?? 20, ct)))
            .RequireAuthorization("Audit");

        attachments.MapGet("/{id:guid}/content", async (Guid proposalId, Guid id, HttpContext http,
            ProposalAttachmentService service, CancellationToken ct) =>
        {
            var result = await service.DownloadAsync(AuthenticatedActor.From(http.User), proposalId, id, ct);
            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers["X-Content-Type-Options"] = "nosniff";
            return Results.File(result.Content, ProposalAttachmentService.ContentType, result.Attachment.FileName);
        }).RequireAuthorization("ReadAttachmentContent");
    }
}
