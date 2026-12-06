# R11a, Specialized data and search (0.14.0): why search reads its own table, why PostgreSQL extensions before new databases, and where documents fit

Up to now every feature stored rows in relational tables and found them by id, by owner or by a
`LIKE` filter. Real products soon need more:

- **Finding things by what they say.** "The note about the budget meeting" is not an id. Users
  expect a search box that ranks results and forgives a typo.
- **Where things are.** Delivery, field service, fleets and maps need "what is near me?" and "what
  is on this part of the map?", in metres, quickly.
- **Measurements over time.** Devices report every few seconds. That is millions of rows a day,
  read as charts and thrown away after a while.
- **Shapes that keep changing.** Some data is read and written whole and grows a field every month;
  forcing it into tables means a migration for each.

This release, 0.14.0, the first of R11's three parts, adds four options, each with a working
example, tests and a guide in the generated project:

- `--fulltext none|postgres|meilisearch`: search over notes;
- `--geo`: places with PostGIS;
- `--timeseries`: sensor readings with TimescaleDB;
- `--docstore none|marten`: checklists as JSON documents with Marten.

The idea that runs through it: **use PostgreSQL further before adding another database.** Three of
the four are PostgreSQL itself or an extension of it, so there is still one database to run, back
up and secure. The fourth (Meilisearch) is offered because search is the one place where a
dedicated engine is clearly better for users, and it is built so you can switch to it later without
rewriting anything.

## Contents

