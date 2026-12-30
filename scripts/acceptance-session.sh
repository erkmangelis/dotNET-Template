#!/usr/bin/env bash
# Acceptance test for one option combination of the ek-session template.
#
# Generates a project outside the source tree from the packed template, then checks what
# "supported" means for this template: restore, build with warnings as errors, format check, all
# tests, the agent files the options ask for and no others, no packages with known
# vulnerabilities, and that a style violation and an analyzer rule fail the build. With --compose
# it also scans the project for secrets with gitleaks, starts it with docker compose, checks
# /health/ready and /presence, plays a short session over a real WebSocket (hello with an access
# token when --auth token, join, chat, resume after a drop, chat history from the database when
# --db postgres), runs the k6 load test (its thresholds must hold), and stops the container to
# check that connected clients are told to come back (server-closing, close code 1012).
#
# With --update-from, the project is first generated from that older package (with the options it
# already had), committed with a file of the team's own, and then brought to the package under test
# with `ek update`. The update must finish without conflicts, keep the team's file, and the result
# must pass every check above.
#
# Usage:
#   scripts/acceptance-session.sh [--transport websocket|udp] [--codec json|messagepack] \
#       [--auth none|token] [--db none|postgres] [--presence none|redis] [--example dots|none] [--web false|true] [--aspire true|false] \
#       [--agents none|shared|claude|copilot|all] \
#       [--package path/to/Ekin.Templates.*.nupkg] [--compose] [--keep] \
#       [--update-from path/to/older/Ekin.Templates.*.nupkg]
set -euo pipefail

TRANSPORT=websocket CODEC=json AUTH=none DB=none PRESENCE=none EXAMPLE=dots WEB=false ASPIRE=false AGENTS=shared
PACKAGE="" COMPOSE=false KEEP=false UPDATE_FROM=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --transport) TRANSPORT="$2"; shift 2 ;;
    --codec) CODEC="$2"; shift 2 ;;
    --auth) AUTH="$2"; shift 2 ;;
    --db) DB="$2"; shift 2 ;;
    --presence) PRESENCE="$2"; shift 2 ;;
    --example) EXAMPLE="$2"; shift 2 ;;
    --web) WEB="$2"; shift 2 ;;
    --aspire) ASPIRE="$2"; shift 2 ;;
    --agents) AGENTS="$2"; shift 2 ;;
    --package) PACKAGE="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"; shift 2 ;;
    --update-from) UPDATE_FROM="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"; shift 2 ;;
    --compose) COMPOSE=true; shift ;;
    --keep) KEEP=true; shift ;;
    *) echo "Unknown argument: $1" >&2; exit 2 ;;
  esac
done

REPO="$(cd "$(dirname "$0")/.." && pwd)"
WORK="$(mktemp -d "${RUNNER_TEMP:-/tmp}/ek-session-acceptance.XXXXXX")"
HIVE="$WORK/hive"
NAME="Acme.Live"
OUT="$WORK/$NAME"

cleanup() {
  if [[ "$COMPOSE" == true && -f "$OUT/compose.yaml" ]]; then
    (cd "$OUT" && docker compose --profile '*' down -v --remove-orphans >/dev/null 2>&1) || true
  fi
  if [[ "$KEEP" == true ]]; then echo "Kept $WORK"; else rm -rf "$WORK"; fi
}
trap cleanup EXIT

step() { echo; echo "==> $*"; }
fail() { echo "FAILED: $*" >&2; exit 1; }

if [[ -z "$PACKAGE" ]]; then
  step "Pack the template"
  dotnet pack "$REPO/Ekin.Templates.csproj" -c Release -o "$WORK/package" --nologo -v quiet
  PACKAGE="$(ls "$WORK"/package/Ekin.Templates.*.nupkg)"
fi

OPTIONS=(--transport "$TRANSPORT" --codec "$CODEC" --auth "$AUTH" --db "$DB" --presence "$PRESENCE" --example "$EXAMPLE" --web "$WEB" --aspire "$ASPIRE" --agents "$AGENTS")
if [[ -z "$UPDATE_FROM" ]]; then
  step "Install $(basename "$PACKAGE") into an isolated template hive"
  dotnet new install "$PACKAGE" --debug:custom-hive "$HIVE" >/dev/null

  step "Generate ${OPTIONS[*]}"
  dotnet new ek-session -n "$NAME" -o "$OUT" "${OPTIONS[@]}" --debug:custom-hive "$HIVE"
  cd "$OUT"
  git init -q && git add -A
