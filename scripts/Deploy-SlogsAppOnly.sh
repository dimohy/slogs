#!/bin/sh
# Run as the existing service UID with Docker access and the existing compose file.
# Application-only release: no model downloads, embedding migration or unrelated restarts.
set -eu
umask 077
root=${1:?release root required}
release=${2:?release id required}
archive=${3:?archive required}
expected=${4:?archive SHA256 required}
case "$root" in /home/service/apps/slogs) ;; *) echo SLOGS_RELEASE_ROOT_INVALID >&2; exit 2;; esac
case "$release" in ''|*[!0-9]*) echo SLOGS_RELEASE_ID_INVALID >&2; exit 2;; esac
case "$expected" in *[!a-f0-9]*|'') echo SLOGS_ARCHIVE_HASH_INVALID >&2; exit 2;; esac
[ "${#expected}" -eq 64 ] || { echo SLOGS_ARCHIVE_HASH_INVALID >&2; exit 2; }
[ "$(id -u)" -eq 1004 ] || { echo SLOGS_SERVICE_UID_REQUIRED >&2; exit 2; }
[ -f "$root/compose.yml" ] && [ -f "$root/.env" ]
[ -f "$archive" ]
actual=$(sha256sum "$archive" | cut -d ' ' -f 1)
[ "$actual" = "$expected" ] || { echo SLOGS_ARCHIVE_HASH_MISMATCH >&2; exit 2; }
[ "$(docker inspect --format '{{.State.Health.Status}}' slogs-bge-m3)" = healthy ] || {
    echo SLOGS_EMBEDDING_RUNTIME_UNHEALTHY >&2; exit 2;
}
[ "$(docker inspect --format '{{.State.Health.Status}}' slogs-postgres)" = healthy ] || {
    echo SLOGS_DATABASE_UNHEALTHY >&2; exit 2;
}
previous=$(readlink -f "$root/current")
case "$previous" in "$root"/releases/*) ;; *) echo SLOGS_PREVIOUS_RELEASE_INVALID >&2; exit 2;; esac
destination="$root/releases/$release"
[ ! -e "$destination" ] || { echo SLOGS_RELEASE_ALREADY_EXISTS >&2; exit 2; }
mkdir "$root/.app-release-lock" || { echo SLOGS_RELEASE_IN_PROGRESS >&2; exit 2; }
activated=0
compose() { docker compose --project-directory "$root" -f "$root/compose.yml" --env-file "$root/.env" "$@"; }
finish() {
    status=$?
    trap - EXIT
    if [ "$status" -ne 0 ] && [ "$activated" -eq 1 ]; then
        ln -sfn "$previous" "$root/current"
        compose up -d --no-deps --force-recreate app || { echo SLOGS_ROLLBACK_FAILED >&2; exit 3; }
        echo SLOGS_PREVIOUS_RELEASE_RESTORED >&2
    fi
    rmdir "$root/.app-release-lock"
    exit "$status"
}
trap finish EXIT
mkdir "$destination"
tar -xzf "$archive" -C "$destination"
mkdir -p "$destination/wwwroot/uploads" "$destination/imports" "$destination/import-state"
chmod 755 "$destination/Slogs"
docker exec slogs-postgres sh -lc 'pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc' > "$root/backups/pre-$release.dump"
SLOGS_APP_DIR="releases/$release" compose run --rm --no-deps -e Slogs__SkipDbInitializer=true app /app/Slogs --bge-m3-migration validate
docker ps --format '{{.ID}} {{.Names}}' > "$root/backups/containers-before-$release.txt"
ln -sfn "$destination" "$root/current"
activated=1
compose up -d --no-deps --force-recreate app
ready=0
i=0
while [ "$i" -lt 60 ]; do
    if wget -q --tries=1 --timeout=2 -O /dev/null http://127.0.0.1:31012/prompts/slogs-mcp-install.ko.md \
       && wget -q --tries=1 --timeout=2 -O /dev/null http://127.0.0.1:31012/prompts/slogs-policy/workflow.ko.md; then ready=1; break; fi
    i=$((i + 1))
    sleep 2
done
[ "$ready" -eq 1 ] || { echo SLOGS_APP_READINESS_FAILED >&2; exit 2; }
SLOGS_APP_DIR=current compose run --rm --no-deps -e Slogs__SkipDbInitializer=true app /app/Slogs --bge-m3-migration validate
while read -r container name; do
    [ "$name" = slogs-app ] && continue
    [ "$(docker inspect --format '{{.State.Running}}' "$container")" = true ] || {
        echo "SLOGS_UNRELATED_CONTAINER_UNAVAILABLE: $name" >&2; exit 2;
    }
done < "$root/backups/containers-before-$release.txt"
echo "SLOGS_APP_RELEASE_PASSED: $release"
