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