else
  step "Generate with $(basename "$UPDATE_FROM"), using the options it already had"
  dotnet new install "$UPDATE_FROM" --debug:custom-hive "$HIVE" >/dev/null
  help="$(dotnet new ek-session --help --debug:custom-hive "$HIVE")"
  OLD_OPTIONS=()
  for pair in "transport $TRANSPORT" "codec $CODEC" "auth $AUTH" "db $DB" "presence $PRESENCE" "example $EXAMPLE" "web $WEB" "aspire $ASPIRE" "agents $AGENTS"; do
    # An option whose short name is its name shows as -db, not --db.
    if grep -qE -- "(^|[ ,])--?${pair%% *} " <<<"$help"; then OLD_OPTIONS+=("--${pair%% *}" "${pair#* }"); else [[ "${pair#* }" =~ ^(none|false|websocket|json|dots)$ ]] || fail "the old template has no --${pair%% *}"; fi
  done
  dotnet new ek-session -n "$NAME" -o "$OUT" "${OLD_OPTIONS[@]}" --debug:custom-hive "$HIVE"
  cd "$OUT"
  git init -q && git add -A && git -c user.name=acceptance -c user.email=acceptance@example.com commit -qm "Generated"
  printf '# Team notes\n\nOur own file, which the update must keep.\n' > docs/team-notes.md
  git add -A && git -c user.name=acceptance -c user.email=acceptance@example.com commit -qm "Team notes"

  step "ek update to $(basename "$PACKAGE")"
  dotnet build "$REPO/src/Ekin.Cli" -c Release -p:EkBundleTemplate=false --nologo -v quiet -o "$WORK/ek"
  dotnet "$WORK/ek/Ekin.Cli.dll" update --from "$UPDATE_FROM" --to "$PACKAGE" || fail "ek update did not finish cleanly"
  [[ -f docs/team-notes.md ]] || fail "the update removed the team's own file"
  git add -A

  step "No merge conflict markers are left"
  if git grep -nE '^(<<<<<<<|>>>>>>>) ' -- . ; then fail "conflict markers left in the output"; fi
fi

step "No template markers or placeholders are left"
if grep -rnE '^\s*(//)?#(if|else|elif|elseif|endif)\b|<!--#(if|else|endif)|MyProject|myproject|EK_[A-Z_]+|ek-app-slug' \
    --exclude-dir=.git --exclude-dir=bin --exclude-dir=obj . ; then
  fail "template markers or placeholders left in the output"
fi

step "Agent files match --agents $AGENTS"
COPILOT_FILE=.github/copilot-instructions.md
case "$AGENTS" in
  none) [[ ! -e AGENTS.md && ! -e CLAUDE.md && ! -e "$COPILOT_FILE" && ! -e .ai && ! -e tests/AGENTS.md ]] || fail "agent files left with --agents none" ;;
  shared) [[ -e AGENTS.md && -e .ai/workflows/add-room-game.md && ! -e CLAUDE.md && ! -e "$COPILOT_FILE" ]] || fail "--agents shared must give AGENTS.md and .ai/ only" ;;
  claude) [[ -e AGENTS.md && -e CLAUDE.md && ! -e "$COPILOT_FILE" ]] || fail "--agents claude must give AGENTS.md and CLAUDE.md" ;;
  copilot) [[ -e AGENTS.md && ! -e CLAUDE.md && -e "$COPILOT_FILE" && -e .github/instructions/tests.instructions.md ]] || fail "--agents copilot must give AGENTS.md and the Copilot instructions" ;;
  all) [[ -e AGENTS.md && -e CLAUDE.md && -e "$COPILOT_FILE" ]] || fail "--agents all must give AGENTS.md, CLAUDE.md and the Copilot instructions" ;;
esac

step "template-origin.json records the template and options"
grep -q '"template": "Ekin.Templates.Session"' template-origin.json || fail "template-origin.json does not record the template"
for pair in transport="\"$TRANSPORT\"" codec="\"$CODEC\"" auth="\"$AUTH\"" db="\"$DB\"" presence="\"$PRESENCE\"" example="\"$EXAMPLE\"" web="$WEB" aspire="$ASPIRE" agents="\"$AGENTS\""; do
  grep -q "\"${pair%%=*}\": ${pair#*=}" template-origin.json || fail "template-origin.json does not record ${pair%%=*}"
done

