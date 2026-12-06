#!/usr/bin/env bash
set -euo pipefail

if [[ $# != 1 ]]; then
    echo "Usage: bash docs/architecture/Generate-DatabaseSchema.sh OUTPUT_DIR" >&2
    exit 2
fi

repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd -P)"
mkdir -p -- "$1"
output_dir="$(cd -- "$1" && pwd -P)"
if [[ -n "$(find "$output_dir" -mindepth 1 -maxdepth 1 -print -quit)" ]]; then
    echo "The SchemaSpy output directory must be empty." >&2
    exit 2
fi

postgres_image='docker.io/library/postgres:17-alpine@sha256:cdef2be34fbbd163d0d633177c02d228c6c47937b95fdffe1eefb91914dfd47f'
sdk_image='mcr.microsoft.com/dotnet/sdk:10.0'
schemaspy_image='schemaspy/schemaspy:7.0.2'
scratch_dir="$(mktemp -d)"
run_id="products-schema-${scratch_dir##*/}"
network="$run_id"
database_container="$run_id-db"
api_container="$run_id-api"

cleanup() {
    docker rm --force --volumes "$api_container" "$database_container" >/dev/null 2>&1 || true
    docker network rm "$network" >/dev/null 2>&1 || true
    rmdir -- "$scratch_dir"
}
trap cleanup EXIT

wait_until_ready() {
    local container="$1" timeout_seconds="$2" deadline
    shift 2
    deadline=$((SECONDS + timeout_seconds))
    until docker exec "$container" "$@" >/dev/null 2>&1; do
        if [[ "$(docker inspect --format '{{.State.Running}}' "$container")" != true ]] ||
            (( SECONDS >= deadline )); then
            echo "$container did not become ready." >&2
            docker logs "$container" >&2
            return 1
        fi
        sleep 1
    done
}

POSTGRES_PASSWORD="$(od -An -N24 -tx1 /dev/urandom | tr -d '[:space:]')"
export POSTGRES_PASSWORD
ConnectionStrings__Products="Host=postgres;Database=products;Username=postgres;Password=$POSTGRES_PASSWORD"
export ConnectionStrings__Products

docker network create "$network" >/dev/null
docker run -d --name "$database_container" --network "$network" --network-alias postgres \
    --tmpfs /var/lib/postgresql/data -e POSTGRES_DB=products -e POSTGRES_PASSWORD \
    "$postgres_image" >/dev/null
wait_until_ready "$database_container" 60 pg_isready -h 127.0.0.1 -U postgres -d products

docker run -d --name "$api_container" --network "$network" \
    --mount "type=bind,source=$repo_root,target=/source,readonly" \
    -e ConnectionStrings__Products -e ASPNETCORE_URLS=http://127.0.0.1:8080 \
    -e Database__UseManagedIdentity=false -e APPLICATIONINSIGHTS_CONNECTION_STRING= \
    "$sdk_image" bash -euo pipefail -c '
        mkdir /build
        cd /build
        tar --exclude=bin --exclude=obj -C /source -cf - global.json Products.Api | tar -xf -
        exec dotnet run --configuration Release --no-launch-profile --project Products.Api/Products.Api.csproj
    ' >/dev/null
# The API opens its listener only after all startup migrations succeed.
wait_until_ready "$api_container" 300 bash -c 'exec 3<>/dev/tcp/127.0.0.1/8080'

docker run --rm --network "$network" --user "$(id -u):$(id -g)" \
    --mount "type=bind,source=$output_dir,target=/output" \
    "$schemaspy_image" -t pgsql11 -host postgres -db products -s public \
    -u postgres -p "$POSTGRES_PASSWORD"

test -s "$output_dir/index.html"
test -s "$output_dir/relationships.html"
