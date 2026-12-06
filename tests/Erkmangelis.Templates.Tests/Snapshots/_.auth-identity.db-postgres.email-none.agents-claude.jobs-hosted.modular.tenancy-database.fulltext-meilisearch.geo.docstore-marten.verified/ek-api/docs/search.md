# Search

Full-text search over notes with Meilisearch (Community Edition, MIT): typo tolerance, prefix
search and fast ranking, in a service of its own that the app feeds.

```http
GET /v1/notes/search?q=budget meeting&page=1&pageSize=20
```

The answer is a page of hits, best first, each with the note's id and title, a score and a snippet
of the content with the matched words in `<mark>` tags. The snippet is safe to put in a page as
HTML: everything else in it is escaped.
Each user finds only their own notes, in the organization they work in.

## How it fits together

Search reads a table of its own, `SearchDocuments` (`Features/Search`), never the notes table.
One row per note: its title, content, owner, organization (when there is one) and when it changed.

1. A note is saved, then `AppEvents` publishes `note.created`, `note.updated` or `note.deleted`.
2. `SearchIndexer`, one of the event sinks, writes or removes the note's row in the same request.
3. The row is marked pending. `MeilisearchSyncLoop` sends pending rows to Meilisearch a moment
   later, in batches, and marks them done only if nothing changed them meanwhile. A failed batch is
   retried later (`Search:Meilisearch:RetryDelaysSeconds`), like webhooks and notifications.
4. Search asks Meilisearch, filtered by owner and organization.

Why a separate table rather than searching the notes table:

- **Other features join without touching search.** Index something new (a comment, a file name)
  by adding a `SearchKinds` value and a sink case; the search endpoint and the rebuild stay as they
  are.
- **The engine can change.** Every engine reads the same table, so moving to another one is a
  template option, not a rewrite.
- **It can be rebuilt.** The table holds nothing that is not in the notes, so it is always safe to
  throw away and fill again.

## What users can type

Meilisearch forgives typos (`budgte` finds `budget`), matches the last word as a prefix
(`budg` finds `budget`) and ranks by how many words match, how close they are and where (title
before content). Phrases in quotes match exactly; `-word` excludes a word.

## Keeping it right

Rows can fall behind the notes: a crash between saving a note and indexing it, notes written by a
script, or a lost volume. Platform admins (permission `search.manage`) fix it:

| Endpoint | Does |
| --- | --- |
| `GET /v1/admin/search` | How many rows the table has, how many wait to be sent or failed, and what Meilisearch holds |
| `POST /v1/admin/search/rebuild` | Copies every note into the table again and removes rows for notes that are gone |
| `POST /v1/admin/search/reindex` | Builds a fresh Meilisearch index from the table and swaps it in, so search keeps working meanwhile |

When the app starts and the table is empty (a new database, or after a restore without it), it
rebuilds by itself (`Search:RebuildWhenEmpty`).

Known limits, on purpose:

- Indexing runs after the note is saved, not in the same transaction. If it fails, the note is
  saved and its row is stale until the next change or rebuild.
- The search table lives in the main database, not in each organization's own, with every row
  naming its organization. A rebuild reads every organization's database.

## Running Meilisearch

Compose runs `getmeili/meilisearch` with its data on the `search-data` volume, reachable only on this
machine. Set `MEILI_MASTER_KEY` in `.env` (at least 16 bytes); the API uses the same key. In
development, run it with `docker compose up -d search` and put the key in user secrets:

```bash
dotnet user-secrets --project src/Acme.Notes.Api set Search:Meilisearch:ApiKey "<the key>"
```

The API calls it through an outbound client (`OutboundHttp:Meilisearch`), with timeouts, retries and
a host allowlist like every other outbound call. Losing the volume loses nothing: run a reindex.
Only Community Edition features are used; Meilisearch's Enterprise features are under the BUSL and
need a licence.
