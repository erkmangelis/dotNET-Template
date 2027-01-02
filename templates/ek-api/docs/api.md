<!--#if (UseNotes) -->
# API conventions

How the endpoints behave, using Notes as the example. Follow the same rules when you add a feature.

## Versions

The version is the first path segment: `/v1/notes`, `/v2/notes`. Each version has its own OpenAPI
document (`/openapi/v1.json`, `/openapi/v2.json`), and the API reference at `/scalar` lists both.
Every response names the versions its endpoint serves in `api-supported-versions`.

A new version exists only for a breaking change: removing or renaming a field, changing a type or a
status code. Adding a response field or an optional request field ships in the current version.
CI holds you to this: on a pull request, the `api-compatibility` job compares each version's OpenAPI
document with the base branch's and fails on a breaking change (see `docs/security-scanning.md`).
Version 2 changes one thing: `GET /v2/notes` drops `totalCount` and `totalPages`, because counting
every match costs a full scan on a large table, and keeps `hasNextPage`. Every other Notes endpoint
serves both versions unchanged, and the rest of the API is version 1 only.

To change an endpoint in a new version:

1. Add the version to `ApiVersions` and its document to `ApiVersions.Documents`.
2. Serve the feature's group in both versions (`api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V3)`).
3. Map the old handler with `.MapToApiVersion(V1)` and the new one with `.MapToApiVersion(V3)`, each
   with its own `WithName`.

When a version is on its way out, mark it with `.HasDeprecatedApiVersion(...)` so responses list it in
`api-deprecated-versions`, tell clients the date, and remove it only after that date.

## Lists: paging, filtering and sorting

`GET /v1/notes` returns one page: `items`, `page`, `pageSize`, `totalCount`, `totalPages` and
`hasNextPage`. `page` starts at 1 and `pageSize` is at most 100.

| Parameter | Meaning |
| --- | --- |
| `search` | Titles that contain the text, ignoring case. `%` and `_` match themselves. |
| `createdFrom`, `createdBefore` | Notes created at or after, and before, a time such as `2026-10-29T12:00:00Z`. |
| `sort` | Up to three of `createdAt`, `updatedAt` and `title`, comma-separated, each with an optional `-` for descending. The default is `-createdAt`. |

Only allowlisted fields sort, so a client can never order by a column you did not choose; anything
else answers 400. Every sort ends with the id, so pages never overlap. For a new list, declare its
fields with `SortFields<T>` the way `NoteListQuery` does.

## Record metadata

Every note has `createdAt` and `updatedAt`. The server sets them on save; a client that sends them is
ignored.
<!--#if (UseAuth) -->
The database also records who created and last changed each row (`CreatedBy`, `UpdatedBy`).
<!--#endif -->

## Concurrent edits and conditional requests

Every note has a `version` that changes on each save, and responses carry it as a strong `ETag`
(`"42"`). There are two ways to make sure an update or delete does not overwrite a newer change:

- Send the `ETag` you read in `If-Match`. When the note changed since, the request answers 412
  ("Precondition failed") and changes nothing. `If-Match` works on `PUT` and `DELETE`.
- Or send the `version` you read in the `PUT` body. A stale version answers 409 ("Edit conflict").

Either way, read the note again, reapply the change and retry. Without either, the request still
fails rather than overwrite a change that races it between the server's read and write.

`GET /v1/notes/{id}` with `If-None-Match: "<etag>"` answers 304 with no body while the note is
unchanged, so a client can keep a cached copy cheaply.

## Large results: streaming

`GET /v1/notes/export` takes the same `search`, `createdFrom`, `createdBefore` and `sort` as the list
and returns every match as one JSON array, written as rows are read from the database. Nothing is
paged and nothing is held in memory whole, so use it for exports and syncs instead of walking pages.

## Retries: idempotency keys

`POST /v1/notes` accepts an `Idempotency-Key` header, any unique value such as a UUID. Send the same
key when you retry after a timeout or a dropped connection:

| What happens | Answer |
| --- | --- |
| The first request finished | Its response again, with `Idempotent-Replayed: true`. Nothing runs twice. |
| The first request is still running | 409. Retry a little later. |
| The key was used for a different request | 422. Use a new key for a new request. |
| The first request failed with a 5xx | Nothing was kept, so the retry runs normally. |

