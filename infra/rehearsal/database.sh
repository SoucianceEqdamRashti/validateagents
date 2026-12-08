#!/bin/sh
set -eu
umask 077

database=${REHEARSAL_DATABASE:?}
migrator=${database}_migrator
marker=products-draft-rehearsal:$database
case "$database" in products_pr_*) ;; *) exit 1 ;; esac
printf '%s' "$database" | grep -Eq '^products_pr_[0-9]+_[0-9]+_[0-9]+$'
printf '%s' "$PGHOST" | grep -Eq '^psql-products-dev-[a-z0-9]+\.postgres\.database\.azure\.com$'
printf '%s' "$PREVIEW_ROLE" | grep -Eq '^app-products-dev-[a-z0-9]+-preview$'
printf '%s' "$CLIENT_ID" | grep -Eq '^[0-9a-f-]{36}$'
export PGSSLMODE=verify-full PGSSLROOTCERT=/etc/ssl/certs/ca-certificates.crt PGCONNECT_TIMEOUT=8
export PGOPTIONS='-c statement_timeout=60000 -c lock_timeout=5000'

login() {
    target=$1
    for attempt in $(seq 1 36); do
        token=$(wget -qO- --timeout=5 --header=Metadata:true \
            "http://169.254.169.254/metadata/identity/oauth2/token?api-version=2018-02-01&resource=https%3A%2F%2Fossrdbms-aad.database.windows.net&client_id=$CLIENT_ID" || :)
        PGPASSWORD=$(printf '%s' "$token" | sed -n 's/.*"access_token"[[:space:]]*:[[:space:]]*"\([^"]*\)".*/\1/p')
        export PGPASSWORD
        if [ -n "$PGPASSWORD" ] && psql -X -w -d "$target" -Atqc 'SELECT 1' >/dev/null 2>&1; then
            return
        fi
        sleep 5
    done
    echo 'Could not connect to the rehearsal PostgreSQL target.' >&2
    exit 1
}

sql() {
    psql -X -w -q -v ON_ERROR_STOP=1 "$@"
}

case "${1:?}" in
    access)
        test "$PGUSER" = 'id-products-bootstrap-dev'
        test "$STACK_DATABASE" = "$database"
        printf '%s\n' '#!/bin/sh' 'exec /bin/sh /tmp/rehearsal.sh cleanup' > /tmp/rehearsal-cleanup
        chmod 700 /tmp/rehearsal-cleanup
        echo 'REHEARSAL_CLEANUP_AVAILABLE'
        login postgres
        phase=$(sql -d postgres -At -v db="$database" -v role="$migrator" -v marker="$marker" <<'SQL'
SELECT CASE
    WHEN NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role') AND EXISTS (
        SELECT FROM pg_database WHERE datname = :'db' AND shobj_description(oid, 'pg_database') IS NULL
    ) THEN 'prepare'
    WHEN EXISTS (SELECT FROM pg_database WHERE datname = :'db' AND shobj_description(oid, 'pg_database') = :'marker')
        AND NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role' AND shobj_description(oid, 'pg_authid') IS DISTINCT FROM :'marker')
        THEN 'recover'
    WHEN NOT EXISTS (SELECT FROM pg_database WHERE datname = :'db')
        AND NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role') THEN 'recover'
    ELSE 'unexpected'
END;
SQL
)
        if [ "$phase" = recover ]; then
            echo 'REHEARSAL_CLEANUP_READY'
            exec sleep 7200
        fi
        test "$phase" = prepare
        sql -d postgres -v db="$database" -v role="$migrator" -v marker="$marker" \
            -v slot="$PREVIEW_ROLE" -v principal="$MIGRATION_PRINCIPAL_ID" <<'SQL'
BEGIN;
SELECT NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role')
   AND EXISTS (SELECT FROM pg_database WHERE datname = :'db' AND shobj_description(oid, 'pg_database') IS NULL)
   AND NOT has_database_privilege(:'slot', 'products', 'CONNECT') AS isolated \gset
\if :isolated
\else
    SELECT 1 / 0;
