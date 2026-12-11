# Ekin

**Plant a production-ready .NET service.**

Ekin is a set of `dotnet new` templates for .NET 10, and `ek`, a tool that generates projects from
them and keeps those projects up to date. *Ekin* is Turkish for "a sown field", and *ek* means
"sow!": the template is the seed you plant with `ek new`, and `ek update` tends the field each
season.

There is one template today: **`ek-api`**, a hardened ASP.NET Core HTTP API that fixes the
security, testing and secrets gaps that come up again and again in project reviews.

```bash
dotnet new install Ekin.Templates
dotnet new ek-api -n RideSense --auth identity --db postgres --agents claude
```

Or with the tool, which asks what you need, offers presets and rejects unsupported combinations:

```bash
dotnet tool install --global Ekin
ek new RideSense --preset saas-api
ek update        # later, inside the project: merge a newer template version's changes
```

Before 0.17 the packages were called `Erkmangelis.Templates` and `Erkmangelis.Ek`. Projects made
with them update across the rename with `ek update`; see
[Moving from the Erkmangelis packages](docs/cli.md#moving-from-the-erkmangelis-packages).

New here? Follow [docs/getting-started.md](docs/getting-started.md). The tool: [docs/cli.md](docs/cli.md).

| To | Read |
| --- | --- |
| See every feature and where it lives | [docs/catalogue.md](docs/catalogue.md) |
| Find the guide for an option | [docs/modules.md](docs/modules.md) |
| Update a generated project | [docs/upgrading.md](docs/upgrading.md) |
| Bring an existing project up to the baseline | [docs/adoption.md](docs/adoption.md) |
| Understand a design decision | [docs/decisions](docs/decisions/README.md) |
| Learn why it is built this way, release by release | [docs/learning](docs/learning/README.md) |
| Work on Ekin itself | [docs/conventions.md](docs/conventions.md) |

## Options

| Option | Values | Default | Adds |
| --- | --- | --- | --- |
| `--architecture` | `compact`, `layered`, `modular` | `compact` | How the code is split. `compact`: one API project with a folder per feature. `layered`: Domain, Application and Infrastructure projects around the Api host, dependencies pointing inward. `modular`: a modular monolith, with a SharedKernel and modules under `src/Modules/` whose types are internal. Both add architecture tests that fail when a project uses one it must not. |
| `--auth` | `none`, `identity`, `external`, `oidc` | `none` | `identity`: ASP.NET Core Identity accounts with bearer tokens or same-site cookie sessions with antiforgery, lockout, email confirmation and reset, authenticator-app MFA, passkeys. `external`: the same accounts plus Google, Apple and Microsoft sign-in, linked only on a provider-verified email. `oidc`: no local accounts; the API trusts access tokens from one OpenID Connect provider, with a development Keycloak and an enterprise SSO (SAML) recipe. Every mode adds roles and permissions, admin endpoints, hashed and scoped API keys, user profiles and an owner-only policy on the example feature, and turns PostgreSQL on when `--db` is `none`. |
| `--db` | `none`, `postgres`, `sqlserver`, `sqlite` | `none` | EF Core with migrations, record metadata, soft delete, audit history, a migration bundle, compose and a backup script. `postgres`: PostgreSQL 18 through Npgsql. `sqlserver`: SQL Server 2022 (Express by default; you accept its licence in `.env`; amd64 only). `sqlite`: one file on a volume, no database server. PostgreSQL and SQL Server tests use Testcontainers. A Dapper recipe covers hand-written SQL for hot read paths. |
| `--email` | `none`, `smtp` | `none` | Templated confirmation and reset emails through SMTP (MailKit), Mailpit for local testing. With `none`, emails are only logged, in development. |
| `--jobs` | `none`, `hosted`, `hangfire` | `none` | Background jobs: queued jobs (`IJob<TArgs>` through `IJobQueue`) and cron-scheduled recurring jobs, bounded retries with backoff, failed-job listing and requeue for admins, idempotent job effects (`JobIdempotency`) and distributed locks (PostgreSQL advisory locks, SQL Server app locks, lock files with SQLite). `hosted`: an in-process queue and cron schedules on hosted services; queued jobs are lost on restart. `hangfire`: Hangfire (LGPL-3.0) storing jobs in the database, so they survive restarts, with a dashboard behind the `jobs.manage` permission; turns PostgreSQL on when `--db` is `none`. Every choice has the scoped background loop for housekeeping. |
| `--storage` | `none`, `s3` | `none` | Private files on any S3-compatible storage (RustFS in compose, Cloudflare R2 or Amazon S3 in production): uploads through the API, signed upload and download links, and resumable tus uploads; size limits, type checks by file signature, optional ClamAV scanning, SHA-256, WebP thumbnails (SkiaSharp), owner-only access and a cleanup loop for temporary, unfinished, refused and orphaned files. Turns PostgreSQL on when `--db` is `none`. |
| `--documents` | `false`, `true` | `false` | CSV and Excel export and import of notes (MiniExcel, Apache-2.0) with formula cells defused, and a PDF report (PdfPig, Apache-2.0, with an embedded Liberation Sans font). |
| `--realtime` | `false`, `true` | `false` | Changes pushed to connected clients over SignalR (`/v1/realtime/hub`), server-sent events (`/v1/realtime/events`) and raw WebSockets (`/v1/realtime/ws`, JSON frames with a version handshake), per user with `--auth`, with an origin check against cross-site WebSocket hijacking and a bounded queue per connection. |
| `--notifications` | `false`, `true` | `false` | An in-app inbox with read status, per-user channel preferences, and delivery in the background by email (with `--email smtp`), mobile push (Firebase Cloud Messaging and Apple Push Notification service, called over HTTP) and SMS (Twilio), with retries and dead-device cleanup. Means local accounts when `--auth` is `none`. |
| `--webhooks` | `false`, `true` | `false` | Standard Webhooks in both directions: incoming with signature and timestamp checks, duplicate detection and queued handlers; outgoing subscriptions to API events with signed deliveries, retries, a delivery log and SSRF-safe sending. Turns PostgreSQL on when `--db` is `none`. |
| `--messaging` | `none`, `rabbitmq` | `none` | Integration events over RabbitMQ with Wolverine (MIT): a transactional outbox and a duplicate-dropping inbox in the app's database, durable scheduled messages and a saga for long-running work, RabbitMQ in compose, Aspire and tests. Turns PostgreSQL on when `--db` is `none`. |
| `--tenancy` | `none`, `shared`, `database` | `none` | Organizations with owners, admins and members, email-bound invitations, per-organization settings (language, time zone, support access) and a personal organization per user: every tenant-owned row carries its organization, an EF Core query filter keeps the others out (and sees nothing when no organization is named), and the cache, jobs, files and idempotency keys are kept apart too. Requests pick an organization with the `X-Organization-Id` header. `shared` keeps every organization in one database; `database` gives each organization people create a database of its own, made, migrated and routed to by the app (not with `--messaging`). With Identity, platform admins can open short-lived, audited support sessions as a user. Means `--auth identity` when `--auth` is `none`. |
| `--billing` | `none`, `plans`, `stripe`, `iyzico` | `none` | Plans for organizations, from configuration: the features each includes and its limits, monthly usage counters that cannot be overrun by requests at once, and a 402 answer with the reason when a plan does not allow something. `plans` lets platform admins assign them; `stripe` adds Stripe Checkout, the customer portal and signed webhooks; `iyzico` adds iyzico's subscription checkout form (Turkish cards and lira) and signed notifications. Webhooks re-read the subscription from the provider, so their order does not matter. Means `--tenancy shared` when `--tenancy` is `none`. |
| `--fulltext` | `none`, `postgres`, `meilisearch` | `none` | Full-text search over notes at `GET /v1/notes/search`, with ranked hits and highlighted snippets, kept up to date by the app's events and rebuilt by admins. `postgres`: PostgreSQL's own full-text search (a weighted `tsvector` column with a GIN index, `websearch_to_tsquery`, `ts_rank`, `ts_headline`), nothing else to run; needs `--db postgres`. `meilisearch`: Meilisearch Community Edition (MIT) over plain HTTP, with typo tolerance and prefix search, fed through an outbox with retries and reindexed without downtime by swapping indexes; works with every database. Turns PostgreSQL on when `--db` is `none`. |
| `--geo` | `false`, `true` | `false` | Places on the map with PostGIS through NetTopologySuite: a `geography` point column with a GiST index, nearby search in metres nearest first, and the places inside a map area as GeoJSON. Needs `--db postgres`. |
| `--timeseries` | `false`, `true` | `false` | Sensor readings in a TimescaleDB hypertable (Apache-2 features only): batch ingestion that skips repeats, raw ranges, `time_bucket` averages, minimums and maximums, each sensor's latest reading, and retention that drops whole chunks. Needs `--db postgres`. |
| `--docstore` | `none`, `marten` | `none` | Checklists stored as JSON documents in PostgreSQL with Marten (MIT): nested items and tags with no migration for their shape, LINQ queries into the JSON with a GIN index, optimistic concurrency, and one tenant per organization with `--tenancy`. Needs `--db postgres`. |
| `--ai` | `none`, `openai`, `ollama` | `none` | Chat (`POST /v1/ai/chat`), streamed answers as server-sent events and note summaries through Microsoft.Extensions.AI (MIT), with OpenTelemetry. Every call's tokens and cost are recorded, and limits per user per day, per organization per month and an app-wide monthly budget answer 429 before a call is made. `openai`: an OpenAI-compatible API (OpenAI, Azure OpenAI and others) with a key. `ollama`: open models (phi4-mini) in Ollama (MIT) in compose and Aspire, nothing leaves the machine. Turns PostgreSQL on when `--db` is `none`. |
| `--rag` | `false`, `true` | `false` | Retrieval over the caller's own notes with pgvector: notes are cut into chunks and embedded by a background loop fed by the app's events, stored in a `vector(768)` column with an HNSW index; similar notes (`GET /v1/notes/similar`) and answers with numbered sources (`POST /v1/ai/ask`). Means `--ai ollama` when `--ai` is `none`; needs `--db postgres`. |
| `--grpc` | `false`, `true` | `false` | A gRPC service for the notes next to REST (Grpc.AspNetCore, Apache-2.0): `notes.proto` with create, get, update and delete with optimistic concurrency, a paged list and a server-streamed export, on its own HTTP/2 port (8081), with gRPC health checks tied to readiness, reflection in development and integration tests through the generated client. |
| `--graphql` | `false`, `true` | `false` | A GraphQL API for the notes with Hot Chocolate 16 (MIT; its Nitro IDE package is under the ChilliCream License and only served in development): cursor paging, filtering, sorting and projections over the notes table, a DataLoader, mutations through the same service as REST, error codes, a depth limit and introspection only in development. Turns PostgreSQL on when `--db` is `none`. |
| `--cache` | `none`, `memory`, `redis` | `none` | HybridCache (MIT) for values, with stampede protection and tags, plus output caching for same-for-everyone responses; the notes read path is the example, with removal after every save. `memory`: each instance's memory. `redis`: Redis as a shared second level (Valkey 9 in compose, Aspire and tests), with a readiness check. |
| `--monitoring` | `false`, `true` | `false` | A `monitoring` compose profile: an OpenTelemetry Collector, Prometheus scraping `/metrics` on a separate port, Alertmanager with four tested alert rules, Tempo for traces, Loki for logs and Grafana with the data sources and an API dashboard provisioned. |
| `--worker` | `false`, `true` | `false` | A worker project and image that runs the jobs while the API only queues them. Means `--jobs hangfire`. |
| `--aspire` | `false`, `true` | `false` | A .NET Aspire AppHost (MIT) that starts the database, the API and the worker for local development, with the Aspire dashboard. |
| `--helm` | `false`, `true` | `false` | A Helm chart for Kubernetes: the API, the worker, migrations as a Job before each install and upgrade, Service, Ingress (with a gRPC host), autoscaling, a disruption budget, a NetworkPolicy, a ServiceMonitor and `helm test`, all pods under the restricted security standard. `scripts/kind-deploy.sh` and a CI job install it on a throwaway kind cluster; the Container workflow publishes it to GHCR. Not with `--db sqlite`. |
| `--iac` | `none`, `hetzner` | `none` | An OpenTofu (MPL-2.0) recipe that creates one Hetzner Cloud server with a firewall and a volume, and on first boot k3s, PostgreSQL through CloudNativePG and the app's chart with Let's Encrypt certificates. Means `--helm`; needs `--db postgres` (set for you when `--db` is `none`). |
| `--agents` | `none`, `shared`, `claude`, `copilot`, `all` | `shared` | Guidance for AI coding agents, written for the chosen options: a root `AGENTS.md` and one per area (tests, data, modules, deploy, monitoring), workflow recipes in `.ai/workflows/`, a task handoff folder `.ai/tasks/`, and a unit test that fails when the guidance names a path that does not exist. `claude` adds a `CLAUDE.md` that imports `AGENTS.md`; `copilot` adds `.github/copilot-instructions.md` and path-scoped `.github/instructions/`; `all` adds both. |

Every `--auth` mode but `none`, `--jobs hangfire`, `--storage s3`, `--notifications`, `--webhooks` and `--messaging rabbitmq` need a
database, so with `--db none` they generate the PostgreSQL output, as do `--fulltext`, `--geo`, `--timeseries`, `--docstore`, `--ai` and `--rag` (all but
`--fulltext meilisearch` and `--ai` need PostgreSQL itself, and `ek` turns `--db` to `postgres` for them); `--rag` means `--ai ollama` when `--ai` is `none`; `--notifications` and `--tenancy shared|database` mean `--auth identity`
when `--auth` is `none`; `--worker` means `--jobs hangfire`; `--tenancy database` means `--messaging none`; `--billing` means `--tenancy shared` when `--tenancy` is `none`; `--graphql` needs a database (PostgreSQL when `--db` is `none`); `--iac hetzner` means `--helm` and `--db postgres`, and `--helm` doesn't go with `--db sqlite`. Every project gets outbound HTTP clients with
timeouts, retries, a circuit breaker and a host allowlist (Microsoft.Extensions.Http.Resilience), and the template's own
Roslyn analyzers (EK0001 time from `TimeProvider`, EK0002 no blocking on tasks, EK0003 no `async void`). These rules live in
[catalog/modules.json](catalog/modules.json): `ek` applies them and rejects a combination that
breaks one, with the reason. Presets (`minimal`, `saas-api`, `api-worker` alias `ek-worker`,
`sso-api`, `single-box`, `realtime`, `service`, `telemetry`, `assistant`) live in [catalog/presets.json](catalog/presets.json).

## Supported means tested

Every combination the catalog's rules accept is supported, and CI tests a set chosen from the
catalog by `ek matrix`: every preset, plus combinations that cover every pair of option values that
can occur together (43 in all, instead of the tens of millions of possible combinations). For each, CI runs
the acceptance test ([scripts/acceptance.sh](scripts/acceptance.sh)):

1. generates the project outside the source tree from the packed `.nupkg`,
2. checks that no template markers and nothing from unselected options are left behind,
3. restores, builds with warnings as errors and runs the format check,
4. runs all generated tests, including ownership, forbidden-access, mass-assignment, API key scope,
   no-secrets-in-logs and (with `--auth external`) unverified-email takeover tests,
5. checks that a deliberate style violation fails the build,
6. starts it with `docker compose` and expects 200 from `/health/ready`, and with `--email smtp` and
   local accounts, that registering sends a confirmation email to the bundled Mailpit, and with
   `--jobs` (or `--worker`) and no sign-in, that a background job imports notes in the containers,
   and with `--storage s3` and no sign-in, that a file uploads to the bundled storage and downloads
   again through the API and a signed link, and without sign-in, that search finds a new note, a
   place is found nearby, a repeated reading is stored once and a checklist is found by its tag,
7. with compose, also scans the history for secrets (gitleaks), runs the k6 load test against the
   containers, and with `--monitoring` checks that Grafana shows the API's metrics, traces and logs.

It also fails on any package with a known vulnerability.

A `kubernetes` job installs the Helm chart on a throwaway kind cluster with the generated
`scripts/kind-deploy.sh` and runs `helm test`, for the `saas-api` preset with gRPC, GraphQL and the
Hetzner recipe (whose OpenTofu code it formats and validates) and for SQL Server with a worker and
RabbitMQ.

CI also generates projects with every released minor version from 0.1.0 on, commits a file of
the team's own, runs `ek update` to the current version and runs the same acceptance test on the
result, and builds the API and worker images for amd64 and arm64.

Snapshot tests ([tests/Ekin.Templates.Tests](tests/Ekin.Templates.Tests)) pin the
generated files for each combination, so every change to the output shows up in review. Tool tests
([tests/Ekin.Cli.Tests](tests/Ekin.Cli.Tests)) check the catalog against the template's
symbols, that `ek new` and plain `dotnet new` give identical output for every preset, and the update
merge. `--agents` only adds or removes agent guidance files, which a snapshot test checks.

## What every generated API has

- .NET 10 LTS pinned in `global.json`, central package versions, recommended analyzers and naming rules enforced in the build
- Typed options validated on start; secrets only in user secrets or environment variables
- ProblemDetails for every error, with a trace id; built-in validation
- OpenAPI with the Scalar UI (Development by default), `/v1` routes, paging
- Per-caller rate limiting, CORS and forwarded headers from settings, HTTPS redirect, HSTS, security headers
- JSON logs with trace ids, OpenTelemetry traces and metrics (OTLP), live and ready health checks
- Problem responses in the caller's language (English and Turkish resources, `Accept-Language`)
- Feature flags from configuration (Microsoft.FeatureManagement, MIT), with targeting when there is sign-in
- `TimeProvider`, graceful shutdown
- Unit and integration tests (xUnit v3, `WebApplicationFactory`)
- A multi-arch Docker image (amd64 and arm64), Docker Compose, and a Raspberry Pi or VPS recipe with HTTPS through a Cloudflare Tunnel
- CI with a k6 load test against the container, container publishing with signed provenance, and Dependabot
- Security scanning: vulnerable packages, secrets in the history (gitleaks) and CodeQL

No default dependency needs a commercial licence: no MediatR, no AutoMapper, no Hangfire Pro.

## Working on the template

```bash
dotnet test tests/Ekin.Templates.Tests        # snapshot tests
dotnet test tests/Ekin.Cli.Tests               # tool tests
dotnet run --project src/Ekin.Cli -- new       # the tool, from source
scripts/acceptance.sh --auth identity --db postgres --email smtp --jobs hangfire --worker true --agents claude --compose
```

Template sources live in [templates/ek-api](templates/ek-api). Conditional code uses the template
engine's `#if (UsePostgres)`-style symbols defined in
[template.json](templates/ek-api/.template.config/template.json). After an intended change to the
output, run the snapshot tests and accept the new output with `scripts/accept-snapshots.sh`, then review the snapshot diff.

Migrations ship pre-generated in `templates/ek-api/.migrations`, one set per sign-in mode. After a
change to the EF model, run `scripts/add-migration.sh <Name>` to add a migration to every set from
the current template; running it again with the newest migration's name replaces that migration.

A new option also needs an entry in [catalog/modules.json](catalog/modules.json), a line in the
template's `template-origin.json` and a regenerated [spec schema](schemas/ek-spec.schema.json); the
tool tests say which one is missing. See [docs/cli.md](docs/cli.md#maintainers).

Releases: push a `v*` tag. The release workflow packs the template and the `ek` tool, attests their
build provenance and attaches both `.nupkg` files to a GitHub release; from 1.0 it then publishes
them to nuget.org through Trusted Publishing once a maintainer approves the run. See
[CHANGELOG.md](CHANGELOG.md) and [docs/conventions.md](docs/conventions.md).

Security baseline: [docs/asvs-l1.md](docs/asvs-l1.md) and [docs/asvs-l2.md](docs/asvs-l2.md) map
OWASP ASVS Levels 1 and 2 to what the template covers, what each project still owns, and the Level 2
gaps that remain. Report vulnerabilities privately: [SECURITY.md](SECURITY.md). The repository's
supply-chain practices are scored weekly by [OpenSSF Scorecard](https://scorecard.dev/viewer/?uri=github.com/erkmangelis/dotNET-Template).

## Licence

[MIT](LICENSE): use Ekin and the projects it generates for anything, including closed-source and
commercial work.