1. [Four options, not one "data" switch](#1-four-options-not-one-data-switch)
2. [Search reads a table of its own](#2-search-reads-a-table-of-its-own)
3. [Fed by app events, after the save](#3-fed-by-app-events-after-the-save)
4. [PostgreSQL full-text search: tsvector, GIN, websearch_to_tsquery](#4-postgresql-full-text-search-tsvector-gin-websearch_to_tsquery)
5. [Meilisearch, not Elasticsearch, OpenSearch or Typesense](#5-meilisearch-not-elasticsearch-opensearch-or-typesense)
6. [Plain HTTP, not the SDK](#6-plain-http-not-the-sdk)
7. [An outbox between the table and Meilisearch](#7-an-outbox-between-the-table-and-meilisearch)
8. [Reindexing without downtime: build, then swap](#8-reindexing-without-downtime-build-then-swap)
9. [Snippets that are safe HTML](#9-snippets-that-are-safe-html)
10. [PostGIS geography, not geometry](#10-postgis-geography-not-geometry)
11. [GeoJSON written by hand](#11-geojson-written-by-hand)
12. [TimescaleDB, and only its Apache-2 half](#12-timescaledb-and-only-its-apache-2-half)
13. [Ingestion with ON CONFLICT DO NOTHING](#13-ingestion-with-on-conflict-do-nothing)
14. [Retention by dropping chunks](#14-retention-by-dropping-chunks)
15. [Marten for documents, and when not to use them](#15-marten-for-documents-and-when-not-to-use-them)
16. [Marten migrates itself at startup](#16-marten-migrates-itself-at-startup)
17. [Tenancy in four different stores](#17-tenancy-in-four-different-stores)
18. [Feature contexts keep the migration sets small](#18-feature-contexts-keep-the-migration-sets-small)
19. [Which database image](#19-which-database-image)
20. [The CI matrix outgrew its algorithm](#20-the-ci-matrix-outgrew-its-algorithm)
21. [Tests and CI](#21-tests-and-ci)
22. [Gotchas worth remembering](#22-gotchas-worth-remembering)

---

## 1. Four options, not one "data" switch

**The choice.** `--fulltext`, `--geo`, `--timeseries` and `--docstore` are separate options. All but
`--fulltext meilisearch` need `--db postgres`, and `ek` sets it when `--db` is left out (rules
`postgres-search-needs-postgres`, `geo-needs-postgres`, `timeseries-needs-postgres`,
`docstore-needs-postgres`). Meilisearch only needs some database (`meilisearch-needs-database`).

**Why.** They answer unrelated needs. A delivery app wants places but no time series; a notes app
wants search and nothing else. Separate options also keep each example's code out of projects that
do not want it, which the acceptance test checks ("leftovers").

The option is called `--fulltext`, not `--search`: `dotnet new` already has a `--search` option of its
own (it searches NuGet for templates), and a template parameter with that name is never reached.

**Alternatives.** One `--data` option with a list (rejected: `dotnet new` has no list-valued
parameters, and rules per value get awkward). Leaving these as recipes in docs, without code
(rejected: the hard parts, such as keeping search in step and tenancy in each store, are exactly
what a template should get right once).

**Trade-offs.** Four more options multiply the combinations (see section 20) and the rules table.

## 2. Search reads a table of its own

**The choice.** Search never queries the notes table. It reads `SearchDocuments`: one row per
searchable thing, with its kind, owner, organization, title, body and when it changed.

```csharp
// src/MyProject.Api/Features/Search/SearchDocument.cs
internal sealed class SearchDocument
{
    public Guid Id { get; set; }
    public string Kind { get; set; } = SearchKinds.Note;
    public Guid? OrganizationId { get; set; }
    public string? OwnerId { get; set; }
    public string Title { get; set; } = "";
    public string? Body { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
```

**Why.**
- **One place to search many things.** A comment, a file name or an organization's name becomes
  searchable by adding a kind; the endpoint, ranking and rebuild do not change.
- **Engines are swappable.** PostgreSQL search queries this table; Meilisearch is fed from it. The
  choice between them is a template option, not a rewrite.
- **It can be thrown away.** Nothing in it is original data, so a rebuild (`POST
  /v1/admin/search/rebuild`) is always safe.
- **The notes table stays lean.** No search column, no extra index, on the table every write touches.

The table always has nullable `OrganizationId` and `OwnerId`, whatever the options. That gives one
model per database provider instead of one per combination of options (see section 18).

**Alternatives.** A `tsvector` column on the notes table (simplest for one entity, but every new
searchable entity adds its own column, query and ranking, and Meilisearch would need a different
pipeline). A database view over several tables (no index of its own; ranking across a `UNION` is slow).

**Trade-offs.** Data is stored twice, and the copy can fall behind (section 3).

## 3. Fed by app events, after the save

**The choice.** `SearchIndexer` is an `IAppEventSink`. When `AppEvents` publishes `note.created`,
`note.updated` or `note.deleted` after a save, it writes or removes the row in the same request.

**Why.** R07 introduced `AppEvents` as the one place where "this changed" is announced, for
real-time clients and webhooks. Search is a third listener, so nothing in the notes code knows search
exists. Imports (CSV, Excel and the import job) did not publish `note.created` before; they do now,
which fixed webhooks and real-time for imported notes too.

**Alternatives.**
- An EF Core interceptor that copies every change of a `Note` (rejected: it misses
  `ExecuteUpdate`/`ExecuteDelete`, which never reach the change tracker, and it ties search to how
  notes are stored rather than to what happened).
- Writing the search row in the same transaction (rejected for now: `AppEvents` deliberately runs
  after the save, so a failing listener never undoes the user's change).
- Logical replication or change data capture (Debezium) into the search engine: the most robust,
  and the most to run. Worth it at a scale this template does not assume.

**Trade-offs.** If indexing fails after the save, the row is stale until the next change or a
rebuild. The rebuild exists for this; on startup an empty table rebuilds itself
(`Search:RebuildWhenEmpty`). The worker registers only the indexing part, so notes the worker
imports reach search but not webhooks or real-time clients, which live in the API.

## 4. PostgreSQL full-text search: tsvector, GIN, websearch_to_tsquery

**The choice.** A stored, generated column with the title weighted above the body, a GIN index on
it, and queries with `websearch_to_tsquery`, `ts_rank` and `ts_headline`, all through Npgsql's EF
Core LINQ functions.

```csharp
// src/MyProject.Api/Features/Search/SearchDocument.cs
document.Property(item => item.SearchVector)
    .HasComputedColumnSql(
        """setweight(to_tsvector('simple', coalesce("Title", '')), 'A') || setweight(to_tsvector('simple', coalesce("Body", '')), 'B')""",
        stored: true);
document.HasIndex(item => item.SearchVector).HasMethod("GIN");
```

**Why.**
- **Nothing else to run.** No service, no sync, no second backup; search is as consistent as the
  table.
- **`websearch_to_tsquery`** accepts what people type into search boxes (`"exact phrase"`, `or`,
  `-exclude`) and never fails on odd input, unlike `to_tsquery`, which throws on a stray `&`.
- **Weights** make a match in the title rank above one in the body, which is what users expect.
- **The `simple` configuration** lower-cases and splits words without stemming. It works the same
  for English, Turkish or anything else; a project in one language can switch to `english` or
  `turkish` (and get "meeting" finding "meetings") with one constant and a migration.

**Alternatives.** `ILIKE '%word%'` with a trigram index (`pg_trgm`): good for substring and typo
matching on short fields, but no ranking by relevance and no phrase or exclusion syntax. The
`pgroonga` or `pg_search` (ParadeDB, BM25) extensions: better ranking, but not in standard images or
most managed PostgreSQL services.

**Trade-offs.** No typo tolerance and no prefix matching ("budg" finds nothing). Ranking is
reasonable, not great. For many products that is enough; when it is not, switch to Meilisearch.

## 5. Meilisearch, not Elasticsearch, OpenSearch or Typesense

**The choice.** Meilisearch Community Edition (MIT), `getmeili/meilisearch:v1.59`.

**Why.** It gives users the search they know from good websites (typo tolerance, prefix search,
sensible ranking) with almost no configuration, in one small binary that runs on a Raspberry Pi. The
Community Edition is MIT; the features under the BUSL (Enterprise Edition: sharding, SSO for the
dashboard) are not used, which keeps the template within its rule of no commercial licence by default.

**Alternatives.**
- **Elasticsearch**: licensed under SSPL/Elastic License, with AGPL added as an option in 2024. Heavy
  (a JVM, gigabytes of memory) for what this needs.
- **OpenSearch** (Apache-2): the open fork of Elasticsearch, as capable and as heavy.
- **Typesense** (GPL-3): close to Meilisearch in features; the GPL is fine for a server you run, but
  Meilisearch's MIT is simpler to explain.
- **Azure AI Search, Algolia**: hosted and good, but paid services, and a vendor lock-in the template
  should not choose for you.

**Trade-offs.** One more service to run, secure and back up (or not: its data can always be rebuilt
from the table, section 8). Its master key is shared with the API in compose; a project that wants
separation can create a search-only API key in Meilisearch and give the API that.

## 6. Plain HTTP, not the SDK

**The choice.** `MeilisearchClient` is a typed `HttpClient` with a dozen small methods (add documents,
delete, search, swap indexes, wait for a task), registered with `AddOutboundClient`.

**Why.** The endpoints used are few and stable, and calling them through the template's outbound
client gives the same timeouts, retries, circuit breaker and host allowlist as every other outbound
call (R08). The official .NET SDK would bring its own `HttpClient` handling and JSON settings, and
another package to keep up to date.

**Alternatives.** The `MeiliSearch` NuGet package (MIT): fine, and worth it if you use many more of
its features (facets, settings, multi-search).

**Trade-offs.** Your own small client to maintain when you use a new endpoint.

## 7. An outbox between the table and Meilisearch

**The choice.** With Meilisearch, a changed row is marked pending (with a new `ChangeId`), and
`MeilisearchSyncLoop` sends pending rows in batches. A batch is completed only for rows whose
`ChangeId` is still the one it sent; a failure is retried later with growing delays.

**Why.** Calling Meilisearch inside the request would make saving a note fail when search is down.
The table already exists, so it doubles as the outbox, with the same `Outbox.ClaimDueAsync` lease
and retry helpers notifications and webhooks use (R07). The `ChangeId` check matters: if a note
changes while its previous version is on the way, the row stays pending and the newer version goes
next, instead of being marked done with stale content.

**Alternatives.** Sending from the event sink directly (rejected for the reason above). A message
broker (rejected: `--messaging` is optional, and this needs nothing more than a table).

**Trade-offs.** Search is a second or two behind the save. Tests wait for it (`Eventually`).

## 8. Reindexing without downtime: build, then swap

**The choice.** `POST /v1/admin/search/reindex` builds a fresh index (`search_rebuild`) from the
table, then calls Meilisearch's swap-indexes, then deletes the old one. Rows that changed during the
build are sent again afterwards.

**Why.** Deleting and refilling the live index leaves search empty for minutes. Swapping is atomic
on Meilisearch's side, so users see the old index until the new one is complete.

**Alternatives.** Deleting all documents and re-adding them (search is partly empty meanwhile).

**Trade-offs.** Twice the disk space during a reindex.

## 9. Snippets that are safe HTML

**The choice.** Both engines are asked to mark matches with two private-use characters (`` and
``), never with `<mark>` directly. `SearchHighlight.ToHtml` HTML-encodes the text and only then
turns those characters into `<mark>` and `</mark>`.

**Why.** A note can contain `<script>`. If the engine inserted `<mark>` itself, the snippet would be
a mix of trusted and untrusted HTML, and a client showing it as HTML would run the script. Encoding
first, then adding the only tags we trust, makes the whole snippet safe to render. Private-use
characters cannot appear in normal text, so they never collide with content.

**Alternatives.** Returning match offsets and letting clients highlight (safest, but every client
reimplements it). Returning `<mark>` from the engine and sanitizing (an HTML sanitizer is a large
dependency for a small job).

**Trade-offs.** A note that really contains those private-use characters would get stray marks.
PostgreSQL's `ts_headline` also drops HTML tags from the text it shows, so snippets lose them (the
test checks `<`, `&&` and `>` survive as text, not tags).

## 10. PostGIS geography, not geometry

**The choice.** `Place.Location` is a NetTopologySuite `Point` stored as `geography(point, 4326)`
with a GiST index; queries use `IsWithinDistance` (ST_DWithin) and `Distance` (ST_Distance).

**Why.** `geography` measures in metres on the curved earth, so "within 500 m" means 500 metres in
Istanbul and in Oslo. `geometry` measures in degrees on a flat plane: a degree of longitude is 111 km
at the equator and 64 km in Oslo, so every radius would be wrong by a different amount. ST_DWithin
uses the index to find candidates; only those are measured exactly and sorted.

NetTopologySuite is what the Npgsql EF Core plugin (`Npgsql.EntityFrameworkCore.PostgreSQL.NetTopologySuite`,
PostgreSQL licence) maps to PostGIS types, and it is BSD-licensed.

**Alternatives.** Two `double` columns and the haversine formula in SQL (no spatial index, so every
query scans the table). `earthdistance`/`cube` extensions (simpler, but no polygons and no GeoJSON
path later). `geometry` with a projected coordinate system per region (fast and exact locally, wrong
across regions).

**Trade-offs.** `geography` is slower than `geometry` for heavy spatial work (polygon intersections
over millions of rows); switch then. Longitude comes first in every point (X, Y), which is a
classic source of bugs: `PlaceEndpoints.PointAt` is the one place that builds points.

## 11. GeoJSON written by hand

**The choice.** `GET /v1/places/area` answers a GeoJSON FeatureCollection built from four small
records (`PlaceGeoJson`, `PlaceFeature`, `PointGeometry`, `PlaceProperties`), with the media type
`application/geo+json`.

**Why.** Map libraries (Leaflet, MapLibre, OpenLayers) draw GeoJSON as it is. The shape here is
fixed and tiny, and records show in OpenAPI, unlike a general GeoJSON converter, which would serialize
any geometry and document none.

**Alternatives.** `NetTopologySuite.IO.GeoJSON4STJ` (a JSON converter for every NTS geometry; worth it
once you return polygons and lines). Vector tiles for very large datasets (a different scale of
problem).

**Trade-offs.** New geometry types need new records.

## 12. TimescaleDB, and only its Apache-2 half

**The choice.** Readings live in a TimescaleDB hypertable split into one-day chunks. The code uses
hypertables, `time_bucket` and `drop_chunks`, which are Apache-2. Compression, continuous aggregates
and the background retention policies (Timescale License) are not used.

**Why.** Time series in plain PostgreSQL works until the table is large; then inserts slow down as
indexes grow, and deleting old rows leaves bloat that vacuum must clean. A hypertable keeps recent
chunks small and hot, lets queries skip chunks outside their time range, and makes retention a matter
of dropping whole chunks. It is still PostgreSQL: same connection, EF Core context, backups.

The Timescale License is free for your own product, but not open source and not allowed if you offer
the database as a service. The template's rule is no commercial licence by default, so it uses only
the Apache-2 part and leaves the rest as your decision (`docs/time-series.md` says how).

**Alternatives.** Plain PostgreSQL with native partitioning (doable, but you write the partition
management TimescaleDB gives you). InfluxDB, QuestDB, ClickHouse: excellent at their job, and another
database to run beside PostgreSQL.

**Trade-offs.** The extension must be installed, which limits managed hosting (Timescale Cloud,
self-hosted, or providers that allow it; Azure Database for PostgreSQL does, AWS RDS does not).

## 13. Ingestion with ON CONFLICT DO NOTHING

**The choice.** `POST /v1/readings` stores up to 1,000 readings in one statement: the values go as
three array parameters, `unnest` turns them into rows, and `ON CONFLICT DO NOTHING` skips readings
already stored. The key is (sensor, time), with the organization in front when there is one.

```csharp
// src/MyProject.Api/Features/Readings/ReadingEndpoints.cs
await db.Database.ExecuteSqlAsync(
    $"""
    INSERT INTO "Readings" ("SensorId", "Time", "Value")
    SELECT sensor, time, value FROM unnest({sensors}, {times}, {values}) AS batch (sensor, time, value)
    ON CONFLICT DO NOTHING
    """,
    cancellationToken);
```

**Why.** Devices resend a batch when they did not hear the answer. With this key and statement a
resend stores nothing twice, without an idempotency key, and the answer's `stored` count says how
many were new. One statement for a thousand rows is far faster than a thousand inserts.
`ExecuteSqlAsync` with an interpolated string turns every value into a parameter, so this is not SQL
built from text.

**Alternatives.** `AddRange` and `SaveChanges` (EF Core has no `ON CONFLICT`, so one duplicate fails
the batch). `COPY` with Npgsql's binary importer (fastest, but no conflict handling).

**Trade-offs.** Hand-written SQL skips EF Core's query filters, so with organizations each query
names the organization itself. A reading with the same sensor and time but a different value is
skipped, not updated: readings are facts, and a correction is a new reading.

## 14. Retention by dropping chunks

**The choice.** `ReadingsRetentionLoop` (a `ScopedBackgroundLoop`) calls `drop_chunks` with a cutoff
of `Readings:RetentionDays` (90) every hour.

**Why.** `drop_chunks` removes whole chunk tables, which costs almost nothing and leaves no dead rows.
TimescaleDB's own `add_retention_policy` would do the same on a schedule, but it is part of the
Timescale License. An app loop is a few lines, and safe on every instance at once (dropping a chunk
twice is a no-op).

**Alternatives.** `DELETE ... WHERE "Time" < cutoff` (slow on large tables, leaves bloat). A Hangfire
recurring job (fine, but `--jobs` is optional; loops are always there).

**Trade-offs.** Retention granularity is a chunk (a day): readings stay until their whole day is
past the cutoff.

## 15. Marten for documents, and when not to use them

**The choice.** Checklists are stored with Marten (MIT): each one a JSON document in a `jsonb` column,
queried with LINQ, in a `documents` schema next to the EF Core tables.

**Why.** A checklist is read and written whole, its items have no life of their own, and its shape
grows. As a document it needs no migration for a new field and no join to load. Marten is mature,
MIT, from the same JasperFx family as Wolverine (R09), so the two share their core library versions.
It adds what a raw `jsonb` column would not: LINQ into the JSON (`Tags.Contains`, `Items.Any`),
optimistic concurrency, duplicated fields as real columns, and multi-tenancy.

**Alternatives.**
- **A `jsonb` column with EF Core** (`OwnsMany(...).ToJson()`): good for a JSON part of a relational
  entity, but no document-level concurrency or tenancy, and queries into the JSON are limited.
- **MongoDB**: a second database to run, and its server licence (SSPL) is not open source.
- **RavenDB, Couchbase**: commercial or source-available licences.

**Trade-offs.** Documents give up foreign keys, unique constraints across documents and easy SQL
reports. The guide says plainly: keep notes, organizations and billing in tables.

## 16. Marten migrates itself at startup

**The choice.** `ApplyAllDatabaseChangesOnStartup` with `AutoCreate.CreateOrUpdate`, in every
environment.

**Why.** The EF Core tables come from a migration bundle that compose runs before the API starts.
Marten has no EF Core migrations; its schema (tables, functions, indexes) is derived from the
configuration and only ever added to. Applying it at startup keeps compose, Aspire, the tests and
production working without a second migration tool. The first draft applied it only with
`Database:MigrateOnStartup`, which is off in production, where the bundle migrates: nothing would
ever have created Marten's tables there.

**Alternatives.** Marten's command line (`db-apply`, or `db-patch` to write SQL for a DBA), run by
the migrator image (more moving parts; documented as the way to go when the app's user must not
change the schema).

**Trade-offs.** The app's database user needs the right to create tables in the `documents` schema.

## 17. Tenancy in four different stores

**The choice.** Each store keeps organizations apart in its own way:

| Store | How |
| --- | --- |
| Places (EF Core context) | `ITenantOwned` and the named `Tenant` query filter, like `AppDbContext`; the interceptor stamps the organization through the new `ITenantDbContext` |
| Readings (EF Core and raw SQL) | The same filter for LINQ; raw SQL names the organization itself |
| Search table | Rows carry the organization; every search filters by it (PostgreSQL query or Meilisearch filter) |
| Checklists (Marten) | Conjoined tenancy: a `tenant_id` column Marten adds to every query of a session opened for an organization (`OrganizationSessions`) |

Each also implements `IOrganizationData`, so an organization's export and deletion (R10d) reach it.

**Why.** Each store has its own idiomatic tool, and the failure mode is the same everywhere: no
organization named, no data (the Marten session factory throws). Every one has an isolation test
with the same user in two organizations.

**Alternatives.** One Meilisearch index or Marten database per organization (stronger isolation,
but thousands of indexes or databases to manage).

**Trade-offs.** With `--tenancy database`, these stores stay in the main database with the
organization on each row; only `AppDbContext` moves to the organization's own database. That is a
known limit, written in each guide.

## 18. Feature contexts keep the migration sets small

**The choice.** Search, places and readings each have a DbContext of their own with its own
migration history table, like notifications and webhooks (R07).

**Why.** The app's main migrations already come in sets per database, sign-in mode, files and
tenancy (dozens of folders under `.migrations/`). Adding four options to `AppDbContext` would
multiply them again. A feature context needs sets only for what changes its own model: one search
set per database plus a Meilisearch variant, three places sets and two readings sets. PostGIS and
TimescaleDB types also stay out of `AppDbContext`, so a project without them never loads the
plugins.

**Alternatives.** Everything in `AppDbContext` (rejected for the multiplication above).

**Trade-offs.** No foreign keys between feature tables and the main ones (a place does not reference
a user row), and each context runs its own migrations after the main one.

## 19. Which database image

**The choice.**

| Options | Image |
| --- | --- |
| neither | `postgres:18-alpine` |
| `--geo` | `postgis/postgis:18-3.7-alpine` |
| `--timeseries` | `timescale/timescaledb:2.26.0-pg18-oss` (Apache-2 build) |
| both | `timescale/timescaledb-ha:pg18-ts2.26` |

Compose, Aspire and the tests use the same image.

**Why.** Each is the official image with exactly what is needed. Only the `-ha` image has both
extensions; it keeps its data in `/home/postgres/pgdata`, so compose and Aspire mount the volume
there for that case.

**Alternatives.** Building our own image with both extensions on the `-oss` base (keeps everything
Apache-2, but the project would have to build and maintain a database image).

**Trade-offs.** The `-ha` image also contains the Timescale License code (unused), and it is large.

## 20. The CI matrix outgrew its algorithm

**The choice.** `ek matrix` now builds pairwise rows one at a time (the AETG method): start from the
first pair of values no row covers yet, then give each other option the value that covers the most
new pairs, among the values that still allow a supported combination. `SpecResolver.SupportedCombinations`
takes fixed values, so "can these values occur together?" is a depth-first search that stops at the
first answer.

**Why.** The old algorithm listed every supported combination and scored each. With the four new
options there were tens of millions; the process ran out of memory and was killed (exit code 137).
The new one never lists them: it asks a few thousand feasibility questions, finishes in a second and
produces 34 rows that still cover every possible pair, which the tests check.

**Alternatives.** Sampling combinations (could miss rare pairs). Constraint solvers such as PICT
(an external tool for a small problem).

**Trade-offs.** The rows are not the minimum possible, and differ from the previous matrix. The
tests no longer count every combination; they check pairs and a sample instead.

## 21. Tests and CI

- **Search**: content and title matches, ranking, changes and deletions, safe snippets, empty query,
  another user's notes, rebuild restoring lost rows, admin-only rebuild, another organization; with
  PostgreSQL also phrases, exclusions and odd input; with Meilisearch typos, prefixes, the sync state
  and a reindex swap.
- **Places**: coordinates round-trip, nearby with distances in metres, GeoJSON with longitude first
  and its media type, move and delete, refused coordinates, another organization.
- **Readings**: a repeated batch stored once, buckets, latest per sensor, refused ranges and batches,
  retention dropping old chunks, another organization.
- **Checklists**: nested items and tags, tag and open filters, 409 on an old version, delete, another
  user, another organization, erasure of one organization only.
- Snapshot scenarios for the three combinations of the new options with the database, architecture
  and tenancy code they change; acceptance in compose checks each feature end to end.

## 22. Gotchas worth remembering

- A template parameter named `search` is shadowed by `dotnet new --search`. Hence `--fulltext`.
- Template conditions inside a line of Markdown (`text<!--#if (X) -->more<!--#endif -->`) remove the
  whole line; put conditions on lines of their own.
- `[AsParameters]` records with `init` defaults bind missing query values as 0, not as the default:
  make them nullable (`int? Page`) and apply the default in code.
- `ts_headline` drops HTML-looking tokens from the text, so a test that expects `<script>` escaped
  in the snippet finds nothing; test with `a < b && c > d` instead.
- `TypedResults.Ok` sets `application/json` after the handler, overwriting a content type set by
  hand; use `TypedResults.Json(value, contentType: "application/geo+json")`.
- Readings' retention runs at startup. Tests that insert old timestamps must use recent ones, or
  another test's retention run drops them.
- Marten's `AutoCreate` and `ConcurrencyException` live in the `JasperFx` namespace in Marten 9, not
  `Marten` or `Marten.Exceptions`.
- Doubles in a URL must be formatted invariantly in tests: on a Turkish machine `41.5` becomes `41,5`.
- Never copy a raw template file into a generated project to test a change: its `#if` lines are not
  processed. Generate again.

## Try it

```bash
ek new Fleet --preset telemetry -y
cd Fleet && docker compose up -d --build
TOKEN=...   # register and sign in, see docs/getting-started.md
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"name":"Depot","latitude":41.0082,"longitude":28.9784}' http://localhost:8080/v1/places
curl -H "Authorization: Bearer $TOKEN" "http://localhost:8080/v1/places/nearby?latitude=41.01&longitude=28.98&radiusMeters=2000"
curl -X POST -H "Authorization: Bearer $TOKEN" -H "Content-Type: application/json" \
  -d '{"readings":[{"sensorId":"truck-1","time":"2026-12-06T10:00:00Z","value":61.5}]}' http://localhost:8080/v1/readings
curl -H "Authorization: Bearer $TOKEN" "http://localhost:8080/v1/notes/search?q=depot"

# Meilisearch and documents
dotnet new ek-api -n Notes --db sqlite --fulltext meilisearch
dotnet new ek-api -n Lists --docstore marten
```

## Further reading

- PostgreSQL [full-text search](https://www.postgresql.org/docs/current/textsearch.html) and Npgsql's
  [EF Core full-text search](https://www.npgsql.org/efcore/mapping/full-text-search.html).
- [Meilisearch documentation](https://www.meilisearch.com/docs) and its
  [licence (Community vs Enterprise Edition)](https://github.com/meilisearch/meilisearch/blob/main/LICENSE).
- [PostGIS: geography type](https://postgis.net/docs/using_postgis_dbmanagement.html#PostGIS_Geography)
  and Npgsql's [spatial mapping with NetTopologySuite](https://www.npgsql.org/efcore/mapping/nts.html).
- [GeoJSON, RFC 7946](https://datatracker.ietf.org/doc/html/rfc7946).
- TimescaleDB [hypertables](https://docs.timescale.com/use-timescale/latest/hypertables/) and its
  [Apache-2 and Timescale License editions](https://docs.timescale.com/about/latest/timescaledb-editions/).
- [Marten documentation](https://martendb.io/): documents, multi-tenancy and schema management.
- Cohen et al., "The AETG system: an approach to testing based on combinatorial design" (1997), the
  greedy pairwise method `ek matrix` now uses.
