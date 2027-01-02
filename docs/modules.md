# Modules: one page per option

This page covers `ek-api`. The `ek-session` template's guides are [at the end](#ek-session).

Each option of `ek-api` comes with a guide inside the generated project, under `docs/`. This page
lists them so you can read a guide before you choose the option. The links open the template's copy,
which still has the template's conditional markers (`<!--#if ... -->`) and the placeholder name
`MyProject`; a generated project's copy has neither.

The [catalogue](catalogue.md) maps every capability to these options. The [README](../README.md#options)
has the full option table with values and defaults.

## Always generated

| Guide | What it covers |
| --- | --- |
| [api.md](../templates/ek-api/docs/api.md) | Routes, versions, errors, paging, idempotency keys, ETags |
| [analyzers.md](../templates/ek-api/docs/analyzers.md) | The project's own analyzer rules, EK0001 to EK0003 |
| [background-work.md](../templates/ek-api/docs/background-work.md) | Background loops; jobs with `--jobs` |
| [deployment.md](../templates/ek-api/docs/deployment.md) | Compose on a Raspberry Pi or a small VPS behind a tunnel |
| [feature-flags.md](../templates/ek-api/docs/feature-flags.md) | Flags from configuration, release and ops flags |
| [load-testing.md](../templates/ek-api/docs/load-testing.md) | The k6 script and what its numbers mean |
| [localization.md](../templates/ek-api/docs/localization.md) | Problem messages in several languages |
| [outbound-http.md](../templates/ek-api/docs/outbound-http.md) | Calling other services: allow-listed hosts, timeouts, retries |
| [security-scanning.md](../templates/ek-api/docs/security-scanning.md) | CodeQL, gitleaks and the vulnerable package check |

## By option

| Option | Guide | What it covers |
| --- | --- | --- |
| `--architecture layered\|modular` | [architecture.md](../templates/ek-api/docs/architecture.md) | The projects, the dependency rules and the tests that enforce them |
| `--auth oidc` | [enterprise-sso.md](../templates/ek-api/docs/enterprise-sso.md) | Keycloak in development, Entra ID and SAML through a broker |
| `--db` | [database.md](../templates/ek-api/docs/database.md), [dapper.md](../templates/ek-api/docs/dapper.md) | Migrations, metadata, soft delete, audit, the migration bundle, backups, hand-written SQL |
| `--jobs` | [background-work.md](../templates/ek-api/docs/background-work.md) | Queued and recurring jobs, retries, idempotency, distributed locks |
| `--storage s3` | [files.md](../templates/ek-api/docs/files.md) | Uploads, signed links, resumable uploads, scanning, cleanup |
| `--media` | [media.md](../templates/ek-api/docs/media.md) | FFmpeg conversion to HLS, MP4 and normalised audio, signed playback, limits on hostile files |
| `--documents` | [documents.md](../templates/ek-api/docs/documents.md) | CSV and Excel import and export, PDF reports |
| `--realtime` | [realtime.md](../templates/ek-api/docs/realtime.md) | SignalR, server-sent events and WebSockets |
| `--notifications` | [notifications.md](../templates/ek-api/docs/notifications.md) | The inbox, preferences, email, push and SMS delivery |
| `--webhooks` | [webhooks.md](../templates/ek-api/docs/webhooks.md) | Incoming and outgoing Standard Webhooks |
| `--messaging rabbitmq` | [messaging.md](../templates/ek-api/docs/messaging.md) | Integration events, the outbox and inbox, sagas |
| `--tenancy` | [tenancy.md](../templates/ek-api/docs/tenancy.md), [compliance.md](../templates/ek-api/docs/compliance.md) | Organizations, isolation, settings, support sessions; audit, export, deletion, approvals |
| `--billing` | [billing.md](../templates/ek-api/docs/billing.md) | Plans, prices, entitlements, quotas, Stripe, iyzico and a simulated provider |
| `--fulltext` | [search.md](../templates/ek-api/docs/search.md) | PostgreSQL full-text search or Meilisearch |
| `--geo` | [geospatial.md](../templates/ek-api/docs/geospatial.md) | PostGIS places and distance queries |
| `--timeseries` | [time-series.md](../templates/ek-api/docs/time-series.md) | TimescaleDB readings, ingestion and retention |
| `--docstore marten` | [document-store.md](../templates/ek-api/docs/document-store.md) | Marten documents next to EF Core tables |
| `--ai`, `--rag` | [ai.md](../templates/ek-api/docs/ai.md) | Chat, streaming, usage limits and costs, retrieval with pgvector |
| `--grpc` | [grpc.md](../templates/ek-api/docs/grpc.md) | The notes service, its contract and its port |
| `--graphql` | [graphql.md](../templates/ek-api/docs/graphql.md) | The schema, paging, filtering, limits; the Nitro licence |
| `--cache` | [caching.md](../templates/ek-api/docs/caching.md) | HybridCache, Redis or Valkey, output caching |
| `--monitoring` | [monitoring.md](../templates/ek-api/docs/monitoring.md) | Prometheus, Grafana, Tempo, Loki and alert rules |
| `--aspire` | [aspire.md](../templates/ek-api/docs/aspire.md) | The AppHost for local development |
| `--helm` | [kubernetes.md](../templates/ek-api/docs/kubernetes.md) | The chart, migrations as a hook job, kind in CI |
| `--iac hetzner` | [infrastructure.md](../templates/ek-api/docs/infrastructure.md) | OpenTofu, one Hetzner server, k3s and CloudNativePG |
| `--agents` | [AGENTS.md](../templates/ek-api/AGENTS.md) | Guidance for coding agents; see below |

## Agent guidance (`--agents`)

| Value | Files |
| --- | --- |
| `none` | None. |
| `shared` (default) | `AGENTS.md` at the root and in the folders with rules of their own (`tests/`, `src/<App>.Api/Data/`, `src/Modules/`, `deploy/`, `monitoring/`, as generated), recipes in `.ai/workflows/`, the handoff format in `.ai/tasks/README.md`, and `AgentGuidanceTests`, which fails when the guidance names a path that is gone. |
| `claude` | `shared`, plus `CLAUDE.md` importing `AGENTS.md`. Claude Code reads the nested AGENTS.md files itself. |
| `copilot` | `shared`, plus `.github/copilot-instructions.md` and `.github/instructions/*.instructions.md`, one per scoped AGENTS.md, for the Copilot features that do not read AGENTS.md. A test keeps each copy identical to its AGENTS.md. |
| `all` | Every adapter above. |

## ek-session

Every `ek-session` project has these guides under `docs/`. The links open the template's copy.

| Guide | What it covers |
| --- | --- |
| [protocol.md](../templates/ek-session/docs/protocol.md) | The messages, the versioned handshake, resuming after a drop, errors, close codes, origins |
| [rooms.md](../templates/ek-session/docs/rooms.md) | How a room runs (actor, tick), writing your own room logic, limits |
| [clients.md](../templates/ek-session/docs/clients.md) | Godot and Unity clients to start from; with `--transport udp`, a LiteNetLib client and what UDP does not protect |
| [deployment.md](../templates/ek-session/docs/deployment.md) | Settings, TLS and proxies, restarts and draining, more than one server |
| [load-testing.md](../templates/ek-session/docs/load-testing.md) | The k6 WebSocket load test and what its numbers mean |
| [analyzers.md](../templates/ek-session/docs/analyzers.md) | The project's own analyzer rules, EK0001 to EK0003 |
| [security-scanning.md](../templates/ek-session/docs/security-scanning.md) | CodeQL, gitleaks and the vulnerable package check |

Its options (`ek list --template session`):

| Option | Values | What it adds |
| --- | --- | --- |
| `--transport` | `websocket`, `udp` | A LiteNetLib UDP listener beside WebSocket, for native game clients |
| `--codec` | `json`, `messagepack` | MessagePack binary frames for clients that ask for the `ek-msgpack` subprotocol |
| `--auth` | `none`, `token` | A JWT in every `hello`, checked against an OpenID Connect authority or a shared key |
| `--db` | `none`, `postgres` | Chat history and round results in PostgreSQL, written in the background |
| `--presence` | `none`, `redis` | `/presence` shared across server instances through Redis or Valkey |
| `--aspire` | `true`, `false` | An Aspire AppHost with the server and its services |

Presets: `minimal`, `game`, `collab`, `assisted`.

`--agents` works as for `ek-api`: `shared` gives `AGENTS.md`, `tests/AGENTS.md`, the recipes
`.ai/workflows/add-room-game.md`, `add-message.md` and `review-change.md`, and `AgentGuidanceTests`;
`claude` and `copilot` add their adapters.
