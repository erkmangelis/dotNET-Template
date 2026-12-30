# Copilot instructions

This repository's instructions for coding agents are in `AGENTS.md` at the root, and in the
AGENTS.md files of the folders listed under "Scoped guidance" there. They are the source: read them
before changing code, and when they and this file disagree, they win. This file repeats only what
every Copilot feature must see, including the ones that do not read AGENTS.md.

## Commands

Run these before you say a change is done. All must pass.

```bash
dotnet build -warnaserror
dotnet format --verify-no-changes
dotnet test
```

## Rules that always apply

<!--#if (UseNotes) -->
- Follow the closest existing feature (`src/MyProject.Api/Features/Notes` is the example) instead
  of adding new patterns or abstractions.
<!--#else -->
- Follow the closest existing feature and `.ai/workflows/add-feature.md` instead of adding new
  patterns or abstractions.
<!--#endif -->
- Endpoints return `TypedResults`; errors are ProblemDetails. Request contracts list only fields a
  client may set; never bind an entity.
- Use the injected `TimeProvider`, never `DateTime.Now` or `DateTime.UtcNow`.
- Never log passwords, tokens, connection strings or request bodies. No secrets in appsettings files.
- Add package versions to `Directory.Packages.props` only, and no packages that need a commercial
  licence.
<!--#if (UseAuth) -->
- Every endpoint that touches user data requires authorization and has a test proving another user
  cannot read or change it.
<!--#endif -->
- Never skip or weaken a test to get a green build.

Recipes for common changes are in `.ai/workflows/`; task handoffs are in `.ai/tasks/`.
