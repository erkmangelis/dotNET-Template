#!/usr/bin/env bash
# Acceptance test for one option combination of the ek-api template.
#
# Generates a project outside the source tree from the packed template, then checks what
# "supported" means for this template:
#   restore, build with warnings as errors, format check, all tests, no leftovers from
#   unselected options, a deliberate style violation fails the build, and (with --compose)
#   docker compose starts, /health/ready answers 200, with --auth identity|external and
#   --email smtp a confirmation email reaches the bundled Mailpit, with --auth none and any
#   --jobs but none (or --worker) a background job imports notes in the container (the worker's,
#   with --worker), and with --auth none and --storage s3 a file uploads to the bundled storage and
#   downloads again, through the API and through a signed link, and with --media true a clip made with
#   ffmpeg converts to HLS whose playlists and first segment load. With --compose it also runs the
#   k6 load test against the container (its thresholds must hold), scans the project for secrets
#   with gitleaks, and with --monitoring true starts the monitoring profile and finds the API's
#   metrics, traces and logs through the bundled Grafana. Every combination is checked for
#   packages with known vulnerabilities.
#
# With --update-from, the project is first generated from that older package (with the options it
# already had), committed with a file of the team's own, and then brought to the package under test
# with `ek update`. The update must finish without conflicts, keep the team's file, and the result
# must pass every check above. This is how "an old project updates to the current version" is tested.
#
# With --turn-on "<option> <value>", the project is generated from the package under test with that
# option off, committed, and the option is then turned on with `ek update --set`. The result must
# pass every check for the options as given. This is how "turning an option on later" is tested.
#
# Usage:
#   scripts/acceptance.sh --auth none|identity|external|oidc --db none|postgres|sqlserver|sqlite \
#       --email none|smtp --jobs none|hosted|hangfire --storage none|s3 --documents false|true \
#       --realtime false|true --notifications false|true --webhooks false|true --messaging none|rabbitmq --tenancy none|shared|database \
#       --billing none|plans|stripe|iyzico|simulated --fulltext none|postgres|meilisearch --geo false|true --timeseries false|true \
#       --docstore none|marten --ai none|openai|ollama --rag false|true --grpc false|true --graphql false|true --cache none|memory|redis --monitoring false|true --worker false|true --aspire false|true \
#       --helm false|true --iac none|hetzner --media false|true --web false|true --example notes|none --agents none|shared|claude|copilot|all [--package path/to/Ekin.Templates.*.nupkg] [--compose] [--keep] \
#       [--update-from path/to/older/Ekin.Templates.*.nupkg] [--turn-on "<option> <value>"]
set -euo pipefail

ARCHITECTURE=compact AUTH=none DB=none EMAIL=none JOBS=none STORAGE=none DOCUMENTS=false REALTIME=false NOTIFICATIONS=false WEBHOOKS=false MESSAGING=none TENANCY=none BILLING=none FULLTEXT=none GEO=false TIMESERIES=false DOCSTORE=none AI=none RAG=false GRPC=false GRAPHQL=false CACHE=none MONITORING=false WORKER=false ASPIRE=false HELM=false IAC=none MEDIA=false WEB=false EXAMPLE=notes AGENTS=shared PACKAGE="" COMPOSE=false KEEP=false UPDATE_FROM="" TURN_ON=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --architecture) ARCHITECTURE="$2"; shift 2 ;;
    --auth) AUTH="$2"; shift 2 ;;
    --db) DB="$2"; shift 2 ;;
    --email) EMAIL="$2"; shift 2 ;;
    --jobs) JOBS="$2"; shift 2 ;;
    --storage) STORAGE="$2"; shift 2 ;;
    --documents) DOCUMENTS="$2"; shift 2 ;;
    --realtime) REALTIME="$2"; shift 2 ;;
    --notifications) NOTIFICATIONS="$2"; shift 2 ;;
    --webhooks) WEBHOOKS="$2"; shift 2 ;;
    --messaging) MESSAGING="$2"; shift 2 ;;
    --tenancy) TENANCY="$2"; shift 2 ;;
    --billing) BILLING="$2"; shift 2 ;;
    --fulltext) FULLTEXT="$2"; shift 2 ;;
    --geo) GEO="$2"; shift 2 ;;
    --timeseries) TIMESERIES="$2"; shift 2 ;;
    --docstore) DOCSTORE="$2"; shift 2 ;;
    --ai) AI="$2"; shift 2 ;;
    --rag) RAG="$2"; shift 2 ;;
    --grpc) GRPC="$2"; shift 2 ;;
    --graphql) GRAPHQL="$2"; shift 2 ;;
    --cache) CACHE="$2"; shift 2 ;;
    --monitoring) MONITORING="$2"; shift 2 ;;
    --worker) WORKER="$2"; shift 2 ;;
    --aspire) ASPIRE="$2"; shift 2 ;;
    --helm) HELM="$2"; shift 2 ;;
    --iac) IAC="$2"; shift 2 ;;
    --media) MEDIA="$2"; shift 2 ;;
    --web) WEB="$2"; shift 2 ;;
    --example) EXAMPLE="$2"; shift 2 ;;
    --agents) AGENTS="$2"; shift 2 ;;
    --package) PACKAGE="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"; shift 2 ;;
    --compose) COMPOSE=true; shift ;;
    --keep) KEEP=true; shift ;;
    --update-from) UPDATE_FROM="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"; shift 2 ;;
    --turn-on) TURN_ON="$2"; shift 2 ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

