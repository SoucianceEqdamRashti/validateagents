#!/bin/sh
set -eu
umask 077

database=products_verification
owner=id-products-verification-db
migrator=id-products-verification-migrator
marker=products-verification-only
expected_deletes=$(printf '%s' "${EXPECTED_DELETES_BASE64:?}" | base64 -d)
printf '%s' "$PGHOST" | grep -Eq '^psql-products-verification-[a-z0-9-]+\.postgres\.database\.azure\.com$'
printf '%s' "$PREVIEW_ROLE" | grep -Eq '^app-products-dev-[a-z0-9]+-preview$'
for id in "$ADMIN_CLIENT_ID" "$MIGRATOR_CLIENT_ID" "$MIGRATOR_PRINCIPAL_ID" "$PREVIEW_PRINCIPAL_ID"; do
    printf '%s' "$id" | grep -Eq '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$'
done
export PGSSLMODE=verify-full PGSSLROOTCERT=/etc/ssl/certs/ca-certificates.crt PGCONNECT_TIMEOUT=8
export PGOPTIONS='-c statement_timeout=60000 -c lock_timeout=5000'

login() {
    export PGUSER="$1"
    client=$2
    target=$3
    for attempt in $(seq 1 36); do
        token=$(wget -qO- --timeout=5 --header=Metadata:true \
            "http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=https%3A%2F%2Fossrdbms-aad.database.windows.net&client_id=$client" || :)
        PGPASSWORD=$(printf '%s' "$token" | sed -n 's/.*"access_token"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p')
        export PGPASSWORD
        if [ -n "$PGPASSWORD" ] && psql -X -w -d "$target" -Atqc 'SELECT 1' >/dev/null 2>&1; then
            return
        fi
        sleep 5
    done
    echo 'Could not connect to the dedicated verification PostgreSQL target.' >&2
    exit 1
}

sql() {
    psql -X -w -q -v ON_ERROR_STOP=1 "$@"
}

case "${1:?}" in
    prepare)
        for input in BASELINE CANDIDATE; do
            case "$input" in
                BASELINE) value=$BASELINE_SQL; file=/tmp/baseline.sql ;;
                CANDIDATE) value=$CANDIDATE_SQL; file=/tmp/candidate.sql ;;
            esac
            printf '%s' "$value" | base64 -d > "$file"
            test -s "$file"
            if grep -Fq '\' "$file"; then
                echo 'Verification SQL must not use psql commands.' >&2
                exit 1
            fi
        done

        export PGOPTIONS='-c statement_timeout=60000 -c lock_timeout=5000 -c search_path=pg_catalog'
        login "$owner" "$ADMIN_CLIENT_ID" postgres
        sql -d postgres -v db="$database" <<'SQL'
SELECT format('CREATE DATABASE %I TEMPLATE template0', :'db')
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'db')
\gexec
SQL
        login "$owner" "$ADMIN_CLIENT_ID" "$database"
        sql -d "$database" -v db="$database" -v marker="$marker" <<'SQL'
SELECT current_database() = :'db' AND EXISTS (
    SELECT FROM pg_database WHERE datname = :'db' AND pg_get_userbyid(datdba) = current_user
      AND (shobj_description(oid, 'pg_database') = :'marker'
        OR (shobj_description(oid, 'pg_database') IS NULL AND NOT EXISTS (
            SELECT FROM pg_class WHERE relnamespace = 'public'::regnamespace
        )))
) AND NOT EXISTS (
    SELECT FROM pg_stat_activity WHERE datname = :'db' AND pid <> pg_backend_pid()
      AND backend_type = 'client backend'
) AS reset_allowed \gset
\if :reset_allowed
\else
    \echo Verification database marker or session isolation check failed.
    SELECT 1 / 0;
\endif
SQL
        login "$owner" "$ADMIN_CLIENT_ID" postgres
        sql -d postgres -v db="$database" -v role="$migrator" -v role_oid="$MIGRATOR_PRINCIPAL_ID" \
            -v slot="$PREVIEW_ROLE" -v slot_oid="$PREVIEW_PRINCIPAL_ID" -v marker="$marker" <<'SQL'
