# Acme.Notes

An HTTP API on .NET 10, generated from the `ek-api` template (see `template-origin.json`).

## Run it

```bash
dotnet run --project src/Acme.Notes.Api
```

Open <http://localhost:5080/scalar> for the API reference. Health: `/health/live` and `/health/ready`.
[docs/api.md](docs/api.md) covers paging, filtering, concurrent edits and safe retries,
[docs/public-access.md](docs/public-access.md) public forms and secret links for people without an
account, and [docs/background-work.md](docs/background-work.md) work that runs outside requests.
[docs/search.md](docs/search.md) covers full-text search, what users can type and rebuilding the index.
[docs/outbound-http.md](docs/outbound-http.md) covers calling other services safely.
[docs/architecture.md](docs/architecture.md) covers the project layout and the tests that keep
dependencies pointing the right way.
[docs/analyzers.md](docs/analyzers.md) covers the project's own code rules (EK0001 and on).
[docs/localization.md](docs/localization.md) covers answering in English, Turkish or another language,
and [docs/feature-flags.md](docs/feature-flags.md) turning features on and off without a deploy.

## Test it

```bash
dotnet build
dotnet format --verify-no-changes
dotnet test
```

Integration tests use a throwaway SQLite file, so they need no Docker.
`tests/Acme.Notes.ArchitectureTests` fail when a project uses one it must not (see [docs/architecture.md](docs/architecture.md)).
CI (`.github/workflows/ci.yml`) runs the same commands with warnings as errors, then starts the
container and runs the k6 load test in `loadtest/` against it ([docs/load-testing.md](docs/load-testing.md)).
`.github/workflows/security.yml` and `codeql.yml` check for vulnerable packages, leaked secrets
and code flaws ([docs/security-scanning.md](docs/security-scanning.md)).

## Layout

To add your own feature, [docs/add-a-feature.md](docs/add-a-feature.md) builds one step by step,
with the code and why each part is written that way.

```text
src/Acme.Notes.Api/
  Program.cs              composition root
  Infrastructure/         options, ProblemDetails, OpenAPI, rate limits, CORS, security headers, telemetry,
                          health, languages, feature flags
  Infrastructure/Idempotency/  Idempotency-Key handling for retried writes
  Infrastructure/Http/    clients for other services: timeouts, retries, allowed hosts
  Infrastructure/Jobs/    background work: the scoped background loop, in-process job queue and cron schedules
  Resources/              messages in English (Messages.resx) and Turkish (Messages.tr.resx)
  Features/Notes/         the example feature's HTTP endpoints; its code lives in the projects below
  Features/Search/        the search table, its indexer and rebuild, and the search endpoint
  Data/                   AppDbContext, entity configuration, audit interceptor, migrations, development seed
  Features/Audit/         audit history endpoints
src/Acme.Notes.Domain/          entities and business rules; depends on nothing
src/Acme.Notes.Application/     use cases, contracts and ports (INoteStore); depends on Domain
src/Acme.Notes.Infrastructure/  adapters for the ports: EF Core and in-memory stores
src/Acme.Notes.Analyzers/  the project's own code rules, with code fixes in Acme.Notes.Analyzers.CodeFixes
tests/Acme.Notes.Api.UnitTests/
tests/Acme.Notes.Api.IntegrationTests/
tests/Acme.Notes.Analyzers.Tests/
tests/Acme.Notes.ArchitectureTests/
loadtest/                 k6 load test
```

Add a feature by putting its entity in Domain, its contracts and ports in Application, its stores in
Infrastructure and its endpoints under the Api's `Features/`, the way Notes is.

## Ship it

`docker compose up -d --build` runs the production image locally. [docs/deployment.md](docs/deployment.md)
covers the Raspberry Pi or VPS setup with HTTPS through a Cloudflare Tunnel.
[docs/database.md](docs/database.md) covers migrations, the migration bundle and backups, and
[docs/dapper.md](docs/dapper.md) hand-written SQL for a hot read path.

## Secrets

Nothing secret lives in the repository. Development uses user secrets; containers read environment
variables from `.env`, which git ignores. The app refuses to start when a required setting is
missing or invalid.

## Update from the template

`template-origin.json` records the template version and options this project was generated with.
With the [`ek` tool](https://github.com/erkmangelis/dotNET-Template/blob/main/docs/cli.md), run
`ek update` on a clean git working tree to take a newer template version's changes: it merges them
into your files, marks conflicts for review and never overwrites what you changed.
