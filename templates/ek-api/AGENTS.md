# AGENTS.md

Guidance for AI coding agents working in this repository. Humans: see README.md.

## Project

MyProject is an ASP.NET Core HTTP API on .NET 10 (minimal APIs), generated from the `ek-api`
template with these options:
<!--#if (UseExternal) -->
- Authentication: ASP.NET Core Identity API endpoints under `/v1/auth`, plus sign-in with Google,
  Apple and Microsoft ID tokens under `/v1/auth/external` (`Features/Auth/External*.cs`).
<!--#elif (UseIdentity) -->
- Authentication: ASP.NET Core Identity API endpoints with bearer tokens under `/v1/auth`.
<!--#elif (UseOidc) -->
- Authentication: a hosted OpenID Connect provider owns the accounts. The API only validates its
  access tokens (`Features/Auth/OidcSetup.cs`); the user id is the token's `sub`.
<!--#else -->
- Authentication: none. Every endpoint is anonymous.
<!--#endif -->
<!--#if (UsePostgres) -->
- Database: PostgreSQL 18 through EF Core and Npgsql (`src/MyProject.Api/Data`).
<!--#elif (UseSqlServer) -->
- Database: SQL Server 2022 through EF Core and Microsoft.Data.SqlClient (`src/MyProject.Api/Data`).
<!--#elif (UseSqlite) -->
- Database: SQLite through EF Core and Microsoft.Data.Sqlite (`src/MyProject.Api/Data`).
<!--#elif (UseNotes) -->
- Database: none. Notes are kept in memory by `InMemoryNoteStore`.
<!--#else -->
- Database: none.
<!--#endif -->
<!--#if (UseSmtp) -->
- Email: SMTP through MailKit, or the log in Development (`src/MyProject.Api/Infrastructure/Email`).
<!--#endif -->
<!--#if (UseHostedJobs) -->
- Jobs: an in-process queue and cron schedules on hosted services (`src/MyProject.Api/Infrastructure/Jobs`).
<!--#elif (UseHangfire) -->
- Jobs: Hangfire, stored in the database (`src/MyProject.Api/Infrastructure/Jobs`).
<!--#endif -->
<!--#if (UseWorker) -->
- Worker: `src/MyProject.Worker` runs the jobs; the API only queues them (`Jobs:RunServer` is off).
  The worker references the API project and registers the same services, so a job's dependencies
  must be registered in both `Program.cs` files.
<!--#endif -->
<!--#if (UseRedis) -->
- Cache: HybridCache with Redis (Valkey in compose) as the shared second level, plus output caching
  (`src/MyProject.Api/Infrastructure/Caching`).
<!--#elif (UseCache) -->
- Cache: HybridCache and output caching, in memory (`src/MyProject.Api/Infrastructure/Caching`).
<!--#endif -->
<!--#if (UseTenantDatabases) -->
- Tenancy: organizations, each one people create with a database of its own; accounts, organizations,
  settings and personal organizations stay in the main database (`src/MyProject.Api/Features/Tenancy`).
  Requests name their organization in the `X-Organization-Id` header, or work in the caller's personal one.
<!--#elif (UseTenancy) -->
- Tenancy: organizations in one shared database (`src/MyProject.Api/Features/Tenancy`). Requests
  name their organization in the `X-Organization-Id` header, or work in the caller's personal one.
<!--#endif -->
<!--#if (UseStripe) -->
- Billing: plans with features and limits from `Billing:Plans`, paid through Stripe Checkout
  (`src/MyProject.Api/Features/Billing`).
<!--#elif (UseIyzico) -->
- Billing: plans with features and limits from `Billing:Plans`, paid through iyzico subscriptions
  (`src/MyProject.Api/Features/Billing`).
<!--#elif (UseSimulatedBilling) -->
- Billing: plans with features, limits and prices from `Billing:Plans`, paid through a simulated
  provider with test cards (`src/MyProject.Api/Features/Billing/SimulatedBilling.cs`); it refuses
  to start in Production unless `Billing:Simulated:AllowInProduction` is set, for a public demo only.
<!--#elif (UseBilling) -->
- Billing: plans with features and limits from `Billing:Plans`, assigned by platform admins
  (`src/MyProject.Api/Features/Billing`).
