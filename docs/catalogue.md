# Capability catalogue

Every capability the template was planned against: the 136 rows of the original blueprint (F001 to
F136) and the 21 generator and distribution additions (X01 to X21), with where each one stands in
1.5.0. Use it to find which option brings a capability, or to see that something is left to your
application on purpose.

| Status | Meaning |
| --- | --- |
| Built in | In every generated project. |
| Option | Generated when you pick the option shown. |
| Repository | Part of this repository or the `ek` tool, not of generated projects. |
| Project | Your application's own behaviour. The template gives the seams, not the rules. |
| Planned | On the roadmap, in the release shown. |
| Not planned | Out of scope for this template. |

Totals: Option 94, Built in 44, Repository 14, Project 5, Planned 0, Not planned 0.

Each option's guide is listed in [modules.md](modules.md). Releases are in [CHANGELOG.md](../CHANGELOG.md).

## 1. Foundation and code organization

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F001 | Runtime and SDK configuration | Built in | `global.json`, .NET 10 | R01 |
| F002 | Dependency management | Built in | `Directory.Packages.props`, Dependabot | R01 |
| F003 | Dependency injection | Built in | `Add<Feature>` registration methods | R01 |
| F004 | Configuration | Built in | typed options classes | R01 |
| F005 | Startup validation | Built in | `ValidateOnStart` | R01 |
| F006 | Secret handling | Built in | user secrets, `.env.example`, gitleaks | R01 |
| F007 | Code conventions | Built in | `.editorconfig`, analyzers, warnings as errors | R01 |
| F008 | Feature organization | Option | `--architecture compact\|layered\|modular` | R01, R09 |
| F009 | Time handling | Built in | `TimeProvider`, analyzer EK0001 | R01, R09 |
| F010 | Cancellation and shutdown | Built in | cancellation tokens, graceful shutdown | R01 |
| F011 | Localization | Built in | `Resources/Messages*.resx` | R08 |
| F012 | Feature flags | Built in | Microsoft.FeatureManagement | R08 |

## 2. HTTP API

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F013 | Endpoints and routing | Built in | minimal APIs, versioned groups | R01 |
| F014 | Request/response models | Built in | contracts separate from entities | R01 |
| F015 | Input validation | Built in | DataAnnotations | R01 |
| F016 | Error handling | Built in | ProblemDetails | R01 |
| F017 | OpenAPI documentation | Built in | OpenAPI document and Scalar UI | R01 |
| F018 | Pagination | Built in | bounded pages | R01 |
| F019 | Filtering and sorting | Built in | allow-listed query options | R03 |
| F020 | API evolution | Built in | `docs/api.md` policy | R03 |
| F021 | Multiple API versions | Built in | Asp.Versioning | R03 |
| F022 | Rate and request limits | Built in | rate limiter, body size limits | R01 |
| F023 | CORS and proxy configuration | Built in | explicit origins, forwarded headers | R01 |
| F024 | Idempotency keys | Built in | `Idempotency-Key` on writes | R03 |
| F025 | Conditional requests | Built in | ETags, `If-Match` | R03 |
| F026 | Streaming responses | Built in | streamed exports | R03 |
| F027 | gRPC / GraphQL | Option | `--grpc`, `--graphql` | R11c |

## 3. Authentication and accounts

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F028 | External identity provider | Option | `--auth oidc` | R02 |
| F029 | Locally managed accounts | Option | `--auth identity` | R02 |
| F030 | Browser sessions | Option | `--auth identity` (cookies with antiforgery) | R02 |
| F031 | Token-based API access | Option | `--auth identity` or `oidc` | R02 |
| F032 | Email verification | Option | `--auth identity` (with `--email smtp` to send) | R02 |
| F033 | Password recovery/change | Option | `--auth identity` | R02 |
| F034 | Login protection | Option | `--auth identity` (lockout, breached-password check, security log) | R02, 1.1 |
| F035 | Session lifecycle | Option | `--auth identity` (session list and revocation, re-authentication for sensitive changes) | R02, 1.1 |
| F036 | Social login | Option | `--auth external` | R02 |
| F037 | MFA / passkeys | Option | `--auth identity` | R02 |
| F038 | Machine credentials / API keys | Option | any `--auth` but `none` | R02 |
| F039 | Enterprise SSO | Option | `--auth oidc` and the SAML recipe in `docs/enterprise-sso.md` | R02 |

