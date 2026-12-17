using CotaFlow.Application;
using CotaFlow.Domain;
using CotaFlow.Observability;
using CotaFlow.Observability.Hosting;
using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics;
using Npgsql;

namespace CotaFlow.Api;

public sealed class ApiExceptionHandler(ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is OperationCanceledException && httpContext.RequestAborted.IsCancellationRequested)
            return false;
        var status = exception switch
        {
            DomainException { Error: DomainError.Validation } => 400,
            ApplicationValidationException => 400,
            BadHttpRequestException bad when bad.StatusCode is >= 400 and < 500 => bad.StatusCode,
            ApplicationForbiddenException => 403,
            ProposalNotFoundException => 404,
            AttachmentNotFoundException => 404,
            AttachmentStorageException => 503,
            DomainException { Error: DomainError.InvalidTransition } => 409,
            ProposalConflictException => 409,
            IdempotencyConflictException => 409,
            GroupUnavailableException => 422,
            CatalogException { Failure: CatalogFailure.BadResponse } => 502,
            CatalogException { Failure: CatalogFailure.Unavailable } => 503,
            CatalogException { Failure: CatalogFailure.Timeout } => 504,
            NpgsqlException { IsTransient: true } => 503,
            _ => 500
        };
        var category = exception switch
        {
            CatalogException c => "catalog_" + c.Failure.ToString().ToLowerInvariant(),
            IdempotencyConflictException => "idempotency_conflict",
            ProposalConflictException => "proposal_conflict",
            ProposalNotFoundException => "not_found",
            AttachmentNotFoundException => "not_found",
            AttachmentStorageException => "attachment_storage",
            ApplicationForbiddenException => "forbidden",
            DomainException => "domain_rule",
            ApplicationValidationException => "validation",
            BadHttpRequestException => "bad_http_request",
            GroupUnavailableException => "group_unavailable",
            NpgsqlException => "database",
            _ => "unexpected"
        };
        AppTelemetry.RecordFailure(status, category);
        if (status >= 500) Activity.Current?.SetStatus(ActivityStatusCode.Error);
        // Never log raw driver errors, request body, SQL, headers or credentials.
        logger.Log(status >= 500 ? LogLevel.Error : LogLevel.Information,
            "API failure {Category} {StatusCode} ExceptionType={ExceptionType} SqlState={SqlState} TraceId={TraceId}",
            category, status, exception.GetType().Name, (exception as PostgresException)?.SqlState, TraceContext.Get(httpContext));
        if (exception is IdempotencyConflictException)
            AppTelemetry.RecordIdempotency("unknown", "conflict");

        await Results.Problem(statusCode: status,
            title: status switch { 400 => "Dados inválidos", 403 => "Acesso negado", 404 => "Não encontrado", 422 => "Grupo indisponível", 502 => "Resposta externa inválida", 503 => "Serviço indisponível", 504 => "Timeout de integração", 500 => "Erro interno", _ => "Conflito" },
            detail: status == 500 ? "Falha interna. Informe o identificador de rastreamento." :
                exception is BadHttpRequestException ? "Requisição HTTP inválida." :
                exception is NpgsqlException ? "Persistência temporariamente indisponível." : exception.Message,
            extensions: new Dictionary<string, object?> { ["traceId"] = TraceContext.Get(httpContext) })
            .ExecuteAsync(httpContext);
        return true;
    }
}
