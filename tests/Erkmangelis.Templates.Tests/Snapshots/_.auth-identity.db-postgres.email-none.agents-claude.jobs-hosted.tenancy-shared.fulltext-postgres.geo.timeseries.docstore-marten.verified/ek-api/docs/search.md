# Search

Full-text search over notes with PostgreSQL's own search engine: nothing else to run or back up.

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
3. Search queries the table: a stored, generated `tsvector` column (title weighted above content)
   with a GIN index, matched with `websearch_to_tsquery`, ranked with `ts_rank` and cut into a
   snippet with `ts_headline`.

Why a separate table rather than searching the notes table:

- **Other features join without touching search.** Index something new (a comment, a file name)
  by adding a `SearchKinds` value and a sink case; the search endpoint and the rebuild stay as they
  are.
- **The engine can change.** Every engine reads the same table, so moving to another one is a
  template option, not a rewrite.
- **It can be rebuilt.** The table holds nothing that is not in the notes, so it is always safe to
  throw away and fill again.

## What users can type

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

## Keeping it right

Rows can fall behind the notes: a crash between saving a note and indexing it, notes written by a
script, or a lost volume. Platform admins (permission `search.manage`) fix it:

| Endpoint | Does |
| --- | --- |
| `GET /v1/admin/search` | How many rows the table has |
| `POST /v1/admin/search/rebuild` | Copies every note into the table again and removes rows for notes that are gone |

When the app starts and the table is empty (a new database, or after a restore without it), it
rebuilds by itself (`Search:RebuildWhenEmpty`).

Known limits, on purpose:

- Indexing runs after the note is saved, not in the same transaction. If it fails, the note is
  saved and its row is stale until the next change or rebuild.
