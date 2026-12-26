#!/usr/bin/env bash
# Acceptance test for one option combination of the ek-session template.
#
# Generates a project outside the source tree from the packed template, then checks what
# "supported" means for this template: restore, build with warnings as errors, format check, all
# tests, the agent files the option asks for and no others, no packages with known
# vulnerabilities, and that a style violation and an analyzer rule fail the build. With --compose
# it also scans the project for secrets with gitleaks, starts it with docker compose, checks
# /health/ready, plays a short session over a real WebSocket (hello, join, chat, resume after a
# drop), runs the k6 load test (its thresholds must hold), and stops the container to check that
# connected clients are told to come back (server-closing, close code 1012).
#
# Usage:
#   scripts/acceptance-session.sh --agents none|shared|claude|copilot|all \
#       [--package path/to/Ekin.Templates.*.nupkg] [--compose] [--keep]
set -euo pipefail

AGENTS=shared PACKAGE="" COMPOSE=false KEEP=false
while [[ $# -gt 0 ]]; do
  case "$1" in
    --agents) AGENTS="$2"; shift 2 ;;
    --package) PACKAGE="$(cd "$(dirname "$2")" && pwd)/$(basename "$2")"; shift 2 ;;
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

step "Install $(basename "$PACKAGE") into an isolated template hive"
dotnet new install "$PACKAGE" --debug:custom-hive "$HIVE" >/dev/null

step "Generate --agents $AGENTS"
dotnet new ek-session -n "$NAME" -o "$OUT" --agents "$AGENTS" --debug:custom-hive "$HIVE"
cd "$OUT"
git init -q && git add -A

step "No template markers or placeholders are left"
if grep -rnE '^\s*(//)?#(if|else|elif|elseif|endif)\b|<!--#(if|else|endif)|MyProject|myproject|EK_[A-Z_]+|ek-app-slug' \
    --exclude-dir=.git . ; then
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
grep -q '"template": "Ekin.Templates.Session"' template-origin.json && grep -q "\"agents\": \"$AGENTS\"" template-origin.json \
  || fail "template-origin.json does not record the template and options"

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
  # Every connection of the load test comes from this machine, so allow more than the production limit.
  echo "MAX_CONNECTIONS_PER_ADDRESS=1000" > .env
  docker compose up -d --build
  ready=false
  for _ in $(seq 1 60); do
    if curl -fsS http://localhost:8080/health/ready > /dev/null 2>&1; then ready=true; break; fi
    sleep 2
  done
  [[ "$ready" == true ]] || { docker compose logs; fail "/health/ready did not answer 200"; }
  [[ "$(curl -s -o /dev/null -w '%{http_code}' http://localhost:8080/)" == 404 ]] || fail "the Development test page is served in Production"
  [[ "$(curl -s -o /dev/null -w '%{http_code}' http://localhost:8080/ws)" == 426 ]] || fail "/ws did not ask a plain request to upgrade"

  step "A session over a real WebSocket: hello, join, chat, resume after a drop"
  # Node 22 has WebSocket built in; its image is used so the runner's own Node version does not matter.
  cat > "$WORK/session.mjs" <<'JS'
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
const ana = await open({ type: "hello", versions: [1], name: "Ana" });
const bo = await open({ type: "hello", versions: [1], name: "Bo" });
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
const again = await open({ type: "hello", versions: [1], resume: { token: welcome.token, lastSeq: joined.seq + 1 } });
const resumed = await again.next("welcome");
if (!resumed.resumed || resumed.sessionId !== welcome.sessionId) fail(`not resumed: ${JSON.stringify(resumed)}`);
const missed = await again.next("chat");
if (missed.text !== "while you were away") fail(`wrong replay: ${JSON.stringify(missed)}`);
console.log("session, rooms, chat and resume work");
process.exit(0);
JS
  node() { docker run --rm --network host -v "$WORK:/work:ro" node:22-alpine node "/work/$1"; }
  node session.mjs || { docker compose logs server; fail "the WebSocket session did not work"; }

  step "k6 load test against the container"
  docker run --rm -i --network host -e VUS=20 -e DURATION=15s grafana/k6:2.4.0 run --quiet - < loadtest/sessions.js \
    || { docker compose logs server; fail "the load test missed its thresholds"; }

  step "Stopping tells connected clients to come back"
  cat > "$WORK/drain.mjs" <<'JS'
const ws = new WebSocket("ws://localhost:8080/ws");
let closing = false;
setTimeout(() => { console.error("timed out"); process.exit(1); }, 40000);
ws.onopen = () => ws.send(JSON.stringify({ type: "hello", versions: [1] }));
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
echo "Acceptance passed: ek-session --agents $AGENTS$([[ "$COMPOSE" == true ]] && echo " (with docker compose)")"
