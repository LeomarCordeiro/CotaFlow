using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;

namespace CotaFlow.Api;

public sealed class PostgresReadinessCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await using var command = dataSource.CreateCommand("""
                SELECT EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 1)
                    AND EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 2)
                    AND EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 3)
                    AND EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 4)
                    AND EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 5)
                    AND EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 6)
                    AND EXISTS (SELECT 1 FROM cotaflow.schema_migrations WHERE version = 7)
                    AND to_regclass('cotaflow.proposal_cache_revision') IS NOT NULL
                    AND to_regclass('cotaflow.proposal_attachments') IS NOT NULL
                    AND to_regclass('cotaflow.proposal_attachment_audit') IS NOT NULL
                    AND to_regclass('cotaflow.proposal_outbox') IS NOT NULL
                    AND to_regclass('cotaflow.proposal_event_queue') IS NOT NULL
                    AND to_regclass('cotaflow.proposal_event_inbox') IS NOT NULL
                    AND to_regclass('cotaflow.proposal_event_projection') IS NOT NULL
                    AND to_regclass('cotaflow.idempotency_records') IS NOT NULL
                    AND to_regclass('cotaflow.proposal_audit') IS NOT NULL
                    AND to_regclass('cotaflow.proposals') IS NOT NULL
                """);
            command.CommandTimeout = 5;
            return await command.ExecuteScalarAsync(cancellationToken) is true
                ? HealthCheckResult.Healthy("Database schema available")
                : HealthCheckResult.Unhealthy("Database migration required");
        }
        catch (NpgsqlException)
        {
            // Do not include the connection string or SQL driver diagnostics in health output.
            return HealthCheckResult.Unhealthy("Database unavailable or migration required");
        }
    }
}