REPO="$(cd "$(dirname "$0")/.." && pwd)"
WORK="$(mktemp -d "${RUNNER_TEMP:-/tmp}/ek-acceptance.XXXXXX")"
HIVE="$WORK/hive"
NAME="Acme.Notes"
OUT="$WORK/$NAME"
# The worker runs Hangfire jobs, so --worker means --jobs hangfire.
OPTIONS="--architecture $ARCHITECTURE --auth $AUTH --db $DB --email $EMAIL --jobs $JOBS --storage $STORAGE --documents $DOCUMENTS --realtime $REALTIME --notifications $NOTIFICATIONS --webhooks $WEBHOOKS --messaging $MESSAGING --tenancy $TENANCY --billing $BILLING --fulltext $FULLTEXT --geo $GEO --timeseries $TIMESERIES --docstore $DOCSTORE --ai $AI --rag $RAG --grpc $GRPC --graphql $GRAPHQL --cache $CACHE --monitoring $MONITORING --worker $WORKER --aspire $ASPIRE --helm $HELM --iac $IAC --media $MEDIA --web $WEB --example $EXAMPLE --agents $AGENTS"
if [[ "$WORKER" == true ]]; then JOBS=hangfire; fi
# Retrieval needs models, so --rag true means Ollama when --ai is none.
if [[ "$RAG" == true && "$AI" == none ]]; then AI=ollama; fi
# Notifications belong to users, so --notifications true means local accounts when --auth is none.
if [[ "$NOTIFICATIONS" == true && "$AUTH" == none ]]; then AUTH=identity; fi
# Plans belong to organizations, so --billing means --tenancy shared when --tenancy is none.
if [[ "$BILLING" != none && "$TENANCY" == none ]]; then TENANCY=shared; fi
# Organizations are made of users, so --tenancy shared means local accounts when --auth is none.
if [[ "$TENANCY" != none && "$AUTH" == none ]]; then AUTH=identity; fi
# Wolverine keeps one outbox, so --tenancy database means no messaging.
if [[ "$TENANCY" == database ]]; then MESSAGING=none; fi
# Every sign-in mode stores users' data, Hangfire stores jobs, file storage keeps file records and
# notifications and webhooks keep their own tables and messaging keeps its outbox and inbox, so each of
# them turns PostgreSQL on when --db is none.
EFFECTIVE_DB="$DB"
if [[ "$DB" == none && ( "$AUTH" != none || "$JOBS" == hangfire || "$STORAGE" == s3 || "$NOTIFICATIONS" == true || "$WEBHOOKS" == true || "$MESSAGING" != none ) ]]; then EFFECTIVE_DB=postgres; fi
# Search, places, readings and checklists keep their data in the database too; all but Meilisearch
# need PostgreSQL itself, so the catalog only pairs them with --db postgres or none.
if [[ "$DB" == none && ( "$FULLTEXT" != none || "$GEO" == true || "$TIMESERIES" == true || "$DOCSTORE" != none ) ]]; then EFFECTIVE_DB=postgres; fi
# AI usage is recorded in the database, and retrieval's embeddings live in PostgreSQL with pgvector.
if [[ "$DB" == none && ( "$AI" != none || "$RAG" == true ) ]]; then EFFECTIVE_DB=postgres; fi
# GraphQL queries the notes table itself, so --graphql true means PostgreSQL when --db is none.
if [[ "$DB" == none && "$GRAPHQL" == true ]]; then EFFECTIVE_DB=postgres; fi
# The infrastructure recipe installs the Helm chart on a server that runs PostgreSQL, so any --iac
# means --helm true, and PostgreSQL when --db is none.
if [[ "$IAC" != none ]]; then HELM=true; fi
if [[ "$DB" == none && "$IAC" != none ]]; then EFFECTIVE_DB=postgres; fi
ACCOUNTS=false; [[ "$AUTH" == identity || "$AUTH" == external ]] && ACCOUNTS=true

cleanup() {
  if [[ "$COMPOSE" == true && -f "$OUT/compose.yaml" ]]; then
    (cd "$OUT" && docker compose --profile '*' down -v --remove-orphans >/dev/null 2>&1) || true
  fi
  if [[ "$KEEP" == true ]]; then echo "Kept $WORK"; else rm -rf "$WORK"; fi
}
trap cleanup EXIT

step() { echo; echo "==> $*"; }
fail() { echo "FAILED: $*" >&2; exit 1; }
# Writes the generated CI's "Start with docker compose" step, without its compose up, to $1.
ci_start_step() {
  awk '/- name: Start with docker compose/ { found = 1; next }
       found && /run: \|/ { inside = 1; next }
       inside && /^      - / { exit }
       inside { print }' .github/workflows/ci.yml \
    | sed 's/^          //' | grep -v '^docker compose .*up -d' > "$1"
  [[ -s "$1" ]] || fail "no \"Start with docker compose\" step in .github/workflows/ci.yml"
}

if [[ -z "$PACKAGE" ]]; then
  step "Pack the template"
  dotnet pack "$REPO/Ekin.Templates.csproj" -c Release -o "$WORK/package" --nologo -v quiet
  PACKAGE="$(ls "$WORK"/package/Ekin.Templates.*.nupkg)"
fi

if [[ -z "$UPDATE_FROM" ]]; then
  step "Install $(basename "$PACKAGE") into an isolated template hive"
  dotnet new install "$PACKAGE" --debug:custom-hive "$HIVE" >/dev/null

  if [[ -z "$TURN_ON" ]]; then
    step "Generate $OPTIONS"
    # shellcheck disable=SC2086
    dotnet new ek-api -n "$NAME" -o "$OUT" $OPTIONS --debug:custom-hive "$HIVE"
    cd "$OUT"
    git init -q && git add -A
  else
    read -r TURN_NAME TURN_VALUE <<<"$TURN_ON"
    TURN_OFF=none; [[ "$TURN_VALUE" == true ]] && TURN_OFF=false
    [[ " $OPTIONS " == *" --$TURN_NAME $TURN_VALUE "* ]] || fail "--turn-on \"$TURN_ON\" must match one of the options given"
    BEFORE_OPTIONS="${OPTIONS/--$TURN_NAME $TURN_VALUE/--$TURN_NAME $TURN_OFF}"
    step "Generate $BEFORE_OPTIONS"
    # shellcheck disable=SC2086
    dotnet new ek-api -n "$NAME" -o "$OUT" $BEFORE_OPTIONS --debug:custom-hive "$HIVE"
    cd "$OUT"
    git init -q && git add -A && git -c user.name=acceptance -c user.email=acceptance@example.com commit -qm "Generated"

    step "ek update --set $TURN_NAME=$TURN_VALUE"
    dotnet build "$REPO/src/Ekin.Cli" -c Release -p:EkBundleTemplate=false --nologo -v quiet -o "$WORK/ek"
    dotnet "$WORK/ek/Ekin.Cli.dll" update --set "$TURN_NAME=$TURN_VALUE" --from "$PACKAGE" --to "$PACKAGE" || fail "ek update --set did not finish cleanly"
    grep -qE "\"$TURN_NAME\": \"?$TURN_VALUE\"?,?$" template-origin.json || fail "template-origin.json does not record $TURN_NAME $TURN_VALUE"
    git add -A
  fi
else
  step "Generate with $(basename "$UPDATE_FROM"), using the options it already had"
  dotnet new install "$UPDATE_FROM" --debug:custom-hive "$HIVE" >/dev/null
  help="$(dotnet new ek-api --help --debug:custom-hive "$HIVE")"
  OLD_OPTIONS=""
  for pair in "architecture $ARCHITECTURE" "auth $AUTH" "db $DB" "email $EMAIL" "jobs $JOBS" "storage $STORAGE" "documents $DOCUMENTS" "realtime $REALTIME" "notifications $NOTIFICATIONS" "webhooks $WEBHOOKS" "messaging $MESSAGING" "tenancy $TENANCY" "billing $BILLING" "fulltext $FULLTEXT" "geo $GEO" "timeseries $TIMESERIES" "docstore $DOCSTORE" "ai $AI" "rag $RAG" "grpc $GRPC" "graphql $GRAPHQL" "cache $CACHE" "monitoring $MONITORING" "worker $WORKER" "aspire $ASPIRE" "helm $HELM" "iac $IAC" "media $MEDIA" "web $WEB" "example $EXAMPLE" "agents $AGENTS"; do
    # An option whose short name is its name shows as -db, not --db.
    if grep -qE -- "(^|[ ,])--?${pair%% *} " <<<"$help"; then OLD_OPTIONS="$OLD_OPTIONS --$pair"; else [[ "${pair#* }" =~ ^(none|false|compact|notes)$ ]] || fail "the old template has no --${pair%% *}"; fi
  done
  # shellcheck disable=SC2086
  dotnet new ek-api -n "$NAME" -o "$OUT" $OLD_OPTIONS --debug:custom-hive "$HIVE"
  cd "$OUT"
  git init -q && git add -A && git -c user.name=acceptance -c user.email=acceptance@example.com commit -qm "Generated"
  printf '# Team notes\n\nOur own file, which the update must keep.\n' > docs/team-notes.md
  git add -A && git -c user.name=acceptance -c user.email=acceptance@example.com commit -qm "Team notes"

  step "ek update to $(basename "$PACKAGE")"
  dotnet build "$REPO/src/Ekin.Cli" -c Release -p:EkBundleTemplate=false --nologo -v quiet -o "$WORK/ek"
  dotnet "$WORK/ek/Ekin.Cli.dll" update --from "$UPDATE_FROM" --to "$PACKAGE" || fail "ek update did not finish cleanly"
  [[ -f docs/team-notes.md ]] || fail "the update removed the team's own file"
  git add -A
