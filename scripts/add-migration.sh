#!/usr/bin/env bash
# Adds a migration with the same name to every migration set the template ships, generated from
# the current template. Run it after changing the EF model, then review the diff.
#
# Usage: scripts/add-migration.sh <Name>
#        ONLY='webhooks$' scripts/add-migration.sh <Name>   (only the sets whose folder matches the regex)
#
# Running it again with the name of the newest migration replaces that migration, so a release in
# progress keeps one migration for all its model changes. A set that does not exist yet (a new
# provider) gets a single InitialCreate migration instead, and a set whose model did not change gets
# none.
set -euo pipefail

NAME="${1:?usage: scripts/add-migration.sh <Name>}"
REPO="$(cd "$(dirname "$0")/.." && pwd)"
TEMPLATE="$REPO/templates/ek-api"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/ek-migrations.XXXXXX")"
trap 'rm -rf "$WORK"' EXIT

# Migration set (folder under .migrations), the options that generate its model, and for a feature
# with a context of its own, that context and its migrations folder.
APP="AppDbContext|Data/Migrations"
SETS=()
for db in postgres sqlserver sqlite; do
  SETS+=("$db/notes|--auth none --db $db|$APP" "$db/identity|--auth identity --db $db|$APP" "$db/oidc|--auth oidc --db $db|$APP")
  # --storage s3 adds the file records.
  SETS+=("$db/notes-files|--auth none --db $db --storage s3|$APP" "$db/identity-files|--auth identity --db $db --storage s3|$APP" "$db/oidc-files|--auth oidc --db $db --storage s3|$APP")
  # --tenancy shared adds organizations and an organization column on notes and files.
  SETS+=("$db/identity-tenancy|--auth identity --db $db --tenancy shared|$APP" "$db/oidc-tenancy|--auth oidc --db $db --tenancy shared|$APP")
  SETS+=("$db/identity-files-tenancy|--auth identity --db $db --storage s3 --tenancy shared|$APP" "$db/oidc-files-tenancy|--auth oidc --db $db --storage s3 --tenancy shared|$APP")
  # The same without the notes sample (--example none), under blank/.
  SETS+=("$db/blank/core|--auth none --db $db --example none|$APP" "$db/blank/identity|--auth identity --db $db --example none|$APP" "$db/blank/oidc|--auth oidc --db $db --example none|$APP")
  SETS+=("$db/blank/core-files|--auth none --db $db --storage s3 --example none|$APP" "$db/blank/identity-files|--auth identity --db $db --storage s3 --example none|$APP" "$db/blank/oidc-files|--auth oidc --db $db --storage s3 --example none|$APP")
  SETS+=("$db/blank/identity-tenancy|--auth identity --db $db --tenancy shared --example none|$APP" "$db/blank/oidc-tenancy|--auth oidc --db $db --tenancy shared --example none|$APP")
  SETS+=("$db/blank/identity-files-tenancy|--auth identity --db $db --storage s3 --tenancy shared --example none|$APP" "$db/blank/oidc-files-tenancy|--auth oidc --db $db --storage s3 --tenancy shared --example none|$APP")
  # Notifications and webhooks have contexts of their own, whatever the other options are.
  SETS+=("$db/notifications|--auth identity --db $db --notifications true|NotificationsDbContext|Data/Migrations/Notifications")
  SETS+=("$db/webhooks|--auth none --db $db --webhooks true|WebhooksDbContext|Data/Migrations/Webhooks")
  # Billing too; its model is the same whichever provider bills.
  SETS+=("$db/billing|--auth identity --db $db --tenancy shared --billing plans|BillingDbContext|Data/Migrations/Billing")
  # The simulated payment provider's own tables, only with --billing simulated.
  SETS+=("$db/simulated-billing|--auth identity --db $db --tenancy shared --billing simulated|SimulatedProviderDbContext|Data/Migrations/SimulatedProvider")
  # The search table that feeds Meilisearch; its model is the same whatever the sign-in and tenancy.
  SETS+=("$db/search-meilisearch|--auth none --db $db --fulltext meilisearch|SearchDbContext|Data/Migrations/Search")
  # AI usage records; their model is the same whatever the provider, sign-in and tenancy.
  SETS+=("$db/ai|--auth none --db $db --ai openai|AiDbContext|Data/Migrations/Ai")
  # Media conversions; the same model whatever the sign-in and tenancy (owner and organization are plain columns).
  SETS+=("$db/media|--auth none --db $db --media true|MediaDbContext|Data/Migrations/Media")
