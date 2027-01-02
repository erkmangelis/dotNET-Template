# Changelog

All notable changes to the template package. Versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.10.0] - 2027-01-02

What the example apps had to build by hand for billing, people without accounts, live rooms and
sensor charts, and three races found while looking for them. The learning doc is
[docs/learning/v1.10-safe-limits-and-strangers.md](docs/learning/v1.10-safe-limits-and-strangers.md).

### Added

- `--billing simulated`: a payment provider that runs inside the API, for demos, tests and building
  billing screens before picking a real one. Checkout, a payment page's two anonymous calls
  (`GET`/`POST /v1/billing/simulated/checkouts/{id}`), test cards (4242 4242 4242 4242 pays,
  4000 0000 0000 0002 is declined, any other number is refused), monthly renewals, cancelling at the
  period's end, and signed webhooks that go through the same handling as Stripe's and iyzico's. Its
  state is in a context of its own (`SimulatedProviderDbContext`). It refuses to start in Production
  unless `Billing:Simulated:AllowInProduction` is set.
- Plan prices: `Billing:Currency` and `MonthlyPrice` / `PerMember` on each plan, shown by
  `GET /v1/billing/plans` as `price`.
- `Entitlements.TryUseCountedAsync` (and `HoldAsync`, `HoldEachAsync`) for limits on how many exist
  at once ("3 projects"): checks and holds a per-organization lock on the meter until the save
  (a PostgreSQL advisory lock, a SQL Server application lock, or a lock in the process on SQLite).
- `SecretLinks`: links for people without an account (a booking to change, a ticket to answer):
  256-bit tokens, stored as SHA-256, malformed ones refused before a query, optionally sealed with
  data protection to repeat them in a later email. `docs/public-access.md` is the recipe for public
  forms and secret links.
- `RateLimitPolicies.PublicForm` (10 a minute per address, `RateLimiting:PublicForm`) for anonymous
  writes.
- `--timeseries`: minute and hour summary hypertables (`ReadingsPerMinute`, `ReadingsPerHour`) kept
  up to date by `ReadingRollup` in the background, late readings summed up again, retention per
  table (`MinuteRetentionDays`, `HourRetentionDays`), and `GET /v1/readings/{sensorId}/series`,
  which reads the raw, minute or hour table as `SeriesPlan.For` picks for the range.
- `ek-session`: `RoomRegistry.Open(name, game)` opens a room from server code with a game made for
  it; `IRoomGame.TakeRefusal()` lets a game say why it refused a join or an input (a code and a
  message instead of `join-refused` or `bad-input`); signed join tickets (`RoomTickets`,
  `RoomTickets:Key`, an optional `ticket` on `join`) give a member a role (`RoomMember.Role`);
  `docs/rooms.md` has the numbers for a collaboration server and for a live audience.

### Changed

