# Workflow: add a feature

<!--#if (UseNotes) -->
A recipe for a new feature with endpoints, storage and tests. Notes (`Features/Notes`) is the
worked example; copy its shape rather than inventing a new one.
<!--#else -->
A recipe for a new feature with endpoints, storage and tests. The project started without a
sample feature (`--example none`); the notes sample of `ek new --example notes` is the worked
example of each step if you want to compare.
<!--#endif -->
`docs/add-a-feature.md` shows each step with code for this project's options.

1. **Agree on the behaviour.** Write down the endpoints (method, route, request, response, error
   cases) and who may call them before writing code. If the request is unclear, ask.
<!--#if (UseCompact) -->
2. **Make the folder.** `src/MyProject.Api/Features/<Feature>/` holds the entity, the request and
   response contracts, the endpoints and the registration (`Add<Feature>` and `Map<Feature>Endpoints`
<!--#if (UseNotes) -->
   extension methods, as `NoteEndpoints.cs` has). Register them in `src/MyProject.Api/Program.cs`.
<!--#else -->
   extension methods). Register them in `src/MyProject.Api/Program.cs`, where a comment marks the place.
<!--#endif -->
<!--#elif (UseLayered) -->
2. **Place the parts.** The entity goes in `src/MyProject.Domain`, contracts and ports in
   `src/MyProject.Application`, the EF Core adapter in `src/MyProject.Infrastructure`, endpoints in
   `src/MyProject.Api/Features/<Feature>/`. Register them in `src/MyProject.Api/Program.cs`.
<!--#else -->
2. **Choose the module.** Add to an existing module under `src/Modules/`, or add a module as
   `src/Modules/AGENTS.md` describes. Endpoints are mapped from `src/MyProject.Api`; types other
   modules need go in the module's `.Contracts` project.
<!--#endif -->
3. **Contracts.** Request records list only what a client may set, with DataAnnotations for
   validation. Responses never expose the entity itself.
4. **Endpoints.** Map them on a versioned group, return `TypedResults`, and answer errors with
   ProblemDetails whose text has an entry in `Resources/Messages.resx`.
<!--#if (UseAuth) -->
<!--#if (UseNotes) -->
5. **Access.** Require authorization. Check ownership with a resource policy (as
   `NoteAuthorization.cs` does) and answer 404 for another user's data. Admin actions need a
   permission in `Permissions.cs`.
<!--#else -->
5. **Access.** Require authorization. Check ownership with a resource policy (an
   `AuthorizationHandler` for the entity) and answer 404 for another user's data. Admin actions
   need a permission in `Permissions.cs`.
<!--#endif -->
<!--#else -->
5. **Access.** This project has no sign-in; every endpoint is anonymous. Do not add data that must
   be private until authentication is added.
<!--#endif -->
<!--#if (UseDatabase) -->
6. **Storage.** Add the entity's configuration and a migration (`.ai/workflows/add-migration.md`).
<!--#if (UseTenancy) -->
   If organizations own it, implement `ITenantOwned` and call `RequireOrganization()` on its group.
<!--#endif -->
<!--#else -->
<!--#if (UseNotes) -->
6. **Storage.** This project has no database: keep state behind an interface, as `INoteStore` and
   `InMemoryNoteStore` do, so a database can be added later.
<!--#else -->
6. **Storage.** This project has no database: keep state behind an interface with an in-memory
   implementation, so a database can be added later.
<!--#endif -->
<!--#endif -->
7. **Tests.** Integration tests for the happy path, validation errors and forbidden access; unit
   tests for logic without HTTP. Follow `tests/AGENTS.md`.
<!--#if (!UseNotes) -->
   Without the sample, the first feature is also the first subject for the platform's own checks
   that need an endpoint: a retried POST with an `Idempotency-Key` replays its answer, a change
   shows in its audit history with `CreatedBy` and `UpdatedAt` set, validation problems come back
   in the caller's language, and a feature flag hides it.
<!--#if (UseTenancy) -->
   Add the test that another organization cannot see it, with the same user in both.
<!--#endif -->
<!--#endif -->
8. **Docs.** Describe the feature where users of the API will look (`README.md` or a page in
   `docs/`), and update these agent files if the feature brings a rule others must follow.
9. **Check.** Run the commands in the root `AGENTS.md` and report the results.