fi

step "No merge conflict markers are left"
if git grep -nE '^(<<<<<<<|>>>>>>>) ' -- . ; then fail "conflict markers left in the output"; fi

step "No template markers or placeholders are left"
if grep -rnE '^\s*(//)?#(if|else|elif|elseif|endif)\b|<!--#(if|else|endif)|MyProject|myproject|EK_[A-Z_]+|ek-app-slug' \
    --exclude-dir=.git --exclude-dir=bin --exclude-dir=obj . ; then
  fail "template markers or placeholders left in the output"
fi

step "No leftovers from unselected options"
# leftover <pattern> <message> [extra pathspecs to skip]
leftover() { if git grep -nIiE "$1" -- . ':!template-origin.json' ':!**/Data/Migrations/**' "${@:3}"; then fail "$2"; fi; }
if [[ "$EFFECTIVE_DB" == none ]]; then
  # load-testing.md names the database its measured number was taken with, whatever the API uses.
  leftover 'Npgsql|EntityFramework|ConnectionStrings(:|__)Default|GetConnectionString\("Default|postgres|Testcontainers\.PostgreSql|migration' "database files or settings left with --db none" ':!docs/load-testing.md'
  [[ ! -e src/$NAME.Api/Data && ! -e .config && ! -e docs/database.md && ! -e scripts/backup.sh ]] || fail "database folders left with --db none"
fi
# database.md names every provider on purpose: its "Code that depends on the database" section is
# the list to check before switching to another one.
if [[ "$EFFECTIVE_DB" != postgres ]]; then
  # The SSO guide's Keycloak runs on its own PostgreSQL, and load-testing.md names the database its
  # measured number was taken with, whatever the API uses.
  leftover 'Npgsql|PostgreSql|POSTGRES_|pg_dump|xmin' "PostgreSQL code or settings left with --db $EFFECTIVE_DB" ':!docs/enterprise-sso.md' ':!docs/load-testing.md' ':!docs/database.md'
fi
if [[ "$EFFECTIVE_DB" != sqlserver ]]; then
  leftover 'SqlServer|SqlClient|MsSql|MSSQL_|sqlcmd' "SQL Server code or settings left with --db $EFFECTIVE_DB" ':!docs/database.md'
fi
if [[ "$EFFECTIVE_DB" != sqlite ]]; then
  leftover 'Sqlite|app-data' "SQLite code or settings left with --db $EFFECTIVE_DB" ':!docs/database.md'
fi
if [[ "$AUTH" == none ]]; then
  # The follow-up saga uses Wolverine's [SagaIdentityFrom], which has nothing to do with sign-in.
  # The search, AI usage, retrieval and media tables have one shape whatever the options, so their
  # rows always have an (empty) owner; the OpenAI client's key type is ApiKeyCredential.
  leftover 'Identity|Bearer|RequireAuthorization|OwnerId|AppUser|ApiKey' "identity code or settings left with --auth none" ':!**/NoteFollowUp.cs' ':!**/Features/Search/**' ':!**/Ai/**' ':!**/Features/Media/**'
  [[ ! -e src/$NAME.Api/Features/Auth && ! -e src/$NAME.Api/Features/ApiKeys ]] || fail "auth folders left with --auth none"
fi
if [[ "$ACCOUNTS" == false ]]; then
  leftover 'AppUser|AspNetCore\.Identity|Passkey|BearerToken' "local account code left with --auth $AUTH"
fi
if [[ "$EXAMPLE" == none ]]; then
  # The project is called Acme.Notes here, so look for the sample's types and routes, not the word.
  # docs/add-a-feature.md builds the sample's notes as its worked example, on purpose.
  leftover 'NoteService|NoteResponse|INotesDbContext|/v1/notes|notes:read|NoteImport' "sample notes code left with --example none" ':!docs/add-a-feature.md'
  [[ ! -e src/$NAME.Api/Features/Notes ]] || fail "notes folder left with --example none"
fi
if [[ "$AUTH" != external ]]; then
  leftover 'ExternalAuth|GOOGLE_CLIENT_ID' "external sign-in code or settings left with --auth $AUTH"
fi
if [[ "$AUTH" != oidc ]]; then
  leftover 'JwtBearer|Keycloak|OIDC_AUTHORITY' "OpenID Connect code or settings left with --auth $AUTH"
  [[ ! -e keycloak ]] || fail "keycloak folder left with --auth $AUTH"
fi
if [[ "$EMAIL" == none ]]; then
  leftover 'MailKit|Mailpit|SMTP_HOST' "SMTP code or settings left with --email none"
  [[ ! -e src/$NAME.Api/Infrastructure/Email ]] || fail "email folder left with --email none"
fi
case "$JOBS" in
  none) leftover 'Hangfire|Cronos|IJobQueue|IRecurringJob' "job code or settings left with --jobs none" ;;
  # The background work guide points at --jobs hangfire as the durable choice.
  hosted) leftover 'Hangfire' "Hangfire code or settings left with --jobs hosted" ':!docs/background-work.md' ;;
  hangfire) leftover 'Cronos|InProcessJob|RecurringJobScheduler' "in-process job code left with --jobs hangfire" ;;
esac
if [[ "$STORAGE" == none ]]; then
  leftover 'AWSSDK|RustFS|tusdotnet|SkiaSharp|IObjectStorage|StoredFile|STORAGE_|/v1/files' "file storage code or settings left with --storage none"
  [[ ! -e src/$NAME.Api/Features/Files && ! -e src/$NAME.Api/Infrastructure/Storage && ! -e docs/files.md ]] || fail "file storage folders left with --storage none"
fi
if [[ "$MEDIA" == false ]]; then
  leftover 'Ffmpeg|MediaAsset|MediaDbContext|/v1/media|MEDIA_' "media code or settings left with --media false"
  [[ ! -e src/$NAME.Api/Features/Media && ! -e docs/media.md ]] || fail "media folders left with --media false"
fi
if [[ "$WEB" == false ]]; then
  leftover 'UseWebApp|MapWebAppFallback|WebAppTests|npm |\bvite\b' "web app code or settings left with --web false"
  [[ ! -e web && ! -e docs/web.md && ! -e src/$NAME.Api/Infrastructure/WebApp.cs ]] || fail "web app files left with --web false"
else
  [[ -e web/package.json && -e web/package-lock.json && -e docs/web.md && -e src/$NAME.Api/Infrastructure/WebApp.cs ]] || fail "--web must give web/ and docs/web.md"
