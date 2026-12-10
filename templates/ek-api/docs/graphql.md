# GraphQL

The notes are also a GraphQL API at `POST /graphql`, for clients that want to choose the fields
they get and fetch related data in one round trip. It uses [Hot Chocolate](https://chillicream.com/docs/hotchocolate)
16 (MIT). Mutations go through the same `NoteService` as REST, so validation, ownership, plan limits,
cache removal, events and messages are the same whichever API changed a note.

```graphql
query {
  notes(first: 10, where: { title: { contains: "budget" } }, order: [{ createdAt: DESC }]) {
    totalCount
    pageInfo { hasNextPage endCursor }
    nodes { id title createdAt version }
  }
}

mutation {
  createNote(input: { title: "From GraphQL", content: "Hello" }) { id version }
}
```

<!--#if (UseAuth) -->
Send the same bearer token as for REST. Each user sees only their own notes: another user's note
is `null` and never appears in a list.
<!--#if (UseTenancy) -->
The organization goes in the `X-Organization-Id` header, as for REST.
<!--#endif -->
<!--#endif -->

## What the schema has

- `notes`: cursor paging (`first`, `after`, at most `Paging.MaxPageSize` a page), `where` filters on
  `title`, `createdAt` and `updatedAt`, `order` on the same fields, and `totalCount`. Only the
  columns a query asks for are read from the database (projections).
- `note(id)`: one note, through a DataLoader, so many `note` fields in one request make one query.
- `createNote`, `updateNote` (with an optional `version` that refuses a stale write) and `deleteNote`.

The `Note` type lists its fields one by one (`NoteTypes.cs`). A new column on the entity does not
appear in the schema until it is added there, so an owner id or a deleted flag never leaks by accident.

## Errors

Failures are GraphQL errors with a code in `extensions.code`:

| Code | When |
| --- | --- |
| `NOTE_INVALID` | Input fails validation (title missing or too long) |
| `NOTE_NOT_FOUND` | No such note, or not yours |
| `NOTE_DUPLICATE_TITLE` | You already have a note with that title |
| `NOTE_STALE` | The note changed since the `version` you sent |
<!--#if (UseBilling) -->
| `NOTE_LIMIT_REACHED` | Your plan's note limit is reached |
<!--#endif -->
<!--#if (UseAuth) -->
| `AUTH_NOT_AUTHENTICATED` | No valid token (other `AUTH_` codes for other refusals) |
<!--#endif -->

## Safety limits

- Queries deeper than `GraphQL:MaxDepth` (8) are refused before they run.
- Introspection is on only in Development, so production doesn't hand out its schema. Clients
  generate their types from the schema you export in development
  (`curl http://localhost:5080/graphql?sdl`, also off elsewhere).
- Exception details are only sent in Development.
- Rate limits apply as for REST. Uploads over GraphQL (multipart requests) are off.

## Nitro, the in-browser IDE

In Development, opening `/graphql` in a browser shows Nitro, ChilliCream's GraphQL IDE. It is turned
off elsewhere. Note its licence: every Hot Chocolate server package depends on `ChilliCream.Nitro.App`,
which is under the [ChilliCream License 1.0](https://chillicream.com/licensing), free to use but not an
OSI open-source licence. Hot Chocolate itself, the server code that runs your queries, is MIT. Check
that this fits your organization's policy; the package can't be left out.

## Why no subscriptions

Real-time updates are what the template's `--realtime` option is for (hubs, server-sent events
and WebSockets, with backplanes and authorization that work across instances). GraphQL subscriptions would be a second way
to do the same thing, so they are left out. Add them with Hot Chocolate's Redis subscription provider
if your clients need them.

## Execution

Resolvers run one after another in a request-scoped DI scope (`ExecutionStrategy.Serial`), because
they share one `DbContext`.
<!--#if (UseTenancy) -->
That DbContext also carries the caller's organization.
<!--#endif -->
A DbContext can't run two queries at once; the DataLoader keeps this fast by batching.