step "Each option brings its own files and no others"
has() { [[ -e "$1" ]] || fail "$2 must give $1"; }
lacks() { [[ ! -e "$1" ]] || fail "$2 must not give $1"; }
SERVER="src/$NAME.Server"
if [[ "$TRANSPORT" == udp ]]; then has "$SERVER/Transport/Udp/UdpTransport.cs" "--transport udp"; else lacks "$SERVER/Transport/Udp" "--transport websocket"; fi
if [[ "$CODEC" == messagepack ]]; then has "$SERVER/Protocol/MessagePackMessageCodec.cs" "--codec messagepack"; else lacks "$SERVER/Protocol/MessagePackMessageCodec.cs" "--codec json"; fi
if [[ "$AUTH" == token ]]; then has "$SERVER/Auth/TokenValidator.cs" "--auth token"; else lacks "$SERVER/Auth" "--auth none"; fi
if [[ "$DB" == postgres ]]; then has "$SERVER/Data/Migrations" "--db postgres"; else lacks "$SERVER/Data" "--db none"; fi
if [[ "$PRESENCE" == redis ]]; then has "$SERVER/Presence/RedisPresence.cs" "--presence redis"; else lacks "$SERVER/Presence/RedisPresence.cs" "--presence none"; fi
if [[ "$EXAMPLE" == dots ]]; then has "$SERVER/Rooms/Dots/DotsGame.cs" "--example dots"; lacks "$SERVER/Rooms/BlankGame.cs" "--example dots"; else has "$SERVER/Rooms/BlankGame.cs" "--example none"; lacks "$SERVER/Rooms/Dots" "--example none"; fi
if [[ "$ASPIRE" == true ]]; then has "src/$NAME.AppHost/AppHost.cs" "--aspire"; else lacks "src/$NAME.AppHost" "no --aspire"; fi
if [[ "$WEB" == true ]]; then has web/package.json "--web"; has "$SERVER/Infrastructure/WebApp.cs" "--web"; has docs/web.md "--web"; lacks "$SERVER/wwwroot/client.js" "--web"; else lacks web "no --web"; lacks "$SERVER/Infrastructure/WebApp.cs" "no --web"; lacks docs/web.md "no --web"; fi

if [[ "$WEB" == true ]]; then
  step "The web app installs, type-checks and builds into wwwroot"
  (cd web && npm ci --no-audit --no-fund && npm run build) || fail "the web app does not build"
  has "$SERVER/wwwroot/index.html" "the web app build"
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
cat > "src/$NAME.Server/StyleViolation.cs" <<'CS'
namespace Acme.Live.Server;

internal sealed class StyleViolation
{
    private int count;

    public int Next() => ++count;
}
CS
if violation="$(dotnet build "src/$NAME.Server" --no-restore -c Release -warnaserror --nologo 2>&1)"; then
  fail "a private field without the _ prefix did not fail the build"
fi
grep -q "error IDE1006" <<<"$violation" || { echo "$violation"; fail "the build failed, but not on the naming rule"; }
rm "src/$NAME.Server/StyleViolation.cs"

step "An analyzer rule fails the build (EK0001: DateTime.UtcNow instead of TimeProvider)"
cat > "src/$NAME.Server/ClockViolation.cs" <<'CS'
namespace Acme.Live.Server;

internal static class ClockViolation
{
    public static DateTime Now() => DateTime.UtcNow;
}
CS
if violation="$(dotnet build "src/$NAME.Server" --no-restore -c Release -warnaserror --nologo 2>&1)"; then
  fail "reading DateTime.UtcNow did not fail the build"
fi
grep -q "error EK0001" <<<"$violation" || { echo "$violation"; fail "the build failed, but not on EK0001"; }
rm "src/$NAME.Server/ClockViolation.cs"