fi
if [[ "$DOCUMENTS" == false ]]; then
  leftover 'MiniExcel|PdfPig|Liberation|Spreadsheets|PdfReports|export/csv' "document code or settings left with --documents false"
  [[ ! -e src/$NAME.Api/Infrastructure/Documents && ! -e docs/documents.md ]] || fail "document folders left with --documents false"
fi
if [[ "$REALTIME" == false ]]; then
  # AI streams its answers as server-sent events whatever --realtime is.
  leftover 'SignalR|ServerSentEvents|IRealtimePublisher|/v1/realtime' "real-time code or settings left with --realtime false" ':!**/Ai/**' ':!docs/ai.md'
  [[ ! -e src/$NAME.Api/Features/Realtime && ! -e docs/realtime.md ]] || fail "real-time folders left with --realtime false"
fi
if [[ "$NOTIFICATIONS" == false ]]; then
  leftover 'INotifier|NotificationsDbContext|PushDevice|Twilio|fcm\.googleapis|/v1/notifications' "notification code or settings left with --notifications false"
  [[ ! -e src/$NAME.Api/Features/Notifications && ! -e docs/notifications.md ]] || fail "notification folders left with --notifications false"
fi
if [[ "$WEBHOOKS" == false ]]; then
  if [[ "$BILLING" == stripe ]]; then
    # Stripe's signing secrets start with whsec_ too; the other names still catch webhook leftovers there.
    leftover 'WebhooksDbContext|StandardWebhooks|webhook-signature|/v1/webhooks' "webhook code or settings left with --webhooks false"
    leftover 'whsec_' "webhook code or settings left with --webhooks false" ':!.env.example' ':!docs/billing.md' ':!**/*Stripe*'
  else
    leftover 'WebhooksDbContext|StandardWebhooks|webhook-signature|whsec_|/v1/webhooks' "webhook code or settings left with --webhooks false"
  fi
  [[ ! -e src/$NAME.Api/Features/Webhooks && ! -e docs/webhooks.md ]] || fail "webhook folders left with --webhooks false"
fi
if [[ "$REALTIME" == false && "$WEBHOOKS" == false && "$FULLTEXT" == none && "$RAG" == false ]]; then
  leftover 'IAppEventSink|AppEvents' "app event code left without real-time, webhooks, search or retrieval"
fi
if [[ "$NOTIFICATIONS" == false && "$WEBHOOKS" == false && "$FULLTEXT" != meilisearch && "$RAG" == false ]]; then
  leftover 'IOutboxItem' "outbox code left without notifications, webhooks, Meilisearch or retrieval"
fi
if [[ "$NOTIFICATIONS" == false && "$WEBHOOKS" == false && "$BILLING" == none && "$FULLTEXT" == none && "$GEO" == false && "$TIMESERIES" == false && "$AI" == none && "$MEDIA" == false ]]; then
  leftover 'ModuleDatabase|efbundle-' "module database code left without notifications, webhooks, billing, search, places, readings, AI or media"
fi
case "$ARCHITECTURE" in
  compact)
    leftover "$NAME\\.(Domain|Application|Infrastructure|SharedKernel|Modules|ArchitectureTests)\\b|src/Modules" "layer or module projects left with --architecture compact"
    [[ ! -e src/$NAME.Domain && ! -e src/Modules && ! -e tests/$NAME.ArchitectureTests && ! -e docs/architecture.md ]] || fail "layer or module folders left with --architecture compact" ;;
  layered)
    leftover "$NAME\\.(SharedKernel|Modules)\\b|src/Modules" "module projects left with --architecture layered"
    [[ ! -e src/Modules && ! -e src/$NAME.Api/Features/Notes/Note.cs ]] || fail "module folders or the compact Notes files left with --architecture layered" ;;
  modular)
    leftover "$NAME\\.(Domain|Application|Infrastructure)\\b" "layer projects left with --architecture modular" ':!tests/*.ArchitectureTests/**'
    [[ ! -e src/$NAME.Domain && ! -e src/$NAME.Api/Features/Notes/Note.cs ]] || fail "layer folders or the compact Notes files left with --architecture modular" ;;
esac
if [[ "$MESSAGING" == none ]]; then
  leftover 'Wolverine|RabbitMQ|RABBITMQ_|ConnectionStrings(:|__)Messaging|NoteFollowUp|IDbContextOutbox' "messaging code or settings left with --messaging none"
  [[ ! -e docs/messaging.md ]] || fail "messaging guide left with --messaging none"
fi
if [[ "$TENANCY" == none ]]; then
  # The search, AI usage, retrieval and media tables have one shape whatever the options, so their
  # rows always have an (empty) organization.
  leftover 'ITenantOwned|TenantFilter|TenantContext|OrganizationDirectory|X-Organization-Id|/v1/organizations|OrganizationId' "tenancy code or settings left with --tenancy none" ':!**/Features/Search/**' ':!**/Ai/**' ':!**/Features/Media/**'
  [[ ! -e src/$NAME.Api/Features/Tenancy && ! -e docs/tenancy.md ]] || fail "tenancy folders left with --tenancy none"
  leftover 'DataExport|DataDeletion|ApprovalWorkflow|IApprovalAction|"Compliance"|Compliance__|approvals\.decide|organizations\.manage' "compliance or approval code left with --tenancy none"
  [[ ! -e src/$NAME.Api/Features/Compliance && ! -e src/$NAME.Api/Features/Approvals && ! -e docs/compliance.md ]] || fail "compliance folders left with --tenancy none"
fi
if [[ "$TENANCY" != database ]]; then
  leftover 'TenantDatabase|TenantConnectionInterceptor|ConnectionStrings(:|__)Tenants|UseDatabase\(' "database-per-organization code or settings left with --tenancy $TENANCY"
fi
if [[ "$TENANCY" == none || "$AUTH" == oidc ]]; then
  leftover 'impersonat|AllowSupportAccess|SupportAccess' "support impersonation code left with --tenancy $TENANCY --auth $AUTH" ':!docs/tenancy.md'
fi
if [[ "$BILLING" == none ]]; then
  # The tenancy guide mentions plans as a template option; the webhooks guide uses billing as an example.
  leftover 'BillingDbContext|Entitlements|PlanCatalog|RequireEntitlement|/v1/billing|Billing:|Billing__|billing\.manage|PlanGroupPrefix' "billing code or settings left with --billing none" ':!docs/tenancy.md' ':!docs/webhooks.md'
  [[ ! -e src/$NAME.Api/Features/Billing && ! -e docs/billing.md ]] || fail "billing folders left with --billing none"
fi
if [[ "$BILLING" != stripe ]]; then
  leftover 'StripeBilling|Billing:Stripe|Billing__Stripe|STRIPE_|api\.stripe\.com' "Stripe code or settings left with --billing $BILLING"
fi
if [[ "$BILLING" != iyzico ]]; then
  leftover 'IyzicoBilling|Billing:Iyzico|Billing__Iyzico|IYZICO_|iyzipay' "iyzico code or settings left with --billing $BILLING"
