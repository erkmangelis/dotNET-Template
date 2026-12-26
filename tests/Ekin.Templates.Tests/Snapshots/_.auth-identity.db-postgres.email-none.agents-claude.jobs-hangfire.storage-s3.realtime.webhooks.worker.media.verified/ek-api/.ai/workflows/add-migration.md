# Workflow: change the database schema

A recipe for a schema change that can be deployed without downtime or data loss. Rules:
`src/Acme.Notes.Api/Data/AGENTS.md`.

1. **Change the model.** Edit the entity and its `IEntityTypeConfiguration<T>`.
2. **Add the migration** with the command in `src/Acme.Notes.Api/Data/AGENTS.md`, named for what it
   does (`AddNoteTags`, not `Update3`).
3. **Read it.** Check the generated `Up` and `Down`:
   - a rename must be a rename, not a drop and an add;
   - a new column on an existing table is nullable or has a default;
   - a new unique index will not fail on rows already there;
   - nothing drops data the running release still reads.
4. **Split risky changes.** Removing or tightening a column takes two releases: first stop using
   it (and backfill), then remove or tighten it in the next release.
5. **Test.** `dotnet test` fails if the model and the migrations disagree, and the integration
   tests run every migration against a fresh database.
6. **Note it.** Say in your report that the change has a migration, and whether it needs a backup
   or a maintenance window. Production applies it through the migration bundle; see
   `docs/database.md`.
