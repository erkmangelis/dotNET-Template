# MyProject

An HTTP API on .NET 10, generated from the `ek-api` template (see `template-origin.json`).

## Run it

```bash
<!--#if (UsePostgres) -->
cp .env.example .env                 # set POSTGRES_PASSWORD
docker compose up -d db
dotnet user-secrets set ConnectionStrings:Default "Host=localhost;Database=app;Username=app;Password=<the same password>" --project src/MyProject.Api
<!--#elif (UseSqlServer) -->
cp .env.example .env                 # set MSSQL_ACCEPT_EULA=Y and MSSQL_SA_PASSWORD
docker compose up -d db
dotnet user-secrets set ConnectionStrings:Default "Server=localhost;Database=app;User Id=sa;Password=<the same password>;TrustServerCertificate=True" --project src/MyProject.Api
<!--#endif -->
<!--#if (UseRedis) -->
docker compose up -d cache           # set CACHE_PASSWORD in .env first
dotnet user-secrets set ConnectionStrings:Cache "localhost:6379,password=<the same password>" --project src/MyProject.Api
<!--#endif -->
dotnet run --project src/MyProject.Api
<!--#if (UseWorker) -->
dotnet run --project src/MyProject.Worker    # in a second terminal: runs the jobs the API queues
<!--#endif -->
```
<!--#if (UseAspire) -->

Or start everything at once with .NET Aspire (Docker must be running), which also opens a dashboard
with every app's logs, traces and metrics: `dotnet run --project src/MyProject.AppHost`. See
[docs/aspire.md](docs/aspire.md).
<!--#endif -->

Open <http://localhost:5080/scalar> for the API reference. Health: `/health/live` and `/health/ready`.
[docs/api.md](docs/api.md) covers paging, filtering, concurrent edits and safe retries,
[docs/public-access.md](docs/public-access.md) public forms and secret links for people without an
account, and [docs/background-work.md](docs/background-work.md) work that runs outside requests.
<!--#if (UseStorage) -->
[docs/files.md](docs/files.md) covers uploads, downloads, signed links and file cleanup; run
`docker compose up -d storage` and set the storage keys in user secrets first.
<!--#endif -->
<!--#if (UseMedia) -->
[docs/media.md](docs/media.md) covers video and audio conversion, playback links and the limits on
uploaded files; install FFmpeg to run conversions and the tests locally.
<!--#endif -->
<!--#if (UseSearch) -->
[docs/search.md](docs/search.md) covers full-text search, what users can type and rebuilding the index.
<!--#endif -->
<!--#if (UseGeo) -->
[docs/geospatial.md](docs/geospatial.md) covers places, nearby search and GeoJSON map areas.
<!--#endif -->
<!--#if (UseTimeseries) -->
[docs/time-series.md](docs/time-series.md) covers readings, time buckets and retention.
<!--#endif -->
<!--#if (UseMarten) -->
[docs/document-store.md](docs/document-store.md) covers JSON documents with Marten.
<!--#endif -->
<!--#if (UseOllama) -->
[docs/ai.md](docs/ai.md) covers chat, streaming, usage limits and costs, and retrieval; run
`docker compose up -d ollama` and pull the models first.
<!--#elif (UseAi) -->
[docs/ai.md](docs/ai.md) covers chat, streaming, usage limits and costs, and retrieval; set
`Ai:Key` in user secrets first.
<!--#endif -->
<!--#if (UseDocuments) -->
[docs/documents.md](docs/documents.md) covers CSV and Excel import and export and PDF reports.
<!--#endif -->
<!--#if (UseWeb) -->
[docs/web.md](docs/web.md) covers the web app in `web/` that the API serves.
<!--#endif -->
<!--#if (UseRealtime) -->
[docs/realtime.md](docs/realtime.md) covers SignalR, server-sent events and WebSockets.
<!--#endif -->
<!--#if (UseNotifications) -->
[docs/notifications.md](docs/notifications.md) covers the in-app inbox, preferences, push and SMS.
<!--#endif -->
<!--#if (UseWebhooks) -->
[docs/webhooks.md](docs/webhooks.md) covers signed incoming and outgoing webhooks.
<!--#endif -->
[docs/outbound-http.md](docs/outbound-http.md) covers calling other services safely.
<!--#if (UseCache) -->
[docs/caching.md](docs/caching.md) covers HybridCache, output caching and how fresh cached data is.
<!--#endif -->
<!--#if (UseMessaging) -->
[docs/messaging.md](docs/messaging.md) covers integration events over RabbitMQ, the outbox and inbox,
and the follow-up workflow.
<!--#endif -->
<!--#if (UseTenancy) -->
[docs/tenancy.md](docs/tenancy.md) covers organizations, invitations, the organization header, how
each organization's data is kept apart and each organization's settings, and
[docs/compliance.md](docs/compliance.md) the audit history, suspension, data export, deletion and
approvals.
<!--#endif -->
<!--#if (UseBilling) -->
[docs/billing.md](docs/billing.md) covers plans, feature gates and quotas, and paying for a plan.
<!--#endif -->
<!--#if (UseGrpc) -->
[docs/grpc.md](docs/grpc.md) covers the notes gRPC service, its port, health checks and changing
the `.proto` contract.
<!--#endif -->
<!--#if (UseGraphql) -->
[docs/graphql.md](docs/graphql.md) covers the GraphQL schema, its errors and safety limits.
<!--#endif -->
<!--#if (!UseCompact) -->
[docs/architecture.md](docs/architecture.md) covers the project layout and the tests that keep
dependencies pointing the right way.
<!--#endif -->
[docs/analyzers.md](docs/analyzers.md) covers the project's own code rules (EK0001 and on).
[docs/localization.md](docs/localization.md) covers answering in English, Turkish or another language,
and [docs/feature-flags.md](docs/feature-flags.md) turning features on and off without a deploy.
<!--#if (UseOidc) -->

