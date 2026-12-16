# Build from the repository root. Existing local and published Compose images stay separate.
ARG API_BASE_IMAGE=ghcr.io/leomarcordeiro/cotaflow-api:v0.6.0

FROM ${API_BASE_IMAGE} AS api-aws
COPY --chmod=0444 infrastructure/aws/container/rds-global-bundle.pem /etc/ssl/certs/rds-global-bundle.pem
COPY --chmod=0555 infrastructure/aws/container/start-api.sh /app/start-api.sh
ENTRYPOINT ["/bin/sh", "/app/start-api.sh"]

FROM postgres:18 AS migration
COPY --chmod=0444 infrastructure/aws/container/rds-global-bundle.pem /etc/ssl/certs/rds-global-bundle.pem
COPY migrations/ /opt/cotaflow/migrations/
COPY --chmod=0555 infrastructure/aws/container/migrate.sh /opt/cotaflow/migrate.sh
COPY infrastructure/aws/container/grant-runtime.sql /opt/cotaflow/grant-runtime.sql
USER postgres
ENTRYPOINT ["/bin/sh", "/opt/cotaflow/migrate.sh"]