fi
if [[ "$BILLING" != simulated ]]; then
  leftover 'SimulatedBilling|SimulatedProvider|Billing:Simulated|Billing__Simulated|/billing/simulated|SIMULATED_' "simulated billing code or settings left with --billing $BILLING"
fi
if [[ "$FULLTEXT" == none ]]; then
  leftover 'SearchDbContext|INoteSearch|websearch_to_tsquery|/notes/search|Search:' "search code or settings left with --fulltext none"
  [[ ! -e src/$NAME.Api/Features/Search && ! -e docs/search.md ]] || fail "search folders left with --fulltext none"
fi
if [[ "$FULLTEXT" != meilisearch ]]; then
  leftover 'Meilisearch|MEILI_' "Meilisearch code or settings left with --fulltext $FULLTEXT"
fi
if [[ "$GEO" == false ]]; then
  leftover 'NetTopologySuite|postgis|PlacesDbContext|/v1/places' "geospatial code or settings left with --geo false"
  [[ ! -e src/$NAME.Api/Features/Places && ! -e docs/geospatial.md ]] || fail "geospatial folders left with --geo false"
fi
if [[ "$TIMESERIES" == false && "$RAG" == true && "$GEO" == true ]]; then
  # No official image has both PostGIS and pgvector, so places with retrieval run TimescaleDB's image,
  # which has both, without using TimescaleDB itself.
  leftover 'timescale' "time-series code or settings left with --timeseries false" ':!compose.yaml' ':!**/AppHost.cs' ':!**/ApiFactory.cs'
  leftover 'ReadingsDbContext|time_bucket|/v1/readings' "time-series code or settings left with --timeseries false"
elif [[ "$TIMESERIES" == false ]]; then
  leftover 'timescale|ReadingsDbContext|time_bucket|/v1/readings' "time-series code or settings left with --timeseries false"
  [[ ! -e src/$NAME.Api/Features/Readings && ! -e docs/time-series.md ]] || fail "time-series folders left with --timeseries false"
fi
if [[ "$DOCSTORE" == none ]]; then
  leftover 'Marten|/v1/checklists' "document store code or settings left with --docstore none"
  [[ ! -e src/$NAME.Api/Features/Checklists && ! -e docs/document-store.md ]] || fail "document store folders left with --docstore none"
fi
if [[ "$AI" == none ]]; then
  leftover 'Microsoft\.Extensions\.AI|IChatClient|AiDbContext|/v1/ai|"Ai":|Ai__|ai\.manage|AI_KEY' "AI code or settings left with --ai none"
  [[ ! -e src/$NAME.Api/Features/Ai && ! -e docs/ai.md ]] || fail "AI folders left with --ai none"
fi
if [[ "$AI" != ollama ]]; then
  # The OpenAI guide names Ollama as one more OpenAI-compatible service.
  leftover 'ollama|phi4|nomic-embed' "Ollama code or settings left with --ai $AI" ':!docs/ai.md'
fi
if [[ "$AI" != openai ]]; then
  leftover 'AI_KEY|api\.openai\.com|gpt-5|text-embedding-3' "OpenAI settings left with --ai $AI"
fi
if [[ "$RAG" == false ]]; then
  leftover 'Pgvector|pgvector|RetrievalDbContext|EmbeddingModel|/notes/similar|/ai/ask' "retrieval code or settings left with --rag false"
fi
if [[ "$CACHE" == none ]]; then
  leftover 'HybridCache|NoteCache|OutputCach|CacheOutput|Caching:|Valkey|CACHE_PASSWORD' "caching code or settings left with --cache none"
  [[ ! -e src/$NAME.Api/Infrastructure/Caching && ! -e docs/caching.md ]] || fail "caching folders left with --cache none"
fi
if [[ "$CACHE" != redis ]]; then
  # The real-time guide names Redis as one SignalR backplane, whatever the cache is.
  leftover 'StackExchange|Valkey|CACHE_PASSWORD|ConnectionStrings__Cache|Testcontainers\.Redis' "Redis code or settings left with --cache $CACHE"
fi
if [[ "$MONITORING" == false ]]; then
  leftover 'Prometheus|Alertmanager|(^|[^a-z])tempo([^a-z]|$)|(^|[^a-z])loki([^a-z]|$)|monitoring/|GRAFANA_' "monitoring stack or settings left with --monitoring false"
  [[ ! -e monitoring && ! -e docs/monitoring.md ]] || fail "monitoring folder left with --monitoring false"
fi
if [[ "$WORKER" == false ]]; then
  leftover "$NAME\.Worker|worker-build|RunServer\": false" "worker project or settings left with --worker false"
  [[ ! -e src/$NAME.Worker ]] || fail "worker folder left with --worker false"
fi
if [[ "$ASPIRE" == false ]]; then
  leftover 'Aspire|\.AppHost' "Aspire AppHost or settings left with --aspire false"
  [[ ! -e src/$NAME.AppHost ]] || fail "AppHost folder left with --aspire false"
fi
if [[ "$GRPC" == false ]]; then
  # OpenTelemetry's collector speaks OTLP over gRPC whatever the API does.
  leftover '(^|[^_])Grpc|protobuf|\.proto\b|h2c' "gRPC code or settings left with --grpc false" ':!monitoring/**'
  [[ ! -e src/$NAME.Api/Features/Grpc && ! -e docs/grpc.md ]] || fail "gRPC folders left with --grpc false"
fi
if [[ "$GRAPHQL" == false ]]; then
  leftover 'HotChocolate|GraphQL|Nitro' "GraphQL code or settings left with --graphql false"
  [[ ! -e src/$NAME.Api/Features/GraphQL && ! -e docs/graphql.md ]] || fail "GraphQL folders left with --graphql false"
fi
if [[ "$HELM" == false ]]; then
  leftover 'deploy/helm|kind-deploy|helm |Kubernetes' "Helm chart or settings left with --helm false"
  [[ ! -e deploy/helm && ! -e scripts/kind-deploy.sh && ! -e docs/kubernetes.md ]] || fail "Helm chart left with --helm false"
fi
if [[ "$IAC" == none ]]; then
  leftover 'deploy/tofu|OpenTofu|hcloud|Hetzner' "infrastructure recipe left with --iac none"
  [[ ! -e deploy/tofu && ! -e docs/infrastructure.md ]] || fail "infrastructure recipe left with --iac none"
fi
COPILOT_FILE=.github/copilot-instructions.md
case "$AGENTS" in
  none) [[ ! -e AGENTS.md && ! -e CLAUDE.md && ! -e "$COPILOT_FILE" && ! -e .ai && ! -e tests/AGENTS.md ]] || fail "agent files left with --agents none" ;;
  shared) [[ -e AGENTS.md && -e .ai/tasks/README.md && ! -e CLAUDE.md && ! -e "$COPILOT_FILE" ]] || fail "--agents shared must give AGENTS.md and .ai/ only" ;;
  claude) [[ -e AGENTS.md && -e CLAUDE.md && ! -e "$COPILOT_FILE" ]] || fail "--agents claude must give AGENTS.md and CLAUDE.md" ;;
  copilot) [[ -e AGENTS.md && ! -e CLAUDE.md && -e "$COPILOT_FILE" && -e .github/instructions/tests.instructions.md ]] || fail "--agents copilot must give AGENTS.md and the Copilot instructions" ;;
  all) [[ -e AGENTS.md && -e CLAUDE.md && -e "$COPILOT_FILE" ]] || fail "--agents all must give AGENTS.md, CLAUDE.md and the Copilot instructions" ;;