\endif
COMMENT ON DATABASE :"db" IS :'marker';
SELECT pg_catalog.pgaadauth_create_principal_with_oid(:'role', :'principal', 'service', false, false);
COMMENT ON ROLE :"role" IS :'marker';
ALTER ROLE :"role" NOLOGIN;
REVOKE ALL ON DATABASE :"db" FROM PUBLIC;
SELECT NOT has_database_privilege(:'role', 'products', 'CONNECT')
   AND NOT has_database_privilege(:'role', 'products_preview', 'CONNECT')
   AND NOT has_database_privilege(regexp_replace(:'slot', '-preview$', ''), :'db', 'CONNECT') AS isolated \gset
\if :isolated
\else
    SELECT 1 / 0;
\endif
COMMIT;
SELECT NOT EXISTS (
    SELECT FROM pg_stat_activity WHERE datname = :'db' AND pid <> pg_backend_pid()
      AND usename NOT IN (:'role', :'slot') AND backend_type = 'client backend'
) AS sessions_isolated \gset
\if :sessions_isolated
\else
    SELECT 1 / 0;
\endif
SQL
        sql -d "$database" -v role="$migrator" -v slot="$PREVIEW_ROLE" <<'SQL'
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT USAGE, CREATE ON SCHEMA public TO :"role";
GRANT USAGE ON SCHEMA public TO :"slot";
SQL
        sql -d postgres -v db="$database" -v role="$migrator" -v slot="$PREVIEW_ROLE" <<'SQL'
BEGIN;
GRANT CONNECT ON DATABASE :"db" TO :"role", :"slot";
ALTER ROLE :"role" LOGIN;
COMMIT;
SQL
        echo 'REHEARSAL_ACCESS_READY'
        exec sleep 7200
        ;;
    migrate)
        test "$PGUSER" = "$migrator"
        printf '%s\n' '#!/bin/sh' 'exec /bin/sh /tmp/rehearsal.sh verify' > /tmp/rehearsal-verify
        chmod 700 /tmp/rehearsal-verify
        login "$database"
        printf '%s' "$BASELINE_SQL" | base64 -d > /tmp/baseline.sql
        printf '%s' "$CANDIDATE_SQL" | base64 -d > /tmp/candidate.sql
        for input in /tmp/baseline.sql /tmp/candidate.sql; do
            test -s "$input"
            if grep -Fq '\' "$input"; then
                echo 'Rehearsal SQL must not use psql commands.' >&2
                exit 1
            fi
        done
        sql -d "$database" -f /tmp/baseline.sql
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
        sql -d "$database" -f /tmp/candidate.sql
        sql -d "$database" -v app="$PREVIEW_ROLE" <<'SQL'
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO :"app";
REVOKE INSERT, UPDATE, DELETE ON "__EFMigrationsHistory" FROM :"app";
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO :"app";
SQL
        echo 'REHEARSAL_MIGRATION_READY'
        exec sleep 7200
        ;;
    verify)
        test "$PGUSER" = "$migrator"
        login "$database"
        sql -d "$database" -v deletes="$EXPECTED_DELETES" <<'SQL'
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
        echo 'REHEARSAL_DATABASE_VERIFIED'
        ;;
    cleanup)
        test "$PGUSER" = 'id-products-bootstrap-dev'
        login postgres
        role_status=$(sql -d postgres -At -v db="$database" -v role="$migrator" -v marker="$marker" <<'SQL'
SELECT CASE
    WHEN EXISTS (SELECT FROM pg_database WHERE datname = :'db' AND shobj_description(oid, 'pg_database') <> :'marker')
        THEN 'unexpected'
    WHEN NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'role') THEN 'absent'
    WHEN EXISTS (SELECT FROM pg_database WHERE datname = :'db' AND shobj_description(oid, 'pg_database') = :'marker')
     AND EXISTS (SELECT FROM pg_roles WHERE rolname = :'role' AND shobj_description(oid, 'pg_authid') = :'marker')
        THEN 'owned'
    ELSE 'unexpected'
END;
SQL
)
        if [ "$role_status" = owned ]; then
            sql -d "$database" -v role="$migrator" <<'SQL'
GRANT :"role" TO CURRENT_USER;
DROP OWNED BY :"role";
SQL
            sql -d postgres -v role="$migrator" <<'SQL'
DROP ROLE :"role";
SQL
        else
            test "$role_status" = absent
        fi
        echo 'REHEARSAL_ROLES_REMOVED'
        ;;
    *) exit 1 ;;
esac
