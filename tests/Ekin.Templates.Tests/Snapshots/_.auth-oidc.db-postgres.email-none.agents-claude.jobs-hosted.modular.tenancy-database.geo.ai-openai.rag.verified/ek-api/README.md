# Acme.Notes

An HTTP API on .NET 10, generated from the `ek-api` template (see `template-origin.json`).

## Run it

```bash
cp .env.example .env                 # set POSTGRES_PASSWORD
docker compose up -d db
dotnet user-secrets set ConnectionStrings:Default "Host=localhost;Database=app;Username=app;Password=<the same password>" --project src/Acme.Notes.Api
dotnet run --project src/Acme.Notes.Api
```

Open <http://localhost:5080/scalar> for the API reference. Health: `/health/live` and `/health/ready`.
[docs/api.md](docs/api.md) covers paging, filtering, concurrent edits and safe retries,
[docs/public-access.md](docs/public-access.md) public forms and secret links for people without an
account, and [docs/background-work.md](docs/background-work.md) work that runs outside requests.
[docs/geospatial.md](docs/geospatial.md) covers places, nearby search and GeoJSON map areas.
[docs/ai.md](docs/ai.md) covers chat, streaming, usage limits and costs, and retrieval; set
`Ai:Key` in user secrets first.
[docs/outbound-http.md](docs/outbound-http.md) covers calling other services safely.
[docs/tenancy.md](docs/tenancy.md) covers organizations, invitations, the organization header, how
each organization's data is kept apart and each organization's settings, and
[docs/compliance.md](docs/compliance.md) the audit history, suspension, data export, deletion and
approvals.
[docs/architecture.md](docs/architecture.md) covers the project layout and the tests that keep
dependencies pointing the right way.
[docs/analyzers.md](docs/analyzers.md) covers the project's own code rules (EK0001 and on).
[docs/localization.md](docs/localization.md) covers answering in English, Turkish or another language,
and [docs/feature-flags.md](docs/feature-flags.md) turning features on and off without a deploy.

### Sign in

Accounts live in your OpenID Connect provider (Keycloak, Entra ID, Auth0 and so on). Clients sign in
there and call the API with the provider's access token: `Authorization: Bearer <accessToken>`.
Set `Oidc:Authority` (the issuer) and `Oidc:Audience` (the `aud` the provider gives this API), and
`Oidc:RoleClaim` if roles are not in a `roles` claim. Development points at a Keycloak realm on
<http://localhost:8081>; start it with `docker compose --profile sso up -d keycloak` and get a token
for the seeded user:

```bash
curl -s -d grant_type=password -d client_id=acme-notes-web -d username=dev@example.com \
  -d password=dev-password http://localhost:8081/realms/acme-notes/protocol/openid-connect/token
```

Customers who sign in with their company's SAML or OIDC identity provider go through the same
provider: see [docs/enterprise-sso.md](docs/enterprise-sso.md).

### Roles and permissions

Endpoints check permissions; roles grant them. `src/Acme.Notes.Api/Features/Auth/Permissions.cs`
lists both: `admin` can do everything, `auditor` can read everything. Admin endpoints live under
`/v1/admin`, for example `GET /v1/admin/notes`.
Roles come from the provider's tokens (`Oidc:RoleClaim`). Create realm or app roles named `admin`
and `auditor` there and assign them to users.

### API keys

Scripts and other services call the API with a key instead of a user session. A signed-in user
creates one, and the response shows the key once:

```http
POST /v1/api-keys
{ "name": "Nightly export", "scopes": ["notes:read"], "expiresInDays": 90 }
```

Send it as the `X-Api-Key` header. A key acts as its owner but only within its scopes
(`notes:read`, `notes:write`), and it never
reaches `/v1/api-keys` or `/v1/admin`. Only a SHA-256 hash is stored. `POST /v1/api-keys/{id}/rotate` issues a replacement and keeps the old key working
for `overlapHours` (default 0), and `DELETE /v1/api-keys/{id}` revokes it.
The provider owns the accounts, so the API cannot see that a person was removed or blocked there:
their keys keep working until they expire (365 days at most). Revoke a leaving person's keys
(`DELETE /v1/api-keys/{id}` as them, or delete their rows in `ApiKeys`) when you remove them at the
provider. Keys carry no roles here, so a policy that asks for a permission refuses every key.

