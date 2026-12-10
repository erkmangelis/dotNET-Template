# R11c, API styles and deployment (0.16.0): why gRPC and GraphQL share one write path, why the chart holds no secrets, and why one server is enough to start

Until now a generated project had one way in (REST over HTTP/1.1 and HTTP/2) and one way out to
production (Docker Compose on a single machine behind a tunnel). Both are the right defaults, and
both stop fitting at some point:

- **Other services** in a larger system want a typed, versioned contract and streaming, not JSON
  they parse by hand. That is gRPC.
- **Rich clients** (a web app with many screens, a mobile app on a slow network) want to ask for
  exactly the fields a screen shows, and several things in one round trip. That is GraphQL.
- **Teams with a cluster** want the app as a Helm chart, not a compose file.
- **Teams without one** still want production to be created by code they can review and repeat,
  not by clicking in a cloud console.

This release, 0.16.0, the last of R11's three parts, adds one option for each, with tests, CI and a
guide in the generated project:

- `--grpc` (`docs/grpc.md`), `--graphql` (`docs/graphql.md`),
- `--helm` (`docs/kubernetes.md`), `--iac none|hetzner` (`docs/infrastructure.md`).

The idea that runs through it: **a new door must not be a new set of rules.** A note created over
gRPC or GraphQL must be checked, limited, cached, audited and announced exactly as one created over
REST; a pod in Kubernetes must be as locked down as the container in compose. The code for each
new style is only translation.

## Contents

