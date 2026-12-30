# Workflow: add a feature

A recipe for a new feature with endpoints, storage and tests. The project started without a
sample feature (`--example none`); the notes sample of `ek new --example notes` is the worked
example of each step if you want to compare.
`docs/add-a-feature.md` shows each step with code for this project's options.

1. **Agree on the behaviour.** Write down the endpoints (method, route, request, response, error
   cases) and who may call them before writing code. If the request is unclear, ask.
2. **Make the folder.** `src/Acme.Notes.Api/Features/<Feature>/` holds the entity, the request and
   response contracts, the endpoints and the registration (`Add<Feature>` and `Map<Feature>Endpoints`
   extension methods). Register them in `src/Acme.Notes.Api/Program.cs`, where a comment marks the place.
3. **Contracts.** Request records list only what a client may set, with DataAnnotations for
   validation. Responses never expose the entity itself.
4. **Endpoints.** Map them on a versioned group, return `TypedResults`, and answer errors with
   ProblemDetails whose text has an entry in `Resources/Messages.resx`.
5. **Access.** Require authorization. Check ownership with a resource policy (an
   `AuthorizationHandler` for the entity) and answer 404 for another user's data. Admin actions
   need a permission in `Permissions.cs`.
6. **Storage.** Add the entity's configuration and a migration (`.ai/workflows/add-migration.md`).
   If organizations own it, implement `ITenantOwned` and call `RequireOrganization()` on its group.
7. **Tests.** Integration tests for the happy path, validation errors and forbidden access; unit
   tests for logic without HTTP. Follow `tests/AGENTS.md`.
   Without the sample, the first feature is also the first subject for the platform's own checks
   that need an endpoint: a retried POST with an `Idempotency-Key` replays its answer, a change
   shows in its audit history with `CreatedBy` and `UpdatedAt` set, validation problems come back
   in the caller's language, and a feature flag hides it.
   Add the test that another organization cannot see it, with the same user in both.
8. **Docs.** Describe the feature where users of the API will look (`README.md` or a page in
   `docs/`), and update these agent files if the feature brings a rule others must follow.
9. **Check.** Run the commands in the root `AGENTS.md` and report the results.