### Sign in

Accounts live in your OpenID Connect provider (Keycloak, Entra ID, Auth0 and so on). Clients sign in
there and call the API with the provider's access token: `Authorization: Bearer <accessToken>`.
Set `Oidc:Authority` (the issuer) and `Oidc:Audience` (the `aud` the provider gives this API), and
`Oidc:RoleClaim` if roles are not in a `roles` claim. Development points at a Keycloak realm on
<http://localhost:8081>; start it with `docker compose --profile sso up -d keycloak` and get a token
for the seeded user:

```bash
curl -s -d grant_type=password -d client_id=ek-app-slug-web -d username=dev@example.com \
  -d password=dev-password http://localhost:8081/realms/ek-app-slug/protocol/openid-connect/token
```

Customers who sign in with their company's SAML or OIDC identity provider go through the same
provider: see [docs/enterprise-sso.md](docs/enterprise-sso.md).
<!--#endif -->
<!--#if (UseIdentity) -->

### Sign in

1. `POST /v1/auth/register` with `{ "email": "...", "password": "..." }`. A password needs 12
   characters or more, with a lower-case and an upper-case letter, a digit and a symbol (Identity's
   rules, set in `Features/Auth/AuthSetup.cs`), and must not be in a known data breach.
2. In Development the confirmation link is written to the console log. Open it.
3. `POST /v1/auth/login` returns an access token and a refresh token. Send `Authorization: Bearer <accessToken>`.
4. `POST /v1/auth/refresh` with the refresh token when the access token expires (after 60 minutes).

Two-factor sign-in with an authenticator app is built in: `POST /v1/auth/manage/2fa` returns a
shared key for the app, and the same endpoint with `{ "enable": true, "twoFactorCode": "..." }`
turns it on and returns recovery codes. After that, `/login` needs `twoFactorCode` or
`twoFactorRecoveryCode` as well.

Passkeys: a signed-in user calls `POST /v1/auth/passkeys/creation-options`, passes the result to
`navigator.credentials.create()`, and posts the credential to `POST /v1/auth/passkeys`. To sign in,
`POST /v1/auth/passkeys/request-options`, `navigator.credentials.get()`, then
`POST /v1/auth/passkeys/login`. Send cookies on both calls of each pair. If the frontend and the API
are on different hosts of one site, set `Passkeys:ServerDomain` to the site (for example `example.com`).

Browser frontends on the same site (for example a Next.js app on `app.example.com` calling
`api.example.com`) should use a cookie session instead of tokens:

1. `POST /v1/auth/login?useCookies=true`. The session cookie is HttpOnly, Secure, SameSite=Strict.
2. `GET /v1/auth/antiforgery`, then send its `token` in the `X-CSRF-TOKEN` header on every
   POST, PUT, PATCH and DELETE. Requests made with the cookie and without the token get 400.
3. `POST /v1/auth/logout` ends the session.

If the frontend calls the API from another origin, list it in `Cors:AllowedOrigins` and set
`Cors:AllowCredentials` to `true`. A frontend that proxies the API under its own origin needs neither.

