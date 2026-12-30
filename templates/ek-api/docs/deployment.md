# Deployment: Raspberry Pi 5 or a small VPS

The API ships as one container image for `linux/amd64` and `linux/arm64`, run with Docker Compose.
HTTPS comes from a Cloudflare Tunnel, so the machine needs no open inbound ports and no certificate
management. Any other TLS-terminating proxy (Caddy, Traefik, Tailscale Funnel) works the same way.

```text
client --HTTPS--> Cloudflare --tunnel--> cloudflared --HTTP--> api:8080
<!--#if (UseDatabase) -->
                                                                   |
<!--#if (UsePostgres) -->
                                                                   db (PostgreSQL 18)
<!--#elif (UseSqlServer) -->
                                                                   db (SQL Server 2022)
<!--#else -->
                                                                   app-data volume (SQLite file)
<!--#endif -->
<!--#endif -->
```

## 1. Prepare the machine

- Raspberry Pi 5 with 64-bit Raspberry Pi OS, or a VPS with Debian or Ubuntu.
- Install Docker Engine and the compose plugin: <https://docs.docker.com/engine/install/>.
<!--#if (UseSqlServer) -->
- SQL Server has no ARM image, so a Raspberry Pi cannot run it: use an amd64 VPS, or point
  `ConnectionStrings__Default` at a managed SQL Server (Azure SQL) and remove the `db` service.
<!--#else -->
- On a Pi, boot from an SSD rather than the SD card if the database is busy.
<!--#endif -->

## 2. Get the code and secrets on the machine

```bash
sudo mkdir -p /srv/ek-app-slug && sudo chown "$USER" /srv/ek-app-slug
git clone <your repository> /srv/ek-app-slug && cd /srv/ek-app-slug
cp .env.example .env && chmod 600 .env
```

<!--#if (UsePostgres) -->
Fill in `.env`: `POSTGRES_PASSWORD` (`openssl rand -base64 32`) and, for step 4, `TUNNEL_TOKEN`.
<!--#elif (UseSqlServer) -->
Fill in `.env`: `MSSQL_ACCEPT_EULA=Y` once you have read the licence terms, `MSSQL_SA_PASSWORD`
(`openssl rand -base64 32`), and, for step 4, `TUNNEL_TOKEN`. `MSSQL_PID=Express` is free in
production up to 10 GB per database; a bigger edition needs a licence.
<!--#else -->
Fill in `TUNNEL_TOKEN` in `.env` for step 4.
<!--#endif -->
<!--#if (UseIdentity) -->
Add `DATAPROTECTION_CERTIFICATE`: run `bash scripts/dataprotection-certificate.sh` and paste its one
line. It encrypts the keys behind sign-ins in the database; keep a copy with your backups (see
[account-security.md](account-security.md)).
<!--#endif -->

## 3. Start it

```bash
docker compose up -d --build
curl -fsS http://localhost:8080/health/ready
```

<!--#if (UseDatabase) -->
`migrate` applies database migrations and exits; `api` starts after it succeeds.
<!--#endif -->
Building on the Pi works but is slow. To build elsewhere instead, push images from CI (the
`container` workflow publishes to GitHub Container Registry on every `v*` tag) and set
`API_IMAGE=ghcr.io/<owner>/<repo>` and `API_TAG=<version>` in `.env`, then
`docker compose pull && docker compose up -d`.

## 4. HTTPS through a Cloudflare Tunnel

1. In the Cloudflare dashboard: Zero Trust, Networks, Tunnels, create a tunnel and copy its token.
2. Add a public hostname, for example `api.example.com`, with service `http://api:8080`.
3. Put the token in `.env` as `TUNNEL_TOKEN` and start the tunnel profile:

```bash
docker compose --profile tunnel up -d
curl -fsS https://api.example.com/health/ready
```

The API trusts `X-Forwarded-For` and `X-Forwarded-Proto` only from the compose network
(`ForwardedHeaders__KnownNetworks__0` in `compose.yaml`), so client IPs in logs and in the rate
limiter are the real ones. HSTS is sent on every response outside Development.

You can remove the `ports:` mapping from the `api` service once the tunnel works, so the API is
reachable only through it.

## 5. Keep it running

