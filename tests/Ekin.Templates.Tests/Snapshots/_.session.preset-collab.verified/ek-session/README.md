# Acme.Live

A real-time session server on .NET 10, generated from the `ek-session` template (see
`template-origin.json`). Clients hold a WebSocket open, join rooms, and the server runs each room's
logic on a fixed tick and sends everyone the result. It fits multiplayer games, virtual offices,
shared whiteboards, live quizzes and anything else where several people see the same thing at once.

## Run it

The server needs its services first. Start them with compose, then tell the server where they are
(user secrets stay out of the repository):

```bash
cp .env.example .env    # set the passwords
docker compose up -d db presence
dotnet user-secrets set ConnectionStrings:Database "Host=localhost;Database=app;Username=app;Password=<POSTGRES_PASSWORD>" --project src/Acme.Live.Server
dotnet user-secrets set ConnectionStrings:Presence "localhost:6379,password=<PRESENCE_PASSWORD>" --project src/Acme.Live.Server
```

```bash
dotnet run --project src/Acme.Live.Server
```

Or start everything with .NET Aspire, which also opens a dashboard with logs, traces and metrics:
`dotnet run --project src/Acme.Live.AppHost`.

Open <http://localhost:5090> in two browser windows, join the same room and move your dot with the
arrow keys or WASD. That page is only served in Development. Health: `/health/live` and `/health/ready`. Who is online:
`/presence`.
Every `hello` needs an access token from your identity provider; in Development the test page gets
one from `POST /dev/token`. Set `Auth:Authority` (or a shared key) before going live.

- [docs/protocol.md](docs/protocol.md): the messages, resuming after a drop, errors and close codes.
  Start here to write a client in a browser, Godot, Unity or anything with WebSockets.
- [docs/clients.md](docs/clients.md): Godot and Unity clients to start from.
- [docs/rooms.md](docs/rooms.md): how rooms run, and replacing the dots sample with your own logic.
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
  Auth/               access token checks, Development test tokens
  Data/               EF Core context, migrations, the background archive of chat and results
  Presence/           who is online, for /presence
  Sessions/           handshake and resume, sessions and their reliable messages, the dispatcher
  Rooms/              room actors, the registry, the IRoomGame interface
  Rooms/Dots/         the sample game: replace it with yours
  Infrastructure/     settings, metrics, telemetry, health, security headers, graceful shutdown
  wwwroot/            the Development test page
src/Acme.Live.AppHost/  .NET Aspire: the server and its services, with a dashboard
tests/
  Acme.Live.Server.UnitTests/         games, codec, rate limit, replay buffer, settings
  Acme.Live.Server.IntegrationTests/  the real server over WebSockets
  Acme.Live.Analyzers.Tests/          the project's own analyzers
loadtest/sessions.js  k6 load test
```

## Run it in a container

```bash
cp .env.example .env
docker compose up -d --build
```

See [docs/deployment.md](docs/deployment.md) for settings and the HTTPS tunnel.
