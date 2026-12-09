#!/usr/bin/env bash
set -euo pipefail

container=$(docker run --detach --rm --network none --env POSTGRES_HOST_AUTH_METHOD=trust \
  docker.io/library/postgres:17-alpine@sha256:cdef2be34fbbd163d0d633177c02d228c6c47937b95fdffe1eefb91914dfd47f)
trap 'docker rm --force "$container" >/dev/null 2>&1 || true' EXIT
for attempt in {1..30}; do
  if docker exec "$container" pg_isready -h 127.0.0.1 -U postgres >/dev/null; then break; fi
  if [[ "$attempt" -eq 30 ]]; then echo 'PostgreSQL fixture did not start.' >&2; exit 1; fi
  sleep 1
done

sql() {
  docker exec -i "$container" psql -X -At -U postgres -d postgres -v ON_ERROR_STOP=1 "$@"
}

# Stub only the Entra catalog calls. Roles, grants, locks and transactions are real PostgreSQL.
sql <<'SQL'
CREATE TABLE registered_roles (name text PRIMARY KEY, oid text, tenant text);
CREATE FUNCTION pg_catalog.pgaadauth_create_principal_with_oid(text, text, text, boolean, boolean)
RETURNS void LANGUAGE plpgsql AS $$
BEGIN
    EXECUTE format('CREATE ROLE %I LOGIN', $1);
    INSERT INTO public.registered_roles VALUES ($1, $2, 'tenant');
END
$$;
CREATE FUNCTION pg_catalog.pgaadauth_list_principals(boolean)
RETURNS TABLE(role_name text, principal_type text, object_id text, tenant_id text, is_mfa boolean, is_admin boolean)
LANGUAGE sql AS $$
    SELECT name, 'service', oid, tenant, false, false FROM public.registered_roles
$$;
SQL

bootstrap() {
  local role=$1 database=$2 identity=$3 live_database=${4:-} live_role=${5:-} retire=${6:-false}
  {
    # Avoid a network dependency on Azure IMDS. The fixture PostgreSQL server uses local trust.
    printf '%s\n' 'wget() { printf '"'"'%s\n'"'"' '"'"'{"access_token":"fixture"}'"'"'; }'
    printf '%s\n' 'psql() { PGHOST= command psql "$@"; }'
    tr -d '\r' < infra/bootstrap.sh
  } | docker exec -i \
    -e PGUSER=postgres -e BOOTSTRAP_CLIENT_ID=fixture -e PGHOST=psql-products-dev-fixtures.postgres.database.azure.com -e "RETIRE_LEGACY_PREVIEW=$retire" \
    -e "APP_ROLE=$role" -e "PRODUCTS_DB=$database" -e "APP_OBJECT_ID=$identity" -e APP_TENANT_ID=tenant \
    -e "LIVE_PRODUCTS_DB=$live_database" -e "LIVE_APP_ROLE=$live_role" "$container" sh -s
}

bootstrap products_live products live-identity
sql -c "SELECT pg_catalog.pgaadauth_create_principal_with_oid('existing_reader', 'reader-identity', 'service', false, false)"
if bootstrap app-products-dev-fixtures-preview products_preview slot-identity products products_live; then
  echo 'Isolation should fail when an existing live caller would lose access.' >&2
  exit 1
fi
test "$(sql -c "SELECT has_database_privilege('existing_reader', 'products', 'CONNECT') AND NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'app-products-dev-fixtures-preview') AND NOT (SELECT datallowconn FROM pg_database WHERE datname = 'products_preview')")" = t

sql -c 'GRANT CONNECT ON DATABASE products TO existing_reader'
bootstrap app-products-dev-fixtures-preview products_preview slot-identity products products_live
bootstrap app-products-dev-fixtures-preview products_preview slot-identity products products_live
test "$(sql -c "SELECT has_database_privilege('products_live', 'products', 'CONNECT') AND has_database_privilege('existing_reader', 'products', 'CONNECT') AND has_database_privilege('app-products-dev-fixtures-preview', 'products_preview', 'CONNECT') AND NOT has_database_privilege('app-products-dev-fixtures-preview', 'products', 'CONNECT') AND NOT has_database_privilege('products_live', 'products_preview', 'CONNECT') AND (SELECT datallowconn FROM pg_database WHERE datname = 'products_preview')")" = t
docker exec "$container" psql -X -At -U app-products-dev-fixtures-preview -d products_preview -c 'SELECT 1' | grep -Fx 1
if docker exec "$container" psql -X -At -U app-products-dev-fixtures-preview -d products -c 'SELECT 1'; then
  echo 'The preview role unexpectedly connected to the live database.' >&2
  exit 1
fi
echo 'PostgreSQL preview isolation, caller preservation, rollback and repeatability verified.'
if bootstrap app-products-dev-fixtures-preview products_preview wrong-identity products products_live true; then
  echo 'Retirement accepted an unexpected Entra identity.' >&2
  exit 1
fi
docker exec "$container" psql -X -At -U app-products-dev-fixtures-preview -d products_preview -c 'SELECT 1' | grep -Fx 1
bootstrap app-products-dev-fixtures-preview products_preview slot-identity products products_live true
bootstrap app-products-dev-fixtures-preview products_preview slot-identity products products_live true
test "$(sql -c "SELECT NOT (SELECT rolcanlogin FROM pg_roles WHERE rolname = 'app-products-dev-fixtures-preview') AND has_database_privilege('products_live', 'products', 'CONNECT') AND has_database_privilege('existing_reader', 'products', 'CONNECT')")" = t
if docker exec "$container" psql -X -At -U app-products-dev-fixtures-preview -d products_preview -c 'SELECT 1'; then
  echo 'The retired preview role could still connect.' >&2
  exit 1
fi
echo 'PostgreSQL verified legacy preview retirement and preserved live access.'