<!--#endif -->
<!--#if (UsePostgresSearch) -->
- Search: PostgreSQL full-text search over a search table fed by app events (`src/MyProject.Api/Features/Search`).
<!--#elif (UseMeilisearch) -->
- Search: Meilisearch, fed from a search table through an outbox (`src/MyProject.Api/Features/Search`).
<!--#endif -->
<!--#if (UseGeo) -->
- Places: PostGIS geography points through NetTopologySuite (`src/MyProject.Api/Features/Places`).
<!--#endif -->
<!--#if (UseTimeseries) -->
- Readings: a TimescaleDB hypertable, Apache-2 features only (`src/MyProject.Api/Features/Readings`).
<!--#endif -->
<!--#if (UseMarten) -->
- Documents: checklists stored as JSON documents with Marten (`src/MyProject.Api/Features/Checklists`).
<!--#endif -->
<!--#if (UseOllama) -->
- AI: Microsoft.Extensions.AI over Ollama's OpenAI-compatible API, with usage limits and costs
  recorded per call (`src/MyProject.Api/Features/Ai`).
<!--#elif (UseOpenAi) -->
- AI: Microsoft.Extensions.AI over an OpenAI-compatible API, with usage limits and costs recorded
  per call (`src/MyProject.Api/Features/Ai`).
<!--#endif -->
<!--#if (UseRag) -->
- Retrieval: note chunks embedded into pgvector by a background loop, for similar notes and
  answers grounded in the caller's notes (`src/MyProject.Api/Features/Ai/Retrieval*.cs`).
<!--#endif -->
<!--#if (UseGrpc) -->
- gRPC: the notes service from `src/MyProject.Api/Features/Grpc/notes.proto` on its own HTTP/2 port
  (8081), next to REST, with gRPC health checks.
<!--#endif -->
<!--#if (UseGraphql) -->
- GraphQL: Hot Chocolate at `/graphql` (`src/MyProject.Api/Features/GraphQL`), with paging,
  filtering and sorting over notes; the Nitro IDE in Development only.
<!--#endif -->
<!--#if (UseHelm) -->
- Kubernetes: the Helm chart in `deploy/helm/`; `scripts/kind-deploy.sh` installs it on a local kind
  cluster as CI does.
<!--#endif -->
<!--#if (UseIac) -->
- Infrastructure: OpenTofu in `deploy/tofu/` creates one Hetzner Cloud server with k3s,
  CloudNativePG and the chart.
<!--#endif -->
<!--#if (UseMedia) -->
- Media: uploaded video and audio converted by FFmpeg in Hangfire jobs into HLS, MP4 and normalised
  audio, played from storage through signed links (`src/MyProject.Api/Features/Media`).
<!--#endif -->
<!--#if (UseMonitoring) -->
- Monitoring: Prometheus scrapes `/metrics` on port 9464; the `monitoring` compose profile adds
  Grafana, Tempo, Loki and alert rules (`monitoring/`).
<!--#endif -->
<!--#if (UseAspire) -->
- Local orchestration: .NET Aspire AppHost in `src/MyProject.AppHost` (development only, never deployed).
<!--#endif -->

## Commands

Run these before you say a change is done. All must pass.