BEGIN;
SELECT NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role') AS create_role \gset
\if :create_role
SELECT pg_catalog.pgaadauth_create_principal_with_oid(:'role', :'role_oid', 'service', false, false);
\endif
SELECT NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'slot') AS create_slot \gset
\if :create_slot
SELECT pg_catalog.pgaadauth_create_principal_with_oid(:'slot', :'slot_oid', 'service', false, false);
\endif
SELECT (SELECT count(*) FROM pg_catalog.pgaadauth_list_principals(false)
    AS principal(role_name, principal_type, object_id, tenant_id, is_mfa, is_admin)
    WHERE ((role_name = :'role' AND object_id::text = :'role_oid')
        OR (role_name = :'slot' AND object_id::text = :'slot_oid'))
      AND principal_type = 'service' AND is_admin::text IN ('0', 'false')) = 2
    AND NOT EXISTS (
        SELECT FROM pg_roles WHERE rolname IN (:'role', :'slot')
          AND (rolsuper OR rolcreaterole OR rolcreatedb OR rolreplication OR rolbypassrls)
    ) AS expected_roles \gset
\if :expected_roles
\else
    \echo Verification Entra roles do not match the non-administrator identities.
    SELECT 1 / 0;
\endif
COMMENT ON DATABASE :"db" IS :'marker';
REVOKE ALL ON DATABASE :"db" FROM PUBLIC, :"role", :"slot";
GRANT CONNECT ON DATABASE :"db" TO :"role";
COMMIT;
SQL
        login "$owner" "$ADMIN_CLIENT_ID" "$database"
        sql -d "$database" -v db="$database" -v role="$migrator" -v slot="$PREVIEW_ROLE" -v marker="$marker" <<'SQL'
BEGIN;
SELECT EXISTS (SELECT FROM pg_database WHERE datname = :'db'
    AND shobj_description(oid, 'pg_database') = :'marker')
    AND NOT EXISTS (SELECT FROM pg_stat_activity WHERE datname = :'db' AND pid <> pg_backend_pid()
        AND backend_type = 'client backend') AS reset_allowed \gset
\if :reset_allowed
\else
    \echo Verification database changed before the reset.
    SELECT 1 / 0;
\endif
DROP SCHEMA public CASCADE;
CREATE SCHEMA public;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE, CREATE ON SCHEMA public TO :"role";
GRANT USAGE ON SCHEMA public TO :"slot";
COMMIT;
SQL

        export PGOPTIONS='-c statement_timeout=60000 -c lock_timeout=5000 -c search_path=public,pg_catalog'
        login "$migrator" "$MIGRATOR_CLIENT_ID" "$database"
        if ! sql -d "$database" -f /tmp/baseline.sql > /tmp/generated-sql.log 2>&1; then
            echo 'The baseline migration SQL failed.' >&2
            exit 1
        fi
        if [ "$expected_deletes" != '[]' ]; then
            sql -d "$database" <<'SQL'
INSERT INTO "Products" ("Id", "Name", "Price", "Version")
VALUES (110001, 'Azure migration rehearsal baseline', 19, 7);
INSERT INTO "ProductUpdateOutbox"
    ("EventId", "ProductId", "ProductVersion", "Name", "Price", "OccurredAt", "AvailableAt", "AttemptCount", "PublishedAt")
SELECT events.id, product."Id", events.version, product."Name", product."Price", '2026-01-01 10:00:00+00',
       events.available, events.attempts, events.published