esac
grep -q "\"architecture\": \"$ARCHITECTURE\"" template-origin.json && grep -q "\"auth\": \"$AUTH\"" template-origin.json && grep -q "\"db\": \"$EFFECTIVE_DB\"" template-origin.json \
  && grep -q "\"email\": \"$EMAIL\"" template-origin.json && grep -q "\"jobs\": \"$JOBS\"" template-origin.json \
  && grep -q "\"storage\": \"$STORAGE\"" template-origin.json && grep -q "\"documents\": $DOCUMENTS" template-origin.json \
  && grep -q "\"realtime\": $REALTIME" template-origin.json && grep -q "\"notifications\": $NOTIFICATIONS" template-origin.json \
  && grep -q "\"webhooks\": $WEBHOOKS" template-origin.json && grep -q "\"messaging\": \"$MESSAGING\"" template-origin.json && grep -q "\"tenancy\": \"$TENANCY\"" template-origin.json \
  && grep -q "\"billing\": \"$BILLING\"" template-origin.json \
  && grep -q "\"fulltext\": \"$FULLTEXT\"" template-origin.json && grep -q "\"geo\": $GEO" template-origin.json \
  && grep -q "\"timeseries\": $TIMESERIES" template-origin.json && grep -q "\"docstore\": \"$DOCSTORE\"" template-origin.json \
  && grep -q "\"ai\": \"$AI\"" template-origin.json && grep -q "\"rag\": $RAG" template-origin.json \
  && grep -q "\"cache\": \"$CACHE\"" template-origin.json && grep -q "\"monitoring\": $MONITORING" template-origin.json \
  && grep -q "\"worker\": $WORKER" template-origin.json && grep -q "\"aspire\": $ASPIRE" template-origin.json \
  && grep -q "\"grpc\": $GRPC" template-origin.json && grep -q "\"graphql\": $GRAPHQL" template-origin.json \
  && grep -q "\"helm\": $HELM" template-origin.json && grep -q "\"iac\": \"$IAC\"" template-origin.json \
  && grep -q "\"media\": $MEDIA" template-origin.json \
  && grep -q "\"web\": $WEB" template-origin.json \
  || fail "template-origin.json does not record the options"

if [[ "$WEB" == true ]]; then
  step "The web app installs, type-checks and builds into wwwroot"
  (cd web && npm ci --no-audit --no-fund && npm run build) || fail "the web app does not build"
  [[ -e src/$NAME.Api/wwwroot/index.html ]] || fail "the web app did not build into wwwroot"
fi

step "Restore"
dotnet restore --nologo

step "Build with warnings as errors"
dotnet build --no-restore -c Release -warnaserror --nologo

step "Format check"
dotnet format --verify-no-changes --no-restore

step "Tests"
dotnet test --no-build -c Release

step "No package with a known vulnerability"
dotnet package list --vulnerable --include-transitive --format json > "$WORK/vulnerable.json"
if jq -e '[.projects[].frameworks[]? | (.topLevelPackages // [])[], (.transitivePackages // [])[]] | length > 0' "$WORK/vulnerable.json" > /dev/null; then
  dotnet package list --vulnerable --include-transitive
  fail "packages with known vulnerabilities"
fi

step "A style violation fails the build"
cat > "src/$NAME.Api/StyleViolation.cs" <<'CS'
namespace Acme.Notes.Api;

internal sealed class StyleViolation
{
    private int count;

    public int Next() => ++count;
}
CS
if violation="$(dotnet build "src/$NAME.Api" --no-restore -c Release -warnaserror --nologo 2>&1)"; then
  fail "a private field without the _ prefix did not fail the build"
fi
grep -q "error IDE1006" <<<"$violation" || { echo "$violation"; fail "the build failed, but not on the naming rule"; }
rm "src/$NAME.Api/StyleViolation.cs"

step "An analyzer rule fails the build (EK0001: DateTime.UtcNow instead of TimeProvider)"
cat > "src/$NAME.Api/ClockViolation.cs" <<'CS'
namespace Acme.Notes.Api;

internal static class ClockViolation
{
    public static DateTime Now() => DateTime.UtcNow;
}
CS
if violation="$(dotnet build "src/$NAME.Api" --no-restore -c Release -warnaserror --nologo 2>&1)"; then
  fail "reading DateTime.UtcNow did not fail the build"
fi
grep -q "error EK0001" <<<"$violation" || { echo "$violation"; fail "the build failed, but not on EK0001"; }
rm "src/$NAME.Api/ClockViolation.cs"

if [[ "$EXAMPLE" == none && "$ARCHITECTURE" == compact ]]; then
  step "The code in docs/add-a-feature.md builds, and its tests pass"
  # In a copy, so the steps below still see the project as generated.
  rm -rf "$WORK/guide" && cp -r . "$WORK/guide"
  guide_ok=true
  cd "$WORK/guide"
  python3 "$REPO/scripts/feature-guide.py" . "$NAME" || guide_ok=false
  if [[ "$guide_ok" == true && "$DB" != none ]]; then
    { dotnet build "src/$NAME.Api" --no-restore -c Release --nologo -v q \
      && dotnet tool restore \
      && dotnet ef migrations add AddNotes --project "src/$NAME.Api" --context AppDbContext --output-dir Data/Migrations --configuration Release; } || guide_ok=false
  fi
  [[ "$guide_ok" == true ]] && { dotnet build --no-restore -c Release -warnaserror --nologo || guide_ok=false; }
  [[ "$guide_ok" == true ]] && { dotnet format --verify-no-changes --no-restore --exclude "src/$NAME.Api/Data/Migrations" || guide_ok=false; }
  [[ "$guide_ok" == true ]] && { dotnet test --no-build -c Release --project "tests/$NAME.Api.IntegrationTests" -- --filter-class '*Guide*' || guide_ok=false; }
  cd "$OUT"
  [[ "$guide_ok" == true ]] || fail "the code in docs/add-a-feature.md does not build or its tests fail"
fi

if [[ "$ARCHITECTURE" != compact ]]; then
  step "A dependency pointing the wrong way fails the architecture tests"
  # The innermost project starts using ASP.NET Core, which only the host may use.
  if [[ "$ARCHITECTURE" == layered ]]; then inner="src/$NAME.Domain"; else inner="src/Modules/Notes/$NAME.Modules.Notes"; fi
  csproj="$(ls "$inner"/*.csproj)"
  cp "$csproj" "$WORK/inner.csproj"
  sed -i 's|</Project>|  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup>\n</Project>|' "$csproj"
  cat > "$inner/ArchitectureViolation.cs" <<'CS'
namespace Acme.Notes;

internal static class ArchitectureViolation
{
    public static Type Context => typeof(Microsoft.AspNetCore.Http.HttpContext);
}
CS
  if violation="$(dotnet test --project "tests/$NAME.ArchitectureTests" -c Release 2>&1)"; then
    fail "a layer or module using ASP.NET Core did not fail the architecture tests"
  fi
  grep -q "Microsoft.AspNetCore" <<<"$violation" || { echo "$violation"; fail "the architecture tests failed, but not on the ASP.NET Core reference"; }
  rm "$inner/ArchitectureViolation.cs"
  cp "$WORK/inner.csproj" "$csproj"