Keys belong to the caller who sent them and are kept for 24 hours (`Idempotency:RetentionHours`).
Callers who are not signed in share one space of keys, so theirs must be at least 32 characters
(a UUID is 36) or the API answers 400: a short key like `order-1` could be guessed, and a stranger
could read another visitor's answer or block their request with it.
To make another endpoint retry-safe, add `.WithIdempotency()` to it. PUT and DELETE need no key:
repeating them gives the same result.
<!--#else -->
# API conventions

How the endpoints behave. The project started without a sample feature, so the examples below use
an `orders` feature you might add; follow the same rules for every feature.

## Versions

The version is the first path segment: `/v1/orders`. Each version has its own OpenAPI document
(`/openapi/v1.json`), and the API reference at `/scalar` lists them. Every response names the
versions its endpoint serves in `api-supported-versions`. Map new endpoints on the `v1` group in
`Program.cs`.

A new version exists only for a breaking change: removing or renaming a field, changing a type or a
status code. Adding a response field or an optional request field ships in the current version.
CI holds you to this: on a pull request, the `api-compatibility` job compares each version's OpenAPI
document with the base branch's and fails on a breaking change (see `docs/security-scanning.md`).

To change an endpoint in a new version:

1. Add the version to `ApiVersions` and its document to `ApiVersions.Documents`.
2. Serve the feature's group in both versions (`api.MapVersionedGroup(ApiVersions.V1, ApiVersions.V2)`).
3. Map the old handler with `.MapToApiVersion(V1)` and the new one with `.MapToApiVersion(V2)`, each
   with its own `WithName`.

When a version is on its way out, mark it with `.HasDeprecatedApiVersion(...)` so responses list it in
`api-deprecated-versions`, tell clients the date, and remove it only after that date.
<!--#if (UseDatabase) -->

## Lists: paging, filtering and sorting

A list endpoint returns one page as a `PagedResult<T>` (`Common/Paging.cs`): `items`, `page`,
`pageSize`, `totalCount`, `totalPages` and `hasNextPage`. `page` starts at 1 and `pageSize` is at
most 100. Filters are query parameters with plain meanings (`search`, `createdFrom`,
`createdBefore`).

Sort only by allowlisted fields, so a client can never order by a column you did not choose:
declare them with `SortFields<T>` (`Common/Sorting.cs`) and answer 400 for anything else. End every
sort with the id, so pages never overlap.

## Record metadata

Entities that implement `IRecordMetadata` get `createdAt` and `updatedAt` set by the server on save;
a client that sends them is ignored.
<!--#if (UseAuth) -->
The database also records who created and last changed each row (`CreatedBy`, `UpdatedBy`).
<!--#endif -->

## Concurrent edits and conditional requests

Give an entity that clients edit a `version` that changes on each save, and send it as a strong
`ETag` (`ETags` in `Common/ETags.cs`). Then a client can make sure an update or delete does not
overwrite a newer change:

- with the `ETag` it read in `If-Match`: a changed entity answers 412 ("Precondition failed"), or
- with the `version` it read in the `PUT` body: a stale version answers 409 ("Edit conflict").

A `GET` with `If-None-Match: "<etag>"` answers 304 with no body while the entity is unchanged.

## Large results: streaming

For exports and syncs, return an `IAsyncEnumerable<T>` from the query: rows are written as they are
read, nothing is paged and nothing is held in memory whole.
<!--#endif -->

## Retries: idempotency keys

Add `.WithIdempotency()` to a `POST` that creates something, and clients may send an
`Idempotency-Key` header, any unique value such as a UUID. Send the same key when you retry after a
timeout or a dropped connection:

| What happens | Answer |
| --- | --- |
| The first request finished | Its response again, with `Idempotent-Replayed: true`. Nothing runs twice. |
| The first request is still running | 409. Retry a little later. |
| The key was used for a different request | 422. Use a new key for a new request. |
| The first request failed with a 5xx | Nothing was kept, so the retry runs normally. |

Keys belong to the caller who sent them and are kept for 24 hours (`Idempotency:RetentionHours`).
Callers who are not signed in share one space of keys, so theirs must be at least 32 characters
(a UUID is 36) or the API answers 400: a short key like `order-1` could be guessed, and a stranger
could read another visitor's answer or block their request with it.
PUT and DELETE need no key: repeating them gives the same result.
<!--#endif -->

## Routes Ekin already uses

