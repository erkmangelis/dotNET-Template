# Adopting the baseline in an existing project

`ek new` is for new projects. Most teams also have services that already run, and those need the
same baseline: the security defaults, the test setup, the CI checks. This guide is for bringing an
existing ASP.NET Core project up to it by hand, in steps you can merge one at a time.

It does not turn the project into a generated one. `ek update` needs a project that started from the
template (it compares two template versions and applies the difference), so an adopted project
copies what it needs and maintains it from then on.

## Start with a reference project

Generate a project with the options closest to yours, next to your repository, and copy from it:

```bash
ek new Reference --auth identity --db postgres --agents shared -o ../reference
```

Use your service's name instead of `Reference` and the copied files need fewer renames. Read
`../reference/README.md` and the guides in `../reference/docs/` for what each piece does.

## The order

Each step is a pull request that stands on its own and leaves the build green. Earlier steps make
the later ones cheaper, so keep the order unless you have a reason not to.

### 1. Build settings

Copy `global.json`, `Directory.Build.props`, `Directory.Packages.props` and `.editorconfig`.

- `Directory.Packages.props` moves package versions into one file (central package management).
  Remove the `Version` attributes from your `.csproj` files' `PackageReference` items and add each
  package there.
- `Directory.Build.props` turns on the recommended analyzers and code style in the build, and makes
  warnings errors in CI only. Leave out the analyzer `ProjectReference` lines for now (step 7).

An existing codebase will show hundreds of warnings. Do not fix them all in this step. Roll them out
gradually:

1. Merge with `TreatWarningsAsErrors` removed. Warnings show; nothing fails.
2. In `.editorconfig`, set the rules with the most hits to `suggestion`
   (`dotnet_diagnostic.CA1848.severity = suggestion`). Write down the list.
3. Turn `TreatWarningsAsErrors` back on for CI. New code now meets the rules that are left.
4. Take one rule off the list per pull request, fix its hits, and put it back to `warning`.

### 2. Secrets and the security checks

Copy `.gitleaks.toml`, `.github/workflows/security.yml` and `.github/workflows/codeql.yml`. Run
gitleaks over the full history once before you merge: a secret already committed must be rotated,
not only deleted. Move development secrets to user secrets (`dotnet user-secrets`) and keep an
`.env.example` with names and no values. See `docs/security-scanning.md` in the reference project.

If the vulnerable-packages job fails on day one, merge it with `continue-on-error: true`, fix the
packages, then remove that line.

### 3. HTTP defaults

The reference project's `Infrastructure/ApiDefaults.cs` and `SecurityHeaders.cs` hold the request
pipeline: forwarded headers, problem details for errors, HSTS and HTTPS redirection outside
development, security headers, CORS, rate limiting and the health endpoints. Copy them and call
`AddApiDefaults()` and `UseApiDefaults()` in your `Program.cs`, then remove what they replace.

Two changes reach your clients, so announce them:

- **Errors become RFC 9457 problem details** (`application/problem+json`). Clients that parse your
  old error shape need to change first.
- **Rate limits** start returning 429. Set the `RateLimiting` limits in `appsettings.json` above your current
  peak, watch the logs for a week, then lower them.

### 4. Observability

Copy `Infrastructure/Observability.cs` (OpenTelemetry traces, metrics and logs) and call
`AddObservability()`. It exports only when `OTEL_EXPORTER_OTLP_ENDPOINT` is set, so it is safe to
merge before you have a collector.

### 5. Tests

Copy the shape of `tests/`: a unit test project, an integration test project that starts the real
API with `WebApplicationFactory` and a real database through Testcontainers, and, if you split the
code into projects, the architecture tests. Start with one integration test per endpoint group that
checks it answers and rejects an anonymous caller; that catches most pipeline mistakes.

### 6. CI and the container

Copy `.github/workflows/ci.yml` and the `Dockerfile` (non-root, multi-arch), and
`.github/workflows/container.yml` if you publish images. Adjust the project paths. CI then builds
with warnings as errors, runs the tests and checks formatting.

### 7. The team's analyzers

Copy `src/<Name>.Analyzers`, `src/<Name>.Analyzers.CodeFixes` and `tests/<Name>.Analyzers.Tests`,
and the analyzer lines of `Directory.Build.props`. Roll the rules out like the warnings in step 1:
set `EK0001` to `suggestion` in `.editorconfig` if the code reads `DateTime.UtcNow` in many places,
and move to `TimeProvider` one area at a time.

### 8. Guidance for coding agents

Copy `AGENTS.md` and, if you use them, the adapters (`CLAUDE.md`, `.github/copilot-instructions.md`).
Rewrite the Commands section with your project's real commands and the Layout section with your
folders; a guide that names folders you do not have misleads an agent more than no guide.
`tests/<Name>.Api.UnitTests/AgentGuidanceTests.cs` checks that the paths it names exist.

## What to leave behind

- `template-origin.json`: it tells `ek update` the project came from the template, which is not true.
- The example `Notes` feature, `scripts/backup.sh`, the compose services and the deployment files,
  unless you need them. Take a piece when you have the problem it solves.
- The migrations. Your database already has a schema; adopt the `AuditableEntityInterceptor` or
  soft delete only with a migration of your own.

## Checking where you are

The [feature catalogue](catalogue.md) lists every feature with where it lives in a generated
project. Copy it into your project's docs and mark each row "adopted", "not needed" or "later": it
is the adoption plan, and it shows reviewers what the project still lacks.
