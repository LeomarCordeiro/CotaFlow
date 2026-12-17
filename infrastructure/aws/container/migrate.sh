#!/bin/sh
set -eu

: "${PGHOST:?Configure PGHOST}"
: "${PGPORT:?Configure PGPORT}"
: "${PGPASSWORD:?Configure the RDS master password}"
if [ "${PGDATABASE:-}" != cotaflow ] || [ "${PGUSER:-}" != cotaflow_admin ]; then
  echo 'Run migrations only against the dedicated CotaFlow AWS database' >&2
  exit 1
fi
case "${COTAFLOW_DB_PASSWORD:-}" in
  *[!A-Za-z0-9_-]*|'') echo 'Invalid CotaFlow database password format' >&2; exit 1 ;;
esac
if [ "${#COTAFLOW_DB_PASSWORD}" -lt 24 ]; then
  echo 'CotaFlow database password must have at least 24 characters' >&2
  exit 1
fi

export PGSSLMODE=verify-full
export PGSSLROOTCERT=/etc/ssl/certs/rds-global-bundle.pem
for migration in /opt/cotaflow/migrations/[0-9][0-9][0-9][0-9]_*.sql; do
  psql -X -w -v ON_ERROR_STOP=1 -f "$migration"
done
psql -X -w -v ON_ERROR_STOP=1 -f /opt/cotaflow/grant-runtime.sql