## 4. Authorization, tenancy and access

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F040 | Policy-based authorization | Option | any `--auth` but `none` | R02 |
| F041 | Ownership checks | Option | any `--auth` but `none`, with tests | R02 |
| F042 | Roles | Option | any `--auth` but `none` | R02 |
| F043 | Fine-grained permissions | Option | any `--auth` but `none` | R02 |
| F044 | Organizations and memberships | Option | `--tenancy shared\|database` | R10a |
| F045 | Invitations | Option | `--tenancy` | R10a |
| F046 | Tenant isolation | Option | `--tenancy` | R10a |
| F047 | Per-tenant configuration | Option | `--tenancy` | R10b |
| F048 | Database-per-tenant operation | Option | `--tenancy database` | R10b |
| F049 | Support impersonation | Option | `--tenancy` with `--auth identity` | R10b |
| F050 | Business-specific access rules | Project | your rules, on the policies above | - |

## 5. Persistence and data integrity

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F051 | EF Core + PostgreSQL | Option | `--db postgres` | R01 |
| F052 | Migrations | Option | any `--db` but `none` | R01, R03 |
| F053 | Constraints and indexes | Option | any `--db` but `none` | R01 |
| F054 | Transaction boundaries | Option | any `--db` but `none` (one `SaveChanges` per request) | R01 |
| F055 | Optimistic concurrency | Option | any `--db` but `none` | R03 |
| F056 | Development/test seed data | Option | any `--db` but `none` | R03 |
| F057 | Creation/update metadata | Option | any `--db` but `none` (`IRecordMetadata`) | R03 |
| F058 | Soft deletion | Option | any `--db` but `none` (`ISoftDeletable`) | R03 |
| F059 | Change history / audit records | Option | any `--db` but `none` (`IAudited`) | R03 |
| F060 | SQL Server / SQLite | Option | `--db sqlserver\|sqlite` | R03 |
| F061 | Direct SQL / Dapper | Option | recipe in `docs/dapper.md` | R03 |
| F062 | Document databases | Option | `--docstore marten` | R11a |
| F063 | Full-text / geospatial / time-series queries | Option | `--fulltext`, `--geo`, `--timeseries` | R11a |
| F064 | Business entities and relationships | Project | your model | - |

## 6. Background work and messaging

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F065 | Hosted background service | Built in | `ScopedBackgroundLoop` | R04 |
| F066 | Durable job processing | Option | `--jobs hangfire` | R04 |
| F067 | Scheduled jobs | Option | `--jobs hosted\|hangfire` | R04 |
| F068 | Retry and failure handling | Option | `--jobs` | R04 |
| F069 | Idempotent processing | Option | `--jobs` (`JobIdempotency`) | R04 |
| F070 | Message broker integration | Option | `--messaging rabbitmq` | R09 |
| F071 | Transactional outbox | Option | `--messaging rabbitmq`; a database outbox for notifications, webhooks and search | R07, R09 |
| F072 | Inbox / deduplication | Option | `--messaging rabbitmq` | R09 |
| F073 | Workflow orchestration | Option | `--messaging rabbitmq` (Wolverine saga) | R09 |
| F074 | Distributed coordination | Option | `--jobs` (`IDistributedLock`) | R04 |
| F075 | Actual job behavior | Project | your jobs | - |

