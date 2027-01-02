# Acme.Notes

An HTTP API on .NET 10, generated from the `ek-api` template (see `template-origin.json`).

## Run it

```bash
cp .env.example .env                 # set POSTGRES_PASSWORD
docker compose up -d db
dotnet user-secrets set ConnectionStrings:Default "Host=localhost;Database=app;Username=app;Password=<the same password>" --project src/Acme.Notes.Api
dotnet run --project src/Acme.Notes.Api
dotnet run --project src/Acme.Notes.Worker    # in a second terminal: runs the jobs the API queues
```

Open <http://localhost:5080/scalar> for the API reference. Health: `/health/live` and `/health/ready`.
[docs/api.md](docs/api.md) covers paging, filtering, concurrent edits and safe retries,
[docs/public-access.md](docs/public-access.md) public forms and secret links for people without an
account, and [docs/background-work.md](docs/background-work.md) work that runs outside requests.
[docs/files.md](docs/files.md) covers uploads, downloads, signed links and file cleanup; run
`docker compose up -d storage` and set the storage keys in user secrets first.
[docs/realtime.md](docs/realtime.md) covers SignalR, server-sent events and WebSockets.
[docs/webhooks.md](docs/webhooks.md) covers signed incoming and outgoing webhooks.
[docs/outbound-http.md](docs/outbound-http.md) covers calling other services safely.
[docs/tenancy.md](docs/tenancy.md) covers organizations, invitations, the organization header, how
each organization's data is kept apart and each organization's settings, and
[docs/compliance.md](docs/compliance.md) the audit history, suspension, data export, deletion and
approvals.
[docs/billing.md](docs/billing.md) covers plans, feature gates and quotas, and paying for a plan.
[docs/analyzers.md](docs/analyzers.md) covers the project's own code rules (EK0001 and on).
[docs/localization.md](docs/localization.md) covers answering in English, Turkish or another language,
and [docs/feature-flags.md](docs/feature-flags.md) turning features on and off without a deploy.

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
`InviteOnly` only an email an organization invited and that has not joined yet,
and `Closed` nobody. The mode covers a first sign-in with an external provider too. In every mode
an admin can add a person with `POST /v1/admin/users` `{ "email": "...", "roles": [] }` (permission
`users.create`): the account is made and the person gets an email with a code to choose a password
at `POST /v1/auth/resetPassword`. An app for one team usually runs `Closed`.

Account security: passwords found in data breaches are refused; `GET /v1/auth/sessions` lists the
signed-in devices and `DELETE /v1/auth/sessions/{id}` ends one; changing the email, two-factor
settings, passkeys or API keys more than five minutes after signing in answers 403
`reauthentication_required` until the client posts the password to `POST /v1/auth/reauthenticate`.
Outside Development the app needs `DataProtection:Certificate`
(`bash scripts/dataprotection-certificate.sh`). Security events go to the `Acme.Notes.Security` log
category. All of it: [docs/account-security.md](docs/account-security.md).

To get a confirmed `dev@example.com` admin, set a password in user secrets before the first run:
`dotnet user-secrets set DevelopmentSeed:UserPassword "<password>" --project src/Acme.Notes.Api`.

No email provider is set up (the template's `--email smtp` option adds one), so outside Development
confirmation emails are dropped and logged as a warning. Until you add one, either confirm users in
the database or set `Identity__SignIn__RequireConfirmedEmail=false`.

### Roles and permissions

Endpoints check permissions; roles grant them. `src/Acme.Notes.Api/Features/Auth/Permissions.cs`
lists both: `admin` can do everything, `auditor` can read everything. Admin endpoints live under
`/v1/admin`, for example `GET /v1/admin/audit`.
The roles are seeded by the migrations. Admins change a user's roles with
`PUT /v1/admin/users/{id}/roles`; the change applies from the user's next sign-in. To make the first
admin, add the role in the database:

```sql
INSERT INTO "AspNetUserRoles" ("UserId", "RoleId")
SELECT u."Id", r."Id" FROM "AspNetUsers" u, "AspNetRoles" r
WHERE u."NormalizedEmail" = upper('you@example.com') AND r."Name" = 'admin';
```

The development seed user `dev@example.com` is an admin.

### API keys

Scripts and other services call the API with a key instead of a user session. A signed-in user
creates one, and the response shows the key once:

```http
POST /v1/api-keys
{ "name": "Nightly export", "scopes": ["files:read"], "expiresInDays": 90 }
```

Send it as the `X-Api-Key` header. A key acts as its owner but only within its scopes (the ones
named in `ApiKeyScopes`: add one for each group of endpoints a key may call), and it never
reaches `/v1/api-keys` or `/v1/admin`. Only a SHA-256 hash is stored. `POST /v1/api-keys/{id}/rotate` issues a replacement and keeps the old key working
for `overlapHours` (default 0), and `DELETE /v1/api-keys/{id}` revokes it.
A key carries its owner's roles, so an endpoint whose policy also asks for a permission
(`AddUserOrKeyPolicy(name, scope, permission)`) takes the key only while its owner holds that
permission, and a locked-out owner's keys stop working.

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

Integration tests start throwaway PostgreSQL and RustFS containers with Testcontainers, so Docker must be running.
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
  Infrastructure/Jobs/    background work: the scoped background loop and Hangfire jobs
  Infrastructure/Storage/ private S3-compatible object storage and signed links
  Common/                 shared types: paging, sorting, record metadata, soft delete
  Resources/              messages in English (Messages.resx) and Turkish (Messages.tr.resx)
  Features/Notes/         the example feature: contracts, endpoints, storage
  Features/Realtime/      SignalR hub, server-sent events and the WebSocket protocol
  Features/Webhooks/      signed incoming and outgoing webhooks with their logs
  Features/Files/         uploads (API, signed links, tus), checks, thumbnails, downloads, cleanup
  Features/Tenancy/       organizations, memberships, invitations, settings and the request's organization
  Features/Billing/       plans, entitlements, usage counters, subscriptions and the payment provider
  Features/Auth/          ASP.NET Core Identity setup and email senders
  Data/                   AppDbContext, entity configuration, audit interceptor, migrations, development seed
  Features/Audit/         audit history endpoints
src/Acme.Notes.Analyzers/  the project's own code rules, with code fixes in Acme.Notes.Analyzers.CodeFixes
src/Acme.Notes.Worker/     runs the API's jobs in its own process and container
tests/Acme.Notes.Api.UnitTests/
tests/Acme.Notes.Api.IntegrationTests/
tests/Acme.Notes.Analyzers.Tests/
loadtest/                 k6 load test
```

Add a feature as a new folder under `Features/` with its own endpoints, contracts and storage, and
register it in `Program.cs` the way Notes is.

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
