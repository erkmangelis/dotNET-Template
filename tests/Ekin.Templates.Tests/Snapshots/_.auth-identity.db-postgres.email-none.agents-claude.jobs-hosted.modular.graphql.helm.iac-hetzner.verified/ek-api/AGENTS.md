# AGENTS.md

Guidance for AI coding agents working in this repository. Humans: see README.md.

## Project

Acme.Notes is an ASP.NET Core HTTP API on .NET 10 (minimal APIs), generated from the `ek-api`
template with these options:
- Authentication: ASP.NET Core Identity API endpoints with bearer tokens under `/v1/auth`.
- Database: PostgreSQL 18 through EF Core and Npgsql (`src/Acme.Notes.Api/Data`).
- Jobs: an in-process queue and cron schedules on hosted services (`src/Acme.Notes.Api/Infrastructure/Jobs`).
- GraphQL: Hot Chocolate at `/graphql` (`src/Acme.Notes.Api/Features/GraphQL`), with paging,
  filtering and sorting over notes; the Nitro IDE in Development only.
- Kubernetes: the Helm chart in `deploy/helm/`; `scripts/kind-deploy.sh` installs it on a local kind
  cluster as CI does.
- Infrastructure: OpenTofu in `deploy/tofu/` creates one Hetzner Cloud server with k3s,
  CloudNativePG and the chart.

## Commands

Run these before you say a change is done. All must pass.

```bash
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

Integration tests need Docker (Testcontainers starts PostgreSQL).

After changing an entity or its configuration, add a migration:
`dotnet tool restore && dotnet ef migrations add <Name> --project src/Acme.Notes.Api --context AppDbContext --output-dir Data/Migrations`.
Never edit a migration that has been merged.

## Layout and conventions

- Modular monolith: business code lives in modules under `src/Modules/<Module>/`, with `internal`
  types. A module never references another module or the host; it uses another module's
  `.Contracts` project only. Endpoints and platform setup stay in `Acme.Notes.Api`.
  `tests/Acme.Notes.ArchitectureTests` checks the boundaries. See `docs/architecture.md`.
- Routes are versioned with Asp.Versioning (`Infrastructure/ApiVersions.cs`): map new endpoints on a
  versioned group in `Program.cs`. Add a version only for a breaking change, and map only the
  endpoints that change to it with `MapToApiVersion`; see `docs/api.md`.
- Endpoints return `TypedResults`. Errors are ProblemDetails (`TypedResults.Problem`), never plain strings.
- Validate request contracts with DataAnnotations; the built-in validation runs them.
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
  a soft-deletable entity: `AuditableEntityInterceptor` does both on save. See `docs/database.md`.
- Queries go through EF Core. Hand-written SQL (Dapper) is only for a measured hot read path; follow
  `docs/dapper.md`, which keeps the soft-delete filter and parameters.
- Every write of a note goes through `NoteService` (`Features/Notes`), whatever the API style:
  it checks limits and ownership, and removes cache entries and publishes events and messages.
  Endpoints only turn its `NoteResult` into their protocol's answer.
- GraphQL types bind their fields explicitly (`NoteTypes.cs`): add a field there on purpose, never
  expose an entity wholesale. Resolvers are instance methods on internal classes wrapped by an
  `ObjectType<T>`; errors are `GraphQLException`s with a code from `NoteErrorCodes`. List queries
  return an `IQueryable` filtered by owner before paging. See `docs/graphql.md`.
- The chart never holds secrets: settings come from the Secret named in `existingSecret`. A new
  setting the app needs in production goes in the `values.yaml` comment that lists the Secret's
  keys. Pods stay restricted (non-root, read-only root filesystem); a folder the app writes to
  needs an `emptyDir` in the deployment. Run `helm lint --strict` after changing the chart.
- Call other services only through a client registered with `AddOutboundClient`, naming the hosts
  it may call. Never `new HttpClient()`, and never follow redirects. See `docs/outbound-http.md`.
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
- Cookie sessions are checked for an antiforgery token on every unsafe request
  (`BrowserSessions.UseBrowserSessionAntiforgery`). Do not add endpoints that bypass it.
- Guard admin endpoints with `.RequirePermission(Permissions.X)`, never with role names. Roles map
  to permissions in `Features/Auth/Permissions.cs`; add a permission there for a new admin action.
- Endpoints an API key may call use a user-or-key policy (`services.AddUserOrKeyPolicy(name, scope)`,
  see `AddNotes`) with a scope from `ApiKeyScopes`. Everything else stays user-only, so keys never
  manage keys or reach admin endpoints.
- Check ownership with the resource policy (`NotePolicies.Owner` is the example) and answer 404,
  not 403, for another user's resource.
- Add an integration test proving one user cannot read or change another user's data.

## Tests

- Unit tests: `tests/Acme.Notes.Api.UnitTests`, for logic without HTTP.
- Integration tests: `tests/Acme.Notes.Api.IntegrationTests`, through `ApiFactory`, one running API
  per test run. Make test data unique (`Guid.NewGuid()`), because tests share it.