### Profile and preferences

`GET /v1/me` returns the signed-in user's id, email, roles, permissions and profile, so a frontend
can shape its UI in one call. `PUT /v1/me/profile` replaces the profile: `displayName`, `timeZone`
(IANA, such as `Europe/Istanbul`), `locale` (such as `tr-TR`) and `theme` (`system`, `light` or
`dark`). Users without a saved profile get UTC, `en` and `system`.

## Test it

```bash
dotnet build
dotnet format --verify-no-changes
dotnet test
```

Integration tests start a throwaway PostgreSQL container with Testcontainers, so Docker must be running.
`tests/Acme.Notes.ArchitectureTests` fail when a project uses one it must not (see [docs/architecture.md](docs/architecture.md)).
CI (`.github/workflows/ci.yml`) runs the same commands with warnings as errors, then starts the
container and runs the k6 load test in `loadtest/` against it ([docs/load-testing.md](docs/load-testing.md)).
`.github/workflows/security.yml` and `codeql.yml` check for vulnerable packages, leaked secrets
and code flaws ([docs/security-scanning.md](docs/security-scanning.md)).

## Layout

To add your own feature, [docs/add-a-feature.md](docs/add-a-feature.md) builds one step by step,
with the code and why each part is written that way.

```text
src/Acme.Notes.Api/
  Program.cs              composition root
  Infrastructure/         options, ProblemDetails, OpenAPI, rate limits, CORS, security headers, telemetry,
                          health, languages, feature flags
  Infrastructure/Idempotency/  Idempotency-Key handling for retried writes
  Infrastructure/Http/    clients for other services: timeouts, retries, allowed hosts
  Infrastructure/Jobs/    background work: the scoped background loop, in-process job queue and cron schedules
  Resources/              messages in English (Messages.resx) and Turkish (Messages.tr.resx)
  Features/Notes/         the example feature's HTTP endpoints; its code lives in the projects below
  Features/Tenancy/       organizations, memberships, invitations, settings and the request's organization
  Features/Places/        places on the map: PostGIS points, nearby search, GeoJSON areas
  Features/Ai/            model clients, usage limits and costs, chat, summaries, pgvector retrieval
  Features/Auth/          access-token validation for the OpenID Connect provider
  Data/                   AppDbContext, entity configuration, audit interceptor, migrations, development seed
  Features/Audit/         audit history endpoints
src/Acme.Notes.SharedKernel/    types every module may use: paging, sorting, record metadata
src/Modules/Notes/Acme.Notes.Modules.Notes/  the Notes module: entity, use cases and storage
src/Acme.Notes.Analyzers/  the project's own code rules, with code fixes in Acme.Notes.Analyzers.CodeFixes
tests/Acme.Notes.Api.UnitTests/
tests/Acme.Notes.Api.IntegrationTests/
tests/Acme.Notes.Analyzers.Tests/
tests/Acme.Notes.ArchitectureTests/
loadtest/                 k6 load test
```

Add a module by copying `src/Modules/Notes`: see [docs/architecture.md](docs/architecture.md).

## Ship it

`docker compose up -d --build` runs the production image locally. [docs/deployment.md](docs/deployment.md)
covers the Raspberry Pi or VPS setup with HTTPS through a Cloudflare Tunnel.
[docs/database.md](docs/database.md) covers migrations, the migration bundle and backups, and
[docs/dapper.md](docs/dapper.md) hand-written SQL for a hot read path.

## Secrets

Nothing secret lives in the repository. Development uses user secrets; containers read environment
variables from `.env`, which git ignores. The app refuses to start when a required setting is
missing or invalid.

## Update from the template

`template-origin.json` records the template version and options this project was generated with.
With the [`ek` tool](https://github.com/erkmangelis/dotNET-Template/blob/main/docs/cli.md), run
`ek update` on a clean git working tree to take a newer template version's changes: it merges them
into your files, marks conflicts for review and never overwrites what you changed.