- The global rate limit belongs to the credential a request came with: each API key has a budget of
  its own (before, a key shared its owner's), then the signed-in user, then the address. Other
  credentials get the same with a `CallerCredential.ClaimType` claim.
- Callers who are not signed in must send an `Idempotency-Key` of at least 32 characters (a UUID);
  a shorter one answers 400. They share one space of keys, so a short key could be guessed.
- The billing webhook handling moved from the endpoint into `BillingWebhooks.HandleAsync`, so a
  provider inside the app delivers its events through the same checks.

### Fixed

- Invitations sent at the same moment could all take the last seat of a plan: with one seat free,
  eight invitations sent at once all went through. Inviting, accepting and claiming invitations now
  check the seats under the meter's lock.

## [1.9.1] - 2026-12-31

Updates you can trust more: what moving the dispatch example from 1.5.0 to 1.9.0 showed `ek update`
missed. The learning doc is [docs/learning/v1.9.1-trustworthy-updates.md](docs/learning/v1.9.1-trustworthy-updates.md).

### Changed

- `ek update` builds a copy of the project with your side of every conflict kept when the merge
  leaves conflict markers, and lists its errors. Before, it skipped the build until every marker
  was resolved, so a cleanly merged line that did not compile went unnoticed.
- `ek update` checks files with conflict markers for lines and types both sides added outside the
  markers (before, only files without conflicts were checked), and checks that every "your project"
  side is your file's text.
- `ek update` notes a setup call the template adds to one file that your project already has in
  another (`UseWebApp()` in `ApiDefaults.cs` and in `Program.cs`).
- `ek update --set web=true` leaves out the starter `web/src/main.ts` and `style.css` when the
  project already has files of its own in `web/src/`; they are listed as "left out".
- `ek remove-example` for options that need the sample (modules, messaging, Meilisearch, gRPC,
  documents and the others in `no-example-standalone-options`): once the sample's files are gone,
  it marks `template-origin.json` with `"exampleRemoved": true`, and `ek update` leaves the sample's
  files out from then on. It used to refuse, so every update brought the sample's tests and docs back.

### Fixed

- With `--messaging` and no `--tenancy`, the generated `AppEvents.cs` had a `;` on a line of its
  own and two empty `{ }` initializers.
- `ek-session` with `--codec messagepack`: a client that resumed on the other codec could get one
  room state frame in the old encoding, when a tick encoded it just before the resume. State for
  the old codec is now dropped; the next tick sends it in the new one.
- With `--tenancy database` on SQL Server, two runs dropping the same organization's database at
  once could deadlock, and the run SQL Server picked as the victim failed while the other was still
  dropping. The drop is now tried up to three times.

## [1.9.0] - 2026-12-31

Turning an option on in a project that already exists, a handful of fixes found by the example
apps, and app events that survive a crash. The learning doc is
[docs/learning/v1.9-turn-options-on.md](docs/learning/v1.9-turn-options-on.md).

### Added

- `ek update --set <option>=<value>`: changes options of a project at the version `ek` carries. It
  makes the template twice (the project's options and the new ones), merges the difference like an
  update, keeps the migration folders the project has and adds an `Enable<Option>` migration per
  database context after the build, lists new `.env.example` settings and the docs to read. Options
  the rules imply are changed too and named. Turning an option off, changing the database, sign-in,
  jobs, billing, search or messaging is refused with what happens to the data and a guide;
  `architecture`, `tenancy` and the session `transport` cannot change after `ek new`.
- With `--messaging`, `AppEvents.PublishAsync(outbox, event)` puts an app event in the outbox in
  the same transaction as the change; the API delivers it to the real-time, webhook and search
  listeners from a durable local queue, also after a crash. The notes sample uses it.
- With `--messaging` and `--worker`, the worker has a send-only bus (`AddMessaging(listen: false)`):
  it sends through the outbox and never handles messages; compose and the Aspire AppHost give it
  the broker.
- With `--tenancy database`, reading a main-database table (organizations, memberships, accounts,
  sessions) after `TenantContext.Enter` throws an `InvalidOperationException` that says so, instead
  of returning nothing from the organization's database.
- With `--timeseries`, `migrationBuilder.CreateHypertable(table, timeColumn, chunkInterval)` for
  time-series tables of your own; the readings migration uses it.
- `docs/api.md` (`ek-api`) and `docs/protocol.md` (`ek-session`) list the routes and paths Ekin
  itself uses for the chosen options.
- Docs: when a room game's input counts (it waits for the next tick), and why the project name
  should be the product's (it becomes the root namespace).

### Changed

- `ek update` warns about a file it added that declares a type your project already has elsewhere,
  and about short lines (ignore entries, CI steps) both sides added to a settings file.
- `ek remove-example` names the migration command for every database context it kept.

### Fixed

- Every `ek` command refuses a flag it does not use (`ek update --web true` used to update and
  ignore it; it now points to `--set`).
- With `--web`, a missing file (under `/assets`, or any path with a file extension) answers 404
  instead of the web page.
- `ek-session`'s own tests pass with `Rooms:AnnounceMembers` or `Rooms:AllowChat` set to false in
  `appsettings.json`: the test server turns them on for itself.

## [1.8.0] - 2026-12-31

A web app served by the project, live updates to one group, a way to drop the sample later, and a
way to report a problem. The learning doc is
[docs/learning/v1.8-web-and-groups.md](docs/learning/v1.8-web-and-groups.md).

### Added

- `--web` (`ek-api` and `ek-session`): a web app in `web/` (Vite and TypeScript, no framework) that
  builds into `wwwroot` and is served from the project's own origin, with hashed assets cached for
  good, `index.html` for the app's own routes, a same-origin Content-Security-Policy for pages, and
  the project's own paths (`/v{n}`, `/health`, `/openapi`; `/ws`, `/presence` in `ek-session`)
  never answered with the page. The Dockerfile builds it in a Node stage, CI builds it and runs
  `npm audit`, Dependabot updates its packages. In `ek-session` it replaces the Development test
  page and is served in every environment; a `/play/<room>` link opens it with the room filled in.
  See `docs/web.md` in the project.
- Real-time audiences (`ek-api --realtime` with accounts): an `AppEvent` with `OrganizationId`
  (with `--tenancy`) reaches the members connected to that organization, with `Permission` only
  those who hold it; `IRealtimePublisher.PublishAsync(RealtimeAudience, ...)` sends to one audience.
  Clients name the organization with `?organization=<id>`; SignalR clients join one group per
  audience, so a backplane carries group sends.
- `ek-session`: `IRoomGame.TakeDirectMessages()` sends a message to one member only (`direct`),
  for what must not be in the shared state; `Rooms:AnnounceMembers=false` leaves out
  `member-joined` and `member-left` in big rooms.
- `ek remove-example`: removes the sample feature from a project made with it, as a merge at the
  project's own version, keeping the migrations and adding a `RemoveExample` migration that drops
  the sample's table.
- `ek feedback` (`--suggest` for an idea): opens the GitHub issue form with Ekin's and .NET's
  versions, the operating system and the project's options filled in, for you to read and submit.
  `ek` points to it when it stops on an unexpected error or when `ek update` leaves a project that
  does not build. No error text goes into the form, and nothing is sent automatically.

### Fixed

- The database's compose health check asks over TCP (`pg_isready -h 127.0.0.1`). On a first start
  the PostgreSQL image runs its init scripts on a server that listens only on its socket, so a
  socket check passed before TCP clients could connect and the migrator sometimes failed (seen in
  CI with the PostGIS image).

## [1.7.0] - 2026-12-30

Start a project without the sample code, decide who may make an account, and the fixes the SQL
Server trial and the example apps asked for. The learning doc is
[docs/learning/v1.7-start-blank.md](docs/learning/v1.7-start-blank.md).

### Added

- `--example notes|none` (`ek-api`) and `--example dots|none` (`ek-session`). `none` starts with
  no sample feature: the platform, its tests and a marked place for the first feature. `ek-api`
  then serves only `/v1` (no `/v2` until you need one), ships migration sets without the notes
  table, and needs `--architecture compact` with `documents`, `messaging`, `fulltext`, `ai`, `rag`,
  `grpc` and `graphql` off, because those options show themselves on the notes (catalog rule
  `no-example-standalone-options`). `ek-session` starts with a `BlankGame` that refuses input.
  Tests that used the sample as their subject use test-only subjects instead (a test job, a
  published event, the API key scheme, the cache itself) or stay with the sample.
- `SignUp:Mode` (`Open`, the default, `InviteOnly` with `--tenancy`, or `Closed`) decides who may
  make an account, for registration and a first external sign-in alike. Admins add people with
  `POST /v1/admin/users` (permission `users.create`); the person gets an email with a code to
  choose their password.
- `POST /v1/invitations/claim` joins every pending invitation sent to the caller's verified email,
  so an account from an OpenID Connect provider links itself on its first sign-in.
- Member lists (`/v1/organizations/{id}/members`, the admin detail, the export) carry each member's
  email and display name.
- `RequireOrganizationRole(...)` and `RequireOrganizationManager()` endpoint filters for roles inside
  an organization.
- `docs/add-a-feature.md` in every `ek-api` project: one small feature built step by step (entity,
  table, contracts, endpoints, rules, tests) with the code and why, showing only the parts the
  project's options use. CI writes its code into each `--example none` project and builds and tests
  it, so the guide cannot go stale.
- `GET /v1/organizations/current`: the organization a request works in (the one named in
  `X-Organization-Id`, or the caller's personal one), with the caller's role and its language and
  time zone settings.
- `EmailLayout`: one layout for every email (header, paragraphs, a details table, a button and a
  footer), HTML-encoded; `EmailTemplates` uses it.
- `RecordMetadata.AsOf(time)`: saves inside it are stamped with that time, the audit included, for
  seed data and imports with a past.
- `[NotAudited]` on a property keeps it out of the audit and out of data exports. With `--geo`,
  geometry is audited as WKT text.
- `ek update` checks every file it merged without conflict markers and lists the ones that need a
  look: a type or a line both sides added and the merge kept twice, or a doc whose text the
  template replaced.
- `ek update` builds the project after a merge without conflicts and lists the compiler errors, so
  a merge that no longer compiles shows at once (exit code 1). `--no-build` skips it.
- `docs/database.md`: the code that depends on the database provider, to check when switching, and
  how to run with a login that is not `sa` on SQL Server.

### Changed

- The database is migrated before anything else opens a connection, so the first `dotnet run` on an
  empty SQL Server no longer fails while Hangfire's storage connects.
- `scripts/backup.sh` backs up SQL Server Express without `COMPRESSION`, which Express does not
  support.
- With OpenID Connect, accepting an invitation needs the token's `email_verified` claim.

### Fixed

- `ek update --to` a release older than the `ek` tool no longer passes options that release does
  not have (1.7.0's `--example` broke updates to 1.6.0).

## [1.6.0] - 2026-12-30

A fixes release: no new options. Six example apps built with Ekin found seven bugs and six places
where the docs or defaults led people wrong; this release fixes all thirteen. The learning doc is
[docs/learning/v1.6-fixes.md](docs/learning/v1.6-fixes.md).

### Added

- This repository runs CodeQL on its own code (the `ek` CLI and the workflows) on every pull request
  and push to `main`, for Scorecard's SAST check. `docs/supply-chain.md` explains the remaining
  Scorecard findings and what clears each one.
- `ek-session`: an `IRoomGate` decides which room names may be opened (`OpenRoomGate`, the default,
  allows every name as before), and `IRoomGame.CanJoin` lets a game refuse a member. New error codes
  `no-such-room`, `join-refused` and `chat-off`. `Rooms:AllowChat` (default `true`) turns chat off,
  and `Rooms:ListNames` (default `false`) decides whether `/presence` lists room names.
  `Rooms:MaxOpenedPerAddress` (default 10, 0 for no limit) caps the running rooms clients from one
  address have opened; past it, a join that would open a room answers `too-many-rooms`.
- `ek-session` projects with `--db postgres` get the `dotnet-ef` tool manifest
  (`.config/dotnet-tools.json`), and the deployment doc says how to add a migration.
- `AddUserOrKeyPolicy` takes an optional permission that the key's owner must hold.
- `MessageScope.RunAsync` (with `--messaging`) resolves internal services for a message handler.
- `ICountedMeter` for billing meters that are counted, not taken monthly (`MemberSeats` is the one
  shipped).
- Unit tests: `ErasureOrderTests`, and `Settings_files_name_each_setting_once` for every
  `appsettings*.json`.

### Changed

- Pinned GitHub Actions that still ran on Node.js 20 move to their Node.js 24 releases, in this
  repository and in generated projects: upload-artifact v7, download-artifact v8, docker/login v4,
  docker/metadata v6, docker/build-push v7, attest-build-provenance v4, setup-helm v5,
  setup-opentofu v2. GitHub already runs them on Node.js 24 with a deprecation warning; the new
  releases remove the warning.
- Enums are written by name in JSON responses and in audit changes (`JsonStringEnumConverter`);
  requests accept a name or a number. Clients that read enums as numbers must read names.
- `/presence` on `ek-session` gives counts only (`online`, `roomCount`, `servers`); room names come
  back only with `Rooms:ListNames=true`.
- With `--messaging`, startup fails when a message has both a saga and a plain handler
  (`AssertNoCombinedHandlers`): Wolverine used to give it to the saga alone without saying so.
- Generated CI writes every secret `compose.yaml` needs to `.env` for the selected options (storage
  keys, OIDC authority and audience, email sender and SMTP host, Meilisearch key, AI key, RabbitMQ
  password; on `ek-session` the Postgres and Redis passwords and a test signing key and token). This
  repository's acceptance runs that same step and checks `docker compose config` for every tested
  combination.
- Generated Dependabot ignores major versions of the `dotnet-ef` tool, like the EF packages.
- Docs: what stays in the main database under `--tenancy database` and how connections grow with the
  number of databases (`docs/tenancy.md`); the Wolverine rules for handlers (`docs/messaging.md`);
  `AGENTS.md` now matches the code (403 for an `X-Organization-Id` you are not a member of, where
  validation does not run, where generated code needs public types); the README lists Identity's
  full password rules and, with `--auth oidc`, that a removed person's API keys must be revoked.

### Fixed

- Erasing an organization deletes its tenant tables in foreign-key order, in one transaction, so a
  table another tenant table points at no longer blocks the erasure (it was name order, and retried
  forever).
- `--tenancy database`: startup migrations skip an organization whose database is gone and never
  create one, so an organization erased while an instance starts no longer comes back empty.
- API keys carry their owner's roles (and so permissions) with `--auth identity` and `external`, so a
  key can never pass a permission check its owner would fail.
- The billing page counts each meter that is not monthly from its own source; every such meter used
  to show the member count.
- The generated `appsettings.json` named `OutboundHttp` twice with `--auth identity` and
  `--fulltext meilisearch` or `--ai`, so the second block silently replaced the first.

## [1.5.0] - 2026-12-27

A hardening release: no new options. Generated projects pin what they build on, check more in CI,
and stay on .NET 10 LTS; three bugs that scans and flaky tests found are fixed; and upgrades from
every release since 1.0.0 are tested. The learning doc is
[docs/learning/v1.5-hardening.md](docs/learning/v1.5-hardening.md).

### Added

- Generated CI checks what it builds and runs: a Trivy scan of the built images (fails on high and
  critical findings that have a fix, `.trivyignore` for accepted ones), and on `ek-api` a passive
  OWASP ZAP scan of every route in the OpenAPI document (`.zap/rules.tsv` for accepted findings).
- `ek-api` pull requests get an `api-compatibility` job: the OpenAPI documents of the branch and of
  its base are compared with oasdiff, and a change that breaks existing clients fails the check.
  The integration test `OpenApi_documents_are_saved_for_the_compatibility_check` saves the documents
  when `OPENAPI_OUTPUT` is set.
- Code coverage with coverlet in every test project, shown as a table in the CI run's summary
  (ReportGenerator). A report, not a gate.
- This repository's CI runs `ek update` from 1.1.0, 1.2.0, 1.3.0 and 1.4.0 for `ek-api`, and from
  1.2.0, 1.3.0 and 1.4.0 for `ek-session` (new `session-update` job, `--update-from` in
  `scripts/acceptance-session.sh`). Every tag from 1.0.0 on is packed automatically, and
  `UpdateCoverageTests` fails when a released version has no update row.
- The acceptance scripts run the same Trivy and ZAP scans as the generated CI.

### Changed

- GitHub Actions in generated workflows are pinned by commit SHA (with the tag as a comment, which
  Dependabot keeps up to date), and the .NET base images by digest. Code scanning no longer reports
  unpinned dependencies in generated repositories, nor in this repository's test snapshots.
- `container.yml` asks for write permissions per job instead of for the whole workflow.
- Generated Dependabot ignores major updates of packages and images that move with .NET (Microsoft
  ASP.NET Core, EF Core and Extensions packages, Npgsql's EF Core provider, Roslyn, `dotnet/*`
  images), so projects are not offered .NET 11 packages. See `docs/security-scanning.md`.
- Aspire 17.0.2. The AppHost is a plain `Microsoft.NET.Sdk` project with `Aspire.Hosting.AppHost`
  and `Aspire.Hosting.Dotnet`, and starts the apps with `AddDotnetProject` by path; the retired
  `Aspire.AppHost.Sdk` and the project references are gone. The YamlDotNet pin stays (Aspire 17 still
  brings 18.1.0).
- Wolverine 6.68.4, Marten 9.64.2, Scalar 3.6.0, MiniExcel 2.0.1, Hot Chocolate 16.8.3, MailKit 5.2.0,
  OpenTelemetry 1.22.0, Microsoft.IdentityModel 8.26.0. All still MIT or Apache-2.0. Wolverine 7 and
  Marten 10 are left out on purpose: they need Npgsql 11, which breaks the .NET 10 EF Core provider
  (built for Npgsql 10) when it creates a database. They come with the move to the next LTS.
- The compose file passes `EXPOSE_OPENAPI` to `Api__ExposeOpenApi` (default `false`), for the ZAP scan.
- Catalogue rows X07, X09 and X10 (website, ZIP download, Create on GitHub) are Repository, not Planned.

### Fixed

- With `--billing`, two requests in a month's first use of a meter could refuse one of them with 402
  although the limit was not reached: the second request's update ran before the first had made the
  month's row, and it then read the row's existence as "over the limit". It now updates again once
  the row exists. This was the rare `Requests_at_once_cannot_take_more_than_the_limit` failure.
- With `--auth identity` or `external`, `GET /v1/auth/antiforgery` (and an unsafe request with the
  session cookie) over plain HTTP answered 500; it is now a 400 that says cookie sessions need HTTPS
  and points at the forwarded-headers settings.
- With `--db postgres`, text PostgreSQL cannot store (a NUL character in a JSON string, which
  JSON allows) answered 500; it is now 400.

## [1.4.0] - 2026-12-26

`ek-api` gets `--media`: uploaded video and audio converted with FFmpeg into files every browser and
phone can play, with the uploaded file treated as hostile input. Catalogue row F086 moves from Not
planned to Option. Defaults are unchanged. The learning doc is
[docs/learning/r14c-media.md](docs/learning/r14c-media.md).

### Added

- `--media` on `ek-api`. `POST /v1/media` with an uploaded file's id queues a Hangfire job; `GET
  /v1/media/{id}` returns status, progress, duration, size and, when ready, signed playback links.
  Video becomes HLS at 360p, 720p and 1080p (never above the source) with a master playlist, an MP4
  (H.264 and AAC, faststart) and a JPEG poster, all from one FFmpeg run. Audio becomes AAC normalised
  to EBU R128 loudness. Outputs live in private storage next to the upload.
- HLS playback without a public bucket: the API serves playlists at `/media-playlists/{id}/...` for a
  Data Protection token that names the media and expires, and rewrites segment lines into signed
  storage links, so players fetch segments from storage directly.
- Hostile-input handling: `ffprobe` first, with limits on duration, picture size, stream count and
  container (`Media:*`); `-protocol_whitelist file` and a container allowlist on every input; an
  argument list with no shell; a temp folder per job; a time limit that kills the process tree;
  `Media:MaxConcurrent`; compose CPU and memory caps (`MEDIA_CPUS`, `MEDIA_MEMORY`). Refused and
  timed-out files fail with a reason and are not retried.
- Events: `media.progress` over `--realtime`; `media.ready` and `media.failed` over `--realtime` and
  `--webhooks` (the worker records webhook deliveries too).
- With `--worker`, conversions run only in the worker; FFmpeg is installed from the Ubuntu package in
  the image that runs them. `MediaDbContext` has its own migrations for PostgreSQL, SQL Server and
  SQLite, an hourly cleanup of conversions whose file is gone, and organization export and erasure.
- Upload type detection recognises MP4, QuickTime, WebM, Matroska, M4A, MP3, AAC, WAV, Ogg and FLAC;
  with media on they are accepted and `Files:MaxSizeBytes` is 1 GB.
- Rules: `--media` needs `--storage s3` and `--jobs hangfire`; `ek` turns them on and says why.
- Integration tests make clips with FFmpeg's test sources at run time and cover a video and an audio
  conversion played back from RustFS, a corrupt file, a file over the limits, a time-out, playlist
  tokens and another user's media.

### Fixed

- A file refused for its type could fail to save when the list of accepted types made the reason
  longer than its 200-character column; the stored reason is now cut to fit.
- The generated CI's container job now writes the storage keys to `.env` when storage is on.
- With `--helm`, `helm test --logs` could fail with "pod not found" after the test passed: the test
  pod was deleted on success before its logs were read. It now stays until the next `helm test`.
- With `--tenancy database` on SQL Server, the app or worker could fail to start when an
  organization's database was dropped while startup migrations ran: SQL Server's provider wraps the
  connection error in an `InvalidOperationException`, which `MigrateAllAsync` did not catch. It now
  logs that database and goes on, as on PostgreSQL.

## [1.3.0] - 2026-12-26

`ek-session` gets its options: how clients connect and encode messages, sign-in, a database, shared
presence and Aspire, plus the `game` and `collab` presets. Defaults are unchanged, so a project
generated without the new options is the 1.2.0 server. The learning doc is
[docs/learning/r14b-session-options.md](docs/learning/r14b-session-options.md).

### Added

- `--codec json|messagepack`. With `messagepack`, a client that asks for the `ek-msgpack` WebSocket
  subprotocol gets MessagePack binary frames (MessagePack-CSharp, MIT); the messages keep their
  JSON shape and are checked by the same strict JSON contracts. Each connection keeps its own codec,
  so browsers on JSON and engines on MessagePack share rooms; room state is encoded once per codec
  per tick. An unknown subprotocol gets 400 before the upgrade.
- `--auth none|token`. With `token`, every `hello` carries `accessToken`, a JWT checked for
  signature, issuer, audience and expiry (Microsoft.IdentityModel, MIT): against an OpenID Connect
  authority's rotating keys (`Auth:Authority`) or a shared HS256 key (`Auth:SigningKey`,
  `Auth:Issuer`). The name and user come from the token; only the same user can resume a session.
  A missing or bad token closes with 4004 (`unauthorized`). In Development, `POST /dev/token`
  issues test tokens with a key made up at start, and the test page uses it.
- `--db none|postgres`. Chat lines and round results go to PostgreSQL through EF Core, written in
  batches by a background archive so a room never waits on the database (a full queue drops and
  counts). A member who joins gets the room's latest chat as a `history` message. `IRoomGame` gains
  `TakeResult()` for a game to report a finished round. Chat older than
  `Database:ChatRetentionDays` (30) is deleted hourly. Migrations, a readiness check, compose and
  Testcontainers tests come with it.
- `/presence` in every project: people online and members per room. `--presence redis` shares it
  across server instances through Redis or Valkey (StackExchange.Redis, MIT; compose runs Valkey):
  each server writes its counts every few seconds with an expiry, so a dead server drops out.
- `--transport websocket|udp`. With `udp`, a LiteNetLib (MIT) listener on `Udp:Port` (5091) sits
  beside the WebSocket endpoint and speaks the same protocol: reliable ordered for events,
  unreliable for room state. Clients connect with `Udp:ConnectionKey` and optionally a codec name.
  UDP packets are not encrypted; the docs say what that means.
- `--aspire`: an AppHost that starts the server with PostgreSQL and Valkey when chosen.
- Presets `game` (UDP, MessagePack, tokens) and `collab` (tokens, PostgreSQL, Redis presence,
  Aspire). The generated `docs/clients.md` has Godot (GDScript) and Unity (C#) clients, and a
  LiteNetLib client with `--transport udp`.
- `scripts/acceptance-session.sh` takes every option; in compose it also checks `/presence`, signs
  its own tokens with `--auth token`, and checks chat history with `--db postgres`. CI runs it for
  every row of `ek matrix --template session` (presets, pairwise and every value). Snapshot tests
  also pin the `game` and `collab` presets.

### Fixed

- With `--transport udp`, a stop that overlapped disposal could crash in LiteNetLib's `Stop` (two
  threads past its running check); the transport now stops once. With `--presence redis`, a second
  stop no longer touches a closed connection.
- `ek-session` in compose no longer fails to start when `ALLOWED_ORIGIN` is empty: blank entries
  in `Server:AllowedOrigins` are ignored.

## [1.2.0] - 2026-12-26

A second template: `ek-session`, a real-time session server, and an `ek` that knows there is more
than one template. The learning doc is [docs/learning/r14a-session-server.md](docs/learning/r14a-session-server.md).

### Added

- The `ek-session` template (identity `Ekin.Templates.Session`, in the same `Ekin.Templates`
  package): an ASP.NET Core server whose clients hold a WebSocket open at `/ws`. A versioned `hello`
  handshake starts a session; a 128-bit resume token brings it back after a dropped connection,
  with the reliable messages it missed (or fresh room state when too many were missed). Rooms are
  actors on a bounded channel, each running its `IRoomGame` on a fixed tick (`Rooms:TickRate`, 20)
  on `TimeProvider`, skipping late ticks instead of queueing them. Every connection has one bounded
  send queue and one writer, and a client whose queue fills is closed (4002), never waited for.
  Limits on message size, messages per second (token bucket), connections per IP, sessions, rooms
  and members; an origin allowlist against cross-site WebSocket hijacking; graceful draining
  (`server-closing`, 1012, 503 and a failing `/health/ready` while stopping); OpenTelemetry metrics
  on the `<Project>.Server` meter; a dots sample game and a Development-only browser test page; a
  k6 WebSocket load test; unit and WebSocket integration tests; a Dockerfile and compose with the
  Cloudflare Tunnel profile; docs (`protocol.md`, `rooms.md`, `deployment.md`, `load-testing.md`);
  and `--agents` with recipes for a new room game and a new protocol message.
- `ek new --template <template>` (`-t`; `api`, `session`, a short name or an identity), asked
  interactively when nothing else is given. `ek templates` lists them. `ek list`, `ek schema` and
  `ek matrix` take `--template`. `ek new --spec`, `ek check` and `ek update` use the template the
  spec or `template-origin.json` names; with none it is `ek-api`, as before.
- `catalog/templates.json` lists the templates; `catalog/session/` holds `ek-session`'s options and
  presets (`minimal`, `assisted`); `schemas/ek-session-spec.schema.json` its spec schema.
- `ek matrix` adds a row for any option value no preset or pairwise row covers, so a template with
  a single option still tests every value. The `ek-api` matrix is unchanged.
- CI: a `session-acceptance` job runs `scripts/acceptance-session.sh` for every row of
  `ek matrix --template session`: build, format, tests, vulnerable packages, style and analyzer
  rules, gitleaks, and in docker compose a real WebSocket session with a resume, the k6 load test,
  and a stop that must tell connected clients to come back. Snapshot tests pin `ek-session`'s output
  for every `--agents` value.

### Changed

- The NuGet packages (`Ekin.Templates` and the `Ekin` tool) link to the project website,
  [getekin.dev](https://getekin.dev), as their project URL, and show the Ekin logo as their icon
  (`assets/icon.png`, rendered from `assets/icon.svg`). The source link still points at GitHub.
- The README links are full GitHub addresses: nuget.org shows the README on the package page,
  where relative links led nowhere. The `Ekin.Templates` description and tags name both
  templates, and the tool's README installs from nuget.org and shows `--template session`.

## [1.1.0] - 2026-12-24

Closes the five OWASP ASVS Level 2 gaps the 1.0 review listed ([docs/asvs-l2.md](docs/asvs-l2.md)),
in projects with local accounts (`--auth identity` or `external`). Their guide is the generated
project's `docs/account-security.md`.

### Added

- Breached passwords are refused: every new password is checked against Have I Been Pwned's range
  API (k-anonymity: five hex characters of the SHA-1 hash leave the server, answers padded). If the
  service cannot be reached the password is accepted and a warning logged. `BreachedPasswords:Enabled`
  turns it off.
- Sessions: every sign-in is a row in the new `UserSessions` table, and its id is in the bearer token,
  refresh token and cookie. `GET /v1/auth/sessions` lists them, `DELETE /v1/auth/sessions/{id}` ends
  one, `DELETE /v1/auth/sessions` ends all but the current one. An ended session's tokens and cookie
  answer 401 on their next request. A password change or reset ends every other session at once.
- Re-authentication: changing the email, two-factor settings, passkeys, linked logins or API keys,
  and deleting the account or an organization, need a sign-in in the last five minutes, or
  `POST /v1/auth/reauthenticate` with the password (plus a code with MFA) or a passkey. Otherwise
  they answer 403 with `"code": "reauthentication_required"`. `.RequireRecentSignIn()` protects a
  new endpoint the same way.
- Data Protection keys are encrypted at rest with a certificate (`DataProtection:Certificate`, PEM or
  base64 of PEM; `DataProtection:PreviousCertificates` for rotation). `scripts/dataprotection-certificate.sh`
  makes one; compose, the Helm values, the OpenTofu recipe and CI supply it.
- A security log: sign-ins, failures, sign-outs, ended sessions, re-authentication and every
  credential change are written under the `<Project>.Security` log category with fixed event ids,
  the user id and IP, never an email or secret.
- `docs/learning/v1.1-account-security.md`.
- CI updates projects generated with 1.0.0 as well.

### Changed

- `POST /v1/auth/logout` ends the current session for bearer tokens too, not only cookies.
- `docs/asvs-l2.md`: V6, V7, V11 and V16 are met by the template; the gaps table now says how each
  was closed.

### Upgrading from 1.0

- **Projects with accounts need a Data Protection certificate outside Development**, or they refuse
  to start. Run `bash scripts/dataprotection-certificate.sh` and set the line it prints as
  `DATAPROTECTION_CERTIFICATE` in `.env` (compose) or `DataProtection__Certificate` in the app's
  Secret (Kubernetes). To deploy before you have one, set `DataProtection__AllowUnencryptedKeys=true`.
  Keys made before stay readable; nobody is signed out.
- `ek update` brings the `AccountSecurity` migration (the `UserSessions` table). Tokens issued
  before the update keep working and become sessions at their next refresh.
- Clients that change the email, two-factor settings, passkeys or API keys long after signing in
  should handle 403 `reauthentication_required` by asking for the password and calling
  `POST /v1/auth/reauthenticate`.
- The API calls `api.pwnedpasswords.com` when a password is set. On a network without internet
  access, set `BreachedPasswords__Enabled=false`.

## [1.0.0] - 2026-12-23

R12c, the public release: the last of R12's three parts. Ekin is on nuget.org from this version.

### Added

- Publishing to nuget.org: after the GitHub release, the release workflow pushes `Ekin.Templates`
  and `Ekin` to nuget.org through Trusted Publishing (a one-hour key from GitHub's OIDC token, no
  stored API key), once a maintainer approves the run in the `nuget` environment.
- `LICENSE` (MIT) and the licence in both packages.
- `SECURITY.md`: how to report a vulnerability privately, and which versions get fixes.
- OpenSSF Scorecard: `.github/workflows/scorecard.yml` scores the repository's supply-chain
  practices on every push to main and weekly, and publishes the result.
- The repository's workflows reference every action by commit SHA (tag kept as a comment), so a moved
  tag cannot change what CI or the release runs.
- `docs/asvs-l2.md`: the template reviewed against OWASP ASVS 5.0 Level 2, with the five gaps that
  remain and what a project does about each.
- A GitHub template repository, `erkmangelis/ekin-api-template`: after the nuget.org publish, the
  release workflow regenerates the starter project (Identity accounts on PostgreSQL, named
  `MyService`) and pushes it there with the release's tag.
- `docs/learning/r12c-public-release.md`.
- CI updates projects generated with 0.17.0 and 0.18.0 as well.

### Changed

- The install commands in the README and docs use nuget.org: `dotnet new install Ekin.Templates`,
  `dotnet tool install --global Ekin`.
- The release workflow's token permissions are set per job; the workflow-wide default is read-only.

### Fixed

- With `--aspire`, restore failed with NU1903: Aspire.Hosting 13.6.5 brings in YamlDotNet 18.1.0, which
  now has a known vulnerability (GHSA-r5w3-c3gf-w53h). The AppHost pins YamlDotNet 18.1.2.
- With `--tenancy database`, two erasures of the same organization at once (the cleanup loop and a
  run started by hand, or two instances) could fail: the second tried to drop a database the first
  had just dropped. Dropping is now safe to run twice at once, and one process runs one cleanup at a
  time. Seen as a rare failure of `ComplianceTests` in CI.
- In Development, the confirmation and reset links the development email sender logs are no longer
  HTML-encoded (`&amp;` instead of `&`), so they work when pasted into a browser.
- In Development, a malformed request such as a confirmation link without its code answers 400
  instead of 500.

## [0.18.0] - 2026-12-11

R12b, docs and agent guidance: the second of R12's three parts on the way to 1.0.

### Added

- `--agents copilot` and `--agents all`. `copilot` adds `.github/copilot-instructions.md` and
  path-specific `.github/instructions/*.instructions.md` files; `all` adds the Claude and Copilot
  adapters together.
- Scoped agent guidance in generated projects (any `--agents` value but `none`): `AGENTS.md` files
  in `tests/`, `src/<Name>.Api/Data/`, `src/Modules/`, `deploy/` and `monitoring/` when those folders
  exist, listed in the root `AGENTS.md` under "Scoped guidance".
- Workflow recipes in `.ai/workflows/` (add a feature, add a migration, review a change) and a task
  handoff folder `.ai/tasks/` with its format.
- `AgentGuidanceTests` in the generated unit tests: fails when guidance names a path that does not
  exist, a scoped `AGENTS.md` is not listed, a `CLAUDE.md` import is missing, or a Copilot file
  differs from the `AGENTS.md` it repeats.
- Repository docs: `docs/catalogue.md` (every planned feature with its status, where it lives and
  its release), `docs/modules.md` (option to guide), `docs/decisions/` (architecture decision
  records 0001 to 0013), `docs/upgrading.md` (running `ek update`, what to check per version),
  `docs/adoption.md` (bringing an existing project up to the baseline step by step) and
  `docs/conventions.md` (how changes to Ekin are made).
- `docs/learning/r12b-docs-and-agent-guidance.md`.

### Changed

- The root `AGENTS.md` ends with "Before you stop" (report the checks run, update docs, leave a
  handoff for unfinished work, no destructive or outward-facing commands unless asked) instead of a
  tests section, which moved to `tests/AGENTS.md`. Helm and monitoring rules moved to their folders.
- The README links the new docs and describes every `--agents` value.

## [0.17.0] - 2026-12-11

R12a, the rename to Ekin: the first of R12's three parts on the way to 1.0. Ekin is Turkish for
"a sown field", and ek means "sow!".

### Changed

- The template package is now `Ekin.Templates` (it was `Erkmangelis.Templates`) and the template
  identity `Ekin.Templates.Api` (it was `Erkmangelis.Templates.Api`). The `ek-api` short name and
  every option are unchanged.
- The tool package is now `Ekin` (it was `Erkmangelis.Ek`): `dotnet tool install --global Ekin`. The
  command is still `ek`.
- The repository's projects, namespaces and solution are `Ekin.Templates`, `Ekin.Cli`,
  `Ekin.Cli.Tests`, `Ekin.Templates.Tests` and `Ekin.slnx`.
- `ek update` downloads versions published as `Ekin.Templates` from nuget.org first, then from the
  GitHub release.

### Added

- `ek update` across the rename: `catalog/modules.json` records the former names and the last
  version published under them (`formerNames`), so the tool finds 0.16.0 and older as
  `Erkmangelis.Templates.<version>.nupkg`, accepts the old identity in `template-origin.json`, and
  the update rewrites that file to the new names. The spec schema accepts both. CI updates projects
  from 0.16.0 as well.
- `docs/cli.md#moving-from-the-erkmangelis-packages`: how to swap the tool and update a project.

## [0.16.0] - 2026-12-10

R11c, API styles and deployment: four new options, the last of R11's three parts.

### Added

- `--grpc`: a `Notes` gRPC service (Grpc.AspNetCore 2.85, Apache-2.0) from
  `Features/Grpc/notes.proto` (package `notes.v1`): create, get, update and delete with optional
  optimistic concurrency (`ABORTED` when stale), a paged list with the same filters as REST and a
  server-streamed export behind the `NoteExport` flag. Its own HTTP/2-only port 8081 (`Grpc:Port`;
  published as `GRPC_PORT`, 8082 on the host with `--auth oidc` because Keycloak has 8081),
  `grpc.health.v1` tied to the readiness checks, reflection in Development, 1 MB message limit.
  Integration tests use the generated client.
- `--graphql`: Hot Chocolate 16.8 (MIT) at `/graphql`: cursor paging with total count, filtering
  and sorting on title and dates, projections, a DataLoader for single notes, mutations, error codes
  (`NOTE_INVALID`, `NOTE_NOT_FOUND`, `NOTE_DUPLICATE_TITLE`, `NOTE_STALE`, `NOTE_LIMIT_REACHED`),
  explicit field binding, a depth limit (`GraphQL:MaxDepth`), introspection, schema downloads and the
  Nitro IDE in Development only. Every Hot Chocolate server package depends on
  `ChilliCream.Nitro.App`, under the ChilliCream License 1.0 (free, not OSI-approved); see
  `docs/graphql.md`. Turns PostgreSQL on when `--db` is none.
- `--helm`: a Helm chart in `deploy/helm/<app>`: API and worker Deployments, migrations as a
  pre-install/pre-upgrade hook Job from the migrator image, Service (with the gRPC port as h2c),
  Ingress (and a gRPC Ingress), HPA, PDB, NetworkPolicy, ServiceMonitor, `helm test`, restricted
  pod security, settings from an existing Secret. `scripts/kind-deploy.sh` installs it on a kind
  cluster with compose's backing services; the project's CI gets a `kubernetes` job and the
  Container workflow publishes the chart to `oci://ghcr.io/<owner>/charts`.
- `--iac none|hetzner`: an OpenTofu (MPL-2.0) recipe in `deploy/tofu`: one Hetzner Cloud server with
  a firewall, a fixed IP and a volume; cloud-init installs k3s, CloudNativePG 1.30 with PostgreSQL 18
  (with PostGIS or pgvector as the options need), Traefik with Let's Encrypt and the chart through
  k3s's Helm controller. CI formats and validates it. Means `--helm`, and PostgreSQL when `--db` is
  none.
- `NoteService`: REST, gRPC and GraphQL share one write path for notes (limits, ownership, cache
  removal, events, outbox messages).
- Catalog rules `graphql-needs-database`, `helm-without-sqlite`, `iac-needs-helm`,
  `hetzner-runs-postgres` and `hetzner-one-postgres-image`. `saas-api` gets `--helm`, `service`
  gets `--grpc`.
- Guides: `docs/grpc.md`, `docs/graphql.md`, `docs/kubernetes.md`, `docs/infrastructure.md`.
  Learning doc: `docs/learning/r11c-api-styles-and-deployment.md`.

### Changed

- Microsoft.* 10.0.15 packages (and `dotnet-ef`) to 10.0.16, because
  Microsoft.AspNetCore.Identity.EntityFrameworkCore and System.Formats.Cbor 10.0.15 have published
  advisories. Microsoft.Bcl.Cryptography is pinned to 10.0.16 with `--auth oidc|external` and with
  Aspire on SQL Server, whose dependencies bring vulnerable versions.
- The acceptance script takes `--grpc`, `--graphql`, `--helm` and `--iac`. CI updates a project
  generated by 0.15.0, and a new `kubernetes` job deploys the chart to kind for two combinations.

## [0.15.0] - 2026-12-09

R11b, AI and retrieval: two new options, the second of R11's three parts.

### Added

- `--ai none|openai|ollama`: model calls through Microsoft.Extensions.AI (MIT): `POST /v1/ai/chat`,
  `POST /v1/ai/chat/stream` (server-sent events: `delta`, then `usage`, or `error`) and
  `POST /v1/notes/{id}/summary`. Code asks for `IChatClient`; the pipeline adds OpenTelemetry
  (GenAI conventions) and `MeteredChatClient`, which checks limits before each call and records
  its tokens and cost (`AiUsage` table, costs in millionths, from `Ai:Prices`) after it, also for a
  stream the caller stopped. Limits: tokens per user per day, tokens per organization per month
  (with `--tenancy`) and an app-wide monthly budget, answered with 429 and the limit's name.
  `GET /v1/ai/usage` reports them; `GET /v1/admin/ai/usage` totals usage by model and operation
  (new permission `ai.manage`). `openai` calls any OpenAI-compatible API with a key; `ollama` runs
  Ollama (MIT) with phi4-mini in compose and Aspire through the same OpenAI-compatible client, with
  no key. Model calls go through the outbound HTTP client `Ai` (host allowlist, timeouts, retries).
  A feature flag (`Ai`) turns everything off; billing gets the plan feature `ai`. Organization
  export and deletion cover the usage records. Turns PostgreSQL on when `--db` is none.
- `--rag`: retrieval over the caller's own notes with pgvector (Pgvector.EntityFrameworkCore, MIT).
  Note changes queue the note (app events), and a background loop cuts it into overlapping chunks,
  embeds them (charged to the note's owner, waiting out a used-up limit) and stores them in a
  `vector(768)` column with an HNSW index. `GET /v1/notes/similar` and `POST /v1/ai/ask`, which
  answers from the nearest chunks with numbered sources and makes no model call when there are
  none. Queries filter by owner and organization with pgvector's iterative index scans. Admins
  see the index (`GET /v1/admin/ai/index`) and rebuild it. Means `--ai ollama` when `--ai` is
  none; needs `--db postgres`. The database image is `pgvector/pgvector:1.0.0-pg18`, or
  TimescaleDB's image (which has pgvector) with `--geo` or `--timeseries`.
- Preset `assistant`: Identity accounts on PostgreSQL, Ollama chat, retrieval, full-text search,
  in-process jobs and an in-memory cache.
- Guide: `docs/ai.md`. Learning doc: `docs/learning/r11b-ai.md`.

### Changed

- The acceptance script takes `--ai` and `--rag`, and in compose checks that the AI usage report
  answers (no model is pulled or called in CI). CI updates a project generated by 0.14.0.
- Packages are current within .NET 10's 10.x line; the 11.0 packages wait for .NET 11.

## [0.14.0] - 2026-12-06

R11a, specialized data and search: four new options, each a working example with its own tests and
guide. The first of three parts of R11 (search, AI and specialized data).

### Added

- `--fulltext none|postgres|meilisearch`: full-text search over notes at `GET /v1/notes/search`,
  ranked, paged, with `<mark>` snippets that are safe to show as HTML. Search reads a table of its
  own (`SearchDocuments`), fed by the app's events after every save and rebuilt by platform admins
  (`POST /v1/admin/search/rebuild`, new permission `search.manage`) or by itself when it is empty.
  `postgres` uses PostgreSQL's own engine: a stored, weighted `tsvector` column with a GIN index,
  `websearch_to_tsquery`, `ts_rank` and `ts_headline`. `meilisearch` uses Meilisearch Community
  Edition (MIT) over plain HTTP through an outbound client, with typo tolerance and prefix search;
  rows reach it through an outbox with retries, and `POST /v1/admin/search/reindex` builds a fresh
  index and swaps it in without downtime. Meilisearch runs in compose, Aspire and the tests, and
  works with every database. The `saas-api` preset turns on `--fulltext postgres`.
- `--geo`: places on the map with PostGIS through NetTopologySuite (`/v1/places`): a
  `geography(point, 4326)` column with a GiST index, nearby search in metres nearest first, and the
  places in a map area as GeoJSON (`application/geo+json`).
- `--timeseries`: sensor readings in a TimescaleDB hypertable (`/v1/readings`), Apache-2 features
  only: batch ingestion of up to 1,000 readings that skips repeats, ranges, `time_bucket` averages,
  minimums and maximums, each sensor's latest reading, and a retention loop that drops whole chunks
  (`Readings:RetentionDays`, 90).
- `--docstore none|marten`: checklists stored as JSON documents with Marten (MIT) in a `documents`
  schema (`/v1/checklists`): nested items and tags with no migration for their shape, LINQ queries
  into the JSON served by a GIN index, optimistic concurrency, and with `--tenancy` one tenant per
  organization (conjoined tenancy), included in organization export and deletion.
- Places, readings and search live in contexts of their own with their own migrations, and are
  part of organization export and deletion. The database image follows the options: PostGIS,
  TimescaleDB (`-oss`), or TimescaleDB's image with PostGIS for both.
- Preset `telemetry`: Identity accounts on PostgreSQL with places, readings, full-text search,
  in-process jobs, an in-memory cache and monitoring.
- Guides: `docs/search.md`, `docs/geospatial.md`, `docs/time-series.md`, `docs/document-store.md`.
- Learning doc: `docs/learning/r11a-data-and-search.md`.

### Changed

- `ek matrix` builds the pairwise rows one at a time (the AETG method) instead of scoring every
  supported combination, which grew to tens of millions with the new options. CI now runs 34
  acceptance rows. `SpecResolver.SupportedCombinations` takes fixed values, so "can these values
  occur together?" is answered without listing every combination.
- The acceptance script takes the four new options, and with no sign-in checks that search finds
  a new note, a place is found nearby, a repeated reading is stored once and a checklist is found
  by its tag in the containers.
- `AuditableEntityInterceptor` stamps the organization through `ITenantDbContext`, so feature
  contexts with tenant-owned rows get it too.
- Package updates: WolverineFx 6.67.1, AWSSDK.S3 4.1.4, SkiaSharp 4.159.0, Microsoft.IdentityModel
  8.25.0, SQLitePCLRaw 2.1.14, xunit.v3 4.0.4.

### Fixed

- Notes created by a CSV, Excel or job import now raise `note.created`, like notes created one by
  one, so webhooks, real-time clients and search see them.

## [0.13.0] - 2026-12-04

R10d, running organizations: their history, suspension, data export, deletion and approvals. The last
of four parts of R10 (Tenancy and SaaS). Everything comes with `--tenancy` (and so with `--billing`);
there is no new option.

### Added

- Audit entries record the organization their record belongs to. Owners and admins read their
  organization's history at `GET /v1/organizations/{id}/audit` (with `from`, `to` and paging up to
  10,000 entries deep); platform admins read any organization's at
  `GET /v1/admin/organizations/{id}/audit`. With `--tenancy database` each page merges the main
  database (the organization, settings, members) with the organization's own.
- Platform admins see an organization with its members and state at `GET /v1/admin/organizations/{id}`
  and suspend it with a reason (`PUT`/`DELETE /v1/admin/organizations/{id}/suspension`, new permission
  `organizations.manage`). A suspended organization's data endpoints answer 403; its members still see
  it and its owners can still export it.
- Data export as a ZIP archive written while it is read: owners download their organization
  (`GET /v1/organizations/{id}/export`: organization, settings, members, invitations, every
  tenant-owned table as `data/<Entity>.json`, file contents with `--storage s3`, billing with
  `--billing`, and the whole history), and every user their account (`GET /v1/me/export`: account,
  profile, organizations, API keys and the rows they own in each organization, notifications with
  `--notifications`). New tenant-owned tables join by themselves; other data joins through
  `IOrganizationData` and `IAccountData`.
- Deletion with a grace period (`Compliance:DeletionGraceDays`, 30 by default). Owners ask with
  `DELETE /v1/organizations/{id}` and cancel with `DELETE /v1/organizations/{id}/deletion`; meanwhile
  the organization's data endpoints answer 409. Users ask with `DELETE /v1/me`, see it at
  `GET /v1/me/deletion` and cancel with `DELETE /v1/me/deletion`; it is refused while they are the only
  owner of an organization others use. `ComplianceLoop` erases what is due: every tenant-owned row,
  feature data (stored files, billing rows, notifications), history, members and the organization
  itself, leaving one audit entry without values; with `--tenancy database` it drops the
  organization's database. An account takes its personal organization and organizations where it
  is the only member with it; a shared organization that lost its last owner during the grace period
  gets its longest-standing admin, or member, as owner. With `--billing stripe|iyzico` an organization
  still billed cannot be deleted until its subscription is cancelled.
- Approval workflow: `ApprovalWorkflow`, `IApprovalAction` and `/v1/admin/approvals` (list, get,
  approve, reject; new permission `approvals.decide`). Nobody decides their own request, the first of
  two simultaneous decisions wins, and undecided requests expire after
  `Compliance:ApprovalLifetimeDays`. Example: `POST /v1/admin/organizations/{id}/deletion` needs a
  second admin before the deletion is scheduled.
- Audit retention: `Compliance:AuditRetentionDays` removes older audit entries (0, the default, keeps
  them).
- Migration `TenantAdminAndCompliance` in the 12 tenancy migration sets.
- [docs/compliance.md](templates/ek-api/docs/compliance.md) in generated projects; AGENTS.md rules for
  export, deletion and approvals.
- A CI update test from 0.12.0.
- Learning doc [r10d-tenant-admin-compliance.md](docs/learning/r10d-tenant-admin-compliance.md).

### Changed

- `OrganizationResponse` and `OrganizationSummary` include `suspended` and `deletionScheduledFor`.
- Support sessions cannot export or delete organizations or accounts.

### Fixed

- With `--messaging rabbitmq`, apps that integration tests start next to the shared one
  (`WithWebHostBuilder`) now run Wolverine in `ServerlessWithOutbox` mode instead of solo mode. Every
  solo app is node 1, and one starting or stopping handed every stored message node 1 owned, the
  shared app's included, back for recovery, so the follow-up saga tests failed now and then (a note
  came due twice, or never).
- With `--tenancy database` on PostgreSQL, the test database allows 300 connections. Each
  organization's database has its own pool in every running test app, and a full run peaked above
  80 of the default 100, so a run now and then failed with "too many clients already".

## [0.12.0] - 2026-12-04

R10c, plans, entitlements and billing: the third of four parts of R10 (Tenancy and SaaS).

### Added

- `--billing none|plans|stripe|iyzico` (means `--tenancy shared`, and so local accounts and
  PostgreSQL, when those are `none`; catalog rule `billing-needs-tenancy`). Plans come from `Billing:Plans` in
  configuration, each with a name, the features it includes (`PlanFeatures`) and limits per meter
  (`Meters`); unknown names stop the app at startup. Organizations without a subscription are on
  `Billing:DefaultPlan`. `GET /v1/billing/plans` lists them anonymously; `GET
  /v1/organizations/{id}/billing` shows members the plan, status and this month's usage.
- Entitlements: `.RequireEntitlement(PlanFeatures.X)` gates an endpoint by plan (note export is the
  example), and `Entitlements.TryUseAsync` takes a monthly quota with one conditional update, so
  requests at the same moment cannot pass the limit (`notes` per month is the example; usage is given
  back when a note is not created). The `members` limit is checked on invitation (members plus open
  invitations) and on accept. Both answer 402 Payment Required with `feature`, or `meter` and `limit`,
  as extensions; the titles are translated into Turkish.
- Platform admins see any organization's billing (`organizations.read`) and put organizations on a
  plan with `PUT /v1/admin/organizations/{id}/plan` (new permission `billing.manage`), unless a
  payment provider bills them.
- `--billing stripe`: Stripe Checkout (`POST .../billing/checkout`), the customer portal
  (`POST .../billing/portal`) and cancelling at the period's end (`POST .../billing/cancel`), owners
  only and not in support sessions. Webhooks at `/v1/billing/webhooks/stripe` are checked
  (`Stripe-Signature`, five-minute tolerance, several secrets for rotation), dropped when seen before,
  and answered by reading the subscription from Stripe again, so their order does not matter.
- `--billing iyzico`: iyzico's subscription checkout form, its callback at
  `/v1/billing/iyzico/callback` (only for tokens the API issued), cancelling, and notifications at
  `/v1/billing/webhooks/iyzico` checked with `X-IYZ-SIGNATURE-V3`. Requests to iyzico are signed
  `IYZWSv2`; Development points at iyzico's sandbox.
- Both providers are called over plain HTTP through `AddOutboundClient`, without SDKs. The plan
  applies while a subscription is active, trialing or past due (the provider is retrying a card).
- `BillingDbContext` (subscriptions, usage counters, handled events, checkout sessions) with its own
  migrations and history table, always in the main database; the Docker `migrate` stage runs every
  module bundle in a loop. Feature flag targeting sees the plan as the group `plan:<id>`.
- `STRIPE_*` and `IYZICO_*` settings in `compose.yaml` and `.env.example`;
  [docs/billing.md](templates/ek-api/docs/billing.md) in generated projects, with sandbox steps.
- The `saas-api` preset now includes `--billing stripe`.
- Snapshot scenarios for each billing mode, and one proving `--billing` alone gives the
  tenancy-shared output; acceptance leftover checks
  for billing, Stripe and iyzico code; a CI update test from 0.11.0.
- Learning doc [r10c-plans-entitlements-billing.md](docs/learning/r10c-plans-entitlements-billing.md).

### Changed

- `docs/tenancy.md` points at billing when it is on; `docs/database.md` describes module bundles
  without naming each feature.
- `ek matrix` skips whole branches of combinations a rule already rules out and counts pairs with
  arrays, so it takes seconds, not many minutes, now that `--billing` makes 16 million combinations.
  The matrix it picks is the same.

## [0.11.0] - 2026-12-02

R10b, tenant settings, a database per organization and support sessions: the second of four parts
of R10 (Tenancy and SaaS).

### Added

- Organization settings: `GET` and `PUT /v1/organizations/{id}/settings` (members read, owners and
  admins change) with `language` (answers requests that send no `Accept-Language` in the
  organization's language), `timeZone` (IANA ids only) and, with Identity, `allowSupportAccess`. Read
  once per request by `TenantResolution` and handed to code as `ITenantContext.Settings`. Feature
  flag targeting also sees the request's organization as the group `organization:<id>`.
- `--tenancy database`: every organization created through the API gets a database of its own, named
  after the main database and the organization's id, on the server of `ConnectionStrings:Tenants` or
  of the main database. The app creates and migrates it before saving the organization, migrates
  every organization's database at startup with `Database:MigrateOnStartup`, and lists or migrates
  them for platform admins at `/v1/admin/organizations/databases` (new permission
  `organizations.databases.manage`). `TenantConnectionInterceptor` sends each `AppDbContext`
  connection to the database of the organization its scope entered, so requests and jobs need no
  change; personal organizations, accounts, organizations and settings stay in the main database. The
  note purge and file cleanup run once per database, and the orphan sweep asks every database.
  `GET /v1/admin/notes` takes `organizationId` to list one organization's database. Not with
  `--messaging` (catalog rule `tenant-databases-without-messaging`).
- Support sessions, with Identity and tenancy: `POST /v1/admin/impersonation` (new permission
  `users.impersonate`, admins only) gives a platform admin a bearer token for a user, for at most an
  hour, that cannot be refreshed and is checked against its session on every request;
  `DELETE /v1/admin/impersonation/{id}` ends it at once and `GET /v1/admin/impersonation` lists
  sessions with their reasons. A session cannot use `/v1/auth`, API keys, invitations, organization
  settings or start another session (`NotWhileImpersonating()`), cannot target platform staff, and is
  refused by organizations that turned `allowSupportAccess` off. Audit entries record the admin as
  `impersonatorId`.
- Migration `TenantSettingsAndSupport` in the twelve tenancy migration sets.
- Snapshot scenarios for `--tenancy database` on each database; acceptance leftover checks for
  database-per-organization and support code.
- Learning doc [r10b-tenant-settings-databases-support.md](docs/learning/r10b-tenant-settings-databases-support.md).

### Changed

- Packages: tusdotnet 2.13.0.

## [0.10.0] - 2026-12-01

R10a, organizations and tenant isolation: the first of four parts of R10 (Tenancy and SaaS).

### Added

- `--tenancy none|shared`. `shared` adds organizations in one shared database: `Organization`,
  `Membership` (owner, admin, member) and `Invitation` in `AppDbContext`, and a personal organization
  made for each user the first time a request needs one. Endpoints under `/v1/organizations`
  (create, rename, members, roles, invitations), `/v1/invitations/accept` and, for platform admins
  (new permission `organizations.read`), `/v1/admin/organizations`. Invitation tokens are shown once,
  stored as a SHA-256 hash, expire after 7 days, work once and only for the account with the invited
  email; with `--email smtp` they are emailed too. Means `--auth identity` when `--auth` is `none`.
  [docs/tenancy.md](templates/ek-api/docs/tenancy.md) in generated projects.
- Tenant isolation: requests pick their organization with the `X-Organization-Id` header (403 for
  non-members, 400 when malformed) or work in the personal one; `TenantResolution` middleware covers
  every endpoint marked with `RequireOrganization()`, resumable uploads included. Every
  `ITenantOwned` entity (notes, file records) gets the named EF Core query filter `Tenant`, which
  matches nothing when no organization is named, and `AuditableEntityInterceptor` stamps new rows and
  refuses rows of another organization. Note cache keys, note import jobs and idempotency keys carry
  the organization; the purge, the platform-admin note list and file cleanup cross tenants by name.
  `TenantIsolationTests` checks it all with the same user in two organizations.
- Twelve migration sets, `.migrations/<db>/{identity,oidc}{,-files}-tenancy`.
- Catalog: option `tenancy`, rule `tenancy-needs-accounts`; the `saas-api` preset now has
  `tenancy: shared`. The acceptance test checks tenancy leftovers, and CI runs the 0.9.0 to 0.10.0
  update.
- Learning doc [r10a-organizations-tenant-isolation.md](docs/learning/r10a-organizations-tenant-isolation.md).

### Changed

- Packages: AWSSDK.S3 4.1.3.1, Scalar.AspNetCore 2.21.0, WolverineFx 6.67.0, TemplateVerifier 10.0.404.

## [0.9.0] - 2026-11-28

R09, architectures and messaging.

### Added

- `--architecture compact|layered|modular`. `compact` is the one-project layout as before.
  `layered` moves the Notes business code into `MyProject.Domain`, `MyProject.Application` and
  `MyProject.Infrastructure`, with dependencies pointing inward; `modular` makes a modular monolith with
  `MyProject.SharedKernel` and a Notes module under `src/Modules/Notes/`, internal types and
  `InternalsVisibleTo` only for the host and tests. Endpoints and the platform (sign-in, files, jobs,
  communication) stay in the Api host, and storage reaches the business code through a small port
  (`INotesDbContext`), so there is still one `AppDbContext` and one migration history.
  [docs/architecture.md](templates/ek-api/docs/architecture.md) in generated projects.
- Architecture tests (`tests/MyProject.ArchitectureTests`) for `layered` and `modular`: they read each
  project's compiled references and fail when a layer or module uses something it must not (the
  domain or a module using ASP.NET Core, a module using another module or the host, a contracts
  project using anything but .NET, internals opened to anyone but the host and tests). The rules are
  data in the test classes, and the acceptance test proves they fail on a deliberate violation.
- `--messaging rabbitmq`: Wolverine 6 (MIT) over RabbitMQ. Note changes publish `NoteCreated`,
  `NoteUpdated` and `NoteDeleted` to a fanout exchange through a transactional outbox in the app's
  database (same transaction as the change, sent after commit), with a durable inbox, durable local
  queues and a `NoteFollowUp` saga that schedules a follow-up for a note nobody touches. RabbitMQ 4.2
  in compose (management UI on loopback) and Aspire; the integration tests start a RabbitMQ container
  and check that an event survives a broker restart. Needs a database (PostgreSQL when `--db none`).
  [docs/messaging.md](templates/ek-api/docs/messaging.md).
- A `service` preset for an independently deployed service: layered, OpenID Connect tokens from the
  shared provider, its own PostgreSQL, RabbitMQ messaging, Redis cache, monitoring and Aspire.
- Every project: its own Roslyn analyzers with tests (`src/MyProject.Analyzers`, code fixes in
  `MyProject.Analyzers.CodeFixes`): EK0001 time from `TimeProvider`, EK0002 no blocking on tasks,
  EK0003 no `async void` (with a code fix). [docs/analyzers.md](templates/ek-api/docs/analyzers.md).
- The acceptance test checks leftovers for both new options, fails the build on an EK0001 violation,
  fails the architecture tests on a wrong-way reference, and with compose checks that the API
  consumes its RabbitMQ queue. CI runs the 0.8.0 to 0.9.0 update.

### Changed

- Package updates folded in from Dependabot (#42 to #48) and since: OpenTelemetry 1.21, MailKit 5
  (new `SendAsync(SendRequest)`), MiniExcel 1.47.1, SkiaSharp 4.158, xunit.v3 4.0.3, AWSSDK.S3 4.1.2.1,
  Testcontainers 4.17, Microsoft.Extensions 10.11.1, Npgsql EF Core 10.0.4, Microsoft.NET.Test.Sdk
  18.12; images RustFS 1.0.5, Mailpit 1.33, Keycloak 26.8.2, cloudflared 2026.11.0; the Docker QEMU and
  Buildx actions to v4. Dependabot now opens security updates only; version updates come with releases.

## [0.8.0] - 2026-11-28

R08, operations and performance.

### Added

- `--cache memory|redis`: HybridCache (Microsoft.Extensions.Caching.Hybrid, MIT) with stampede
  protection, tags and a size limit, and output caching with a `shared` policy (on the OpenAPI
  document). `GET /v1/notes/{id}` reads through `NoteCache`; every save removes the entry, writes never
  read the cache, and ownership is checked on the cached note. `redis` adds Redis as the shared second
  level through one `IConnectionMultiplexer`, a `cache` readiness check, Valkey 9 in compose (no
  persistence, LRU eviction, password), Aspire and the integration tests.
  [docs/caching.md](templates/ek-api/docs/caching.md) in generated projects.
- `--monitoring`: a `monitoring` compose profile with the OpenTelemetry Collector, Prometheus
  (scraping `/metrics` on port 9464, which the main port refuses), Alertmanager, Tempo, Loki and
  Grafana with provisioned data sources (trace and log links) and an API overview dashboard. Four
  alert rules (API down, error rate, p95 latency, thread pool starvation) with promtool tests run in
  CI. With Prometheus on, OTLP carries only traces and logs. [docs/monitoring.md](templates/ek-api/docs/monitoring.md).
- Every project: problem responses in the caller's language. English and Turkish resources
  (`Resources/Messages.resx`), `Accept-Language` as the only culture source, `Content-Language` on
  responses, and the formatting culture kept invariant. Framework and validation messages are matched
  by pattern, so code keeps writing English. [docs/localization.md](templates/ek-api/docs/localization.md).
- Every project: feature flags with Microsoft.FeatureManagement (MIT) from configuration, with user
  and role targeting when there is sign-in. The notes export is gated by `NoteExport`.
  [docs/feature-flags.md](templates/ek-api/docs/feature-flags.md).
- Every project: a k6 load test (`loadtest/notes.js`) with thresholds, run by CI against the
  production container; a measured number in [docs/load-testing.md](templates/ek-api/docs/load-testing.md).
  `RATE_LIMITING_ENABLED` in `.env` turns rate limiting off for it.
- Every project: `security.yml` (vulnerable packages, direct and transitive, and gitleaks over the
  whole history, also weekly) and `codeql.yml` (C# and workflows, `security-extended`), with a
  `.gitleaks.toml` allowlist. [docs/security-scanning.md](templates/ek-api/docs/security-scanning.md).
- The acceptance test runs gitleaks and k6 with compose, checks Grafana for the API's metrics, traces
  and logs with `--monitoring`, and fails on any vulnerable package. `saas-api` now has
  `--cache redis --monitoring`, `api-worker` `--monitoring`, `single-box` and `realtime` `--cache memory`.

### Changed

- Microsoft.* 10.0.14 packages to 10.0.15, because System.Formats.Cbor 10.0.14 has a published
  advisory; Aspire 13.6.4 to 13.6.5 for the same reason.

## [0.7.0] - 2026-10-31

R07, communication and real-time.

### Added

- Outbound HTTP in every project: `AddOutboundClient` registers typed or named clients with
  Microsoft.Extensions.Http.Resilience (MIT): total and per-attempt timeouts, retries with backoff
  for safe methods only, a circuit breaker, and a host allowlist (`AllowedHostsHandler`) that refuses
  any other host before connecting. Redirects are never followed. `PublicNetwork.ConnectAsync`
  refuses private and reserved addresses after DNS, for URLs that users choose.
  [docs/outbound-http.md](templates/ek-api/docs/outbound-http.md) in generated projects.
- `--realtime`: a SignalR hub (`/v1/realtime/hub`), server-sent events (`/v1/realtime/events`, with
  heartbeats) and a raw WebSocket (`/v1/realtime/ws`) with JSON frames, a hello/welcome version
  handshake and close codes for each failure. Events come from `AppEvents`, which the notes endpoints
  publish to; with `--auth` each user hears only their own. WebSockets from another site's page are
  refused (cross-site WebSocket hijacking); slow clients are disconnected instead of buffered.
  [docs/realtime.md](templates/ek-api/docs/realtime.md).
- `--notifications`: an in-app inbox with read status and unread count, per-user preferences per
  type and channel, push devices and an SMS number, and an admin announcement endpoint. Deliveries
  go out in the background by email (with `--email smtp`), Firebase Cloud Messaging (HTTP v1,
  service-account sign-in), Apple Push Notification service (HTTP/2, ES256 provider token) and Twilio
  SMS, all over plain HTTP with no vendor SDK, with retries and dead-token cleanup. Development uses
  log transports. Needs accounts, so it means `--auth identity` when `--auth` is `none`.
  [docs/notifications.md](templates/ek-api/docs/notifications.md).
- `--webhooks`: Standard Webhooks signatures (`webhook-id`, `webhook-timestamp`,
  `webhook-signature`). Incoming: per-source secrets with rotation, a timestamp tolerance against
  replays, duplicate detection by `webhook-id`, and queued handlers (`IIncomingWebhookHandler`) with
  retries. Outgoing: subscriptions to event types with a secret shown once, signed deliveries with a
  retry schedule, a delivery log with manual retry, 410 Gone turning a subscription off, and SSRF
  checks on the URL and the connection. [docs/webhooks.md](templates/ek-api/docs/webhooks.md).
- A `realtime` preset (`--auth identity --db postgres --jobs hosted --realtime --notifications`);
  `saas-api` now has notifications and webhooks.
- Notifications and webhooks keep their tables in contexts of their own (`NotificationsDbContext`,
  `WebhooksDbContext`) with their own migrations and history table, so turning them on adds a
  migration set per database instead of one per option combination.

## [0.6.0] - 2026-10-30

R06, files and documents.

### Added

- `--storage none|s3`: private files on any S3-compatible storage through `IObjectStorage`
  (AWSSDK.S3, Apache-2.0). Compose runs RustFS (Apache-2.0) as the storage; Cloudflare R2 and
  Amazon S3 work by configuration. MinIO is not used: it no longer publishes container images.
  Needs a database, so it turns PostgreSQL on when `--db` is `none`.
  - Three ways to upload: through the API (`POST /v1/files`, multipart), a signed upload link
    (`POST /v1/files/uploads`, then `POST /v1/files/{id}/complete`), and resumable tus uploads at
    `/v1/files/tus` (tusdotnet, MIT).
  - One check for every route (`FileProcessor`): size limit (`Files:MaxSizeBytes`, the body limit is
    raised for the upload endpoints only), type by file signature against `Files:AllowedTypes`
    (never the name or the client's content type), a pixel limit for images, optional ClamAV
    scanning over clamd's INSTREAM (compose profile `scan`), and a SHA-256.
  - WebP thumbnails for images (SkiaSharp, MIT), without the original's metadata.
  - Downloads through the API as attachments, or through short-lived signed links
    (`GET /v1/files/{id}/link`).
  - Owner-only files with `--auth`: another user's file answers 404 on every route, tus included;
    API key scopes `files:read` and `files:write`.
  - `FileCleanupLoop` removes temporary files, uploads never completed, refused files, objects no
    record points to and abandoned tus uploads.
  - `/health/ready` checks the bucket. Integration tests run against a RustFS container.
  - [docs/files.md](templates/ek-api/docs/files.md) in generated projects.
- `--documents`: CSV and Excel export of notes (`GET /v1/notes/export/csv`, `/export/xlsx`) with
  formula cells defused against CSV injection, import from CSV or Excel with per-row errors
  (`POST /v1/notes/imports/file`), and a PDF report (`GET /v1/notes/report`). MiniExcel and PdfPig
  (both Apache-2.0), with Liberation Sans (SIL OFL) embedded so Turkish and other non-English text
  prints correctly. QuestPDF, PDFsharp 6.5+ (now AGPL), ClosedXML (needs SixLabors.Fonts) and
  EPPlus are left out for their licences. [docs/documents.md](templates/ek-api/docs/documents.md)
  in generated projects.
- Migration sets for `--storage s3` (`.migrations/<provider>/<auth>-files`); `add-migration.sh`
  skips sets whose model did not change.

### Changed

- Presets: `saas-api` adds file storage and documents, `single-box` adds file storage.
- `template-origin.json` records `storage` and `documents`.
- CI: the acceptance matrix covers the new options (17 combinations), the compose check uploads
  and downloads a file with `--storage s3`, the update job also starts from 0.5.0, and the image
  build includes file storage, so SkiaSharp's native library is built for amd64 and arm64.

## [0.5.0] - 2026-10-30

R05, generator tooling.

### Added

- `ek`, a dotnet tool (`Erkmangelis.Ek`) that carries the template package of its own version:
  - `ek new` asks for the name and a preset or each option, offering only values the rules accept
    with the earlier answers, prints the equivalent `dotnet new` command and runs it in a private
    template hive. `-y`, `--spec`, `--save-spec`, `--dry-run`, `-o` and `--package`.
  - `ek update` regenerates the project at its recorded version and at the new one and three-way
    merges the difference into the project, Copier-style: unchanged files take the new version,
    changed files are merged line by line, overlapping changes get conflict markers, and nothing
    the project changed is overwritten. Needs a clean git working tree. Keeps user secrets ids.
  - `ek check`, `ek list`, `ek schema`, `ek matrix`.
- A versioned project spec (`specVersion` 1) with a JSON Schema,
  [schemas/ek-spec.schema.json](schemas/ek-spec.schema.json), generated from the catalog.
- [catalog/modules.json](catalog/modules.json): the template's options with `requires`, `excludes`
  and fallback rules, each with a reason. Tests check it against the template's real symbols and
  that its rules give the same effective options as the template's computed symbols.
- Presets in [catalog/presets.json](catalog/presets.json): `minimal`, `saas-api`, `api-worker`
  (alias `ek-worker`), `sso-api` and `single-box`.
- Generated projects: a README section on updating with `ek update`.
- CI: an `update` job that generates projects with 0.1.0, 0.3.0 and 0.4.0, adds a file of the
  team's own, runs `ek update` and the full acceptance test on the result.

### Changed

- `template-origin.json` is now a full spec: it adds `specVersion` and the project `name`, so
  `ek new --spec template-origin.json` reproduces the project.
- The CI acceptance matrix comes from `ek matrix`: every preset plus pairwise coverage of the
  option values (18 combinations, was 32 picked by hand). The release workflow also packs and
  attests the tool.

## [0.4.0] - 2026-10-30

R04, background work and the worker.

### Added

- `ScopedBackgroundLoop`: a hosted service base for repeating in-process work, with a new DI scope
  per run, `TimeProvider` timers and failures logged without stopping the loop. Idempotency key
  cleanup now runs on it.
- `--jobs none|hosted|hangfire`. Both job choices share the contracts: `IJob<TArgs>` queued through
  `IJobQueue`, and `IRecurringJob` with a cron schedule (overridable in `Jobs:Schedules`). The notes
  feature gains `POST /v1/notes/imports` (202, a job creates the notes) and a daily job that purges
  notes deleted more than 30 days ago.
  - `hosted`: a bounded in-process queue, `Jobs:WorkerCount` runners and a Cronos (MIT) scheduler.
    Queued jobs are lost on restart.
  - `hangfire`: Hangfire 1.8 (LGPL-3.0) storing jobs in PostgreSQL, SQL Server or a SQLite file
    next to the database, so a queued job survives a restart (tested). The dashboard at `/jobs`
    (`Jobs:Dashboard`) needs the new `jobs.manage` permission, or local requests without sign-in.
    Turns PostgreSQL on when `--db` is `none`.
- Retries: a failing job runs up to `Jobs:MaxAttempts` times with exponential backoff from
  `Jobs:RetryDelaySeconds`, then stays failed and is logged as an error. With sign-in, admins list
  failed jobs (`GET /v1/admin/jobs/failed`) and requeue one with all its attempts
  (`POST /v1/admin/jobs/failed/{id}/requeue`).
- `JobIdempotency.RunOnceAsync`: a job's effect happens once per key, in the same transaction as the
  work when there is a database, so a repeated or retried job has no repeated effect (tested).
- `IDistributedLock`: PostgreSQL advisory locks, SQL Server application locks, lock files next to a
  SQLite database, or an in-process lock. The hosted scheduler uses it with `JobIdempotency` so a
  recurring job runs once per scheduled time across instances.
- `--worker`: `src/MyProject.Worker` references the API project and runs the Hangfire server while
  the API only queues jobs. It has its own image stage (published for amd64 and arm64 by the
  generated container workflow) and compose service. Means `--jobs hangfire`.
- `--aspire`: a .NET Aspire 13.6 AppHost (MIT) that starts PostgreSQL or SQL Server, the API and the
  worker for local development; the dashboard receives the apps' existing OTLP telemetry.
- `template-origin.json` records `jobs`, `worker` and `aspire`.
- CI: fourteen new combinations (32 in all) and a job that builds the API and worker images for
  linux/amd64 and linux/arm64.

## [0.3.0] - 2026-10-29

R03, Data and API depth.

### Added

- Filtering and sorting on `GET /v1/notes` (and the admin list): `search` matches titles ignoring
  case with LIKE wildcards taken literally, `createdFrom` and `createdBefore` bound the creation
  time, and `sort` takes up to three allowlisted fields (`createdAt`, `updatedAt`, `title`), each with an optional
  `-` for descending. Anything else answers 400. `SortFields<T>` is the reusable allowlist.
- Record metadata: `CreatedAt`, `UpdatedAt` and, with sign-in, `CreatedBy` and `UpdatedBy`, filled
  in by an EF Core `SaveChangesInterceptor` (and the in-memory store) from `TimeProvider` and the
  signed-in user, never from a request. `PUT /v1/notes/{id}` replaces a note's title and content.
- `scripts/add-migration.sh` regenerates a migration for every shipped migration set.
- Soft delete: `DELETE /v1/notes/{id}` marks the note deleted (`DeletedAt`, and `DeletedBy` with
  sign-in) through the same interceptor; a named `SoftDelete` query filter hides it, and unique
  indexes cover only rows that are not deleted, so the title can be used again.
- Audit history: every change to an `IAudited` entity writes an `AuditEntry` in the same transaction
  with each changed value before and after, the actor and the trace id. `GET /v1/notes/{id}/history`
  for the owner; `GET /v1/admin/audit` for roles with the new `audit.read` permission (admin, auditor).
- Optimistic concurrency: notes carry a `version` (PostgreSQL's `xmin` through Npgsql's row version).
  An update can send the version it read; the save's `UPDATE` matches only that version, so a stale
  update or a change racing between read and write answers 409 ProblemDetails ("Edit conflict")
  instead of overwriting someone else's change.
- Idempotency keys: `.WithIdempotency()` endpoints (`POST /v1/notes`) honour `Idempotency-Key`. A
  retry with the same key and request replays the stored response (`Idempotent-Replayed: true`), a
  different request with the key answers 422, a retry while the first runs answers 409, and 5xx
  responses are not kept. Keys are per caller, stored in the database (in memory with `--db none`)
  for `Idempotency:RetentionHours` and cleaned up hourly.
- Conditional requests: notes answer with a strong `ETag` from their version; `If-None-Match` on
  `GET /v1/notes/{id}` answers 304, and `If-Match` on `PUT` and `DELETE` answers 412 when the note
  changed. `ETags` in `Common/` parses both headers for any feature.
- Streaming: `GET /v1/notes/export` streams every note matching the list's filters as one JSON array
  through `IAsyncEnumerable`, never holding the result in memory.
- API versions: Asp.Versioning (MIT) with the version in the URL, one OpenAPI document per version,
  both in the Scalar reference, and `api-supported-versions` on responses. Notes serve v1 and v2;
  `GET /v2/notes` drops the total count (`PageSlice<T>`), everything else is unchanged in v2.
  Location headers follow the requested version.
- `docs/api.md` in generated projects: the API conventions above, for clients and for new features.
- `--db sqlserver`: SQL Server 2022 through Microsoft.Data.SqlClient, with a `rowversion` for the
  note version, Testcontainers, a compose service (Express edition by default; `MSSQL_ACCEPT_EULA`
  in `.env` accepts the licence, so the template never does), and `BACKUP DATABASE` backups. The
  image is amd64 only.
- `--db sqlite`: one database file on the `app-data` volume, no database server. The note version is
  a concurrency token the store increments, `DateTimeOffset` values are stored as UTC ticks so they
  sort, integration tests use a temporary file, and backups use SQLite's online backup.
- `docs/dapper.md`: a Dapper recipe for hot read paths, for each provider, that keeps the
  soft-delete and owner filters and is checked against EF by a test.

### Changed

- Notes gain `PUT` and `DELETE`, and responses gain `updatedAt` and `version`.
- `/v1` routes are mapped through Asp.Versioning instead of a plain route group.
- The template's migration sets live under `.migrations/<provider>/`; `scripts/add-migration.sh`
  covers all nine and starts a new set with `InitialCreate`.
- CI runs eighteen combinations: every auth mode on SQL Server and SQLite as well.

## [0.2.0] - 2026-10-29

R02, Accounts.

### Added

- `--email none|smtp`: an email transport behind `IEmailTransport`, SMTP through MailKit with
  settings validated on start, HTML-encoded templates for confirmation and reset, a log transport
  for development only, Mailpit in compose (profile `mail`) and a Testcontainers test.
- `--auth external`: Identity accounts plus Google, Apple and Microsoft sign-in from the provider's
  ID token (audience, issuer, signature, nonce). A provider identity links to an existing account only
  when the provider says the email is verified; signing in that way to an unconfirmed account wipes
  the unproven credentials first. Linking, unlinking (never the last sign-in method) and tests for
  each path, including the unverified-email takeover.
- `--auth oidc`: no local accounts; JWT bearer tokens from one OpenID Connect provider, roles from a
  configurable claim path, a development Keycloak with an imported realm (compose profile `sso`), and
  an enterprise SSO recipe for brokering customers' SAML or OIDC identity providers.
- Browser sessions: same-site `__Host-` cookie sessions for a Next.js frontend, with antiforgery
  tokens checked on every unsafe request, and logout.
- MFA and passkeys: authenticator-app two-factor with recovery codes, and WebAuthn passkeys for
  registration and sign-in (Identity schema v3), tested with a software authenticator.
- Roles and permissions: `admin` and `auditor` roles mapped to permissions, `RequirePermission`,
  admin endpoints for notes and users, and forbidden-access tests.
- API keys: hashed with SHA-256, scoped, expiring, rotatable with an overlap and revocable. Keys act
  for their owner only on endpoints that opt in, never on key management or admin.
- Profiles: `GET /v1/me` with roles and permissions, `PUT /v1/me/profile` for display name, time
  zone, locale and theme.

### Changed

- Every `--auth` mode turns PostgreSQL on.
- `template-origin.json` records `email`.
- CI runs the ten code-relevant combinations with `--agents` rotated across them.

## [0.1.0] - 2026-10-29

First release (R01, Core API).

### Added

- `ek-api` template: a hardened ASP.NET Core HTTP API on .NET 10 in a compact single-project layout
  with feature folders, plus unit and integration test projects.
- Base API: typed options validated on start, secrets kept out of the repository, ProblemDetails with
  trace ids, built-in validation, OpenAPI with Scalar, `/v1` routes, paging, per-caller rate limiting,
  CORS and forwarded headers from settings, `TimeProvider`, graceful shutdown, HTTPS redirect, HSTS
  and security headers. Example feature: Notes.
- Observability: JSON logs with trace ids and no secrets, OpenTelemetry traces, metrics and logs over
  OTLP, live and ready health checks.
- `--db postgres`: EF Core with Npgsql, the first migration, unique indexes, development-only seed
  data, Testcontainers, a migration bundle image, a compose service and a nightly `pg_dump` script.
- `--auth identity`: ASP.NET Core Identity API endpoints with bearer tokens, lockout, email
  confirmation and reset with a development sender that logs the link, an owner-only policy on
  Notes, and forbidden-access, mass-assignment and no-secrets-in-logs tests.
- Containers: multi-arch (amd64, arm64) image, Docker Compose, and a Raspberry Pi or VPS recipe with
  HTTPS through a Cloudflare Tunnel. Generated CI, container publishing with signed provenance and
  Dependabot.
- `--agents shared|claude`: `AGENTS.md` written for the chosen options, and a `CLAUDE.md` that imports it.
- `template-origin.json` in every generated project, recording the template version and options.
- Template repository: acceptance test for all nine supported combinations in CI, TemplateVerifier
  snapshot tests, Dependabot, and a release workflow that attests build provenance for the package.
