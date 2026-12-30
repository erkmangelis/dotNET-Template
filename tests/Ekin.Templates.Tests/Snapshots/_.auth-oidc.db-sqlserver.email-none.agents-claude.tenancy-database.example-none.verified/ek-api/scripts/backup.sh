#!/usr/bin/env bash
# Nightly SQL Server backup for the compose deployment. See docs/database.md.
#   crontab -e
#   15 3 * * * cd /srv/acme-notes && ./scripts/backup.sh >> backups/backup.log 2>&1
set -euo pipefail

cd "$(dirname "$0")/.."
KEEP_DAYS="${KEEP_DAYS:-14}"
mkdir -p backups

name="app-$(date -u +%Y%m%dT%H%M%SZ).bak"
file="backups/$name"
# A full backup written inside the container, then copied out and removed there. Compressed where
# the edition allows it: Express (engine edition 4, the compose default) refuses COMPRESSION.
target="TO DISK = N'/var/opt/mssql/data/$name'"
docker compose exec -T db bash -c "/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P \"\$MSSQL_SA_PASSWORD\" -C -b \
  -Q \"IF CAST(SERVERPROPERTY('EngineEdition') AS int) = 4 BACKUP DATABASE [app] $target WITH INIT ELSE BACKUP DATABASE [app] $target WITH COMPRESSION, INIT\" > /dev/null"
docker compose cp "db:/var/opt/mssql/data/$name" "$file.partial"
docker compose exec -T db rm "/var/opt/mssql/data/$name"
mv "$file.partial" "$file"
echo "$(date -u +%FT%TZ) wrote $file ($(du -h "$file" | cut -f1))"

find backups -name 'app-*.bak' -mtime +"$KEEP_DAYS" -delete
