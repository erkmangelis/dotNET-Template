# Search

<!--#if (UsePostgresSearch) -->
Full-text search over notes with PostgreSQL's own search engine: nothing else to run or back up.
<!--#else -->
Full-text search over notes with Meilisearch (Community Edition, MIT): typo tolerance, prefix
search and fast ranking, in a service of its own that the app feeds.
<!--#endif -->

```http
GET /v1/notes/search?q=budget meeting&page=1&pageSize=20
```

The answer is a page of hits, best first, each with the note's id and title, a score and a snippet
of the content with the matched words in `<mark>` tags. The snippet is safe to put in a page as
HTML: everything else in it is escaped.
<!--#if (UseTenancy) -->
Each user finds only their own notes, in the organization they work in.
<!--#elif (UseAuth) -->
Each user finds only their own notes.
<!--#endif -->

## How it fits together

Search reads a table of its own, `SearchDocuments` (`Features/Search`), never the notes table.
One row per note: its title, content, owner, organization (when there is one) and when it changed.

1. A note is saved, then `AppEvents` publishes `note.created`, `note.updated` or `note.deleted`.
2. `SearchIndexer`, one of the event sinks, writes or removes the note's row in the same request.
<!--#if (UseMeilisearch) -->
3. The row is marked pending. `MeilisearchSyncLoop` sends pending rows to Meilisearch a moment
   later, in batches, and marks them done only if nothing changed them meanwhile. A failed batch is
   retried later (`Search:Meilisearch:RetryDelaysSeconds`), like webhooks and notifications.
4. Search asks Meilisearch, filtered by owner and organization.
<!--#else -->
3. Search queries the table: a stored, generated `tsvector` column (title weighted above content)
   with a GIN index, matched with `websearch_to_tsquery`, ranked with `ts_rank` and cut into a
   snippet with `ts_headline`.
<!--#endif -->

Why a separate table rather than searching the notes table:

- **Other features join without touching search.** Index something new (a comment, a file name)
  by adding a `SearchKinds` value and a sink case; the search endpoint and the rebuild stay as they
  are.
- **The engine can change.** Every engine reads the same table, so moving to another one is a
  template option, not a rewrite.
- **It can be rebuilt.** The table holds nothing that is not in the notes, so it is always safe to
  throw away and fill again.

## What users can type

<!--#if (UsePostgresSearch) -->
`websearch_to_tsquery` accepts what people type into search boxes and never fails on it:

| Typed | Finds |
| --- | --- |
| `budget meeting` | notes with both words |
| `"budget meeting"` | the words next to each other |
| `budget or forecast` | either word |
| `budget -draft` | budget, but not draft |

Words are matched whole, after lower-casing (the `simple` configuration: no stemming, so `meeting`
does not find `meetings`, but it works the same for every language). For stemming in one language,
change `SearchDbContext.TextSearchConfig` to `english`, `turkish` and so on, and add a migration:
the generated column is rebuilt.
<!--#else -->
Meilisearch forgives typos (`budgte` finds `budget`), matches the last word as a prefix
(`budg` finds `budget`) and ranks by how many words match, how close they are and where (title
before content). Phrases in quotes match exactly; `-word` excludes a word.
<!--#endif -->

## Keeping it right

Rows can fall behind the notes: a crash between saving a note and indexing it, notes written by a
script, or a lost volume. Platform admins (permission `search.manage`) fix it:

| Endpoint | Does |
| --- | --- |
<!--#if (UseMeilisearch) -->
| `GET /v1/admin/search` | How many rows the table has, how many wait to be sent or failed, and what Meilisearch holds |
<!--#else -->
| `GET /v1/admin/search` | How many rows the table has |
<!--#endif -->
| `POST /v1/admin/search/rebuild` | Copies every note into the table again and removes rows for notes that are gone |
<!--#if (UseMeilisearch) -->
| `POST /v1/admin/search/reindex` | Builds a fresh Meilisearch index from the table and swaps it in, so search keeps working meanwhile |
<!--#endif -->

When the app starts and the table is empty (a new database, or after a restore without it), it
rebuilds by itself (`Search:RebuildWhenEmpty`).

Known limits, on purpose:

- Indexing runs after the note is saved, not in the same transaction. If it fails, the note is
  saved and its row is stale until the next change or rebuild.
<!--#if (UseWorker) -->
- Notes the worker imports reach the search table, but not webhooks or real-time clients, which run
  in the API.
<!--#endif -->
<!--#if (UseTenantDatabases) -->
- The search table lives in the main database, not in each organization's own, with every row
  naming its organization. A rebuild reads every organization's database.
<!--#endif -->
<!--#if (UseMeilisearch) -->

## Running Meilisearch

Compose runs `getmeili/meilisearch` with its data on the `search-data` volume, reachable only on this
machine. Set `MEILI_MASTER_KEY` in `.env` (at least 16 bytes); the API uses the same key. In
development, run it with `docker compose up -d search` and put the key in user secrets:

```bash
dotnet user-secrets --project src/MyProject.Api set Search:Meilisearch:ApiKey "<the key>"
```

The API calls it through an outbound client (`OutboundHttp:Meilisearch`), with timeouts, retries and
a host allowlist like every other outbound call. Losing the volume loses nothing: run a reindex.
Only Community Edition features are used; Meilisearch's Enterprise features are under the BUSL and
need a licence.
<!--#endif -->