```bash
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

Integration tests and how to write them: `tests/AGENTS.md`.
<!--#if (UseDatabase) -->
Changing an entity or adding a migration: `src/MyProject.Api/Data/AGENTS.md`.
<!--#endif -->

## Scoped guidance

Some folders have an AGENTS.md of their own with the rules for that area. Read it before you change
files there; it adds to this file and never relaxes it.

<!--#if (UseCompact) -->
- `tests/AGENTS.md`: unit, integration and analyzer tests.
<!--#else -->
- `tests/AGENTS.md`: unit, integration, architecture and analyzer tests.
<!--#endif -->
<!--#if (UseDatabase) -->
- `src/MyProject.Api/Data/AGENTS.md`: entities, migrations and the migration bundle.
<!--#endif -->
<!--#if (UseModular) -->
- `src/Modules/AGENTS.md`: module boundaries and adding a module.
<!--#endif -->
<!--#if (UseHelm) -->
<!--#if (UseIac) -->
- `deploy/AGENTS.md`: the Helm chart and the OpenTofu recipe.
<!--#else -->
- `deploy/AGENTS.md`: the Helm chart.
<!--#endif -->
<!--#endif -->
<!--#if (UseMonitoring) -->
- `monitoring/AGENTS.md`: Prometheus, alerts and dashboards.
<!--#endif -->

## Workflows

Step-by-step recipes for common changes, written for this project's options. Follow the one that
fits the task instead of improvising:

- `.ai/workflows/add-feature.md`: a new feature with endpoints, storage and tests.
<!--#if (UseDatabase) -->
- `.ai/workflows/add-migration.md`: a schema change that is safe to deploy.
<!--#endif -->
- `.ai/workflows/review-change.md`: checking a change, yours or someone else's, before it merges.

## Layout and conventions

<!--#if (UseCompact) -->
- One project, feature folders: `src/MyProject.Api/Features/<Feature>/` holds that feature's
  contracts, endpoints and storage. Cross-cutting setup lives in `Infrastructure/`.
<!--#elif (UseLayered) -->
- Layered: entities in `MyProject.Domain`, contracts and ports in `MyProject.Application`, adapters
  in `MyProject.Infrastructure`, endpoints and platform setup in `MyProject.Api`. Dependencies point
  inward only; `tests/MyProject.ArchitectureTests` fails otherwise. See `docs/architecture.md`.
<!--#else -->
- Modular monolith: business code lives in modules under `src/Modules/<Module>/`, with `internal`
  types. A module never references another module or the host; it uses another module's
  `.Contracts` project only. Endpoints and platform setup stay in `MyProject.Api`.
  `tests/MyProject.ArchitectureTests` checks the boundaries. See `docs/architecture.md`.
<!--#endif -->
- Routes are versioned with Asp.Versioning (`Infrastructure/ApiVersions.cs`): map new endpoints on a
  versioned group in `Program.cs`. Add a version only for a breaking change, and map only the
  endpoints that change to it with `MapToApiVersion`; see `docs/api.md`.
- Endpoints return `TypedResults`. Errors are ProblemDetails (`TypedResults.Problem`), never plain strings.
- Validate request contracts with DataAnnotations; the built-in validation runs them, but only on
  `public` types and JSON bodies: an `internal` record and a form (multipart) body are skipped
  without a warning. Check those by hand, and prove with a test that a bad value answers 400.
- App types are `internal`. Code that a library generates or finds by reflection sees only public
  types, so request and response contracts are `public`, and services stay internal.
<!--#if (UseMessaging) -->
  So are integration events and message handlers, which Wolverine compiles code against.
<!--#endif -->
<!--#if (UseGraphql) -->
  A GraphQL type without an `ObjectType<T>` wrapper must be public too; wrap internal ones.
<!--#endif -->
- Request contracts list only the fields a client may set. Never bind an entity directly.
- Settings are typed options classes with `ValidateOnStart`. No secrets in appsettings files.
- Use the injected `TimeProvider`, not `DateTime.Now`, so tests can control time (analyzer EK0001).
  Never block on a task (EK0002) or write `async void` (EK0003); see `docs/analyzers.md`.
<!--#if (UseMessaging) -->
- Integration events are public records published through `IDbContextOutbox` in the same
  transaction as the change; change them like an API (add fields, never rename or remove).
  Handlers must be safe to run twice. A handler is a public class whose name ends in `Handler` or
  `Consumer` (Wolverine finds no other), takes `IServiceScopeFactory` and resolves internal services
  in `MessageScope.RunAsync`. A saga takes its messages alone: never add a second handler of one of
  them (`AssertNoCombinedHandlers` fails startup). See `docs/messaging.md`.
<!--#endif -->
- Repeating in-process work derives from `ScopedBackgroundLoop`; never start a raw `Task.Run` or
  timer. See `docs/background-work.md`.
<!--#if (UseJobs) -->
- Slow work a request asks for goes into a job (`IJob<TArgs>`, queued with `IJobQueue`); scheduled
  work is an `IRecurringJob`. Job arguments are records of ids and values with arrays, never
  entities or services. Every job must be safe to run twice: wrap effects that must happen once
  in `JobIdempotency.RunOnceAsync` with a key for that piece of work.
- Work that only one instance may do at a time takes an `IDistributedLock` and skips when it is held.
<!--#endif -->
<!--#if (UseDatabase) -->
- Never set `CreatedAt`, `UpdatedAt` or `DeletedAt` (or the `*By` fields) by hand, and never hard-delete
  a soft-deletable entity: `AuditableEntityInterceptor` does both on save. Seed data and imports that
  need past times save inside `RecordMetadata.AsOf(time)` instead. Mark a property that must not be
  kept in the history or exports (a secret's hash, a token) `[NotAudited]`. See `docs/database.md`.
- Queries go through EF Core. Hand-written SQL (Dapper) is only for a measured hot read path; follow
  `docs/dapper.md`, which keeps the soft-delete filter and parameters.
<!--#endif -->
<!--#if (UseTenancy) -->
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
<!--#if (UseTenantDatabases) -->
- Never pick a database by hand. A scope's `AppDbContext` talks to the main database until the
  organization is named (`TenantContext.Enter`), and to that organization's database from then on, so
  read accounts, organizations and settings before entering. Work that serves every organization
  runs in `TenantDatabases.ForEachDatabaseAsync`, once per database. A new tenant-owned table needs
  nothing more: every organization's database gets every migration.
<!--#endif -->
- Organization and account data leave through `DataExport` and go through `DataDeletion`, never by
  hand. Tenant-owned tables are exported and erased by themselves; data kept anywhere else (object
  storage, another context, rows keyed by user id) gets an `IOrganizationData` or `IAccountData`
  that exports it and erases it safely twice. Deletion is scheduled with a grace period; never
  erase in the request. See `docs/compliance.md`.
- An admin action that cannot be undone goes through `ApprovalWorkflow` with an `IApprovalAction`,
  so a second admin approves it; the requester never decides their own request.
<!--#endif -->
<!--#if (UseBilling) -->
- What a plan allows is checked in code, never by plan id: gate a feature with
  `.RequireEntitlement(PlanFeatures.X)` and take a monthly quota with `Entitlements.TryUseAsync`
  before the work (give it back with `ReleaseAsync` if the work does not happen). A limit on how many
  exist at once ("3 projects") is checked and saved inside `Entitlements.TryUseCountedAsync`, never
  by counting and comparing by hand, so two requests cannot both take the last place. Add new names to
  `PlanFeatures` or `Meters` first. Never write a subscription's plan or status from a client request:
  only the provider's verified webhook or a platform admin changes them. See `docs/billing.md`.
<!--#endif -->
<!--#if (UseStorage) -->
- Files go through `FileProcessor`, whatever the route, and live in storage under `ObjectKeys`
  built from the file id. Never build a storage key from client input, never trust a client's
  content type (`FileSignatures` decides) and serve files as attachments only. See `docs/files.md`.
<!--#endif -->
<!--#if (UseMedia) -->
- FFmpeg runs only through `FfmpegRunner` with arguments from `FfmpegArguments`: an argument list,
  never a shell string, every input behind `InputGuards` (file protocol and container allowlist),
  a time limit and a per-job temp folder. Probe and check limits (`MediaProbe.Refusal`) before any
  conversion. Never pass a client's file name, URL or option to FFmpeg. See `docs/media.md`.
<!--#endif -->
<!--#if (UseSearch) -->
- Search reads only the search table, never the notes table. Something new becomes searchable
  through a `SearchKinds` value and a case in `SearchIndexer`, which reacts to `AppEvents`; code
  that changes notes outside the endpoints must publish the same events. Search queries always
  filter by owner and organization. See `docs/search.md`.
<!--#endif -->
<!--#if (UseGeo) -->
- Points are longitude (X) then latitude (Y) in SRID 4326: build them with `PlaceEndpoints.PointAt`,
  never by hand. Distances use `geography`, so they are metres. See `docs/geospatial.md`.
<!--#endif -->
<!--#if (UseTimeseries) -->
- Readings are only inserted and dropped by chunk, never updated or deleted row by row. Every
  readings query has a time range. Hand-written SQL on readings passes values as parameters and
  names the organization itself where there is one, because it skips the tenant filter. See
  `docs/time-series.md`.
  A new time-series table is made a hypertable in its migration with
  `migrationBuilder.CreateHypertable`, never with hand-written SQL.
  Charts read through `SeriesPlan.For` and `SeriesReader`, which pick the raw, minute or hour table.
  The minute and hour tables are written only by `ReadingRollup`; readings written around
  `POST /v1/readings` call `ReadingRollup.RewindAsync` so their summaries are made again.
<!--#endif -->
<!--#if (UseMarten) -->
- Use Marten documents only for data read and written whole, with no relations; everything else
  stays in EF Core tables. Get sessions from DI (`IDocumentSession`, `IQuerySession`), which are
  opened for the caller's organization where there is one; never open one with another tenant id.
  See `docs/document-store.md`.
<!--#endif -->
<!--#if (UseAi) -->
- Call models only through the injected `IChatClient` (and `IEmbeddingGenerator`), never a
  provider's SDK: the pipeline checks the limits and records usage and cost for every call. Name a
  new kind of call in `AiOperations` and set it on `AiCaller`; background work names its owner with
  `AiCaller.Use`. Answer `AiLimitExceededException` and provider failures through `AiProblems`.
- Text from users goes to the model fenced with `Prompts.Data`, after the app's instructions, and
  callers never send system messages. Treat model output as untrusted text: never execute it, never
  give the model tools or data the caller may not use. See `docs/ai.md`.
<!--#endif -->
<!--#if (UseRag) -->
- Retrieval reads only the retrieval tables, fed by `RetrievalIndexer` from `AppEvents`; embedding
  runs in `RetrievalIndexLoop`, never in a request. Every retrieval query filters by owner and
  organization. Embeddings have `RetrievalDbContext.Dimensions` numbers; changing the embedding
  model needs a migration if that changes, and a rebuild of the index either way.
<!--#endif -->
<!--#if (UseNotes) -->
- Every write of a note goes through `NoteService` (`Features/Notes`), whatever the API style:
  it checks limits and ownership, and removes cache entries and publishes events and messages.
  Endpoints only turn its `NoteResult` into their protocol's answer.
<!--#else -->
- The project started without a sample feature. Give each feature a service that every write goes
  through (limits, ownership, cache entries, events), and keep endpoints to turning its result
  into an answer. `.ai/workflows/add-feature.md` lists what each new feature needs, and
  `docs/add-a-feature.md` shows the code.
<!--#endif -->
<!--#if (UseGrpc) -->
- `notes.proto` is a public contract: add fields with new numbers, never renumber or reuse one
  (mark removed ones `reserved`), and put a breaking change in a new package (`notes.v2`). Map
  outcomes to gRPC status codes as `NotesGrpcService` does. See `docs/grpc.md`.
<!--#endif -->
<!--#if (UseGraphql) -->
- GraphQL types bind their fields explicitly (`NoteTypes.cs`): add a field there on purpose, never
  expose an entity wholesale. Resolvers are instance methods on internal classes wrapped by an
  `ObjectType<T>`; errors are `GraphQLException`s with a code from `NoteErrorCodes`. List queries
  return an `IQueryable` filtered by owner before paging. See `docs/graphql.md`.
<!--#endif -->
<!--#if (UseDocuments) -->
- Exports go through `Spreadsheets` so formula cells are defused; PDFs through `PdfReports`.
  Check a document library's licence before adding or upgrading it. See `docs/documents.md`.
<!--#endif -->
- Call other services only through a client registered with `AddOutboundClient`, naming the hosts
  it may call. Never `new HttpClient()`, and never follow redirects. See `docs/outbound-http.md`.
<!--#if (UseRealtime || UseWebhooks) -->
- Publish changes with `AppEvents.PublishAsync` after saving, with a type from `AppEventTypes`;
  real-time clients and webhook subscribers both get it from there.
<!--#if (UseMessaging) -->
  Where the change is saved through `IDbContextOutbox`, pass the outbox
  (`AppEvents.PublishAsync(outbox, event)` before `SaveChangesAndFlushMessagesAsync`), so the event
  commits with the change and survives a crash.
<!--#endif -->
<!--#endif -->
<!--#if (UseRealtime) -->
<!--#if (UseAuth) -->
- A real-time event goes to the audience its `AppEvent` names (a user, an organization, a
  permission) and to everyone when it names none: never leave them empty for data that only some
  may see. Listeners are checked when they connect, so events carry ids and summaries, and clients
  load details through the API. See `docs/realtime.md`.
<!--#endif -->
<!--#endif -->
<!--#if (UseWeb) -->
- The web app lives in `web/` (Vite, TypeScript) and builds into the API's `wwwroot` (ignored by
  git). It calls the API with relative paths from the same origin. Every path under `/v{n}`,
  `/health` and `/openapi` stays the API's (`SecurityHeaders.IsApi`): never let the page fallback
  answer an API path. Loosen the page's Content-Security-Policy one directive at a time. See
  `docs/web.md`.
<!--#endif -->
<!--#if (UseNotifications) -->
- Notify users through `INotifier` with a type from `NotificationTypes`. Never call a push or SMS
  provider directly. See `docs/notifications.md`.
<!--#endif -->
<!--#if (UseWebhooks) -->
- Incoming webhooks are handled by an `IIncomingWebhookHandler` registered for their source, in the
  background, and must be safe to run twice. Never skip the signature check. See `docs/webhooks.md`.
<!--#endif -->
<!--#if (UseSmtp) -->
- Send email by rendering a message with `EmailLayout` (through `EmailTemplates` for account email,
  or a templates class of the feature's own) and passing it to `IEmailTransport`. Never build HTML
  by hand from user input.
<!--#endif -->
<!--#if (UseCache) -->
- Read through `HybridCache` only where a slightly old value is fine, never before a write or a
  decision. Build keys from ids, remove the entry after every save that changes it, and check access
  on the cached value. Output caching is for same-for-everyone responses only. See `docs/caching.md`.
<!--#endif -->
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
<!--#if (UseAuth) -->

## Security rules

- Every endpoint that touches user data requires authorization.
- The few anonymous endpoints (a public form, a secret link, a payment page) follow
  `docs/public-access.md`: `RateLimitPolicies.PublicForm`, links made and checked by `SecretLinks`
  (stored hashed), and 404 for an unknown or malformed link, never 403.
<!--#if (UseIdentity) -->
- Cookie sessions are checked for an antiforgery token on every unsafe request
  (`BrowserSessions.UseBrowserSessionAntiforgery`). Do not add endpoints that bypass it.
- An endpoint that changes how an account signs in or that hands out a lasting credential (email,
  two-factor, passkeys, linked logins, API keys, deleting the account) gets `.RequireRecentSignIn()`.
  Every sign-in goes through `AppSignInManager` and every credential change through `AppUserManager`,
  which keep sessions and the security log right: never sign in or write credentials around them.
  Log security events through `SecurityLog`, never with a user's email. See `docs/account-security.md`.
- Who may make an account is `SignUp:Mode` (`SignUpPolicy`), for registration and a first external
  sign-in alike; admins add people with `POST /v1/admin/users`. Never create accounts around them.
<!--#endif -->
- Guard admin endpoints with `.RequirePermission(Permissions.X)`, never with role names. Roles map
  to permissions in `Features/Auth/Permissions.cs`; add a permission there for a new admin action.
<!--#if (UseNotes) -->
- Endpoints an API key may call use a user-or-key policy (`services.AddUserOrKeyPolicy(name, scope)`,
  see `AddNotes`) with a scope from `ApiKeyScopes`.
<!--#else -->
- Endpoints an API key may call use a user-or-key policy (`services.AddUserOrKeyPolicy(name, scope)`)
  with a scope you add to `ApiKeyScopes`.
<!--#endif --> Everything else stays user-only, so keys never
  manage keys or reach admin endpoints. Shared data guarded by a permission takes keys only with
  `AddUserOrKeyPolicy(name, scope, permission)`, which a key passes only when its owner holds the
  permission. Never write "the user has the permission, or the key has the scope": anyone can make a key.
<!--#if (UseNotes) -->
- Check ownership with the resource policy (`NotePolicies.Owner` is the example) and answer 404,
  not 403, for another user's resource.
<!--#else -->
- Check ownership with a resource policy (an `AuthorizationHandler` for the entity) and answer 404,
  not 403, for another user's resource.
<!--#endif -->
- Add an integration test proving one user cannot read or change another user's data.
<!--#if (UseTenancy) -->
- Add an integration test proving one organization cannot read or change another's data, with the
  same user in both (a `TenantIsolationTests` class). Another organization's organization
  endpoints answer 404, and so does another organization's resource. Naming an organization the
  caller is not a member of in `X-Organization-Id` answers 403 ("Not a member"), before any endpoint runs.
<!--#endif -->
<!--#if (UseImpersonation) -->
- Support sessions (`Features/Auth/Impersonation.cs`) act as a user. Mark every endpoint that changes
  credentials, contact channels or who may get in, or that exports or deletes data, with
  `.NotWhileImpersonating()`, and never let a session start another one or change `AllowSupportAccess`.
<!--#endif -->
<!--#if (UseExternal) -->
- Link a provider's login to an existing account only when the provider verified the email
  (`ExternalAuthEndpoints`). Never relax this rule; `ExternalSignInTests` guards it.
<!--#endif -->
<!--#endif -->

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
