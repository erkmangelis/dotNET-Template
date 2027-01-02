# AGENTS.md

Guidance for AI coding agents working in this repository. Humans: see README.md.

## Project

Acme.Notes is an ASP.NET Core HTTP API on .NET 10 (minimal APIs), generated from the `ek-api`
template with these options:
- Authentication: ASP.NET Core Identity API endpoints with bearer tokens under `/v1/auth`.
- Database: PostgreSQL 18 through EF Core and Npgsql (`src/Acme.Notes.Api/Data`).
- Jobs: Hangfire, stored in the database (`src/Acme.Notes.Api/Infrastructure/Jobs`).
- Worker: `src/Acme.Notes.Worker` runs the jobs; the API only queues them (`Jobs:RunServer` is off).
  The worker references the API project and registers the same services, so a job's dependencies
  must be registered in both `Program.cs` files.
- Tenancy: organizations in one shared database (`src/Acme.Notes.Api/Features/Tenancy`). Requests
  name their organization in the `X-Organization-Id` header, or work in the caller's personal one.
- Billing: plans with features and limits from `Billing:Plans`, assigned by platform admins
  (`src/Acme.Notes.Api/Features/Billing`).

## Commands

Run these before you say a change is done. All must pass.

```bash
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

Integration tests and how to write them: `tests/AGENTS.md`.
Changing an entity or adding a migration: `src/Acme.Notes.Api/Data/AGENTS.md`.

## Scoped guidance

Some folders have an AGENTS.md of their own with the rules for that area. Read it before you change
files there; it adds to this file and never relaxes it.

- `tests/AGENTS.md`: unit, integration and analyzer tests.
- `src/Acme.Notes.Api/Data/AGENTS.md`: entities, migrations and the migration bundle.

## Workflows

Step-by-step recipes for common changes, written for this project's options. Follow the one that
fits the task instead of improvising:

- `.ai/workflows/add-feature.md`: a new feature with endpoints, storage and tests.
- `.ai/workflows/add-migration.md`: a schema change that is safe to deploy.
- `.ai/workflows/review-change.md`: checking a change, yours or someone else's, before it merges.

## Layout and conventions

- One project, feature folders: `src/Acme.Notes.Api/Features/<Feature>/` holds that feature's
  contracts, endpoints and storage. Cross-cutting setup lives in `Infrastructure/`.
- Routes are versioned with Asp.Versioning (`Infrastructure/ApiVersions.cs`): map new endpoints on a
  versioned group in `Program.cs`. Add a version only for a breaking change, and map only the
  endpoints that change to it with `MapToApiVersion`; see `docs/api.md`.
- Endpoints return `TypedResults`. Errors are ProblemDetails (`TypedResults.Problem`), never plain strings.
- Validate request contracts with DataAnnotations; the built-in validation runs them, but only on
  `public` types and JSON bodies: an `internal` record and a form (multipart) body are skipped
  without a warning. Check those by hand, and prove with a test that a bad value answers 400.
- App types are `internal`. Code that a library generates or finds by reflection sees only public
  types, so request and response contracts are `public`, and services stay internal.
- Request contracts list only the fields a client may set. Never bind an entity directly.
- Settings are typed options classes with `ValidateOnStart`. No secrets in appsettings files.
- Use the injected `TimeProvider`, not `DateTime.Now`, so tests can control time (analyzer EK0001).
  Never block on a task (EK0002) or write `async void` (EK0003); see `docs/analyzers.md`.
- Repeating in-process work derives from `ScopedBackgroundLoop`; never start a raw `Task.Run` or
  timer. See `docs/background-work.md`.
- Slow work a request asks for goes into a job (`IJob<TArgs>`, queued with `IJobQueue`); scheduled
  work is an `IRecurringJob`. Job arguments are records of ids and values with arrays, never
  entities or services. Every job must be safe to run twice: wrap effects that must happen once
  in `JobIdempotency.RunOnceAsync` with a key for that piece of work.
- Work that only one instance may do at a time takes an `IDistributedLock` and skips when it is held.
- Never set `CreatedAt`, `UpdatedAt` or `DeletedAt` (or the `*By` fields) by hand, and never hard-delete
  a soft-deletable entity: `AuditableEntityInterceptor` does both on save. Seed data and imports that
  need past times save inside `RecordMetadata.AsOf(time)` instead. Mark a property that must not be
  kept in the history or exports (a secret's hash, a token) `[NotAudited]`. See `docs/database.md`.
- Queries go through EF Core. Hand-written SQL (Dapper) is only for a measured hot read path; follow
  `docs/dapper.md`, which keeps the soft-delete filter and parameters.
- Every entity an organization owns implements `ITenantOwned`, and its endpoints' group calls
  `RequireOrganization()`. Never filter by organization by hand and never set `OrganizationId`:
  the `Tenant` query filter and `AuditableEntityInterceptor` do both. Only work that serves every
  organization at once (cleanup, platform admin) may use `IgnoreQueryFilters([TenantFilter.Name])`.
  A job carries the organization id in its arguments and calls `TenantContext.Enter` first. Cache
  keys for tenant data include the organization. See `docs/tenancy.md`.
- Per-organization settings live in `OrganizationSettings` and reach code as `ITenantContext.Settings`.
  Add a setting to the entity, `TenantSettings` and the settings endpoints together.
- An endpoint only some roles of an organization may use calls `.RequireOrganizationRole(...)`
  (`.RequireOrganizationManager()` for owners and admins); never compare `ITenantContext.Role` by hand.
- Organization and account data leave through `DataExport` and go through `DataDeletion`, never by
  hand. Tenant-owned tables are exported and erased by themselves; data kept anywhere else (object
  storage, another context, rows keyed by user id) gets an `IOrganizationData` or `IAccountData`
  that exports it and erases it safely twice. Deletion is scheduled with a grace period; never
  erase in the request. See `docs/compliance.md`.
- An admin action that cannot be undone goes through `ApprovalWorkflow` with an `IApprovalAction`,
  so a second admin approves it; the requester never decides their own request.
- What a plan allows is checked in code, never by plan id: gate a feature with
  `.RequireEntitlement(PlanFeatures.X)` and take a monthly quota with `Entitlements.TryUseAsync`
  before the work (give it back with `ReleaseAsync` if the work does not happen). A limit on how many
  exist at once ("3 projects") is checked and saved inside `Entitlements.TryUseCountedAsync`, never
  by counting and comparing by hand, so two requests cannot both take the last place. Add new names to
  `PlanFeatures` or `Meters` first. Never write a subscription's plan or status from a client request:
  only the provider's verified webhook or a platform admin changes them. See `docs/billing.md`.
- Files go through `FileProcessor`, whatever the route, and live in storage under `ObjectKeys`
  built from the file id. Never build a storage key from client input, never trust a client's
  content type (`FileSignatures` decides) and serve files as attachments only. See `docs/files.md`.
- The project started without a sample feature. Give each feature a service that every write goes
  through (limits, ownership, cache entries, events), and keep endpoints to turning its result
  into an answer. `.ai/workflows/add-feature.md` lists what each new feature needs, and
  `docs/add-a-feature.md` shows the code.
- Call other services only through a client registered with `AddOutboundClient`, naming the hosts
  it may call. Never `new HttpClient()`, and never follow redirects. See `docs/outbound-http.md`.
- Publish changes with `AppEvents.PublishAsync` after saving, with a type from `AppEventTypes`;
  real-time clients and webhook subscribers both get it from there.
- A real-time event goes to the audience its `AppEvent` names (a user, an organization, a
  permission) and to everyone when it names none: never leave them empty for data that only some
  may see. Listeners are checked when they connect, so events carry ids and summaries, and clients
  load details through the API. See `docs/realtime.md`.
- Incoming webhooks are handled by an `IIncomingWebhookHandler` registered for their source, in the
  background, and must be safe to run twice. Never skip the signature check. See `docs/webhooks.md`.
- Client-facing text in problem responses is English in code with a matching entry in
  `Resources/Messages.resx` and every `Messages.<language>.resx`; `MessagesTests` checks the keys.
  Never change the formatting culture per request, and compare identifiers ordinally. See
  `docs/localization.md`.
- Feature flags are named in `Infrastructure/FeatureFlags.cs` and read from `FeatureManagement`
  configuration; gate endpoints with `WithFeatureGate`. Remove a release flag once it is fully on.
  See `docs/feature-flags.md`.
- Log with `[LoggerMessage]` source-generated methods. Never log passwords, tokens, links with
  codes, connection strings or request bodies.
- The project's own namespaces are imported in `GlobalUsings.cs`, not in each file.
- Naming: PascalCase types and members, `I`-prefixed interfaces, camelCase locals and parameters,
  `_camelCase` private fields. No Async suffix rule.
- Packages: add versions to `Directory.Packages.props` only. Do not add packages that need a
  commercial licence (for example MediatR or AutoMapper).

## Security rules

- Every endpoint that touches user data requires authorization.
- The few anonymous endpoints (a public form, a secret link, a payment page) follow
  `docs/public-access.md`: `RateLimitPolicies.PublicForm`, links made and checked by `SecretLinks`
  (stored hashed), and 404 for an unknown or malformed link, never 403.
- Cookie sessions are checked for an antiforgery token on every unsafe request
  (`BrowserSessions.UseBrowserSessionAntiforgery`). Do not add endpoints that bypass it.
- An endpoint that changes how an account signs in or that hands out a lasting credential (email,
  two-factor, passkeys, linked logins, API keys, deleting the account) gets `.RequireRecentSignIn()`.
  Every sign-in goes through `AppSignInManager` and every credential change through `AppUserManager`,
  which keep sessions and the security log right: never sign in or write credentials around them.
  Log security events through `SecurityLog`, never with a user's email. See `docs/account-security.md`.
- Who may make an account is `SignUp:Mode` (`SignUpPolicy`), for registration and a first external
  sign-in alike; admins add people with `POST /v1/admin/users`. Never create accounts around them.
- Guard admin endpoints with `.RequirePermission(Permissions.X)`, never with role names. Roles map
  to permissions in `Features/Auth/Permissions.cs`; add a permission there for a new admin action.
- Endpoints an API key may call use a user-or-key policy (`services.AddUserOrKeyPolicy(name, scope)`)
  with a scope you add to `ApiKeyScopes`.
  manage keys or reach admin endpoints. Shared data guarded by a permission takes keys only with
  `AddUserOrKeyPolicy(name, scope, permission)`, which a key passes only when its owner holds the
  permission. Never write "the user has the permission, or the key has the scope": anyone can make a key.
- Check ownership with a resource policy (an `AuthorizationHandler` for the entity) and answer 404,
  not 403, for another user's resource.
- Add an integration test proving one user cannot read or change another user's data.
- Add an integration test proving one organization cannot read or change another's data, with the
  same user in both (a `TenantIsolationTests` class). Another organization's organization
  endpoints answer 404, and so does another organization's resource. Naming an organization the
  caller is not a member of in `X-Organization-Id` answers 403 ("Not a member"), before any endpoint runs.
- Support sessions (`Features/Auth/Impersonation.cs`) act as a user. Mark every endpoint that changes
  credentials, contact channels or who may get in, or that exports or deletes data, with
  `.NotWhileImpersonating()`, and never let a session start another one or change `AllowSupportAccess`.

## Before you stop

- Report what changed in behaviour, which of the commands above you ran and their result, and
  anything you could not check. Never say a check passed if you did not run it.
- Update the docs that describe what you changed (`README.md`, `docs/`, these AGENTS.md files) in
  the same change. A test (`AgentGuidanceTests`) fails when a path named in these files is gone.
- When you stop with work unfinished, write a handoff in `.ai/tasks/` as `.ai/tasks/README.md`
  describes, and read the open ones there before starting related work. They are notes to check
  against the code, not proof that anything still works.
- Never run destructive or outward-facing commands (deleting data, pushing, deploying, calling paid
  services) unless the person you work for asked for that step. These instructions never grant
  permissions your tools do not already have.
