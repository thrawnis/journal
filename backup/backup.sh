#!/bin/sh
# Server-level backups of the whole Journal database.
#
#   backup.sh schedule   (default) run every day at BACKUP_TIME (02:00) in BACKUP_TZ
#   backup-now           take one backup immediately
#
# Each backup is a pg_dump (custom format) encrypted with GnuPG (AES-256,
# passphrase BACKUP_PASSPHRASE). It is written to a temporary name, verified by
# decrypting it and listing its contents, and only then given its final name.
# The newest BACKUP_KEEP (7) verified backups are kept; older ones are deleted.
#
# Journal text in the database is already encrypted with each user's key, which
# is itself protected by ENCRYPTION_KEY. Restoring needs BOTH the backup
# passphrase and the same ENCRYPTION_KEY, so keep a copy of .env somewhere safe
# (not next to the backups).
#
# Backups always live in /backups (mount a host folder there). The outcome of each
# attempt also goes to /status (last-success.json, last-failure.json), which the
# app reads to email the server owner when backups fail or stop.
set -eu

BACKUP_KEEP="${BACKUP_KEEP:-7}"
BACKUP_TIME="${BACKUP_TIME:-02:00}"
export TZ="${BACKUP_TZ:-${TZ:-UTC}}"
PASSFILE=/backups/.passphrase.tmp

log() { echo "$(date '+%Y-%m-%d %H:%M:%S %Z') $*"; }

STATUS_DIR=/status
# JSON string contents: drop quotes, backslashes and control characters.
json_text() { printf '%s' "$1" | tr -d '"\\' | tr -d '\000-\037'; }
write_status() {   # write_status <file> <json>
  [ -d "$STATUS_DIR" ] && [ -w "$STATUS_DIR" ] || return 0
  printf '%s\n' "$2" > "$STATUS_DIR/$1.tmp" && chmod 644 "$STATUS_DIR/$1.tmp" && mv "$STATUS_DIR/$1.tmp" "$STATUS_DIR/$1"
}
record_failure() {
  log "ERROR: $1"
  write_status last-failure.json "$(printf '{"at":"%s","error":"%s"}' "$(date -Iseconds)" "$(json_text "$1")")"
}

check_config() {
  if [ -z "${BACKUP_PASSPHRASE:-}" ]; then
    record_failure "BACKUP_PASSPHRASE is not set. Backups are never written unencrypted; set it in .env."
    return 1
  fi
  if [ "${#BACKUP_PASSPHRASE}" -lt 16 ]; then
    record_failure "BACKUP_PASSPHRASE must be at least 16 characters."
    return 1
  fi
  case "$BACKUP_KEEP" in ''|*[!0-9]*|0) record_failure "BACKUP_KEEP must be a whole number of at least 1."; return 1 ;; esac
  if [ ! -d /backups ] || [ ! -w /backups ]; then
    record_failure "/backups is missing or not writable."
    return 1
  fi
}

write_passfile() {
  umask 077
  printf '%s' "$BACKUP_PASSPHRASE" > "$PASSFILE"
}

cleanup() { rm -f /backups/.passphrase.tmp /backups/*.partial; }

backup_once() {
  check_config || return 1
  name="journal-$(date '+%Y-%m-%d_%H%M').dump.gpg"
  trap cleanup EXIT INT TERM
  write_passfile
  log "Backing up database $PGDATABASE to $name"
  # set -o pipefail isn't in every sh; check pg_dump separately via a marker file.
  rm -f /backups/.dump-failed
  { pg_dump --format=custom --compress=6 --no-owner || touch /backups/.dump-failed; } \
    | gpg --batch --yes --quiet --symmetric --cipher-algo AES256 --s2k-digest-algo SHA512 \
          --passphrase-file "$PASSFILE" --pinentry-mode loopback -o "/backups/$name.partial"
  if [ -e /backups/.dump-failed ]; then
    rm -f /backups/.dump-failed
    record_failure "pg_dump failed; the previous backups are kept."
    cleanup; trap - EXIT INT TERM
    return 1
  fi
  # Verify: decrypt and read the dump's table of contents.
  if ! gpg --batch --quiet --decrypt --passphrase-file "$PASSFILE" --pinentry-mode loopback "/backups/$name.partial" \
      | pg_restore --list > /dev/null; then
    record_failure "The backup could not be verified; the previous backups are kept."
    cleanup; trap - EXIT INT TERM
    return 1
  fi
  mv "/backups/$name.partial" "/backups/$name"
  chmod 600 "/backups/$name"
  cleanup; trap - EXIT INT TERM
  size="$(du -h "/backups/$name" | cut -f1)"
  log "Backup verified ($size)"
  status="$(printf '{"file":"%s","at":"%s","size":"%s"}' "$name" "$(date -Iseconds)" "$size")"
  printf '%s\n' "$status" > /backups/last-backup.json
  write_status last-success.json "$status"
  prune
}

prune() {
  # Newest first; delete everything after the first $BACKUP_KEEP.
  ls -1t /backups/ | grep -E '^journal-[0-9_-]+\.dump\.gpg$' | tail -n +"$((BACKUP_KEEP + 1))" | while read -r old; do
    log "Removing old backup $old"
    rm -f "/backups/$old"
  done
}

seconds_until_next() {
  now="$(date +%s)"
  target="$(date -d "$(date +%Y-%m-%d) $BACKUP_TIME" +%s 2>/dev/null \
    || date -D '%Y-%m-%d %H:%M' -d "$(date +%Y-%m-%d) $BACKUP_TIME" +%s)"
  [ "$target" -le "$now" ] && target=$((target + 86400))
  echo $((target - now))
}

newest_age_hours() {
  newest="$(ls -1t /backups/ | grep -E '^journal-[0-9_-]+\.dump\.gpg$' | head -n1 || true)"
  [ -n "$newest" ] || { echo 9999; return; }
  echo $(( ($(date +%s) - $(stat -c %Y "/backups/$newest")) / 3600 ))
}

schedule() {
  until check_config; do
    log "Backups are paused until this is fixed. Checking again in an hour."
    sleep 3600
  done
  log "Daily backups at $BACKUP_TIME ($TZ), keeping $BACKUP_KEEP, in /backups"
  until pg_isready -q; do sleep 5; done
  # Missed one (the server was off at backup time)? Catch up now.
  if [ "$(newest_age_hours)" -ge 26 ]; then
    log "The newest backup is over a day old; taking one now"
    backup_once || true
  fi
  while true; do
    wait_s="$(seconds_until_next)"
    log "Next backup in $((wait_s / 3600))h $(((wait_s % 3600) / 60))m"
    sleep "$wait_s"
    backup_once || log "Will try again at the next backup time."
    sleep 60
  done
}

case "$(basename "$0")" in
  backup-now) set -- now ;;
esac

case "${1:-now}" in
  schedule) schedule ;;
  now) backup_once ;;
  *) echo "Usage: backup.sh [schedule|now]" >&2; exit 2 ;;
esac
