#!/usr/bin/env bash
# rebuild.sh — Pull the latest main branch (discarding local changes) and redeploy with Docker
# Usage: ./rebuild.sh [--force] [--pull-base-images] [--ignore-busy]
#   Rebuilds only when the running api/frontend/db-backup containers weren't
#   built from the latest commit on main (each image is labeled with its
#   commit), or when a container isn't running. Otherwise it reports
#   "up to date" and exits.
#   --force              Rebuild and redeploy even if already up to date.
#   --ignore-busy        Restart even if an import or AI work is running.
#                         Normally the script waits (up to 15 minutes) for it
#                         to finish before restarting the app, and stops
#                         without restarting if it's still going.
#   --pull-base-images   Also re-pull the base images (postgres, dotnet, node,
#                         nginx) before building, to pick up security patches.
# Prints exactly one ##DEPLOY_STATUS:UPDATED## or ##DEPLOY_STATUS:NO_CHANGE##
# line (before building) for deployment tooling.
# Run from the repository root on your server.

set -euo pipefail

PULL_BASE_IMAGES=0
FORCE=0
IGNORE_BUSY=0
for arg in "$@"; do
  case "$arg" in
    --pull-base-images) PULL_BASE_IMAGES=1 ;;
    --force) FORCE=1 ;;
    --ignore-busy|--ignore-sync) IGNORE_BUSY=1 ;;
    *) echo "Unknown argument: $arg" >&2; exit 1 ;;
  esac
done

REPO_DIR="$(cd "$(dirname "$0")" && pwd)"
BRANCH="${REBUILD_BRANCH:-main}"

API_IMAGE="journal-api:latest"
FRONTEND_IMAGE="journal-frontend:latest"
BACKUP_IMAGE="journal-backup:latest"

# -- Get the latest code, discarding anything changed locally ------------------
# The server's copy always matches origin/$BRANCH exactly: local edits, local
# commits and new files that aren't part of the repository are discarded.
# Files git ignores — .env and data/ (the database, backups) — are kept.
echo "==> Pulling latest code from branch: $BRANCH (local changes are discarded)"
cd "$REPO_DIR"
SCRIPT_BEFORE="$(git hash-object "$REPO_DIR/rebuild.sh")"

fetched=0
for attempt in 1 2 3 4; do
  if git fetch --prune origin "$BRANCH"; then fetched=1; break; fi
  [ "$attempt" -eq 4 ] && break
  echo "    fetch failed (attempt $attempt); retrying in $((attempt * 5))s..."
  sleep $((attempt * 5))
done
if [ "$fetched" -ne 1 ]; then
  echo "ERROR: couldn't fetch from origin; not rebuilding from possibly stale code." >&2
  exit 1
fi

if [ -n "$(git status --porcelain)" ]; then
  echo "    discarding local changes:"
  git status --porcelain | sed 's/^/      /'
fi
git checkout -f -B "$BRANCH" "origin/$BRANCH"
git reset --hard "origin/$BRANCH"
git clean -fd

# If this pull changed rebuild.sh itself, restart with the new version (bash
# reads a script as it runs, so carrying on would mix old and new lines).
if [ "$(git hash-object "$REPO_DIR/rebuild.sh")" != "$SCRIPT_BEFORE" ] && [ -z "${REBUILD_REEXEC:-}" ]; then
  echo "==> rebuild.sh was updated; restarting it"
  REBUILD_REEXEC=1 exec "$REPO_DIR/rebuild.sh" "$@"
fi

COMMIT="$(git rev-parse HEAD)"
echo "==> Latest commit: $(git log -1 --format='%h %s' HEAD)"

# -- Check .env before touching anything that's running -----------------------
_env_get() {
  local key="$1"
  grep -m1 "^${key}=" "$REPO_DIR/.env" 2>/dev/null \
    | cut -d= -f2- \
    | sed "s/[[:space:]]*#.*//; s/^['\"]//; s/['\"]$//" \
    || true
}
if [ ! -f "$REPO_DIR/.env" ]; then
  echo "ERROR: no .env file. Copy .env.example to .env and fill it in (see README.md)." >&2
  exit 1
fi
missing=()
for key in DB_PASSWORD JWT_KEY ENCRYPTION_KEY BACKUP_PASSPHRASE; do
  value="$(_env_get "$key")"
  if [ -z "$value" ] || [ "$value" = "change_me" ]; then missing+=("$key"); fi
done
if [ "${#missing[@]}" -gt 0 ]; then
  echo "ERROR: set these in .env first: ${missing[*]}" >&2
  echo "       See .env.example for the command that generates each one." >&2
  exit 1
fi
# The api refuses to start with a badly sized key, so catch it here, before
# stopping anything that's running.
problems=()
for key in ENCRYPTION_KEY ENCRYPTION_KEY_PREVIOUS; do
  value="$(_env_get "$key")"
  [ -n "$value" ] || continue
  bytes="$(printf '%s' "$value" | base64 -d 2>/dev/null | wc -c | tr -d ' ')" || bytes=0
  if ! printf '%s' "$value" | base64 -d >/dev/null 2>&1 || [ "$bytes" != "32" ]; then
    problems+=("$key must be exactly 32 bytes of base64 (it decodes to ${bytes:-0}). Generate one with: openssl rand -base64 32")
  fi