1. [One write path: NoteService](#1-one-write-path-noteservice)
2. [gRPC with Grpc.AspNetCore, contract first](#2-grpc-with-grpcaspnetcore-contract-first)
3. [A port of its own for gRPC](#3-a-port-of-its-own-for-grpc)
4. [Outcomes to gRPC status codes, and gRPC health](#4-outcomes-to-grpc-status-codes-and-grpc-health)
5. [Hot Chocolate, and its licence catch](#5-hot-chocolate-and-its-licence-catch)
6. [Fields bound one by one](#6-fields-bound-one-by-one)
7. [Queries as IQueryable, one DbContext, serial resolvers](#7-queries-as-iqueryable-one-dbcontext-serial-resolvers)
8. [Guarding a GraphQL endpoint](#8-guarding-a-graphql-endpoint)
9. [No GraphQL subscriptions](#9-no-graphql-subscriptions)
10. [Helm, not Kustomize or raw manifests](#10-helm-not-kustomize-or-raw-manifests)
11. [The chart runs the app, not the database](#11-the-chart-runs-the-app-not-the-database)
12. [Migrations as a hook Job](#12-migrations-as-a-hook-job)
13. [Restricted pods and a NetworkPolicy](#13-restricted-pods-and-a-networkpolicy)
14. [kind in CI, with compose as the source of truth](#14-kind-in-ci-with-compose-as-the-source-of-truth)
15. [OpenTofu, not Terraform](#15-opentofu-not-terraform)
16. [Hetzner, k3s and CloudNativePG](#16-hetzner-k3s-and-cloudnativepg)
17. [Cloud-init only bootstraps](#17-cloud-init-only-bootstraps)
18. [The new catalog rules](#18-the-new-catalog-rules)
19. [Gotchas worth remembering](#19-gotchas-worth-remembering)

---

## 1. One write path: NoteService

**The choice.** Every create, update and delete of a note goes through `NoteService`, whatever
the API style. It returns a `NoteResult` with an outcome (`Done`, `NotFound`, `DuplicateTitle`,
`Stale`, `LimitReached`); each endpoint turns that into its own protocol's answer.

```csharp
// templates/ek-api/src/MyProject.Api/Features/Notes/NoteService.cs (trimmed)
internal enum NoteOutcome { Done, NotFound, DuplicateTitle, Stale, LimitReached }

internal sealed class NoteService(INoteStore store, /* auth, events, cache, outbox, plans */ TimeProvider clock)
{
    public async Task<NoteResult> CreateAsync(ClaimsPrincipal user, string title, string? content, CancellationToken ct)
    {
        // plan limit -> TryAdd -> outbox message -> forget cached copies -> publish note.created
    }
}
```

```csharp
// REST: Features/Notes/NoteEndpoints.cs          gRPC: Features/Grpc/NotesGrpcService.cs
NoteOutcome.Stale => 412 or 409                   NoteOutcome.Stale => StatusCode.Aborted
NoteOutcome.DuplicateTitle => 409                 NoteOutcome.DuplicateTitle => StatusCode.AlreadyExists
```

**Why.** Before this release the REST endpoints did all of it inline. Copying that into a gRPC
service and GraphQL mutations would have made three places to keep in step, and the first time
someone added a rule to one, the other two would become a way around it (create notes over GraphQL
past your plan's limit). A service with outcomes, not exceptions or HTTP results, is the smallest
thing all three can share.

**Alternatives.**
- **Call the REST endpoint methods from gRPC and GraphQL.** They return `IResult`s: unpacking HTTP
  answers to build gRPC ones is translation in the wrong direction.
- **MediatR-style commands and handlers.** The same idea with a dispatcher and a licence question
  (MediatR became commercial in 2025). One class with methods is enough for one feature.
- **Exceptions for outcomes.** "Not found" and "stale" are normal answers, not failures; exceptions
  would make every caller a try/catch and cost a stack trace each time.

**Trade-offs.** HTTP-only details (ETags, `If-Match`, 412 vs 409) stay in the REST endpoint, so
the REST code still has some logic of its own. The service is registered only in the API
(`AddNoteApi`): the worker doesn't have the HTTP-side services it needs, and validating its DI
container would fail.

## 2. gRPC with Grpc.AspNetCore, contract first

**The choice.** `Features/Grpc/notes.proto` is the source of truth; `Grpc.Tools` generates the
server base class and the client at build time (`GrpcServices="Both"`, so the integration tests use
the real generated client). The service is `notes.v1.Notes`.

```proto
// templates/ek-api/src/MyProject.Api/Features/Grpc/notes.proto (trimmed)
service Notes {
  rpc UpdateNote (UpdateNoteRequest) returns (Note);        // ABORTED when version is stale
  rpc ListNotes (ListNotesRequest) returns (ListNotesResponse);
  rpc ExportNotes (NoteFilter) returns (stream Note);
}
message UpdateNoteRequest { string id = 1; string title = 2; optional string content = 3; optional uint64 version = 4; }
```

**Why.** Grpc.AspNetCore (Apache-2.0) is the official .NET implementation, maintained by the
ASP.NET team; it runs on Kestrel, so auth, rate limiting, logging and OpenTelemetry already
apply. Contract first means the `.proto` file is what other teams review and copy, in any language.
A version in the package name (`notes.v1`) leaves room for a `v2` next to it.

**Alternatives.**
- **Code-first (protobuf-net.Grpc).** C# interfaces instead of `.proto` files. Nice inside a .NET-only
  shop, but the contract other languages need is then generated from C#, not reviewed as itself.
- **gRPC-Web or JSON transcoding.** Useful for browsers; left out because REST already serves them.
- **Connect / Twirp.** Simpler protocols on HTTP/1.1, but with smaller .NET ecosystems.

**Trade-offs.** Protobuf has no "null": a field that can be absent must be `optional` or a
wrapper, which is easy to forget. Validation reuses the REST request records' DataAnnotations
(`Validator.TryValidateObject`), so limits stay in one place, but the mapping is hand-written.

## 3. A port of its own for gRPC

**The choice.** gRPC listens on port 8081 with HTTP/2 only; 8080 stays as it was.

```csharp
// templates/ek-api/src/MyProject.Api/Features/Grpc/GrpcSetup.cs
builder.WebHost.ConfigureKestrel(kestrel => kestrel.ConfigureEndpointDefaults(listen =>
{
    // Applies to the ports from ASPNETCORE_HTTP_PORTS or --urls too.
    if (listen.IPEndPoint?.Port == settings.Port) listen.Protocols = HttpProtocols.Http2;
}));
```

**Why.** gRPC needs HTTP/2. With TLS, a client and server agree on HTTP/2 through ALPN, and one
port serves both. Without TLS, which is how the app runs behind a proxy or ingress, a client must
speak HTTP/2 from the first byte ("prior knowledge", h2c), and a port that does that can't also
serve HTTP/1.1 clients (curl, health probes, most proxies). So: two ports, each with one job.
`ConfigureEndpointDefaults` keeps the port list where it already was (`ASPNETCORE_HTTP_PORTS`),
so compose, the Dockerfile and the chart only add `8081` to it.

**Alternatives.** Run everything on HTTP/2 only (breaks HTTP/1.1 health checks and tools); require
TLS inside the cluster (certificates for every pod, for no gain behind an ingress that already ends TLS).

**Trade-offs.** One more port everywhere: compose, Dockerfile, Service, NetworkPolicy, Ingress.
With `--auth oidc` the development Keycloak already has host port 8081, so compose publishes gRPC
on 8082 there: a wart, but the container port is the same.

## 4. Outcomes to gRPC status codes, and gRPC health

**The choice.** Outcomes map to the status codes gRPC defines for them: `NOT_FOUND`,
`ALREADY_EXISTS`, `ABORTED` for a stale version (gRPC's own guidance for optimistic concurrency),
`RESOURCE_EXHAUSTED` for a plan limit, `INVALID_ARGUMENT`, `PERMISSION_DENIED`, `UNIMPLEMENTED`
when the export flag is off. `grpc.health.v1` answers from the same readiness checks as
`/health/ready`.

**Why.** Clients in other languages retry and report by status code. `ABORTED` tells a client
"read again and retry", where `FAILED_PRECONDITION` would say "don't retry". The standard health
service is what Kubernetes' `grpc` probe and gRPC load balancers call.

**Trade-offs.** An app with no readiness checks at all (no database, in-memory storage) made the
health service answer `UNKNOWN`, because the mapped service had no checks. An untagged `grpc`
check that is always healthy is included in the mapping so the answer is `SERVING`. The
integration test found this, not a reviewer.

## 5. Hot Chocolate, and its licence catch

**The choice.** Hot Chocolate 16 (MIT) for GraphQL. Its Nitro IDE is served in Development only.

**Why.** Hot Chocolate is the most complete GraphQL server for .NET: spec-current, fast, with
paging, filtering, sorting and projections that turn into EF Core queries, DataLoaders, cost
analysis and authorization built in, and active development by ChilliCream.

**The catch.** Every Hot Chocolate server package depends on `ChilliCream.Nitro.App`, the
in-browser IDE, which is under the ChilliCream License 1.0: free to use, but not an OSI open-source
licence. It can't be left out (the build fails without it). This was a decision for Erkman, made
in the project thread: keep Hot Chocolate, serve the IDE only in Development, and say so in
`docs/graphql.md` and the README.

**Alternatives.**
- **GraphQL.NET** (MIT throughout). Mature, but lower level: paging, filtering and projections to
  EF Core are code you write and test yourself, which is most of what a template would add.
- **Hot Chocolate 13 or older.** No Nitro dependency, but unsupported and missing security fixes.
- **No GraphQL.** Honest for many APIs; that's why it is an option and off by default.

**Trade-offs.** A licence that legal teams may ask about, in exchange for much less code. Your
organization's policy decides; the guide tells you so.

## 6. Fields bound one by one

**The choice.** `NoteType : ObjectType<Note>` lists every field (`id`, `title`, `content`,
`createdAt`, `updatedAt`, `version`) with `BindFieldsExplicitly`. Filter and sort input types list
their fields too.

**Why.** By default Hot Chocolate exposes every public property of the entity. The `Note` entity
has an owner id, an organization id and soft-delete columns that no client should see or filter
by. Explicit binding means a new column stays private until someone adds it to the schema on
purpose; a test asserts that `ownerId` and `deletedAt` aren't in the schema.

**Alternatives.** Separate DTO classes (also safe, but projections then need mapping code); binding
implicitly and ignoring fields (safe only until the next column).

**Trade-offs.** One more file to touch when a field should appear. That's the point.

## 7. Queries as IQueryable, one DbContext, serial resolvers

**The choice.** `notes` returns an `IQueryable<Note>` already filtered by owner (and organization),
and Hot Chocolate adds paging, filtering, sorting and the selected columns to it. Single notes go
through a `BatchDataLoader`. Resolvers run with `ExecutionStrategy.Serial` in the request's DI scope.

```csharp
// templates/ek-api/src/MyProject.Api/Features/GraphQL/GraphQLSetup.cs
.ModifyOptions(options =>
{
    options.DefaultQueryDependencyInjectionScope = DependencyInjectionScope.Request;
    options.DefaultResolverStrategy = ExecutionStrategy.Serial;
})
```

**Why.** Filtering before paging, in SQL, is the only way the page and its total count are right and
cheap; the owner filter comes first, so no `where` a client writes can widen it. The DbContext is
per request everywhere else in the template, and with tenancy it carries the caller's organization;
a fresh DbContext per resolver (Hot Chocolate's pooled-factory pattern) would lose that. A
DbContext runs one query at a time, so resolvers run one after another; the DataLoader still
batches many `note(id)` fields into one query.

**Alternatives.** `IDbContextFactory` per resolver with parallel execution: faster for wide queries,
but every resolver would need to set up the tenant again.

**Trade-offs.** A query with many independent root fields runs them in sequence. For this API's
shape that costs little; a schema with many slow, independent fields would want the factory pattern.

## 8. Guarding a GraphQL endpoint

**The choice.** A maximum depth (`GraphQL:MaxDepth`, 8), Hot Chocolate's cost analysis (on by
default), the page size cap from REST, introspection and schema downloads only in Development,
exception details only in Development, multipart (upload) requests off, the same rate limits and
authorization policies as REST, and error codes in `extensions.code`.

**Why.** One GraphQL request can ask for a lot: deep nesting and huge pages are the classic
denial-of-service shapes (OWASP's GraphQL cheat sheet lists them first). Introspection in
production hands attackers a map; clients generate their types from the schema exported in
development instead.

**Trade-offs.** Tools that discover a production schema don't work; that's on purpose.

## 9. No GraphQL subscriptions

**The choice.** Queries and mutations only.

**Why.** Pushing changes to clients is what `--realtime` already does (SignalR, server-sent events,
WebSockets), with a backplane across instances and the same authorization. Subscriptions would be a
second real-time system with its own transport, scaling and auth story.

**Trade-offs.** A team that wants one GraphQL client for everything adds subscriptions with Hot
Chocolate's Redis provider; the guide says how.

## 10. Helm, not Kustomize or raw manifests

**The choice.** A Helm chart in `deploy/helm/<app>`, linted with `helm lint --strict` and published
by the Container workflow as an OCI artifact next to the images.

**Why.** Helm is what most clusters, GitOps tools (Argo CD, Flux) and k3s's own Helm controller
install. A chart is parameterized (replicas, ingress host, resources) without copying YAML, has
release history and rollback, and hooks (section 12). Versioning the chart with the images makes
"deploy 1.2.0" one number.

**Alternatives.**
- **Kustomize.** No templating language, overlays instead; good for a team's own environments, but
  it has no hooks or release history, and consumers can't install it from a registry by version.
- **Raw manifests.** Simple to read, but every environment edits copies.
- **Aspire's Kubernetes publisher.** Generates manifests from the AppHost; still young, and not
  every project has the AppHost.

**Trade-offs.** Go templates in YAML are hard to read and easy to break; `helm lint --strict` and
the kind deploy in CI are the safety net.

## 11. The chart runs the app, not the database

**The choice.** The chart deploys the API, the worker and the migration job. Databases, caches and
brokers are outside it; their addresses come through a Secret you create (`existingSecret`). The
chart never contains a password.

**Why.** A database in a cluster needs an operator (backups, failover, upgrades), or a managed
service. Bundling a single-pod PostgreSQL subchart makes `helm install` look complete and leaves a
production database with no backups. The usual source of such subcharts, Bitnami, also moved most
of its images behind a paid catalog in 2025, so a chart depending on them can stop installing.
Secrets in values files end up in git and in Helm's release history; an existing Secret (made by
hand, by Sealed Secrets or External Secrets) keeps them out of both.

**Trade-offs.** `helm install` alone doesn't give a working app: you create the Secret and the
services first. `docs/kubernetes.md` and the comment in `values.yaml` list the keys each option needs.

## 12. Migrations as a hook Job

**The choice.** The migration bundles run in a Job annotated `helm.sh/hook: pre-install,pre-upgrade`,
from the `-migrator` image compose already uses.

```yaml
# templates/ek-api/deploy/helm/ek-app-slug/templates/migrations-job.yaml
annotations:
  helm.sh/hook: pre-install,pre-upgrade
  helm.sh/hook-delete-policy: before-hook-creation,hook-succeeded
```

**Why.** Migrations must finish before new pods serve requests, and exactly once, not once per pod.
A pre-upgrade hook does both, and a failed migration fails the release while the old pods keep
serving. Migrating in the app at startup races between replicas and needs DDL rights in the app's
own credentials.

**Alternatives.** An init container (runs per pod, so races); a separate pipeline step (works, but
outside the chart, so every deploy tool must remember it); Argo CD sync waves (Argo-only).

**Trade-offs.** New pods start after the migration, while old pods still run: every migration must
work with the previous version too (add before you remove), as `docs/database.md` already says.

## 13. Restricted pods and a NetworkPolicy

**The choice.** Every pod meets the "restricted" Pod Security Standard: non-root, read-only root
filesystem, no privilege escalation, all capabilities dropped, `RuntimeDefault` seccomp, no service
account token. A small `emptyDir` is mounted at `/tmp`. A NetworkPolicy allows traffic in only on
the app's ports.

**Why.** The image already runs as a non-root user; the chart makes the cluster enforce it, so a
namespace labelled `pod-security.kubernetes.io/enforce: restricted` accepts it. A read-only
filesystem stops an attacker who gets code execution from dropping files. The migration bundle
unpacks itself, so its Job sets `DOTNET_BUNDLE_EXTRACT_BASE_DIR=/tmp`.

**Trade-offs.** Anything that writes to disk needs an explicit volume: file uploads' temporary
folder does, and the next library that writes a cache file will fail until it gets one too.

## 14. kind in CI, with compose as the source of truth

**The choice.** `scripts/kind-deploy.sh` (in the generated project) builds the images, creates a
[kind](https://kind.sigs.k8s.io) cluster, turns the services the API depends on in `compose.yaml`
into pods with the same names, builds the app's Secret from the API's environment in compose,
installs the chart and runs `helm test`. The generated project's CI and the template's CI both run it.

**Why.** "Helm chart deploys to a local cluster in CI" was the release's bar. The hard part of such
a test is the backing services; compose already describes them correctly for every option
combination, so reusing it means no second list to keep in step. Same names mean the connection
strings from compose work unchanged.

**Alternatives.** k3d or minikube (both fine; kind has the official GitHub Action and is what
Kubernetes itself tests with); a chart test with mocked services (proves less).

**Trade-offs.** The test's database pods have no volumes: they prove the chart, not a production
database. The script needs python3 to translate compose's JSON.

## 15. OpenTofu, not Terraform

**The choice.** The infrastructure recipe is OpenTofu code (`deploy/tofu`, `tofu apply`).

**Why.** HashiCorp moved Terraform to the Business Source License in 2023; OpenTofu is the fork
under MPL-2.0, run by the Linux Foundation. A template should not ship code that only runs under a
licence with use restrictions. OpenTofu reads the same HCL and uses the same providers, and adds
features Terraform lacks, such as state encryption.

**Alternatives.** Terraform (licence); Pulumi (real languages, Apache-2.0 engine, but its state
service is a product and the code is less portable); Ansible (configures servers well, models
cloud resources poorly).

**Trade-offs.** A few newer Terraform-only features don't exist in OpenTofu, and the other way round.

## 16. Hetzner, k3s and CloudNativePG

**The choice.** One Hetzner Cloud server (about €4 a month) with a firewall, a fixed IP and a
volume; k3s on it; PostgreSQL by CloudNativePG on the volume; the app's chart installed by k3s's
Helm controller from GHCR; Traefik (bundled with k3s) getting certificates from Let's Encrypt.
This was Erkman's pick in the project thread, over a managed-Kubernetes or managed-database recipe.

**Why.** It is the cheapest real production that still uses the chart: the same artifact a team
would later install on a managed cluster. k3s is a certified Kubernetes in one binary that fits
on 4 GB. CloudNativePG (Apache-2.0, a CNCF project) is the operator that does PostgreSQL in
Kubernetes properly: failover, backups to object storage, point-in-time recovery when you turn
them on. Hetzner's provider is official and its prices make "one server" a sensible start.

**Alternatives.** A managed cluster (EKS, AKS, GKE, DigitalOcean): more resilient, ten to fifty times
the cost; docker compose on a VM (simpler, but then the chart is unused, and `docs/deployment.md`
already covers that path); AWS or Azure recipes (more code, more cost, and no single obvious shape).

**Trade-offs.** One server is one point of failure. TimescaleDB can't run on CloudNativePG's
images, and none of them has both PostGIS and pgvector, so those combinations are excluded by
catalog rules (section 18). The volume has `prevent_destroy`, so `tofu destroy` stops at the data.

## 17. Cloud-init only bootstraps

**The choice.** Tofu creates the cloud resources; cloud-init installs k3s, the operator, the
database and the first release, once. After that the cluster is managed with kubectl and Helm, and
the server ignores changes to its user data.

**Why.** Re-running cloud-init means replacing the server. Pretending tofu manages what's inside the
cluster (with the Kubernetes or Helm providers in the same apply) makes one `apply` depend on a
cluster that apply is creating, a well-known chicken-and-egg problem.

**Trade-offs.** App settings and the registry token reach the server in its user data, which
Hetzner stores and anyone with the project's API token can read. The bootstrap writes them into a
Kubernetes Secret (encrypted at rest by k3s) and shreds its copy, and the state file must be kept
encrypted. A setup with a secret manager would avoid this, at the price of one more service; the
guide states the trade-off plainly.

## 18. The new catalog rules

| Rule | Why |
| --- | --- |
| `graphql-needs-database` | GraphQL queries page and filter the notes table in SQL. |
| `helm-without-sqlite` | A SQLite file can't be shared by several pods. |
| `iac-needs-helm` | The recipe installs the chart. |
| `hetzner-runs-postgres` | The recipe runs PostgreSQL (and turns it on when `--db` is none, since the server runs it anyway); CloudNativePG has no TimescaleDB. |
| `hetzner-one-postgres-image` | No CloudNativePG image has both PostGIS and pgvector. |

Presets: `saas-api` gets `--helm` (a product sold to organizations will most likely run on a
cluster), `service` gets `--grpc` (a service among several is the case gRPC is for).

## 19. Gotchas worth remembering

- Hot Chocolate ignores `internal` classes and `static` resolver methods given to `AddQueryType<T>`
  ("Unable to infer or resolve a schema type"). The resolvers are instance methods on internal
  classes, wrapped in `ObjectType<T>` types.
- Hot Chocolate adds its own global usings (`HotChocolate`, `HotChocolate.Types`, `GreenDonut`,
  `HotChocolate.Data`) to the whole project, and `HotChocolate.Path` then clashes with
  `System.IO.Path` in every file that handles files. The API turns them off
  (`HotChocolateImplicitUsings=disable`) and the GraphQL files name their usings.
- Generated gRPC types (`CreateNoteRequest`) clash with the REST contracts' names: the tests alias the
  generated namespace (`V1`).
- `#if` in `.tf` and `.tftpl` files needs the template engine to be told about the file types
  (`SpecialCustomOperations`), or the markers stay in the output.
- The acceptance test greps for leftovers case-insensitively, comments included: a comment in a shared
  file that says "REST, gRPC and GraphQL" fails every project without them. Shared comments stay
  neutral ("each API style").
- New advisories for Microsoft packages (10.0.15, and Microsoft.Bcl.Cryptography, which
  Microsoft.IdentityModel.Tokens and Aspire.Hosting.SqlServer bring in old versions of) failed the
  vulnerability check in the middle of the release; the packages moved to 10.0.16 and
  Microsoft.Bcl.Cryptography is pinned where it comes in.
- `dotnet new` doesn't keep a script's executable bit, so CI and the guides run
  `bash scripts/kind-deploy.sh`.

## Try it

```bash
ek new Garage --preset saas-api --grpc true --graphql true -y
cd Garage && docker compose up -d --build

grpcurl -plaintext localhost:8081 grpc.health.v1.Health/Check
curl -s -H 'Content-Type: application/json' \
  -d '{"query":"{ notes(first: 5) { totalCount nodes { id title } } }"}' \
  -H "Authorization: Bearer $TOKEN" http://localhost:8080/graphql

bash scripts/kind-deploy.sh --keep     # needs docker, kind, kubectl, helm
kubectl -n app get pods

# A server on Hetzner Cloud (costs money; read docs/infrastructure.md first)
dotnet new ek-api -n Shop --auth identity --db postgres --iac hetzner
```

## Further reading

- [gRPC on .NET](https://learn.microsoft.com/aspnet/core/grpc/) and the
  [protobuf language guide](https://protobuf.dev/programming-guides/proto3/), especially "Updating
  a message type".
- [gRPC status codes](https://grpc.github.io/grpc/core/md_doc_statuscodes.html) and the
  [health checking protocol](https://github.com/grpc/grpc/blob/master/doc/health-checking.md).
- [Hot Chocolate documentation](https://chillicream.com/docs/hotchocolate) and the
  [ChilliCream licensing page](https://chillicream.com/licensing).
- [OWASP GraphQL cheat sheet](https://cheatsheetseries.owasp.org/cheatsheets/GraphQL_Cheat_Sheet.html).
- [Helm chart best practices](https://helm.sh/docs/chart_best_practices/) and
  [chart hooks](https://helm.sh/docs/topics/charts_hooks/).
- [Pod Security Standards](https://kubernetes.io/docs/concepts/security/pod-security-standards/).
- [OpenTofu](https://opentofu.org/docs/) and its [state encryption](https://opentofu.org/docs/language/state/encryption/).
- [k3s](https://docs.k3s.io) and its [Helm controller](https://docs.k3s.io/helm).
- [CloudNativePG](https://cloudnative-pg.io/documentation/current/), especially "Backup and recovery".
