#!/bin/bash
# Runs once, when the PostgreSQL data volume is first created.
# Creates the role the API connects with. It owns the schema (so migrations can run) but is not a
# superuser and cannot bypass row-level security, so the tenant-isolation policies apply to it.
set -euo pipefail

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
  -v app_password="$PLATFORM_APP_PASSWORD" <<-'EOSQL'
    CREATE ROLE platform_app LOGIN NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE PASSWORD :'app_password';
    GRANT CONNECT, CREATE, TEMPORARY ON DATABASE platformdb TO platform_app;
    ALTER SCHEMA public OWNER TO platform_app;
EOSQL