done
if [ "${#problems[@]}" -gt 0 ]; then
  for p in "${problems[@]}"; do echo "ERROR: $p" >&2; done
  echo "       Only replace ENCRYPTION_KEY if no journal has been written with it yet;" >&2
  echo "       otherwise see \"Rotating the master key\" in README.md." >&2
  exit 1
fi
if [ "$(_env_get JWT_KEY | wc -c)" -le 32 ]; then
  echo "ERROR: JWT_KEY must be at least 32 characters. Generate one with: openssl rand -base64 48" >&2
  exit 1
fi
if [ "$(_env_get BACKUP_PASSPHRASE | wc -c)" -le 16 ]; then
  echo "ERROR: BACKUP_PASSPHRASE must be at least 16 characters. Generate one with: openssl rand -hex 24" >&2
  exit 1
fi
# Passkeys only work at the addresses in APP_ORIGINS, and only over HTTPS. A
# warning, not an error: the authenticator app still works without them.
origins="$(_env_get APP_ORIGINS)"
https_origins="$(printf '%s' "$origins" | tr ',' '\n' | sed 's/^[[:space:]]*//; s/[[:space:]]*$//' | grep -c '^https://' || true)"
if [ "${https_origins:-0}" -eq 0 ]; then
  echo "WARNING: APP_ORIGINS (${origins:-not set}) has no https:// address, so passkeys will only work on" >&2
  echo "         localhost. Set it to the address people open, e.g. APP_ORIGINS=https://journal.example.com" >&2
  echo "         (list each one, comma-separated, if it's reachable at more than one, such as through" >&2
  echo "         Nginx Proxy Manager and a Cloudflare Tunnel)." >&2
fi

# -- Is the latest version already running? ------------------------------------
# Each image carries the commit it was built from (see the build step); a
# container keeps the labels of the image it was created from.
REVISION_LABEL="org.opencontainers.image.revision"
running_revision() {
  local id
  id="$(docker compose ps -q --status running "$1" 2>/dev/null | head -n1)"
  [ -n "$id" ] || { echo "not running"; return; }
  docker inspect -f "{{ index .Config.Labels \"$REVISION_LABEL\" }}" "$id" 2>/dev/null || echo "unknown"
}
all_current() {
  [ "$(running_revision api)" = "$COMMIT" ] && [ "$(running_revision frontend)" = "$COMMIT" ] \
    && [ "$(running_revision db-backup)" = "$COMMIT" ]
}
echo "    api running:       $(running_revision api | cut -c1-12)"
echo "    frontend running:  $(running_revision frontend | cut -c1-12)"
echo "    db-backup running: $(running_revision db-backup | cut -c1-12)"

if [ "$FORCE" -eq 0 ] && all_current; then
  echo "==> Already running the latest version; nothing to do (use --force to rebuild anyway)."
  echo "##DEPLOY_STATUS:NO_CHANGE##"
  exit 0
fi
# For deployment tooling: whether this run deploys new code (printed once,
# before the build, whatever its outcome). A --force rebuild of what's already
# running isn't new code.
if all_current; then
  echo "##DEPLOY_STATUS:NO_CHANGE##"
  echo "==> --force: rebuilding"
else
  echo "##DEPLOY_STATUS:UPDATED##"
  echo "==> Running version is not the latest; rebuilding"
fi

echo "==> Ensuring data directories exist"
for dir in data/postgres data/backups; do
  mkdir -p "$REPO_DIR/$dir" || { echo "ERROR: cannot create $dir" >&2; exit 1; }
done
chmod 700 "$REPO_DIR/data/backups" 2>/dev/null || true

# -- Bundled Ollama? ------------------------------------------------------------
AI_BASE_URL="$(_env_get AI_BASE_URL)"
OLLAMA_PROFILE=""
OLLAMA_MODELS=""
case "$AI_BASE_URL" in
  http://ollama:*|http://ollama/*|http://ollama)
    echo "==> Using the bundled Ollama container (AI_BASE_URL points at it)"
    OLLAMA_PROFILE="--profile local-ollama"
    mkdir -p "$REPO_DIR/data/ollama" || { echo "ERROR: cannot create data/ollama" >&2; exit 1; }
    for m in "$(_env_get AI_MODEL)" "$(_env_get AI_EMBEDDING_MODEL)"; do
      [ -n "$m" ] && OLLAMA_MODELS="$OLLAMA_MODELS $m"
    done
    ;;
  "") echo "==> AI is not configured (AI_BASE_URL is blank)" ;;
  *) echo "==> AI server: $AI_BASE_URL" ;;
esac

# -- Build ----------------------------------------------------------------------
# Built directly with `docker buildx build` (BuildKit) rather than `docker
# compose build`, which can fall back to the legacy builder that doesn't
# understand the Dockerfiles' cache mounts. --tag in its long form on purpose.
BUILDX_PULL_FLAG=()
if [ "$PULL_BASE_IMAGES" -eq 1 ]; then
  echo "==> Will re-pull base images before building (--pull-base-images)"
  BUILDX_PULL_FLAG=(--pull)
