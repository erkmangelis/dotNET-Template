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
The database also records who created and last changed each row (`CreatedBy`, `UpdatedBy`).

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

## Routes Ekin already uses

Pick paths for your own endpoints that are not on this list, so a later `ek update` or
`ek update --set` never brings in a route that clashes with yours. Every path under `/v1` comes from a
group here; add your own groups next to them in `Program.cs`.

| Path | What it is |
| --- | --- |
| `/health/live`, `/health/ready` | Health checks for the container and the load balancer |
| `/openapi/...`, `/scalar` | The API description and its reference page, when `Api:ExposeOpenApi` is on (Development) |
| `/v1/auth/...` | Sign-up, sign-in, tokens, two-factor, passkeys, sessions, re-authentication |
| `/v1/me`, `/v1/api-keys` | The caller's profile and API keys |
| `/v1/admin/...` | Admin endpoints; each feature below adds its own group there |
| `/v1/admin/audit` | Audit history |
| `/v1/admin/users` | Adding people |
| `/v1/admin/impersonation` | Support sessions |
| `/v1/admin/jobs` | Failed background jobs |
| `/v1/organizations`, `/v1/invitations`, `/v1/admin/organizations`, `/v1/admin/approvals` | Organizations, members, invitations, export, deletion, approvals |
| `/v1/billing/...`, `/v1/organizations/{id}/billing`, `/v1/admin/billing` | Plans, checkout, the provider's webhooks, usage |
| `/v1/files` | File uploads and downloads |
| `/v1/realtime/events`, `/v1/realtime/ws`, `/v1/realtime/hub` | Server-sent events, WebSockets and SignalR |
| `/v1/webhooks/subscriptions`, `/v1/webhooks/incoming/{source}` | Outgoing and incoming webhooks |