Who may sign up is `SignUp:Mode`: `Open` (the default) lets anyone register,
<!--#if (UseTenancy) -->
`InviteOnly` only an email an organization invited and that has not joined yet,
<!--#endif -->
and `Closed` nobody. The mode covers a first sign-in with an external provider too. In every mode
an admin can add a person with `POST /v1/admin/users` `{ "email": "...", "roles": [] }` (permission
`users.create`): the account is made and the person gets an email with a code to choose a password
at `POST /v1/auth/resetPassword`. An app for one team usually runs `Closed`.

Account security: passwords found in data breaches are refused; `GET /v1/auth/sessions` lists the
signed-in devices and `DELETE /v1/auth/sessions/{id}` ends one; changing the email, two-factor
settings, passkeys or API keys more than five minutes after signing in answers 403
`reauthentication_required` until the client posts the password to `POST /v1/auth/reauthenticate`.
Outside Development the app needs `DataProtection:Certificate`
(`bash scripts/dataprotection-certificate.sh`). Security events go to the `MyProject.Security` log
category. All of it: [docs/account-security.md](docs/account-security.md).
<!--#if (UseExternal) -->

To sign in with Google, Apple or Microsoft, the app uses the provider's own SDK (Google Identity
Services, Sign in with Apple, MSAL), then sends the ID token: `POST /v1/auth/external/google` with
`{ "idToken": "..." }`. The answer is the same as `/v1/auth/login`. Turn a provider on by setting
its client id, for example `ExternalAuth:Providers:Google:ClientIds:0`. A provider's login joins an
existing account only when the provider says the email is verified; a signed-in user can link any
login with `POST /v1/auth/external/{provider}/link`.
<!--#endif -->

<!--#if (UseNotes) -->
To get a confirmed `dev@example.com` user with sample notes, set a password in user secrets before
the first run: `dotnet user-secrets set DevelopmentSeed:UserPassword "<password>" --project src/MyProject.Api`.
<!--#else -->
To get a confirmed `dev@example.com` admin, set a password in user secrets before the first run:
`dotnet user-secrets set DevelopmentSeed:UserPassword "<password>" --project src/MyProject.Api`.
<!--#endif -->

