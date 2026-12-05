#!/bin/sh
# Creates least-privilege roles on first database initialisation:
#   reelus_migrator — owns the schema, runs migrations (DDL).
#   reelus_app      — runtime role used by the API: DML only, no DDL, not superuser.
# Passwords are passed as psql variables (:'var') so they are quoted safely.
set -eu
psql -v ON_ERROR_STOP=1 \
     -v app_pw="$REELUS_APP_DB_PASSWORD" \
     -v mig_pw="$REELUS_MIGRATOR_DB_PASSWORD" \
     --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<'EOSQL'
CREATE ROLE reelus_migrator LOGIN PASSWORD :'mig_pw' NOSUPERUSER NOCREATEDB NOCREATEROLE;
CREATE ROLE reelus_app LOGIN PASSWORD :'app_pw' NOSUPERUSER NOCREATEDB NOCREATEROLE;
GRANT CONNECT ON DATABASE reelus TO reelus_app, reelus_migrator;
ALTER SCHEMA public OWNER TO reelus_migrator;
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE ON SCHEMA public TO reelus_app;
ALTER DEFAULT PRIVILEGES FOR ROLE reelus_migrator IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO reelus_app;
ALTER DEFAULT PRIVILEGES FOR ROLE reelus_migrator IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO reelus_app;
EOSQL