## 7. Files, media and import/export

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F076 | File upload/download | Option | `--storage s3` | R06 |
| F077 | Object storage | Option | `--storage s3` | R06 |
| F078 | Signed download/upload URLs | Option | `--storage s3` | R06 |
| F079 | File metadata and ownership | Option | `--storage s3` | R06 |
| F080 | Validation and scanning | Option | `--storage s3` (ClamAV optional) | R06 |
| F081 | Cleanup and retention | Option | `--storage s3` | R06 |
| F082 | CSV/Excel import/export | Option | `--documents` | R06 |
| F083 | PDF/report generation | Option | `--documents` | R06 |
| F084 | Image transformations | Option | `--storage s3` (WebP thumbnails) | R06 |
| F085 | Large/resumable uploads | Option | `--storage s3` (tus) | R06 |
| F086 | Media transcoding | Option | `--media` (FFmpeg: HLS, MP4, poster, normalised audio) | R14c |

## 8. Communication and integrations

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F087 | Outbound HTTP clients | Built in | `AddOutboundClient` | R07 |
| F088 | Resilience policies | Built in | standard resilience handler | R07 |
| F089 | Email delivery | Option | `--email smtp` | R02 |
| F090 | SMS / mobile push | Option | `--notifications` | R07 |
| F091 | In-app notifications | Option | `--notifications` | R07 |
| F092 | Real-time updates | Option | `--realtime` (SignalR) | R07 |
| F093 | Server-sent events | Option | `--realtime` | R07 |
| F094 | Raw WebSockets | Option | `--realtime`; a whole session server with rooms, ticks and resume is the `ek-session` template | R07, R14a |
| F095 | Incoming webhooks | Option | `--webhooks` | R07 |
| F096 | Outgoing webhooks | Option | `--webhooks` | R07 |
| F097 | Provider-specific integrations | Project | your adapters; Stripe and iyzico in `--billing` are examples | - |

## 9. Performance and observability

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F098 | Structured logging | Built in | `[LoggerMessage]`, JSON logs | R01 |
| F099 | Sensitive-data handling in logs | Built in | redaction rules | R01 |
| F100 | Trace/request correlation | Built in | OpenTelemetry trace ids | R01 |
| F101 | Basic metrics and tracing | Built in | OpenTelemetry | R01 |
| F102 | Health checks | Built in | `/health/live`, `/health/ready` | R01 |
| F103 | Monitoring exporters | Built in | OTLP; Prometheus with `--monitoring` | R01, R08 |
| F104 | Dashboards and alerts | Option | `--monitoring` | R08 |
| F105 | In-memory caching | Option | `--cache memory` | R08 |
| F106 | Distributed caching | Option | `--cache redis` | R08 |
| F107 | HTTP/output caching | Option | `--cache memory\|redis` | R08 |
| F108 | Load-test scenarios | Built in | k6 script in `loadtest/` | R08 |
| F109 | Search service | Option | `--fulltext meilisearch` | R11a |

## 10. Operations, testing and delivery

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F110 | Unit tests | Built in | xUnit v3 | R01 |
| F111 | Integration tests | Built in | `ApiFactory`, Testcontainers | R01 |
| F112 | Authorization tests | Option | any `--auth` but `none` | R02 |
| F113 | Architecture checks | Option | `--architecture layered\|modular` | R09 |
| F114 | Generated-project tests | Repository | snapshot tests and `scripts/acceptance.sh` in CI | R01, R05 |
| F115 | Container packaging | Built in | `Dockerfile`, non-root, multi-arch | R01 |
| F116 | Local orchestration | Built in | `compose.yaml`; .NET Aspire with `--aspire` | R01, R04 |
| F117 | CI | Built in | GitHub Actions; coverage summary, OpenAPI breaking-change check (`ek-api`) | R01, 1.5 |
| F118 | Dependency/security scanning | Built in | CodeQL, gitleaks, vulnerable package check, Trivy image scan, OWASP ZAP API scan (`ek-api`) | R01, R08, 1.5 |
| F119 | Release versioning | Repository | `CHANGELOG.md`, tags, signed provenance | R01 |
| F120 | Deployment recipes | Built in | `docs/deployment.md` (compose on a VPS or Pi) | R01 |
| F121 | Database deployment procedure | Option | any `--db` but `none` (migration bundle) | R03 |
| F122 | Backup/restore procedures | Option | any `--db` but `none` (`scripts/backup.sh`) | R03 |
| F123 | Aspire integration | Option | `--aspire` | R04 |
| F124 | Kubernetes / infrastructure as code | Option | `--helm`, `--iac hetzner` | R11c |

