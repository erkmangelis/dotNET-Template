# Acme.Live

A real-time session server on .NET 10, generated from the `ek-session` template (see
`template-origin.json`). Clients hold a WebSocket open, join rooms, and the server runs each room's
logic on a fixed tick and sends everyone the result. It fits multiplayer games, virtual offices,
shared whiteboards, live quizzes and anything else where several people see the same thing at once.

## Run it

```bash
dotnet run --project src/Acme.Live.Server
```

Build the web app once (`cd web && npm install && npm run build`; [docs/web.md](docs/web.md)), then
open <http://localhost:5090> in two browser windows, join the same room and move your dot with the
arrow keys or WASD.
The page is the web app in `web/`, served in every environment.
`/presence`.

- [docs/protocol.md](docs/protocol.md): the messages, resuming after a drop, errors and close codes.
  Start here to write a client in a browser, Godot, Unity or anything with WebSockets.
- [docs/clients.md](docs/clients.md): Godot and Unity clients to start from.
- [docs/rooms.md](docs/rooms.md): how rooms run, and writing your own room logic.
- [docs/web.md](docs/web.md): the web app in `web/`, how the server serves it, and growing it.
- [docs/deployment.md](docs/deployment.md): settings, TLS, restarts and draining.
- [docs/load-testing.md](docs/load-testing.md): the k6 load test and what to watch.
- [docs/analyzers.md](docs/analyzers.md): the project's own code rules (EK0001 and on).

## Test it

```bash
dotnet build
dotnet format --verify-no-changes
dotnet test
```

CI (`.github/workflows/ci.yml`) runs the same commands with warnings as errors, then starts the
container and runs the k6 load test in `loadtest/` against it. `.github/workflows/security.yml` and
`codeql.yml` check for vulnerable packages, leaked secrets and code flaws
([docs/security-scanning.md](docs/security-scanning.md)).

## Layout

```text
src/Acme.Live.Server/
  Program.cs          composition root
  Protocol/           the messages, protocol versions, error and close codes, the JSON codec
  Transport/          the /ws endpoint, one WebSocket connection with its send queue, limits per IP
  Presence/           who is online, for /presence
  Sessions/           handshake and resume, sessions and their reliable messages, the dispatcher
  Rooms/              room actors, the registry, the IRoomGame interface
  Rooms/Dots/         the sample game: replace it with yours
  Infrastructure/     settings, metrics, telemetry, health, security headers, graceful shutdown
  wwwroot/            the built web app (from web/, ignored by git)
tests/
  Acme.Live.Server.UnitTests/         games, codec, rate limit, replay buffer, settings
  Acme.Live.Server.IntegrationTests/  the real server over WebSockets
  Acme.Live.Analyzers.Tests/          the project's own analyzers
loadtest/sessions.js  k6 load test
web/                  the web app (Vite, TypeScript), built into the server's wwwroot
```

## Run it in a container

```bash
cp .env.example .env
docker compose up -d --build
```

See [docs/deployment.md](docs/deployment.md) for settings and the HTTPS tunnel.
