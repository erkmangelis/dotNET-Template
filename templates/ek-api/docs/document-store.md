# Document store

Checklists are stored as JSON documents with Marten (MIT), in PostgreSQL next to the EF Core
tables. The code is in `Features/Checklists`.

| Endpoint | Does |
| --- | --- |
| `POST /v1/checklists` | Creates one: `{ "title": "Trip", "items": [{ "text": "Passport" }], "tags": ["travel"] }` |
| `GET /v1/checklists?tag=&open=` | Lists them, newest first, by tag or with open items |
| `GET`, `DELETE /v1/checklists/{id}` | Reads or deletes one |
| `PUT /v1/checklists/{id}` | Replaces one; send the `version` you read, or get 409 |

<!--#if (UseAuth) -->
Each user sees only their own checklists, and with organizations only in the organization they work in.
<!--#endif -->

## When a document, when a table

A checklist is read and written whole, its items have no life of their own, and its shape will
grow (due dates, sub-items, attachments). As a document that needs no migration and no join: Marten
keeps it in a `jsonb` column and turns LINQ into queries on the JSON (`Tags.Contains(tag)`,
`Items.Any(item => !item.Done)`), served by a GIN index.

Keep EF Core tables for data with relations, constraints and reports across records (notes,
organizations, billing). Do not move them to documents for convenience: foreign keys, unique
constraints and SQL reports are what you would give up.

## How it is set up

`AddChecklists` registers Marten with:

- **The `documents` schema**, apart from EF Core's tables.
- **System.Text.Json**, the same serializer as the API.
- **Optimistic concurrency.** Marten gives every save a new `Version` (a Guid). A `PUT` with an old
  one answers 409, checked before saving and again by the database.
<!--#if (UseAuth) -->
- **`OwnerId` duplicated** into a column of its own, so "my checklists" is a plain index lookup.
<!--#endif -->
<!--#if (UseTenancy) -->
- **Conjoined tenancy**: one table, with a `tenant_id` column that Marten adds to every query of a
  session opened for an organization. `OrganizationSessions` opens every session the endpoints get
  for the caller's organization, and refuses without one. Export and deletion of an organization
  reach its checklists through `ChecklistData`.
<!--#endif -->
<!--#if (UseTenantDatabases) -->
- Checklists stay in the main database even for organizations with a database of their own; the
  tenant column keeps them apart.
<!--#endif -->

## Schema changes

The EF Core tables come from migrations. Marten instead brings its own tables, functions and
indexes up to date when the app starts (`ApplyAllDatabaseChangesOnStartup`), in every environment.
It only adds: a new duplicated field or index is created, nothing is dropped, and a new property in
the document needs nothing at all. The app's database user must be allowed to create tables in the
`documents` schema.

Where the app must not change the schema, set `AutoCreateSchemaObjects` to `AutoCreate.None` and
remove `ApplyAllDatabaseChangesOnStartup`, then create the tables with Marten's command line
(`dotnet run -- db-apply` after adding `app.RunJasperFxCommands(args)`), or write the SQL with
`db-patch` for a DBA to run.
