set -eu

export PGSSLMODE=verify-full
export PGSSLROOTCERT=/etc/ssl/certs/ca-certificates.crt
export PGCONNECT_TIMEOUT=10

for attempt in $(seq 1 30); do
    token_response=$(wget -q -O - --timeout=5 --header=Metadata:true \
        "http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=https%3A%2F%2Fossrdbms-aad.database.windows.net&client_id=$BOOTSTRAP_CLIENT_ID") || token_response=
    PGPASSWORD=$(printf '%s' "$token_response" | sed -n 's/.*"access_token"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p')
    export PGPASSWORD
    if [ -n "$PGPASSWORD" ] && psql -X -At -d postgres -c 'SELECT 1' >/dev/null 2>&1; then
        break
    fi
    if [ "$attempt" -eq 30 ]; then
        printf '%s\n' 'Could not connect to PostgreSQL as the bootstrap identity.' >&2
        exit 1
    fi
    sleep 10
done

if [ "${RETIRE_LEGACY_PREVIEW:-false}" = true ]; then
    test "$PRODUCTS_DB" = products_preview
    printf '%s' "$PGHOST" | grep -Eq '^psql-products-dev-[a-z0-9]+\.postgres\.database\.azure\.com$'
    printf '%s' "$APP_ROLE" | grep -Eq '^app-products-dev-[a-z0-9]+-preview$'
    psql -X -v ON_ERROR_STOP=1 -d postgres -v role="$APP_ROLE" -v oid="$APP_OBJECT_ID" \
        -v tenant="$APP_TENANT_ID" -v db="$PRODUCTS_DB" <<'SQL'
BEGIN;
SELECT pg_advisory_xact_lock(hashtext('products-database-bootstrap'));
SELECT NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role') AS role_absent \gset
\if :role_absent
\else
SELECT EXISTS (
    SELECT FROM pg_catalog.pgaadauth_list_principals(false)
        AS principal(role_name, principal_type, object_id, tenant_id, is_mfa, is_admin)
    WHERE role_name = :'role' AND object_id::text = :'oid' AND tenant_id::text = :'tenant'
      AND principal_type = 'service' AND is_admin::text IN ('0', 'false')
) AND NOT EXISTS (SELECT FROM pg_stat_activity WHERE usename = :'role') AS safe_to_disable \gset
\if :safe_to_disable
ALTER ROLE :"role" NOLOGIN;
SELECT EXISTS (SELECT FROM pg_database WHERE datname = :'db') AS database_present \gset
\if :database_present
REVOKE ALL ON DATABASE :"db" FROM :"role";
\endif
\else
    \echo The legacy preview identity is unexpected or still has client sessions.
    SELECT 1 / 0;
\endif
\endif
COMMIT;
SQL
    printf '%s\n' 'LEGACY_PREVIEW_LOGIN_DISABLED'
    exit 0
fi

preview=false
if [ -n "${LIVE_PRODUCTS_DB:-}" ]; then
    preview=true
    for attempt in $(seq 1 30); do
        ready=$(psql -X -At -v ON_ERROR_STOP=1 -d postgres \
            -v live_db="$LIVE_PRODUCTS_DB" -v live_role="$LIVE_APP_ROLE" <<'SQL'
SELECT EXISTS (SELECT FROM pg_database WHERE datname = :'live_db')
   AND EXISTS (SELECT FROM pg_roles WHERE rolname = :'live_role');
SQL
        )
        if [ "$ready" = t ]; then
            break
        fi
        if [ "$attempt" -eq 30 ]; then
            printf '%s\n' 'Live database and role were not ready for preview isolation.' >&2
            exit 1
        fi
        sleep 5
    done
fi

psql -X -v ON_ERROR_STOP=1 -d postgres -v role="$APP_ROLE" -v oid="$APP_OBJECT_ID" \
    -v tenant="$APP_TENANT_ID" -v db="$PRODUCTS_DB" -v preview="$preview" \
    -v live_db="${LIVE_PRODUCTS_DB:-}" -v live_role="${LIVE_APP_ROLE:-}" -v bootstrap_role="$PGUSER" <<'SQL'
SELECT pg_advisory_lock(hashtext('products-database-bootstrap'));

\if :preview
-- Keep a new preview database closed until the identity and database permissions commit together.
SELECT format('CREATE DATABASE %I WITH ALLOW_CONNECTIONS false', :'db')
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'db')
\gexec
BEGIN;
\endif

SELECT (NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role')) AS create_role \gset
\if :create_role
SELECT pg_catalog.pgaadauth_create_principal_with_oid(:'role', :'oid', 'service', false, false);
\endif

SELECT EXISTS (
    SELECT FROM pg_catalog.pgaadauth_list_principals(false)
        AS principal(role_name, principal_type, object_id, tenant_id, is_mfa, is_admin)
    WHERE role_name = :'role' AND object_id::text = :'oid'
      AND tenant_id::text = :'tenant' AND principal_type = 'service'
      AND is_admin::text IN ('0', 'false')
) AS expected_identity \gset
\if :expected_identity
\else
    \echo App role is linked to an unexpected identity or has administrator rights.
    SELECT 1 / 0;
\endif

\if :preview
CREATE TEMP TABLE live_database_callers ON COMMIT DROP AS
SELECT role_name
FROM pg_catalog.pgaadauth_list_principals(false)
    AS principal(role_name, principal_type, object_id, tenant_id, is_mfa, is_admin)
WHERE role_name <> :'role'
  AND has_database_privilege(role_name, :'live_db', 'CONNECT');

GRANT CONNECT ON DATABASE :"live_db" TO :"live_role", :"bootstrap_role";
GRANT CONNECT ON DATABASE :"db" TO :"role", :"bootstrap_role";
REVOKE CONNECT ON DATABASE :"live_db", :"db" FROM PUBLIC;

SELECT NOT has_database_privilege(:'role', :'live_db', 'CONNECT')
   AND NOT has_database_privilege(:'live_role', :'db', 'CONNECT')
   AND has_database_privilege(:'role', :'db', 'CONNECT')
   AND has_database_privilege(:'live_role', :'live_db', 'CONNECT')
   AND has_database_privilege(:'bootstrap_role', :'db', 'CONNECT')
   AND has_database_privilege(:'bootstrap_role', :'live_db', 'CONNECT')
   AND NOT EXISTS (
       SELECT FROM live_database_callers
       WHERE NOT has_database_privilege(role_name, :'live_db', 'CONNECT')
   )
   AND NOT EXISTS (
       SELECT FROM pg_stat_activity
       WHERE (datname = :'live_db' AND usename = :'role')
          OR (datname = :'db' AND usename = :'live_role')
   ) AS isolated \gset
\if :isolated
ALTER DATABASE :"db" WITH ALLOW_CONNECTIONS true;
COMMIT;
\else
\echo Preview isolation would leave cross-database access or remove an existing live caller. Rolling back.
SELECT 1 / 0;
\endif
\endif

SELECT format('CREATE DATABASE %I', :'db')
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'db')
\gexec
GRANT CONNECT ON DATABASE :"db" TO :"role";
\connect :db
GRANT USAGE, CREATE ON SCHEMA public TO :"role";

SELECT EXISTS (
    SELECT FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relname IN ('Products', '__EFMigrationsHistory')
      AND pg_get_userbyid(c.relowner) <> :'role'
) AS legacy_tables \gset
\if :legacy_tables
    \echo Existing application tables require a reviewed ownership handover to the managed identity.
    SELECT 1 / 0;
\endif
SQL
printf '%s\n' 'PostgreSQL workload identity is ready.'