if [[ "$COMPOSE" == true ]]; then
  step "No secrets in the project (gitleaks, as its Security workflow runs it)"
  git -c user.name=acceptance -c user.email=acceptance@example.com commit -qm "Acceptance" --allow-empty
  docker run --rm -v "$PWD:/repo" --entrypoint sh zricethezav/gitleaks:v8.30.1 \
    -c 'git config --global --add safe.directory /repo && gitleaks git /repo --config /repo/.gitleaks.toml --redact --no-banner' \
    || fail "gitleaks found secrets"

  step "docker compose up and /health/ready"
  # The project's own CI job writes every secret compose.yaml needs before it starts the containers:
  # run that step here, so a CI job that would fail on a new project fails this test first.
  awk '/- name: Start with docker compose/ { found = 1; next }
       found && /run: \|/ { inside = 1; next }
       inside && /^      - / { exit }
       inside { print }' .github/workflows/ci.yml | sed 's/^          //' > "$WORK/ci-start.sh"
  [[ -s "$WORK/ci-start.sh" ]] || fail "no \"Start with docker compose\" step in .github/workflows/ci.yml"
  GITHUB_ENV="$WORK/github-env" bash -euo pipefail "$WORK/ci-start.sh"
  AUTH_ENV=()
  if [[ "$AUTH" == token ]]; then
    # The scripts below sign their own tokens with the key the CI step wrote.
    AUTH_KEY="$(sed -n 's/^AUTH_SIGNING_KEY=//p' .env)"
    AUTH_ENV=(-e "AUTH_KEY=$AUTH_KEY" -e AUTH_ISSUER=https://id.example.com -e AUTH_AUDIENCE=ci)
  fi
  ready=false
  for _ in $(seq 1 60); do
    if curl -fsS http://localhost:8080/health/ready > /dev/null 2>&1; then ready=true; break; fi
    sleep 2
  done
  [[ "$ready" == true ]] || { docker compose logs; fail "/health/ready did not answer 200"; }
  if [[ "$WEB" == true ]]; then
    # The image built the web app in its Node stage, and serves it in every environment.
    page="$(curl -fsS -D - http://localhost:8080/play/ci)" || fail "the web app is not served"
    grep -qi '^content-security-policy:.*script-src .self.' <<<"$page" || fail "the web app has no page Content-Security-Policy"
    grep -q '<script type="module"' <<<"$page" || fail "the web app's index.html was not built"
  else
    [[ "$(curl -s -o /dev/null -w '%{http_code}' http://localhost:8080/)" == 404 ]] || fail "the Development test page is served in Production"
  fi
  [[ "$(curl -s -o /dev/null -w '%{http_code}' http://localhost:8080/ws)" == 426 ]] || fail "/ws did not ask a plain request to upgrade"
  curl -fsS http://localhost:8080/presence | jq -e '.online >= 0 and (.rooms | type == "object")' > /dev/null || fail "/presence did not answer"

  # Signs an HS256 access token like an identity provider would, when the server wants one.
  cat > "$WORK/token.mjs" <<'JS'
import { createHmac } from "node:crypto";
const part = (value) => Buffer.from(JSON.stringify(value)).toString("base64url");
export function token(sub, name) {
  if (!process.env.AUTH_KEY) return undefined;
  const now = Math.floor(Date.now() / 1000);
  const body = `${part({ alg: "HS256", typ: "JWT" })}.${part({ sub, name, iss: process.env.AUTH_ISSUER, aud: process.env.AUTH_AUDIENCE, iat: now, nbf: now, exp: now + 600 })}`;
  return `${body}.${createHmac("sha256", Buffer.from(process.env.AUTH_KEY, "base64")).update(body).digest("base64url")}`;
}
JS

  step "A session over a real WebSocket: hello, join, chat, resume after a drop"
  # Node 22 has WebSocket built in; its image is used so the runner's own Node version does not matter.
  cat > "$WORK/session.mjs" <<'JS'
import { token } from "./token.mjs";
const url = "ws://localhost:8080/ws";
const fail = (message) => { console.error(message); process.exit(1); };
setTimeout(() => fail("timed out"), 15000);
function open(hello) {
  const ws = new WebSocket(url);
  const queue = [];
  const waiters = [];
  ws.onmessage = (event) => {
    const message = JSON.parse(event.data);
    const index = waiters.findIndex((waiter) => waiter.type === message.type);
    if (index >= 0) waiters.splice(index, 1)[0].resolve(message); else queue.push(message);
  };
  const next = (type) => {
    const index = queue.findIndex((message) => message.type === type);
    if (index >= 0) return Promise.resolve(queue.splice(index, 1)[0]);
    return new Promise((resolve) => waiters.push({ type, resolve }));
  };
  const send = (message) => ws.send(JSON.stringify(message));
  return new Promise((resolve) => { ws.onopen = () => { send(hello); resolve({ ws, next, send }); }; });
}
const ana = await open({ type: "hello", versions: [1], name: "Ana", accessToken: token("ana", "Ana") });
const bo = await open({ type: "hello", versions: [1], name: "Bo", accessToken: token("bo", "Bo") });
const welcome = await ana.next("welcome");
await bo.next("welcome");
ana.send({ type: "join", room: "acceptance" });
const joined = await ana.next("joined");
bo.send({ type: "join", room: "acceptance" });
await bo.next("joined");
await ana.next("member-joined");
ana.ws.close(4000, "drop");
bo.send({ type: "chat", room: "acceptance", text: "while you were away" });
await bo.next("chat");
const again = await open({ type: "hello", versions: [1], accessToken: token("ana", "Ana"), resume: { token: welcome.token, lastSeq: joined.seq + 1 } });
const resumed = await again.next("welcome");
if (!resumed.resumed || resumed.sessionId !== welcome.sessionId) fail(`not resumed: ${JSON.stringify(resumed)}`);
const missed = await again.next("chat");
if (missed.text !== "while you were away") fail(`wrong replay: ${JSON.stringify(missed)}`);
if (process.env.HISTORY === "true") {
  // A newcomer gets the room's chat from the database-backed history.
  const cy = await open({ type: "hello", versions: [1], name: "Cy", accessToken: token("cy", "Cy") });
  await cy.next("welcome");
  cy.send({ type: "join", room: "acceptance" });
  const history = await cy.next("history");
  if (!history.messages.some((line) => line.text === "while you were away")) fail(`no history: ${JSON.stringify(history)}`);
}
console.log("session, rooms, chat and resume work");
process.exit(0);
JS
  node() { docker run --rm --network host -v "$WORK:/work:ro" -e "HISTORY=$([[ "$DB" == postgres ]] && echo true || echo false)" "${AUTH_ENV[@]}" node:22-alpine node "/work/$1"; }
  node session.mjs || { docker compose logs server; fail "the WebSocket session did not work"; }

  step "No high or critical vulnerability with a fix in the image (Trivy, as the generated CI runs it)"
  for image in $(docker compose config --format json | jq -r '.services[] | select(.build) | .image' | sort -u); do
    docker run --rm -v /var/run/docker.sock:/var/run/docker.sock -v "$PWD/.trivyignore:/.trivyignore:ro" aquasec/trivy:0.77.0 \
      image --exit-code 1 --severity HIGH,CRITICAL --ignore-unfixed --ignorefile /.trivyignore --no-progress --skip-version-check --quiet "$image" \
      || fail "Trivy found vulnerabilities in $image"
  done

  step "k6 load test against the container"
  LOAD_TOKEN=()
  if [[ "$AUTH" == token ]]; then
    LOAD_TOKEN=(-e "ACCESS_TOKEN=$(docker run --rm -v "$WORK:/work:ro" "${AUTH_ENV[@]}" node:22-alpine node -e 'import("/work/token.mjs").then((m) => console.log(m.token("load", "Load")))')")
  fi
  docker run --rm -i --network host -e VUS=20 -e DURATION=15s "${LOAD_TOKEN[@]}" grafana/k6:2.4.0 run --quiet - < loadtest/sessions.js \
    || { docker compose logs server; fail "the load test missed its thresholds"; }

  step "Stopping tells connected clients to come back"
  cat > "$WORK/drain.mjs" <<'JS'
import { token } from "./token.mjs";
const ws = new WebSocket("ws://localhost:8080/ws");
let closing = false;
setTimeout(() => { console.error("timed out"); process.exit(1); }, 40000);
ws.onopen = () => ws.send(JSON.stringify({ type: "hello", versions: [1], accessToken: token("drain", "Drain") }));
ws.onmessage = (event) => {
  const message = JSON.parse(event.data);
  if (message.type === "welcome") console.log("connected");
  if (message.type === "server-closing") closing = true;
};
ws.onclose = (event) => {
  if (closing && event.code === 1012) { console.log("told to come back"); process.exit(0); }
  console.error(`closed with ${event.code} (server-closing seen: ${closing})`);
  process.exit(1);
};
JS
  node drain.mjs > "$WORK/drain.log" 2>&1 &
  drain=$!
  for _ in $(seq 1 300); do grep -q connected "$WORK/drain.log" 2>/dev/null && break; sleep 0.1; done
  docker compose stop server
  wait "$drain" || { cat "$WORK/drain.log"; docker compose logs server; fail "clients were not told the server is stopping"; }
fi

echo
echo "Acceptance passed: ek-session ${OPTIONS[*]}$([[ "$COMPOSE" == true ]] && echo " (with docker compose)")"