- Updates: `git pull && docker compose up -d --build` (or `pull` with CI images).
- Logs: `docker compose logs -f api`. Logs are JSON, one event per line, with trace ids.
<!--#if (UseDatabase) -->
- Backups: schedule `scripts/backup.sh` as described in [database.md](database.md).
<!--#endif -->
<!--#if (UseMonitoring) -->
- Monitoring: `docker compose --profile monitoring up -d` runs Prometheus, Grafana, Tempo, Loki and
  alerts on the same machine (about 1 GB of memory); see [monitoring.md](monitoring.md). To use a
  hosted backend instead, set `OTEL_EXPORTER_OTLP_ENDPOINT` in `.env`.
<!--#else -->
- Telemetry: set `OTEL_EXPORTER_OTLP_ENDPOINT` in `.env` to send traces, metrics and logs to an
  OpenTelemetry collector.
<!--#endif -->
- Stops are graceful: requests in flight get up to 30 seconds (`Api__ShutdownTimeoutSeconds`).

## Settings reference

All settings can be set as environment variables with `__` between sections.

| Setting | Default | What it does |
| --- | --- | --- |
| `Api__ExposeOpenApi` | `false` (`true` in Development) | Serves `/openapi/v1.json` and the Scalar UI at `/scalar` |
| `Api__UseHttpsRedirection` | `true` (`false` in compose) | Redirects plain HTTP to HTTPS |
| `Cors__AllowedOrigins__0` | none | Browser origins allowed to call the API |
| `Cors__AllowCredentials` | `false` | Let those origins send cookies (cookie sessions from another origin) |
| `RateLimiting__PermitLimit` | `100` | Requests per caller per window |
| `RateLimiting__WindowSeconds` | `60` | Rate limit window |
| `ForwardedHeaders__KnownNetworks__0` | none | Proxy networks trusted for `X-Forwarded-*` |
| `RateLimiting__Enabled` | `true` | Rate limiting; `RATE_LIMITING_ENABLED=false` in `.env` turns it off for a load test |
| `Localization__Languages__0` | `en`, `tr` | Languages the API answers in; see [localization.md](localization.md) |
<!--#if (UseNotes) -->
| `FeatureManagement__NoteExport` | `true` | Feature flags; see [feature-flags.md](feature-flags.md) |
<!--#else -->
| `FeatureManagement__<Flag>` | per flag | Feature flags; see [feature-flags.md](feature-flags.md) |
<!--#endif -->
<!--#if (UseRedis) -->
| `ConnectionStrings__Cache` | the `cache` service in compose | Redis for the shared cache; see [caching.md](caching.md) |
<!--#endif -->
<!--#if (UseCache) -->
| `Caching__LocalExpirationSeconds` | `30` | How long an instance keeps a cached value in memory |
<!--#endif -->
<!--#if (UseMonitoring) -->
| `Monitoring__Prometheus__Enabled` | `true` in compose | Serves `/metrics` on port 9464 and sends only traces and logs over OTLP |
<!--#endif -->
<!--#if (UseDatabase) -->
<!--#if (UsePostgres) -->
| `ConnectionStrings__Default` | none, required | PostgreSQL connection string |
<!--#elif (UseSqlServer) -->
| `ConnectionStrings__Default` | none, required | SQL Server connection string |
<!--#else -->
| `ConnectionStrings__Default` | `Data Source=/data/app.db` in compose | SQLite file |
<!--#endif -->
<!--#endif -->
<!--#if (UseIdentity) -->
| `Identity__SignIn__RequireConfirmedEmail` | `true` | Users must confirm their email before signing in |
| `Passkeys__ServerDomain` | the API's host | WebAuthn relying party id; set it to the site when the frontend is on another host |
<!--#endif -->
<!--#if (UseExternal) -->
| `ExternalAuth__Providers__Google__ClientIds__0` | none | Your Google client id; turns Google sign-in on (same for `Apple` and `Microsoft`) |
<!--#endif -->
<!--#if (UseOidc) -->
| `Oidc__Authority` | none, required | The OpenID Connect issuer that owns the accounts |
| `Oidc__Audience` | none, required | The `aud` value in access tokens for this API |
| `Oidc__RoleClaim` | `roles` | Where tokens keep roles, for example `realm_access.roles` for Keycloak |
<!--#endif -->
<!--#if (UseSmtp) -->
| `Email__FromAddress` | none, required | Sender address |
| `Email__Smtp__Host` | none, required | SMTP server |
| `Email__Smtp__Port` | `587` | SMTP port |
| `Email__Smtp__Security` | `StartTls` | `StartTls`, `SslOnConnect`, or `None` for a private relay |
| `Email__Smtp__UserName`, `Email__Smtp__Password` | none | SMTP sign-in, when the server needs one |
<!--#endif -->