FROM "Products" AS product
CROSS JOIN (VALUES
    ('75000000-0000-4000-8000-000000000001'::uuid, 6, '2026-01-01 10:00:00+00'::timestamptz, 1, '2026-01-01 10:00:01+00'::timestamptz),
    ('75000000-0000-4000-8000-000000000002'::uuid, 7, '2099-01-01 10:00:00+00'::timestamptz, 3, NULL)
) AS events(id, version, available, attempts, published)
WHERE product."Name" = 'Azure migration rehearsal baseline';
SQL
        fi
        if ! sql -d "$database" -f /tmp/candidate.sql > /tmp/generated-sql.log 2>&1; then
            echo 'The candidate migration SQL failed.' >&2
            exit 1
        fi
        sql -d "$database" -v app="$PREVIEW_ROLE" <<'SQL'
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO :"app";
REVOKE INSERT, UPDATE, DELETE ON "__EFMigrationsHistory" FROM :"app";
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO :"app";
SQL
        export PGOPTIONS='-c statement_timeout=60000 -c lock_timeout=5000 -c search_path=pg_catalog'
        login "$owner" "$ADMIN_CLIENT_ID" postgres
        sql -d postgres -v db="$database" -v slot="$PREVIEW_ROLE" <<'SQL'
GRANT CONNECT ON DATABASE :"db" TO :"slot";
SQL
        printf '%s\n' '#!/bin/sh' 'exec /bin/sh /tmp/verification.sh verify' > /tmp/verify-database
        chmod 700 /tmp/verify-database
        echo 'VERIFICATION_DATABASE_READY'
        exec sleep 1800
        ;;
    verify)
        login "$migrator" "$MIGRATOR_CLIENT_ID" "$database"
        sql -d "$database" -c 'SELECT 1 / (COUNT(*) > 0)::integer FROM "__EFMigrationsHistory"'
        if [ "$expected_deletes" != '[]' ]; then
            sql -d "$database" -v deletes="$expected_deletes" <<'SQL'
BEGIN READ ONLY;
SELECT set_config('rehearsal.expected_deletes', :'deletes', true);
DO $$
DECLARE expected_deletes jsonb := current_setting('rehearsal.expected_deletes')::jsonb;
BEGIN
    IF NOT EXISTS (
        SELECT FROM "Products" WHERE "Name" = 'Azure migration rehearsal baseline'
          AND "Id" = 110001 AND "Price" = 19 AND "Version" = 7
    ) THEN
        RAISE EXCEPTION 'The rehearsal baseline product was not preserved';
    END IF;
    IF (SELECT count(*) FROM "ProductUpdateOutbox" WHERE "ProductId" = 110001
        AND "Name" = 'Azure migration rehearsal baseline' AND "Price" = 19 AND (
            ("EventId" = '75000000-0000-4000-8000-000000000001' AND "ProductVersion" = 6
                AND "PublishedAt" = '2026-01-01 10:00:01+00' AND "AttemptCount" = 1)
            OR ("EventId" = '75000000-0000-4000-8000-000000000002' AND "ProductVersion" = 7
                AND "PublishedAt" IS NULL AND "AttemptCount" = 3))) <> 2 THEN
        RAISE EXCEPTION 'The historical pending and confirmed events were not preserved';
    END IF;
    IF jsonb_array_length(expected_deletes) > 0 THEN
        IF (SELECT count(*) FROM "ProductDeletionOutbox") <> jsonb_array_length(expected_deletes)
           OR EXISTS (SELECT "ProductId", "ProductVersion" FROM "ProductDeletionOutbox"
                EXCEPT ALL SELECT id, version FROM jsonb_to_recordset(expected_deletes) AS events(id integer, version bigint))
           OR EXISTS (SELECT FROM "ProductDeletionOutbox" WHERE "ProductVersion" < 1
               OR "EventId" = '00000000-0000-0000-0000-000000000000'::uuid
               OR "RequestTraceParent" IS NULL OR length("RequestTraceParent") <> 55) THEN
            RAISE EXCEPTION 'The expected deletion events were not durably recorded and correlated';
        END IF;
    END IF;
END $$;
COMMIT;
SQL
        fi
        echo 'VERIFICATION_DATABASE_VERIFIED'
        ;;
    *) exit 1 ;;
esac