fi

if [[ "$COMPOSE" == true ]]; then
  step "No secrets in the project (gitleaks, as its Security workflow runs it)"
  git -c user.name=acceptance -c user.email=acceptance@example.com commit -qm "Acceptance" --allow-empty
  docker run --rm -v "$PWD:/repo" --entrypoint sh zricethezav/gitleaks:v8.30.1 \
    -c 'git config --global --add safe.directory /repo && gitleaks git /repo --config /repo/.gitleaks.toml --redact --no-banner' \
    || fail "gitleaks found secrets"

  step "docker compose up and /health/ready, with the .env the generated CI writes"
  # The project's own CI job writes every secret compose.yaml needs before it starts the containers.
  # Run that step here (all but its compose up, which comes below with the profiles this script
  # needs), so a CI job that would fail on a new project fails this test first.
  ci_start_step "$WORK/ci-env.sh"
  GITHUB_ENV="$WORK/github-env" bash -euo pipefail "$WORK/ci-env.sh"
  docker compose --profile '*' config -q || fail "the generated CI leaves a variable compose.yaml needs unset"
  PROFILES=()
  if [[ "$EMAIL" == smtp ]]; then
    PROFILES+=(--profile mail)
  fi
  if [[ "$MONITORING" == true ]]; then
    PROFILES+=(--profile monitoring)
  fi
  docker compose "${PROFILES[@]}" up -d --build
  for _ in $(seq 1 60); do
    if curl -fsS http://localhost:8080/health/ready; then echo; break; fi
    sleep 2
  done
  status="$(curl -s -o /dev/null -w '%{http_code}' http://localhost:8080/health/ready || true)"
  if [[ "$status" != 200 ]]; then docker compose logs; fail "/health/ready answered $status"; fi

  if [[ "$MESSAGING" == rabbitmq ]]; then
    step "The API listens on its RabbitMQ queue"
    password="$(sed -n 's/^RABBITMQ_PASSWORD=//p' .env)"
    consumers=0
    for _ in $(seq 1 20); do
      consumers="$(curl -fsS -u "app:$password" http://localhost:15672/api/queues | jq '[.[] | .consumers] | add // 0' || echo 0)"
      [[ "$consumers" -gt 0 ]] && break
      sleep 3
    done
    [[ "$consumers" -gt 0 ]] || { docker compose logs api broker | tail -60; fail "no queue on the broker has a consumer"; }
  fi

  if [[ "$EMAIL" == smtp && "$ACCOUNTS" == true ]]; then
    step "Registering sends a confirmation email through SMTP"
    status="$(curl -s -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
      -d '{"email":"acceptance@example.com","password":"Acceptance-Passw0rd!"}' http://localhost:8080/v1/auth/register)"
    [[ "$status" == 200 ]] || { docker compose logs api; fail "registration answered $status"; }
    for _ in $(seq 1 30); do
      if curl -fsS http://localhost:8025/api/v1/messages | grep -q 'acceptance@example.com'; then break; fi
      sleep 1
    done
    curl -fsS http://localhost:8025/api/v1/messages | grep -q 'acceptance@example.com' \
      || { docker compose logs api; fail "no confirmation email reached Mailpit"; }
  fi

  if [[ "$JOBS" != none && "$AUTH" == none && "$EXAMPLE" == notes ]]; then
    step "A background job imports notes"
    title="Acceptance import $(openssl rand -hex 8)"
    status="$(curl -s -o /dev/null -w '%{http_code}' -H 'Content-Type: application/json' \
      -d "{\"notes\":[{\"title\":\"$title\"}]}" http://localhost:8080/v1/notes/imports)"
    [[ "$status" == 202 ]] || { docker compose logs api; fail "the import answered $status"; }
    query="search=$(sed 's/ /%20/g' <<<"$title")"
    for _ in $(seq 1 30); do
      if curl -fsS "http://localhost:8080/v1/notes?$query" | grep -q "$title"; then break; fi
      sleep 1
    done
    curl -fsS "http://localhost:8080/v1/notes?$query" | grep -q "$title" \
      || { docker compose logs api worker 2>/dev/null || docker compose logs api; fail "the import job did not create the note"; }
  fi

  if [[ "$STORAGE" == s3 && "$AUTH" == none ]]; then
    step "A file uploads to the storage and downloads again"
    printf 'acceptance %s\n' "$(openssl rand -hex 8)" > "$WORK/upload.txt"
    response="$(curl -fsS -F "file=@$WORK/upload.txt;type=text/plain" http://localhost:8080/v1/files)" \
      || { docker compose logs api storage; fail "the upload failed"; }
    id="$(sed -E 's/.*"id":"([^"]+)".*/\1/' <<<"$response")"
    curl -fsS "http://localhost:8080/v1/files/$id/content" | cmp -s - "$WORK/upload.txt" || fail "the download through the API differs"
    link="$(curl -fsS "http://localhost:8080/v1/files/$id/link" | sed -E 's/.*"url":"([^"]+)".*/\1/')"
    curl -fsS "$link" | cmp -s - "$WORK/upload.txt" || fail "the download through the signed link differs"
  fi

  if [[ "$MEDIA" == true && "$AUTH" == none ]]; then
    step "A video converts to HLS that plays from the storage"
    ffmpeg -hide_banner -nostdin -v error -y -f lavfi -i testsrc=size=640x360:rate=25 -f lavfi -i sine=frequency=440 -t 4 \
      -c:v libx264 -preset ultrafast -pix_fmt yuv420p -c:a aac -shortest "$WORK/clip.mp4" || fail "ffmpeg could not make the test clip"
    file="$(curl -fsS -F "file=@$WORK/clip.mp4;type=video/mp4" http://localhost:8080/v1/files | sed -E 's/.*"id":"([^"]+)".*/\1/')" \
      || fail "the clip upload failed"
    media="$(curl -fsS -H 'Content-Type: application/json' -d "{\"fileId\":\"$file\"}" http://localhost:8080/v1/media | sed -E 's/.*"id":"([^"]+)".*/\1/')" \
      || fail "asking for the conversion failed"
    for _ in $(seq 1 120); do
      state="$(curl -fsS "http://localhost:8080/v1/media/$media")"
      grep -qE '"status":"(ready|failed)"' <<<"$state" && break
      sleep 2
    done
    grep -q '"status":"ready"' <<<"$state" || { docker compose logs api worker 2>/dev/null || docker compose logs api; fail "the conversion did not finish: $state"; }
    hls="$(sed -E 's/.*"hls":"([^"]+)".*/\1/' <<<"$state")"
    master="$(curl -fsS "$hls")" || fail "the master playlist did not load"
    grep -q '^#EXTM3U' <<<"$master" || fail "the master playlist is not HLS"
    variant="$(grep -m1 '^0/index.m3u8' <<<"$master")" || fail "the master playlist names no size"
    segment="$(curl -fsS "${hls%%master.m3u8*}$variant" | grep -m1 '^http')" || fail "the size playlist lists no segment"
    [[ "$(curl -fsS "$segment" | head -c1 | od -An -tx1 | tr -d ' ')" == 47 ]] || fail "the first segment is not MPEG-TS from the storage"
  fi

  if [[ "$FULLTEXT" != none && "$AUTH" == none ]]; then
    step "A new note is found by a word in its content"
    word="acceptance$(openssl rand -hex 6 | tr '0-9' 'g-p')"
    curl -fsS -o /dev/null -H 'Content-Type: application/json' -d "{\"title\":\"Search\",\"content\":\"about $word\"}" http://localhost:8080/v1/notes \
      || fail "creating a note failed"
    for _ in $(seq 1 30); do
      if curl -fsS "http://localhost:8080/v1/notes/search?q=$word" | grep -q "<mark>$word</mark>"; then break; fi
      sleep 1
    done
    curl -fsS "http://localhost:8080/v1/notes/search?q=$word" | grep -q "<mark>$word</mark>" \
      || { docker compose logs api; fail "search did not find the note"; }
  fi

  if [[ "$GEO" == true && "$AUTH" == none ]]; then
    step "A place is found near its own coordinates"
    curl -fsS -o /dev/null -H 'Content-Type: application/json' -d '{"name":"Acceptance","latitude":41.0082,"longitude":28.9784}' http://localhost:8080/v1/places \
      || { docker compose logs api; fail "creating a place failed"; }
    curl -fsS "http://localhost:8080/v1/places/nearby?latitude=41.0083&longitude=28.9784&radiusMeters=100" | grep -q '"Acceptance"' \
      || { docker compose logs api; fail "the place was not found nearby"; }
  fi

  if [[ "$TIMESERIES" == true && "$AUTH" == none ]]; then
    step "Readings are stored once and the latest is answered"
    sensor="acceptance-$(openssl rand -hex 6)"
    body="{\"readings\":[{\"sensorId\":\"$sensor\",\"time\":\"$(date -u +%Y-%m-%dT%H:%M:%SZ)\",\"value\":21.5}]}"
    curl -fsS -H 'Content-Type: application/json' -d "$body" http://localhost:8080/v1/readings | grep -q '"stored":1' \
      || { docker compose logs api; fail "storing a reading failed"; }
    curl -fsS -H 'Content-Type: application/json' -d "$body" http://localhost:8080/v1/readings | grep -q '"stored":0' \
      || fail "a repeated reading was stored twice"
    curl -fsS http://localhost:8080/v1/readings/latest | grep -q "$sensor" || fail "the latest readings miss the sensor"
  fi

  if [[ "$DOCSTORE" != none && "$AUTH" == none ]]; then
    step "A checklist document is stored and found by its tag"
    tag="acceptance$(openssl rand -hex 6)"
    curl -fsS -o /dev/null -H 'Content-Type: application/json' -d "{\"title\":\"Acceptance\",\"items\":[{\"text\":\"Check\"}],\"tags\":[\"$tag\"]}" http://localhost:8080/v1/checklists \
      || { docker compose logs api; fail "creating a checklist failed"; }
    curl -fsS "http://localhost:8080/v1/checklists?tag=$tag" | grep -q '"Acceptance"' || fail "the checklist was not found by its tag"
  fi

  if [[ "$AI" != none && "$AUTH" == none ]]; then
    # No model is pulled or paid for in CI: this checks the AI module starts, reaches its usage
    # table and reports the limits, without a model call.
    step "The AI usage report answers with its limits"
    curl -fsS http://localhost:8080/v1/ai/usage | grep -q '"monthlyBudget"' || { docker compose logs api; fail "the AI usage report failed"; }
  fi

  step "No high or critical vulnerability with a fix in the images (Trivy, as the generated CI runs it)"
  for image in $(docker compose config --format json | jq -r '.services[] | select(.build) | .image' | sort -u); do
    docker run --rm -v /var/run/docker.sock:/var/run/docker.sock -v "$PWD/.trivyignore:/.trivyignore:ro" aquasec/trivy:0.77.0 \
      image --exit-code 1 --severity HIGH,CRITICAL --ignore-unfixed --ignorefile /.trivyignore --no-progress --skip-version-check --quiet "$image" \
      || fail "Trivy found vulnerabilities in $image"
  done

  step "OWASP ZAP finds nothing on the running API (passive scan of every route, as the generated CI runs it)"
  mkdir -p "$WORK/zap" && cp .zap/rules.tsv "$WORK/zap/" && chmod -R 777 "$WORK/zap"
  docker run --rm --network host -v "$WORK/zap:/zap/wrk:rw" zaproxy/zap-stable:2.17.1 \
    zap-api-scan.py -t http://localhost:8080/openapi/v1.json -f openapi -S -c rules.tsv -P 18090 -z "-silent" \
    || { docker compose logs api | tail -50; fail "ZAP reported findings"; }

  step "k6 load test against the container"
  docker run --rm -i --network host -e VUS=10 -e DURATION=15s grafana/k6:2.4.0 run --quiet - < "$(ls loadtest/*.js)" \
    || { docker compose logs api; fail "the load test missed its thresholds"; }

  if [[ "$MONITORING" == true ]]; then
    step "Grafana shows the API's metrics, traces and logs"
    grafana() { curl -fsS -u admin:admin "http://localhost:3000/api/datasources/proxy/uid/$1" "${@:2}"; }
    # Health checks are not traced, and with sign-in k6 calls only those, so make a few traced
    # requests of our own (an anonymous call to a protected endpoint answers 401, and is traced).
    traced=/v1/notes; [[ "$EXAMPLE" == none ]] && traced=/v1/me
    for _ in $(seq 1 20); do curl -s -o /dev/null "http://localhost:8080$traced" || true; done
    metrics=false; traces=false; logs=false
    for _ in $(seq 1 30); do
      [[ "$(grafana prometheus/api/v1/query --get --data-urlencode 'query=sum(http_server_request_duration_seconds_count{job="api"})' || true)" == *'"value"'* ]] && metrics=true
      [[ "$(grafana tempo/api/search --get --data-urlencode 'q={}' --data-urlencode "start=$(( $(date +%s) - 3600 ))" --data-urlencode "end=$(date +%s)" || true)" == *'"traceID"'* ]] && traces=true
      [[ "$(grafana loki/loki/api/v1/query_range --get --data-urlencode 'query={service_name=~".+"}' --data-urlencode 'limit=1' || true)" == *'"values"'* ]] && logs=true
      [[ "$metrics" == true && "$traces" == true && "$logs" == true ]] && break
      sleep 5
    done
    if [[ "$metrics" != true || "$traces" != true || "$logs" != true ]]; then
      for service in otel-collector prometheus tempo loki; do docker compose --profile monitoring logs "$service" | tail -30; done
      fail "Grafana does not show the API's telemetry (metrics: $metrics, traces: $traces, logs: $logs)"
    fi
    docker run --rm -v ./monitoring/prometheus:/etc/prometheus:ro --entrypoint promtool prom/prometheus:v3.9.1 test rules /etc/prometheus/alerts.test.yml \
      || fail "the alert rule tests failed"
  fi
fi

echo
echo "PASSED: $OPTIONS"
