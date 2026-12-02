#!/bin/sh
# Restore the whole database from an encrypted server backup.
#
#   docker compose stop api
#   docker compose run --rm db-backup restore                          # lists backups
#   docker compose run --rm db-backup restore journal-2026-12-02_0200.dump.gpg
#   docker compose start api
#
# This replaces EVERYTHING in the database with the backup. The api must use the
# same ENCRYPTION_KEY it had when the backup was taken, or entries can't be read.
set -eu

list() {
  ls -1t /backups/ | grep -E '^journal-[0-9_-]+\.dump\.gpg$' || true
}

if [ $# -eq 0 ]; then
  echo "Backups in /backups (newest first):"
  list
  echo
  echo "Restore one with: docker compose run --rm db-backup restore <file>"
  exit 0
fi

name="$(basename "$1")"
case "$name" in
  journal-*.dump.gpg) ;;
  *) echo "Not a journal backup: $name" >&2; exit 1 ;;
esac
[ -f "/backups/$name" ] || { echo "No such backup: /backups/$name" >&2; exit 1; }
[ -n "${BACKUP_PASSPHRASE:-}" ] || { echo "BACKUP_PASSPHRASE is not set" >&2; exit 1; }

cleanup() { rm -f /backups/.restore-pass.tmp /backups/.restore.dump; }
trap cleanup EXIT INT TERM
umask 077
printf '%s' "$BACKUP_PASSPHRASE" > /backups/.restore-pass.tmp

echo "Checking $name…"
gpg --batch --quiet --decrypt --passphrase-file /backups/.restore-pass.tmp --pinentry-mode loopback \
  "/backups/$name" > /backups/.restore.dump
pg_restore --list /backups/.restore.dump > /dev/null

if [ "${RESTORE_CONFIRM:-}" != "yes" ]; then
  printf 'This replaces everything in database "%s" with this backup. Type RESTORE to continue: ' "$PGDATABASE"
  read -r answer
  [ "$answer" = "RESTORE" ] || { echo "Cancelled."; exit 1; }
fi

echo "Restoring…"
pg_restore --clean --if-exists --no-owner --single-transaction --exit-on-error -d "$PGDATABASE" /backups/.restore.dump
echo "Done. Start the api again: docker compose start api"