done
# PostgreSQL only: full-text search, PostGIS places and TimescaleDB readings.
# The readings sets' InitialCreate and AddRollups call migrationBuilder.CreateHypertable (Features/Readings/Hypertables.cs): re-add it if you regenerate them.
SETS+=("postgres/search|--auth none --db postgres --fulltext postgres|SearchDbContext|Data/Migrations/Search")
SETS+=("postgres/places|--auth none --db postgres --geo true|PlacesDbContext|Data/Migrations/Places")
SETS+=("postgres/places-auth|--auth identity --db postgres --geo true|PlacesDbContext|Data/Migrations/Places")
SETS+=("postgres/places-tenancy|--auth identity --db postgres --tenancy shared --geo true|PlacesDbContext|Data/Migrations/Places")
SETS+=("postgres/readings|--auth none --db postgres --timeseries true|ReadingsDbContext|Data/Migrations/Readings")
# pgvector retrieval: sources and chunks with embeddings; the same model whatever the sign-in and tenancy.
SETS+=("postgres/retrieval|--auth none --db postgres --ai openai --rag true|RetrievalDbContext|Data/Migrations/Retrieval")
SETS+=("postgres/readings-tenancy|--auth identity --db postgres --tenancy shared --timeseries true|ReadingsDbContext|Data/Migrations/Readings")

# Every source folder must exist, or the template does not load.
for entry in "${SETS[@]}"; do mkdir -p "$TEMPLATE/.migrations/${entry%%|*}"; done
dotnet new install "$TEMPLATE" --debug:custom-hive "$WORK/hive" >/dev/null

for entry in "${SETS[@]}"; do
  IFS='|' read -r set options context folder <<<"$entry"
  if [[ -n "${ONLY:-}" && ! "$set" =~ $ONLY ]]; then continue; fi
  echo "==> $set ($options, $context)"
  out="$WORK/$set"
  migration="$NAME"
  compgen -G "$TEMPLATE/.migrations/$set/*.cs" >/dev/null || migration=InitialCreate
  # Named MyProject, so the generated code already carries the template's own names.
  # shellcheck disable=SC2086
  dotnet new ek-api -n MyProject -o "$out" $options --email none --agents none --debug:custom-hive "$WORK/hive" >/dev/null
  (
    cd "$out"
    dotnet tool restore >/dev/null && dotnet restore >/dev/null
    ef() { dotnet ef "$@" --project src/MyProject.Api --context "$context"; }
    if compgen -G "src/MyProject.Api/$folder/*_$migration.cs" >/dev/null; then
      # Rolls the model snapshot back too; --force skips the check against a database.
      ef migrations remove --force >/dev/null
    fi
    if [[ "$migration" == "$NAME" ]] && ef migrations has-pending-model-changes >/dev/null 2>&1; then
      echo "    no model changes"
      exit 0
    fi
    ef migrations add "$migration" --output-dir "$folder" >/dev/null
  )
  rm -rf "${TEMPLATE:?}/.migrations/$set"
  mkdir -p "$(dirname "$TEMPLATE/.migrations/$set")"
  cp -r "$out/src/MyProject.Api/$folder" "$TEMPLATE/.migrations/$set"
done

echo "Done. Review: git diff --stat -- templates/ek-api/.migrations"
