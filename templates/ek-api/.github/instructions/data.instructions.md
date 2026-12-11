---
applyTo: "src/MyProject.Api/Data/**"
---

# AGENTS.md: data

Rules for entities, the database context and migrations. The root `AGENTS.md` still applies.

## Changing the model

- Configure an entity in its own `IEntityTypeConfiguration<T>` class, picked up by `AppDbContext`.
  Give it the constraints and indexes the data needs; the database enforces them, not only code.
- Opt into record metadata, soft delete and audit history with `IRecordMetadata`, `ISoftDeletable`
  and `IAudited`; never set those fields by hand. See `docs/database.md`.
- After any change to an entity or its configuration, add a migration (below). A unit test fails
  when the model and the migrations disagree.

## Migrations

```bash
dotnet tool restore
dotnet ef migrations add <Name> --project src/MyProject.Api --context AppDbContext --output-dir Data/Migrations
```

<!--#if (UseModuleContexts) -->
Features with a context of their own (the `*DbContext` classes under `Features/`) keep their own
migrations: pass that context with `--context` and its folder with `--output-dir`.
<!--#endif -->
- Never edit or delete a migration that has been merged; add a new one.
- Read the generated migration before you keep it. Renames show up as a drop and an add: fix them
  by hand so no data is lost.
- The previous release of the API must keep working against the new schema: add columns as
  nullable, backfill, and tighten in a later release. Follow `.ai/workflows/add-migration.md`.
- Production never migrates on start: the migration bundle in the `Dockerfile` does it.
