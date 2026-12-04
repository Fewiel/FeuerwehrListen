#!/bin/bash
# FeuerwehrListen Auto-Update (Cron alle 5 Min, eingerichtet durch setup.sh)
#
# Sicherheit: Dieses Skript laeuft als root und baut, was auf master liegt. Wer auf master
# schreiben kann, kann damit den Server uebernehmen. Deshalb:
#   * master auf GitHub schuetzen (2FA, kein Force-Push, Review-Pflicht).
#   * Optional nur signierte Commits ausrollen: FWL_REQUIRE_SIGNED=1 setzen (z. B. in
#     /etc/default/feuerwehrlisten) und den oeffentlichen Schluessel der Freigebenden in
#     den GPG-Schluesselbund von root importieren. Unsignierte Staende werden dann nicht
#     gebaut, sondern nur im Log gemeldet.

set -euo pipefail

REPO_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
LOG_FILE="$REPO_DIR/auto-update.log"
BACKUP_DIR="$REPO_DIR/backups"
CONTAINER="feuerwehr-listen"

# Optionale Einstellungen (FWL_REQUIRE_SIGNED=1)
[ -f /etc/default/feuerwehrlisten ] && . /etc/default/feuerwehrlisten
FWL_REQUIRE_SIGNED="${FWL_REQUIRE_SIGNED:-0}"

# Docker ist in Cron oft nicht im PATH
export PATH="/usr/local/bin:/usr/bin:/bin:$PATH"

log() { echo "[$(date '+%Y-%m-%d %H:%M:%S')] $1" >> "$LOG_FILE"; }
trap 'log "FEHLER in Zeile $LINENO (Exit $?)"' ERR

# Lock gegen parallele Ausfuehrung - nicht in /tmp (dort koennte jeder lokale Nutzer die
# Datei vorab anlegen oder umbiegen).
LOCK_DIR="/run/lock"; [ -d "$LOCK_DIR" ] || LOCK_DIR="/var/lock"
exec 200>"$LOCK_DIR/feuerwehrlisten-update.lock"
flock -n 200 || exit 0

cd "$REPO_DIR"

git fetch origin master --quiet
LOCAL=$(git rev-parse HEAD)
REMOTE=$(git rev-parse origin/master)

if [ "$LOCAL" = "$REMOTE" ]; then
    exit 0
fi

# Bereits gemeldeten, abgelehnten Stand nicht alle 5 Minuten erneut versuchen.
REJECTED_FILE="$REPO_DIR/.auto-update-rejected"
if [ -f "$REJECTED_FILE" ] && [ "$(cat "$REJECTED_FILE")" = "$REMOTE" ]; then
    exit 0
fi

if [ "$FWL_REQUIRE_SIGNED" = "1" ] && ! git verify-commit "$REMOTE" >/dev/null 2>&1; then
    log "Update ABGELEHNT: $(git rev-parse --short "$REMOTE") ist nicht gueltig signiert."
    echo "$REMOTE" > "$REJECTED_FILE"
    exit 0
fi

log "Update gefunden: $(git rev-parse --short HEAD) -> $(git rev-parse --short "$REMOTE")"

# Nur vorspulen - lokale Aenderungen oder umgeschriebene Historie nicht still uebernehmen.
if ! git merge --ff-only "$REMOTE" --quiet; then
    log "Update ABGELEHNT: kein Fast-Forward moeglich (lokale Aenderungen oder Force-Push auf master?)."
    echo "$REMOTE" > "$REJECTED_FILE"
    exit 0
fi
rm -f "$REJECTED_FILE"

# Datenbank vor dem Update sichern (Migrationen laufen beim Start). Letzte 10 behalten.
mkdir -p "$BACKUP_DIR"
chmod 700 "$BACKUP_DIR"
if docker cp "$CONTAINER:/app/data/feuerwehr.db" "$BACKUP_DIR/feuerwehr-$(date '+%Y%m%d-%H%M%S').db" >/dev/null 2>&1; then
    ls -1t "$BACKUP_DIR"/feuerwehr-*.db 2>/dev/null | tail -n +11 | xargs -r rm -f
else
    log "Hinweis: Datenbank-Sicherung nicht moeglich (Container nicht gefunden?)."
fi

docker compose up --build -d >> "$LOG_FILE" 2>&1
docker image prune -f > /dev/null 2>&1 || true
log "Update abgeschlossen: $(git rev-parse --short HEAD)"

# Log auf 500 Zeilen begrenzen
tail -n 500 "$LOG_FILE" > "$LOG_FILE.tmp" && mv "$LOG_FILE.tmp" "$LOG_FILE"