Pick paths for your own endpoints that are not on this list, so a later `ek update` or
`ek update --set` never brings in a route that clashes with yours. Every path under `/v1` comes from a
group here; add your own groups next to them in `Program.cs`.

| Path | What it is |
| --- | --- |
| `/health/live`, `/health/ready` | Health checks for the container and the load balancer |
| `/openapi/...`, `/scalar` | The API description and its reference page, when `Api:ExposeOpenApi` is on (Development) |
<!--#if (UseNotes && UseAuth) -->
| `/v1/notes`, `/v2/notes`, `/v1/admin/notes` | The sample feature; `ek remove-example` takes it out |
<!--#elif (UseNotes) -->
| `/v1/notes`, `/v2/notes` | The sample feature; `ek remove-example` takes it out |
<!--#endif -->
<!--#if (UseIdentity) -->
| `/v1/auth/...` | Sign-up, sign-in, tokens, two-factor, passkeys, sessions, re-authentication |
<!--#endif -->
<!--#if (UseExternal) -->
| `/v1/auth/external/...` | Sign-in with an outside provider |
<!--#endif -->
<!--#if (UseAuth) -->
| `/v1/me`, `/v1/api-keys` | The caller's profile and API keys |
| `/v1/admin/...` | Admin endpoints; each feature below adds its own group there |
| `/v1/admin/audit` | Audit history |
<!--#endif -->
<!--#if (UseIdentity) -->
| `/v1/admin/users` | Adding people |
<!--#endif -->
<!--#if (UseImpersonation) -->
| `/v1/admin/impersonation` | Support sessions |
<!--#endif -->
<!--#if (UseJobs && UseAuth) -->
| `/v1/admin/jobs` | Failed background jobs |
<!--#endif -->
<!--#if (UseTenancy) -->
| `/v1/organizations`, `/v1/invitations`, `/v1/admin/organizations`, `/v1/admin/approvals` | Organizations, members, invitations, export, deletion, approvals |
<!--#endif -->
<!--#if (UseBilling) -->
| `/v1/billing/...`, `/v1/organizations/{id}/billing`, `/v1/admin/billing` | Plans, checkout, the provider's webhooks, usage |
<!--#endif -->
<!--#if (UseStorage) -->
| `/v1/files` | File uploads and downloads |
<!--#endif -->
<!--#if (UseMedia) -->
| `/v1/media`, `/media-playlists/...` | Video and audio, and their signed playlists |
<!--#endif -->
<!--#if (UseRealtime) -->
| `/v1/realtime/events`, `/v1/realtime/ws`, `/v1/realtime/hub` | Server-sent events, WebSockets and SignalR |
<!--#endif -->
<!--#if (UseNotifications) -->
| `/v1/notifications`, `/v1/admin/notifications` | Notifications and devices |
<!--#endif -->
<!--#if (UseWebhooks) -->
| `/v1/webhooks/subscriptions`, `/v1/webhooks/incoming/{source}` | Outgoing and incoming webhooks |
<!--#endif -->
<!--#if (UseSearch && UseAuth) -->
| `/v1/notes/search`, `/v1/admin/search` | Full-text search over notes, and rebuilding the index |
<!--#elif (UseSearch) -->
| `/v1/notes/search` | Full-text search over notes |
<!--#endif -->
<!--#if (UseGeo) -->
| `/v1/places` | Places and distance queries |
<!--#endif -->
<!--#if (UseTimeseries) -->
| `/v1/readings` | Readings |
<!--#endif -->
<!--#if (UseMarten) -->
| `/v1/checklists` | Checklists in the document store |
<!--#endif -->
<!--#if (UseAi && UseAuth) -->
| `/v1/ai`, `/v1/admin/ai` | The assistant, its usage and limits |
<!--#elif (UseAi) -->
| `/v1/ai` | The assistant and its usage |
<!--#endif -->
<!--#if (UseGraphql) -->
| `/graphql` | GraphQL |
<!--#endif -->
<!--#if (UseGrpc) -->
| gRPC services | On their own HTTP/2 port (see docs/grpc.md) |
<!--#endif -->
<!--#if (UseMonitoring) -->
| `/metrics` | Prometheus, on the monitoring port only |
<!--#endif -->
<!--#if (UseWeb) -->
| everything else | The web app's pages (`index.html`) and files from `wwwroot`; see docs/web.md |
<!--#endif -->
