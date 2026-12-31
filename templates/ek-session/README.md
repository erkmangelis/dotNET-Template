# MyProject

A real-time session server on .NET 10, generated from the `ek-session` template (see
`template-origin.json`). Clients hold a WebSocket open, join rooms, and the server runs each room's
logic on a fixed tick and sends everyone the result. It fits multiplayer games, virtual offices,
shared whiteboards, live quizzes and anything else where several people see the same thing at once.

## Run it

<!--#if (UsePostgres || UseRedisPresence) -->
The server needs its services first. Start them with compose, then tell the server where they are
(user secrets stay out of the repository):

```bash
cp .env.example .env    # set the passwords
<!--#if (UsePostgres && UseRedisPresence) -->
docker compose up -d db presence
<!--#elif (UsePostgres) -->
docker compose up -d db
<!--#else -->
docker compose up -d presence
<!--#endif -->
<!--#if (UsePostgres) -->
dotnet user-secrets set ConnectionStrings:Database "Host=localhost;Database=app;Username=app;Password=<POSTGRES_PASSWORD>" --project src/MyProject.Server
<!--#endif -->
<!--#if (UseRedisPresence) -->
dotnet user-secrets set ConnectionStrings:Presence "localhost:6379,password=<PRESENCE_PASSWORD>" --project src/MyProject.Server
<!--#endif -->
```

<!--#endif -->
```bash
dotnet run --project src/MyProject.Server
```
<!--#if (UseAspire) -->

Or start everything with .NET Aspire, which also opens a dashboard with logs, traces and metrics:
`dotnet run --project src/MyProject.AppHost`.
<!--#endif -->

<!--#if (UseWeb) -->
Build the web app once (`cd web && npm install && npm run build`; [docs/web.md](docs/web.md)), then
<!--#endif -->
<!--#if (UseExample) -->
open <http://localhost:5090> in two browser windows, join the same room and move your dot with the
arrow keys or WASD.
<!--#else -->
open <http://localhost:5090> in two browser windows, join the same room and chat. Rooms run
`Rooms/BlankGame.cs`, which takes no input yet: replace it with your own ([docs/rooms.md](docs/rooms.md)).
<!--#endif -->
<!--#if (UseWeb) -->
The page is the web app in `web/`, served in every environment.
<!--#else -->
That page is only served in Development.
<!--#endif --> Health: `/health/live` and `/health/ready`. Who is online:
`/presence`.
<!--#if (UseTokenAuth) -->
Every `hello` needs an access token from your identity provider; in Development the test page gets
one from `POST /dev/token`. Set `Auth:Authority` (or a shared key) before going live.
<!--#endif -->
<!--#if (UseUdp) -->
Native clients can also connect over UDP on port 5091 (LiteNetLib); see docs/clients.md.
<!--#endif -->

- [docs/protocol.md](docs/protocol.md): the messages, resuming after a drop, errors and close codes.
  Start here to write a client in a browser, Godot, Unity or anything with WebSockets.
- [docs/clients.md](docs/clients.md): Godot and Unity clients to start from.
- [docs/rooms.md](docs/rooms.md): how rooms run, and writing your own room logic.
<!--#if (UseWeb) -->
- [docs/web.md](docs/web.md): the web app in `web/`, how the server serves it, and growing it.
<!--#endif -->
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
src/MyProject.Server/
  Program.cs          composition root
<!--#if (UseMessagePack) -->
  Protocol/           the messages, protocol versions, error and close codes, JSON and MessagePack
<!--#else -->
  Protocol/           the messages, protocol versions, error and close codes, the JSON codec
<!--#endif -->
  Transport/          the /ws endpoint, one WebSocket connection with its send queue, limits per IP
<!--#if (UseUdp) -->
  Transport/Udp/      the LiteNetLib listener and one UDP client's connection
<!--#endif -->
<!--#if (UseTokenAuth) -->
  Auth/               access token checks, Development test tokens
<!--#endif -->
<!--#if (UsePostgres) -->
  Data/               EF Core context, migrations, the background archive of chat and results
<!--#endif -->
  Presence/           who is online, for /presence
  Sessions/           handshake and resume, sessions and their reliable messages, the dispatcher
  Rooms/              room actors, the registry, the IRoomGame interface
<!--#if (UseExample) -->
  Rooms/Dots/         the sample game: replace it with yours
<!--#else -->
  Rooms/BlankGame.cs  the room game to replace with yours
<!--#endif -->
  Infrastructure/     settings, metrics, telemetry, health, security headers, graceful shutdown
<!--#if (UseWeb) -->
  wwwroot/            the built web app (from web/, ignored by git)
<!--#else -->
  wwwroot/            the Development test page
<!--#endif -->
<!--#if (UseAspire) -->
src/MyProject.AppHost/  .NET Aspire: the server and its services, with a dashboard
<!--#endif -->
tests/
  MyProject.Server.UnitTests/         games, codec, rate limit, replay buffer, settings
  MyProject.Server.IntegrationTests/  the real server over WebSockets
  MyProject.Analyzers.Tests/          the project's own analyzers
loadtest/sessions.js  k6 load test
<!--#if (UseWeb) -->
web/                  the web app (Vite, TypeScript), built into the server's wwwroot
<!--#endif -->
```

## Run it in a container

```bash
cp .env.example .env
docker compose up -d --build
```

See [docs/deployment.md](docs/deployment.md) for settings and the HTTPS tunnel.
