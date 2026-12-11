# AGENTS.md: modules

Rules for the business modules of this modular monolith. The root `AGENTS.md` still applies.

- A module is `src/Modules/<Module>/Acme.Notes.Modules.<Module>` plus a
  `Acme.Notes.Modules.<Module>.Contracts` project with what other code may use: request and response
  records, events and interfaces. Everything else in a module is `internal`.
- A module never references another module or `Acme.Notes.Api`. It may reference
  `Acme.Notes.SharedKernel` and other modules' `.Contracts` projects only.
- Endpoints, authentication and platform setup stay in `Acme.Notes.Api`, which references the
  modules and maps their endpoints.
- `tests/Acme.Notes.ArchitectureTests` checks these boundaries. A new module needs no new rule: the
  tests find modules by folder. See `docs/architecture.md`.