fi

echo "==> Building api image: $API_IMAGE"
docker buildx build "${BUILDX_PULL_FLAG[@]}" --label "$REVISION_LABEL=$COMMIT" --tag "$API_IMAGE" --load "$REPO_DIR/backend"

echo "==> Building frontend image: $FRONTEND_IMAGE"
docker buildx build "${BUILDX_PULL_FLAG[@]}" --label "$REVISION_LABEL=$COMMIT" --tag "$FRONTEND_IMAGE" --load "$REPO_DIR/frontend"

echo "==> Building backup image: $BACKUP_IMAGE"
docker buildx build "${BUILDX_PULL_FLAG[@]}" --label "$REVISION_LABEL=$COMMIT" --tag "$BACKUP_IMAGE" --load "$REPO_DIR/backup"

# --no-build everywhere below: the images above are already built.

# -- Don't restart in the middle of an import or AI work -----------------------
# Building didn't touch the running app; restarting it would cut off work in
# progress. The API reports it on an endpoint that only answers requests from
# this machine. If it can't be reached (app not running), go ahead.
API_PORT="$(_env_get API_PORT)"
API_URL="${REBUILD_API_URL:-http://127.0.0.1:${API_PORT:-5014}}"
BUSY_WAIT_SECONDS="${REBUILD_BUSY_WAIT_SECONDS:-900}"
if [ "$BUSY_WAIT_SECONDS" -ge 60 ]; then WAIT_LABEL="$((BUSY_WAIT_SECONDS / 60)) min"; else WAIT_LABEL="${BUSY_WAIT_SECONDS}s"; fi
app_busy() {
  command -v curl >/dev/null 2>&1 || return 1
  curl -fsS --max-time 5 "$API_URL/api/system/busy" 2>/dev/null | grep -q '"busy":true'
}
if [ "$IGNORE_BUSY" -eq 0 ] && app_busy; then
  echo "==> An import or AI work is running; waiting for it to finish before restarting (up to $WAIT_LABEL)..."
  waited=0
  while app_busy; do
    if [ "$waited" -ge "$BUSY_WAIT_SECONDS" ]; then
      echo "ERROR: still busy after $WAIT_LABEL; not restarting." >&2
      echo "       The new images are built. Run ./rebuild.sh again later, or ./rebuild.sh --ignore-busy to restart anyway." >&2
      exit 1
    fi
    sleep 10
    waited=$((waited + 10))
  done
  echo "    finished; continuing."
fi

# -- Start ----------------------------------------------------------------------
# db without --force-recreate, so existing connections are kept.
echo "==> Starting db"
# shellcheck disable=SC2086
docker compose $OLLAMA_PROFILE up -d --no-build db

if [ -n "$OLLAMA_PROFILE" ]; then
  echo "==> Starting ollama"
  # shellcheck disable=SC2086
  docker compose $OLLAMA_PROFILE up -d --no-build ollama
fi

echo "==> Deploying api, frontend and db-backup"
# shellcheck disable=SC2086
docker compose $OLLAMA_PROFILE up -d --no-build --force-recreate --remove-orphans api frontend db-backup

if [ -n "$OLLAMA_PROFILE" ] && [ -n "${OLLAMA_MODELS// /}" ]; then
  echo "==> Pulling Ollama model(s):$OLLAMA_MODELS (this may take a while the first time)"
  for i in $(seq 1 30); do
    docker compose exec -T ollama ollama list > /dev/null 2>&1 && break
    echo "   Waiting for Ollama to start ($i/30)..."
    sleep 2
  done
  for model in $OLLAMA_MODELS; do
    docker compose exec -T ollama ollama pull "$model" || \
      echo "   Warning: could not pull model '$model' -- it may already be cached."
  done
fi

# -- Check it came up -----------------------------------------------------------
echo "==> Waiting for the api to answer"
healthy=0
for i in $(seq 1 30); do
  if curl -fsS --max-time 3 "$API_URL/api/system/health" 2>/dev/null | grep -q '"ok":true'; then healthy=1; break; fi
  sleep 2
done
if [ "$healthy" -eq 1 ]; then
  echo "    api is healthy"
else
  echo "WARNING: the api didn't report healthy within a minute. Its latest log lines:" >&2
  docker compose logs --no-log-prefix --tail=15 api 2>&1 | sed 's/^/    /' >&2 || true
  echo "    (full log: docker compose logs api)" >&2
fi

if all_current; then
  echo "==> Verified: api, frontend and db-backup are running ${COMMIT:0:12}"
else
  echo "WARNING: expected ${COMMIT:0:12} but api=$(running_revision api | cut -c1-12) frontend=$(running_revision frontend | cut -c1-12) db-backup=$(running_revision db-backup | cut -c1-12)" >&2
fi

echo "==> Removing dangling images"
docker image prune -f

APP_PORT="$(_env_get APP_PORT)"
echo "==> Done. Journal is running on port ${APP_PORT:-3014}."
# shellcheck disable=SC2086
docker compose $OLLAMA_PROFILE ps
