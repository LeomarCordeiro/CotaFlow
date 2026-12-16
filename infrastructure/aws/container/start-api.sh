#!/bin/sh
set -eu

: "${PGHOST:?Configure PGHOST}"
: "${PGPORT:?Configure PGPORT}"
: "${PGDATABASE:?Configure PGDATABASE}"
case "${COTAFLOW_DB_PASSWORD:-}" in
  *[!A-Za-z0-9_-]*|'') echo 'Invalid CotaFlow database password format' >&2; exit 1 ;;
esac
if [ "${#COTAFLOW_DB_PASSWORD}" -lt 24 ]; then
  echo 'CotaFlow database password must have at least 24 characters' >&2
  exit 1
fi

export ConnectionStrings__CotaFlow="Host=$PGHOST;Port=$PGPORT;Database=$PGDATABASE;Username=cotaflow_app;Password=$COTAFLOW_DB_PASSWORD;SSL Mode=VerifyFull;Root Certificate=/etc/ssl/certs/rds-global-bundle.pem"
unset COTAFLOW_DB_PASSWORD
exec dotnet CotaFlow.Api.dll