<!--#if (!UseSmtp) -->
No email provider is set up (the template's `--email smtp` option adds one), so outside Development
confirmation emails are dropped and logged as a warning. Until you add one, either confirm users in
the database or set `Identity__SignIn__RequireConfirmedEmail=false`.
<!--#endif -->
<!--#endif -->
<!--#if (UseSmtp) -->

### Email

In Development, email is written to the console log (`Email:Transport` is `Log`). To see real
messages, start Mailpit and point the app at it, then open <http://localhost:8025>:

```bash
docker compose --profile mail up -d mailpit
dotnet user-secrets set Email:Transport Smtp --project src/MyProject.Api
dotnet user-secrets set Email:Smtp:Host localhost --project src/MyProject.Api
dotnet user-secrets set Email:Smtp:Port 1025 --project src/MyProject.Api
dotnet user-secrets set Email:Smtp:Security None --project src/MyProject.Api
```

In production, set `EMAIL_FROM` and the `SMTP_*` values in `.env`. The account messages live in
`src/MyProject.Api/Infrastructure/Email/EmailTemplates.cs`. Every message goes through `EmailLayout`
(header, paragraphs, a button, a table of details, a footer), which encodes every value: build your
own feature's messages with it instead of writing HTML.
<!--#endif -->

<!--#if (UseAuth) -->
### Roles and permissions

Endpoints check permissions; roles grant them. `src/MyProject.Api/Features/Auth/Permissions.cs`
lists both: `admin` can do everything, `auditor` can read everything. Admin endpoints live under
<!--#if (UseNotes) -->
`/v1/admin`, for example `GET /v1/admin/notes`.
<!--#else -->
`/v1/admin`, for example `GET /v1/admin/audit`.
<!--#endif -->
<!--#if (UseIdentity) -->
The roles are seeded by the migrations. Admins change a user's roles with
`PUT /v1/admin/users/{id}/roles`; the change applies from the user's next sign-in. To make the first
admin, add the role in the database:

```sql
INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
SELECT u."Id", r."Id" FROM "AspNetUsers" u, "AspNetRoles" r
WHERE u."NormalizedEmail" = upper('you@example.com') AND r."Name" = 'admin';
```

The development seed user `dev@example.com` is an admin.
<!--#else -->
Roles come from the provider's tokens (`Oidc:RoleClaim`). Create realm or app roles named `admin`
and `auditor` there and assign them to users.
<!--#endif -->

### API keys

Scripts and other services call the API with a key instead of a user session. A signed-in user
creates one, and the response shows the key once:

```http
POST /v1/api-keys
<!--#if (UseNotes) -->
{ "name": "Nightly export", "scopes": ["notes:read"], "expiresInDays": 90 }
<!--#elif (UseStorage) -->
{ "name": "Nightly export", "scopes": ["files:read"], "expiresInDays": 90 }
<!--#else -->
{ "name": "Nightly export", "scopes": ["orders:read"], "expiresInDays": 90 }
<!--#endif -->
```

<!--#if (UseNotes) -->
Send it as the `X-Api-Key` header. A key acts as its owner but only within its scopes
(`notes:read`, `notes:write`), and it never
<!--#else -->
Send it as the `X-Api-Key` header. A key acts as its owner but only within its scopes (the ones
named in `ApiKeyScopes`: add one for each group of endpoints a key may call), and it never
<!--#endif -->
reaches `/v1/api-keys` or `/v1/admin`. Only a SHA-256 hash is stored. `POST /v1/api-keys/{id}/rotate` issues a replacement and keeps the old key working
for `overlapHours` (default 0), and `DELETE /v1/api-keys/{id}` revokes it.
<!--#if (UseIdentity) -->
A key carries its owner's roles, so an endpoint whose policy also asks for a permission
(`AddUserOrKeyPolicy(name, scope, permission)`) takes the key only while its owner holds that
permission, and a locked-out owner's keys stop working.
<!--#endif -->
<!--#if (UseOidc) -->
The provider owns the accounts, so the API cannot see that a person was removed or blocked there:
their keys keep working until they expire (365 days at most). Revoke a leaving person's keys
(`DELETE /v1/api-keys/{id}` as them, or delete their rows in `ApiKeys`) when you remove them at the
provider. Keys carry no roles here, so a policy that asks for a permission refuses every key.
<!--#endif -->

### Profile and preferences

`GET /v1/me` returns the signed-in user's id, email, roles, permissions and profile, so a frontend
can shape its UI in one call. `PUT /v1/me/profile` replaces the profile: `displayName`, `timeZone`
(IANA, such as `Europe/Istanbul`), `locale` (such as `tr-TR`) and `theme` (`system`, `light` or
`dark`). Users without a saved profile get UTC, `en` and `system`.

<!--#endif -->
## Test it

```bash
dotnet build
dotnet format --verify-no-changes
dotnet test
```

<!--#if (UsePostgres) -->
<!--#if (UseStorage) -->
Integration tests start throwaway PostgreSQL and RustFS containers with Testcontainers, so Docker must be running.
<!--#else -->
Integration tests start a throwaway PostgreSQL container with Testcontainers, so Docker must be running.
<!--#endif -->
<!--#elif (UseSqlServer) -->
<!--#if (UseStorage) -->
Integration tests start throwaway SQL Server and RustFS containers with Testcontainers, so Docker must be running.
<!--#else -->
Integration tests start a throwaway SQL Server container with Testcontainers, so Docker must be running.
<!--#endif -->
<!--#elif (UseSqlite) -->
<!--#if (UseStorage) -->
Integration tests use a throwaway SQLite file and a RustFS container, so Docker must be running.
<!--#elif (UseRedis) -->
Integration tests use a throwaway SQLite file and a Valkey container, so Docker must be running.
<!--#else -->
Integration tests use a throwaway SQLite file, so they need no Docker.
<!--#endif -->
<!--#endif -->
<!--#if ((UseRedis && UsePostgres) || (UseRedis && UseSqlServer) || (UseRedis && UseStorage)) -->
They also start a Valkey container for the cache.
<!--#elif (UseRedis && !UseDatabase) -->
Integration tests start a throwaway Valkey container for the cache, so Docker must be running.
<!--#endif -->
<!--#if (UseMessaging) -->
Integration tests also start a throwaway RabbitMQ container for the messaging tests.
<!--#endif -->
<!--#if (!UseCompact) -->
`tests/MyProject.ArchitectureTests` fail when a project uses one it must not (see [docs/architecture.md](docs/architecture.md)).
<!--#endif -->
CI (`.github/workflows/ci.yml`) runs the same commands with warnings as errors, then starts the
container and runs the k6 load test in `loadtest/` against it ([docs/load-testing.md](docs/load-testing.md)).
`.github/workflows/security.yml` and `codeql.yml` check for vulnerable packages, leaked secrets
and code flaws ([docs/security-scanning.md](docs/security-scanning.md)).

## Layout

To add your own feature, [docs/add-a-feature.md](docs/add-a-feature.md) builds one step by step,
with the code and why each part is written that way.

```text
src/MyProject.Api/
  Program.cs              composition root
  Infrastructure/         options, ProblemDetails, OpenAPI, rate limits, CORS, security headers, telemetry,
                          health, languages, feature flags
  Infrastructure/Idempotency/  Idempotency-Key handling for retried writes
  Infrastructure/Http/    clients for other services: timeouts, retries, allowed hosts
<!--#if (UseHostedJobs) -->
  Infrastructure/Jobs/    background work: the scoped background loop, in-process job queue and cron schedules
<!--#elif (UseHangfire) -->
  Infrastructure/Jobs/    background work: the scoped background loop and Hangfire jobs
<!--#else -->
  Infrastructure/Jobs/    background work: the scoped background loop
<!--#endif -->
<!--#if (UseCache) -->
  Infrastructure/Caching/ HybridCache and output caching setup
<!--#endif -->
<!--#if (UseMessaging) -->
  Infrastructure/Messaging/  Wolverine: RabbitMQ, outbox and inbox, durable local queues
<!--#endif -->
<!--#if (UseSmtp) -->
  Infrastructure/Email/   email transports (SMTP, development log) and message templates
<!--#endif -->
<!--#if (UseStorage) -->
  Infrastructure/Storage/ private S3-compatible object storage and signed links
<!--#endif -->
<!--#if (UseDocuments) -->
  Infrastructure/Documents/  CSV and Excel in and out, PDF reports and their fonts
<!--#endif -->
<!--#if (UseCompact) -->
  Common/                 shared types: paging, sorting, record metadata, soft delete
<!--#endif -->
  Resources/              messages in English (Messages.resx) and Turkish (Messages.tr.resx)
<!--#if (UseCompact) -->
  Features/Notes/         the example feature: contracts, endpoints, storage
<!--#else -->
  Features/Notes/         the example feature's HTTP endpoints; its code lives in the projects below
<!--#endif -->
<!--#if (UseRealtime) -->
  Features/Realtime/      SignalR hub, server-sent events and the WebSocket protocol
<!--#endif -->
<!--#if (UseNotifications) -->
  Features/Notifications/ inbox, preferences, push (FCM, APNs) and SMS (Twilio) delivery
<!--#endif -->
<!--#if (UseWebhooks) -->
  Features/Webhooks/      signed incoming and outgoing webhooks with their logs
<!--#endif -->
<!--#if (UseStorage) -->
  Features/Files/         uploads (API, signed links, tus), checks, thumbnails, downloads, cleanup
<!--#endif -->
<!--#if (UseTenancy) -->
  Features/Tenancy/       organizations, memberships, invitations, settings and the request's organization
<!--#endif -->
<!--#if (UseBilling) -->
  Features/Billing/       plans, entitlements, usage counters, subscriptions and the payment provider
<!--#endif -->
<!--#if (UseGrpc) -->
  Features/Grpc/          notes.proto and the gRPC service, its own HTTP/2 port and health checks
<!--#endif -->
<!--#if (UseGraphql) -->
  Features/GraphQL/       the GraphQL schema: note type, queries, mutations, DataLoader
<!--#endif -->
<!--#if (UseSearch) -->
  Features/Search/        the search table, its indexer and rebuild, and the search endpoint
<!--#endif -->
<!--#if (UseGeo) -->
  Features/Places/        places on the map: PostGIS points, nearby search, GeoJSON areas
<!--#endif -->
<!--#if (UseTimeseries) -->
  Features/Readings/      sensor readings in a TimescaleDB hypertable, minute and hour summaries, charts and retention
<!--#endif -->
<!--#if (UseMarten) -->
  Features/Checklists/    checklists as Marten JSON documents
<!--#endif -->
<!--#if (UseRag) -->
  Features/Ai/            model clients, usage limits and costs, chat, summaries, pgvector retrieval
<!--#elif (UseAi) -->
  Features/Ai/            model clients, usage limits and costs, chat and summaries
<!--#endif -->
<!--#if (UseExternal) -->
  Features/Auth/          ASP.NET Core Identity setup, email senders, Google/Apple/Microsoft sign-in
<!--#elif (UseIdentity) -->
  Features/Auth/          ASP.NET Core Identity setup and email senders
<!--#elif (UseOidc) -->
  Features/Auth/          access-token validation for the OpenID Connect provider
<!--#endif -->
<!--#if (UseDatabase) -->
  Data/                   AppDbContext, entity configuration, audit interceptor, migrations, development seed
  Features/Audit/         audit history endpoints
<!--#endif -->
<!--#if (UseLayered) -->
src/MyProject.Domain/          entities and business rules; depends on nothing
src/MyProject.Application/     use cases, contracts and ports (INoteStore); depends on Domain
src/MyProject.Infrastructure/  adapters for the ports: EF Core and in-memory stores
<!--#elif (UseModular) -->
src/MyProject.SharedKernel/    types every module may use: paging, sorting, record metadata
src/Modules/Notes/MyProject.Modules.Notes/  the Notes module: entity, use cases and storage
<!--#if (UseMessaging) -->
src/Modules/Notes/MyProject.Modules.Notes.Contracts/  what other modules may use of Notes
<!--#endif -->
<!--#endif -->
src/MyProject.Analyzers/  the project's own code rules, with code fixes in MyProject.Analyzers.CodeFixes
<!--#if (UseWorker) -->
src/MyProject.Worker/     runs the API's jobs in its own process and container
<!--#endif -->
<!--#if (UseAspire) -->
src/MyProject.AppHost/    .NET Aspire: starts the apps and the database for local development
<!--#endif -->
tests/MyProject.Api.UnitTests/
tests/MyProject.Api.IntegrationTests/
tests/MyProject.Analyzers.Tests/
<!--#if (!UseCompact) -->
tests/MyProject.ArchitectureTests/
<!--#endif -->
loadtest/                 k6 load test
<!--#if (UseMonitoring) -->
monitoring/               collector, Prometheus, alert rules, Alertmanager, Tempo, Loki, Grafana dashboards
<!--#endif -->
<!--#if (UseHelm) -->
deploy/helm/              the Helm chart for Kubernetes
<!--#endif -->
<!--#if (UseIac) -->
deploy/tofu/              OpenTofu: one Hetzner Cloud server with k3s, PostgreSQL and the chart
<!--#endif -->
```

<!--#if (UseCompact) -->
Add a feature as a new folder under `Features/` with its own endpoints, contracts and storage, and
register it in `Program.cs` the way Notes is.
<!--#elif (UseLayered) -->
Add a feature by putting its entity in Domain, its contracts and ports in Application, its stores in
Infrastructure and its endpoints under the Api's `Features/`, the way Notes is.
<!--#else -->
Add a module by copying `src/Modules/Notes`: see [docs/architecture.md](docs/architecture.md).
<!--#endif -->

## Ship it

`docker compose up -d --build` runs the production image locally. [docs/deployment.md](docs/deployment.md)
covers the Raspberry Pi or VPS setup with HTTPS through a Cloudflare Tunnel.
<!--#if (UseHelm) -->
[docs/kubernetes.md](docs/kubernetes.md) covers installing the Helm chart on a cluster, and
`scripts/kind-deploy.sh` tries it on a throwaway local one.
<!--#endif -->
<!--#if (UseIac) -->
[docs/infrastructure.md](docs/infrastructure.md) covers creating a production server on Hetzner
Cloud with OpenTofu, in one `tofu apply`.
<!--#endif -->
<!--#if (UseMonitoring) -->
`docker compose --profile monitoring up -d` adds Prometheus, Grafana, Tempo, Loki and alerts; see
[docs/monitoring.md](docs/monitoring.md).
<!--#endif -->
<!--#if (UseDatabase) -->
[docs/database.md](docs/database.md) covers migrations, the migration bundle and backups, and
[docs/dapper.md](docs/dapper.md) hand-written SQL for a hot read path.
<!--#endif -->

## Secrets

Nothing secret lives in the repository. Development uses user secrets; containers read environment
variables from `.env`, which git ignores. The app refuses to start when a required setting is
missing or invalid.

## Update from the template

`template-origin.json` records the template version and options this project was generated with.
With the [`ek` tool](https://github.com/erkmangelis/dotNET-Template/blob/main/docs/cli.md), run
`ek update` on a clean git working tree to take a newer template version's changes: it merges them
into your files, marks conflicts for review and never overwrites what you changed.
