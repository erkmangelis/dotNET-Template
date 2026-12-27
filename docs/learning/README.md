# Learning docs: why the template is built the way it is

The rest of `docs/` says **what** the template does and **how** to use it. These docs say **why**:
why each library, pattern and folder was picked, what else was on the table, and what the choice
costs. They are written to learn from, so each one explains the idea behind a decision before the
decision itself, and points at the real code in this repository.

Every release adds one doc here. That is a standing rule for the project: a release is not done
until its learning doc is written.

| Release | Version | Doc | What you learn |
| --- | --- | --- | --- |
| R01 | 0.1.0 | [Core API](r01-core-api.md) | `dotnet new` templates, minimal APIs, feature folders, options validation, ProblemDetails, security headers, rate limiting, OpenTelemetry, testing a template, containers |
| R02 | 0.2.0 | [Accounts](r02-accounts.md) | ASP.NET Core Identity, bearer tokens vs cookies, CSRF, external sign-in and account takeover, OIDC, roles vs permissions, API keys, MFA and passkeys |
| R03 | 0.3.0 | [Data and API depth](r03-data-api.md) | EF Core interceptors, soft delete, audit history, optimistic concurrency, ETags, idempotency keys, streaming, API versioning, three database providers, Dapper |
| R04 | 0.4.0 | [Jobs, worker and Aspire](r04-jobs-worker-aspire.md) | Hosted services, job queues, Hangfire vs in-process, at-least-once delivery and idempotency, distributed locks, splitting a worker, .NET Aspire |
| R05 | 0.5.0 | [Generator tooling](r05-generator-tooling.md) | Why a CLI on top of `dotnet new`, catalogs and rules, presets, specs, pairwise testing, the three-way merge behind `ek update` |
| R06 | 0.6.0 | [Files and documents](r06-files-documents.md) | Object storage and S3, signed links, resumable uploads, trusting bytes not names, choosing libraries by licence, CSV injection, PDF fonts |
| R07 | 0.7.0 | [Communication and real-time](r07-communication-realtime.md) | Resilient HTTP clients, SSRF, SignalR vs SSE vs WebSockets, protocol versioning, WebSocket hijacking, back-pressure, signed webhooks and replays, a database outbox, push and SMS without SDKs |
| R08 | 0.8.0 | [Operations and performance](r08-operations-performance.md) | HybridCache and cache invalidation, Redis vs Valkey, output caching, Prometheus vs OTLP, a monitoring stack per signal, alerting on symptoms, load testing with k6, security scanning, localization and the Turkish i, feature flags |
| R09 | 0.9.0 | [Architectures and messaging](r09-architectures-messaging.md) | Compact, layered and modular layouts behind one switch, ports instead of moving the DbContext, architecture tests by reflection and proving they bite, module boundaries with internal types, Wolverine vs MassTransit, RabbitMQ, the transactional outbox and inbox, sagas, events as contracts, custom Roslyn analyzers |
| R10a | 0.10.0 | [Organizations and tenant isolation](r10a-organizations-tenant-isolation.md) | Shared-database multi-tenancy vs schema or database per tenant, personal organizations, tenant from a header, EF Core named query filters and failing closed, when failing closed deletes everything, caches in front of filters, jobs that carry their tenant, invitation tokens bound to an email, testing isolation with one user in two tenants |
| R10b | 0.11.0 | [Tenant settings, a database per organization and support sessions](r10b-tenant-settings-databases-support.md) | Typed settings vs key-value, the tenant's language vs the caller's, feature flags by organization, hybrid database-per-tenant, one migration history for every database, routing with a connection interceptor, provisioning order, migrating many databases, cleanup across databases, support tokens that cannot be refreshed, revocable sessions, what support may not do, auditing both people |
| R10c | 0.12.0 | [Plans, entitlements and billing](r10c-plans-entitlements-billing.md) | Plans in configuration vs a table, checking features not plan names, 402 Payment Required, race-free quotas with a conditional UPDATE, counting vs metering, a billing context outside tenant databases, grace periods, calling Stripe and iyzico without SDKs, webhooks that re-read the provider, signature checks and the empty-key trap, iyzico's checkout form and signed requests, faking a provider at the HTTP boundary |
| R10d | 0.13.0 | [Running organizations](r10d-tenant-admin-compliance.md) | An organization on every audit entry, one history out of two databases, suspension that blocks data but not export, streamed ZIP exports with .NET 10 async ZipArchive, exporting and erasing every tenant-owned table by reflection, scheduled deletion with a grace period, idempotent erasure past query filters, tombstones and pseudonymous ids, hand-over before account deletion, a small four-eyes approval workflow vs workflow engines, concurrency tokens, testing erasure in a shared database |
| R11a | 0.14.0 | [Specialized data and search](r11a-data-and-search.md) | A search table fed by app events, PostgreSQL full-text search (tsvector, GIN, websearch_to_tsquery) vs Meilisearch vs Elasticsearch/OpenSearch/Typesense, an outbox and index swaps for Meilisearch, safe HTML snippets, PostGIS geography vs geometry, hand-written GeoJSON, TimescaleDB's Apache-2 half, idempotent ingestion with ON CONFLICT, retention by dropping chunks, Marten documents vs tables, tenancy in four stores, feature contexts, database images, an AETG pairwise matrix |
| R11b | 0.15.0 | [AI and retrieval](r11b-ai.md) | Microsoft.Extensions.AI vs vendor SDKs and Semantic Kernel, one OpenAI-compatible client for OpenAI and Ollama, metering as client middleware, limits as a budget, money in millionths, streaming with SSE, prompt injection, pgvector vs vector databases, embeddings through an outbox, chunking, filtered HNSW with iterative scans, cited answers, fake models in tests |
| R11c | 0.16.0 | [API styles and deployment](r11c-api-styles-and-deployment.md) | One write path for REST, gRPC and GraphQL, contract-first gRPC on its own h2c port, status codes and gRPC health, Hot Chocolate vs GraphQL.NET and the Nitro licence, explicit field binding, IQueryable with serial resolvers, guarding GraphQL, no subscriptions, Helm vs Kustomize, a chart without databases or secrets, migrations as a hook Job, restricted pods, kind in CI from compose, OpenTofu vs Terraform's BSL, Hetzner + k3s + CloudNativePG, cloud-init as bootstrap only |
| R12a | 0.17.0 | [The rename to Ekin](r12a-rename-to-ekin.md) | Why rename before nuget.org, checking a name where people type it, choosing package IDs for a tool and a template pack, renaming the label not the interface, former names as catalog data so `ek update` crosses the rename, nuget.org's flat container with a GitHub fallback, keeping a changelog as a record |
| R12b | 0.18.0 | [Docs and agent guidance](r12b-docs-and-agent-guidance.md) | A catalogue with a status per feature, decision records written after the fact, upgrade notes that say "no action", adopting the baseline by hand with gradual rollout, scoped AGENTS.md files, workflow recipes and handoffs as files, importing vs copying for assistant adapters, testing guidance like code |
| R12c | 1.0.0 | [The public release](r12c-public-release.md) | Trusted Publishing instead of API keys, an approval gate before an irreversible publish, choosing MIT, OpenSSF Scorecard and what it measures, an ASVS Level 2 review that lists its gaps, the stranger test and the bugs only a newcomer's path finds, what a 1.0 promises |
| 1.1 | 1.1.0 | [Account security](v1.1-account-security.md) | Breached-password checks with k-anonymity, failing open vs closed, server-side sessions next to self-contained tokens, one choke point in SignInManager, rejecting a principal with a 401 not a 403, a recent-sign-in window vs step-up tokens, filters on endpoints you do not own, Data Protection keys encrypted with a certificate, failing closed in a minor version, a log category as the security log |
| R14a | 1.2.0 | [The session server](r14a-session-server.md) | A second template vs an option, raw WebSockets vs SignalR for engine clients, a versioned handshake, strict source-generated JSON, sessions that outlive connections with resume tokens and a replay buffer, reliable vs droppable messages, rooms as actors on channels vs locks and Orleans, a fixed tick that skips instead of queueing, one bounded queue per connection, limits on everything, cross-site WebSocket hijacking, draining with StoppingAsync, testing WebSockets, one tool for several templates |
| R14b | 1.3.0 | [Session server options](r14b-session-options.md) | Options that add and never take away, encodings picked per connection by subprotocol, MessagePack with the JSON shapes, the access token in hello instead of the URL, JWT checks against an authority or a shared key, development tokens with an in-memory key, a write-behind archive the room never waits for, presence as expiring heartbeats in Redis/Valkey, UDP with LiteNetLib and what it leaves unprotected, one connection interface for two transports, testing with real services |
| R14c | 1.4.0 | [Media](r14c-media.md) | An option on ek-api instead of a template, FFmpeg as a separate process with our own wrapper vs Xabe.FFmpeg, FFMpegCore and native bindings, treating uploads as attacks (protocol and container allowlists, no shell, time limits), probing before converting, HLS and MP4 from one run, loudness normalisation, HLS from a private bucket by rewriting playlists, which failures retry, distribution FFmpeg and the GPL, clips made at test time |
| 1.5 | 1.5.0 | [Hardening](v1.5-hardening.md) | What "done" means for a template, pinning by SHA and digest and who updates the pins, staying on an LTS runtime with Dependabot ignore rules, image scanning vs package audit, a passive DAST scan in CI, API breaking-change checks from OpenAPI documents, coverage as a report not a gate, testing upgrades from every release, a check-then-act race in a quota counter, reading a scan's 500s as bugs, migrating off a retired SDK |

## How to read them

- Read them in order the first time. Each release builds on the one before, and later docs refer
  back ("the interceptor from R03") instead of explaining again.
- Each doc has the same shape: what the release added, then one section per decision with
  **The choice**, **Why**, **Alternatives** and **Trade-offs**, a short code excerpt from the
  repository, and a "Try it" list at the end.
- Code excerpts are trimmed. The file path above each one points at the full source under
  `templates/ek-api/` (the template) or `src/` (the `ek` tool). Lines starting with `#if` are
  template conditions, explained in R01.
- When a doc says "we" it means the template's authors: decisions were made with Erkman in the
  project thread and the reasons recorded at the time.

## Writing the next one

For a new release, copy the shape of the latest doc into `rNN-<topic>.md` and add a row to the
table above. Cover every choice a reader might question: each new library (and the ones rejected),
each pattern, each folder or project added, and each rule added to the catalog. Prefer one honest
trade-off over a list of benefits.