## 11. Reusable product capabilities

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| F125 | User profiles and preferences | Option | `--auth identity\|external\|oidc` | R02 |
| F126 | Organization administration | Option | `--tenancy` | R10a, R10d |
| F127 | Notification preferences | Option | `--notifications` | R07 |
| F128 | Subscription billing and payment integration | Option | `--billing stripe\|iyzico\|simulated` | R10c, 1.10 |
| F129 | Entitlements, quotas and usage metering | Option | `--billing` | R10c |
| F130 | Audit-log viewer / admin dashboard | Option | admin audit endpoints with `--db`; no UI | R03, R10d |
| F131 | Data export, account deletion, retention workflows | Option | `--tenancy` | R10d |
| F132 | Approval workflows | Option | `--tenancy` | R10d |
| F133 | Search indexing | Option | `--fulltext` | R11a |
| F134 | AI-provider integration, streaming, usage tracking | Option | `--ai ollama\|openai` | R11b |
| F135 | Embeddings / retrieval pipelines | Option | `--rag` | R11b |
| F136 | Carts, trading strategies, ride analysis, game rules | Project | your product | - |

## 12. Generator, distribution and AI guidance

| ID | Capability | Status | Where | Release |
| --- | --- | --- | --- | --- |
| X01 | Separate product-repository and generated-application structures | Repository | this repository vs `templates/ek-api` and `templates/ek-session` | R01, R14a |
| X02 | Versioned generation specification and schema | Repository | `schemas/ek-spec.schema.json`, `ek new --spec` | R05 |
| X03 | Module compatibility metadata and validation | Repository | `catalog/templates.json`, `catalog/modules.json`, `catalog/session/`, `ek` | R05, R14a |
| X04 | GitHub template distribution | Repository | `erkmangelis/ekin-api-template`, regenerated by each release | R12c |
| X05 | NuGet template package | Repository | `Ekin.Templates` and `Ekin` on nuget.org (Trusted Publishing) and GitHub releases | R01, R12c |
| X06 | Interactive CLI | Repository | `ek` (package `Ekin`) | R05 |
| X07 | Public documentation/configurator website | Repository | [getekin.dev](https://getekin.dev), from the `ekin-website` repository | R13 |
| X08 | Downloadable spec / generated CLI command | Repository | `ek new --save-spec`, `ek` prints the `dotnet new` command; the getekin.dev configurator shows both | R05, R13 |
| X09 | Downloadable project ZIP | Repository | getekin.dev, Download ZIP | R13 |
| X10 | Authorized GitHub repository creation | Repository | getekin.dev, Create on GitHub (the `getekin` GitHub App) | R13 |
| X11 | Versioned code-policy presets | Built in | one policy: `.editorconfig`, analyzers, warnings as errors | R01, R09 |
| X12 | Optional custom Roslyn analyzers and code fixes | Built in | EK0001 to EK0003 with code fixes | R09 |
| X13 | Source provenance and upgrade guidance | Repository | `template-origin.json`, `ek update`, `docs/upgrading.md` | R05, R12b |
| X14 | Existing-project adoption guidance | Repository | `docs/adoption.md` | R12b |
| X15 | Generated AI-agent repository instructions | Option | `--agents shared` (default) | R01 |
| X16 | Scoped project/module guidance | Option | `--agents`: AGENTS.md per area | R12b |
| X17 | Repeatable agent workflow recipes | Option | `--agents`: `.ai/workflows/` | R12b |
| X18 | Task handoffs and session continuity | Option | `--agents`: `.ai/tasks/` | R12b |
| X19 | Optional assistant-specific instruction adapters | Option | `--agents claude\|copilot\|all` | R01, R12b |
| X20 | Instruction consistency and generation checks | Option | `--agents`: `AgentGuidanceTests` | R12b |
| X21 | Setup-time AI-guidance selection | Option | `--agents` in `dotnet new` and `ek new` | R01, R12b |
