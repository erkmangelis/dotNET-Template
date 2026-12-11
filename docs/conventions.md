# Maintainer conventions

How changes to Ekin are made. This is for whoever works on the template and the `ek` tool, person or
coding agent. The generated project has its own rules in its `AGENTS.md`; these are the rules for
this repository.

## The shape of a release

Every release is one pull request that:

1. Changes the template, the tool or both.
2. Bumps `<Version>` in `Ekin.Templates.csproj` and `src/Ekin.Cli/Ekin.Cli.csproj` and the
   `TemplateVersion` constant in `template.json` (all three must match; snapshot tests show the
   version in every `template-origin.json`).
3. Adds a `CHANGELOG.md` entry with **Added**, **Changed**, **Fixed** and **Removed** sections as
   needed. The release workflow copies that entry into the GitHub release notes.
4. Adds a learning doc, `docs/learning/r<NN><letter>-<topic>.md`, and a row in
   [docs/learning/README.md](learning/README.md). It explains *why* each choice was made: what else was
   considered, what it costs, when you would choose differently. A release without one is not done.
5. Adds an [architecture decision record](decisions/README.md) when a choice binds later releases.
6. Updates [catalogue.md](catalogue.md) and [modules.md](modules.md) when a feature or option is
   added.

After the merge a maintainer tags the merge commit from an up-to-date clone:

```bash
git fetch origin && git tag -a v1.0.0 -m v1.0.0 origin/main && git push origin v1.0.0
```

Fetch first: a stale `origin/main` tags the previous merge, and the release workflow fails because
the tag does not match `<Version>`.

The release workflow then creates the GitHub release and waits: the **Publish to nuget.org** job
runs only after a maintainer approves it (Actions, the run, **Review deployments**). Check the GitHub
release's packages and notes first; a version on nuget.org can be unlisted but never replaced. The same approval lets the
**template-repository** job regenerate `ekin-api-template` afterwards.

## Adding an option

An option touches six places. The tool tests name the ones you missed.

| Place | What goes there |
| --- | --- |
| `templates/ek-api/.template.config/template.json` | The parameter symbol, any computed `Use…` symbols, and `sources.modifiers` excludes for files that belong only to some values. |
| `catalog/modules.json` | The option, its values with descriptions, its default, and any rules (`requires`, `conflicts`, fallbacks) that make some combinations unsupported. |
| `templates/ek-api/template-origin.json` | A line recording the chosen value, so `ek update` can regenerate the project. |
| `schemas/ek-spec.schema.json` | Regenerate: `dotnet run --project src/Ekin.Cli -p:EkBundleTemplate=false -- schema > schemas/ek-spec.schema.json`. |
| `tests/Ekin.Templates.Tests` | Snapshot cases for the values that change code, then `scripts/accept-snapshots.sh`. |
| `scripts/acceptance.sh` | The flag, and leftover checks: with the option off, no file may still name it. |

Then add a guide under `templates/ek-api/docs/` and link it from the generated README and from
[modules.md](modules.md). CI picks the new values up from `ek matrix`; you do not edit the workflow.

## Template conditionals

The template engine has a few traps. Each has cost a release some time.

- **Markdown:** a `<!--#if (X) -->` inside a line drops the whole line. Put every condition on a
  line of its own.
- **Compound conditions:** `A && (B || C)` can evaluate wrong. Write `(A && B) || (A && C)`.
- **New file types** (`.tf`, `.tftpl`, `.proto` and so on) need a `SpecialCustomOperations` entry
  before `#if` works in them.
- **Executable bits** are lost by `dotnet new`. Scripts are run as `bash scripts/x.sh` in docs and
  CI.
- **Leftover checks are case-insensitive.** The acceptance script greps the generated project for
  the names of options that are off, comments included. Keep shared comments neutral: "the search
  engine", not the product name.

## Dependencies

- **No default dependency with a commercial licence.** A library whose free use is limited (by
  revenue, seats or a "community" edition) is only allowed behind an option that is off by default,
  and its guide says so. See [ADR 0003](decisions/0003-no-default-dependency-with-a-commercial.md).
- **Packages are bumped by hand** in a release, never by Dependabot pull requests: a version change
  alters snapshot output, so it needs `accept-snapshots.sh` and a look at the diff. Dependabot stays
  on for security alerts.
- A package with a published advisory is pinned past it, even when it only arrives transitively.

## Migrations

The template ships pre-generated migrations under `templates/ek-api/.migrations/<set>/`, one set per
combination that changes the EF model. After a model change run
`scripts/add-migration.sh <Name>` (or `ONLY='<regex>' scripts/add-migration.sh <Name>` for some sets).
Running it again with the newest migration's name replaces that migration, so a release keeps one
migration for all its changes.

## Tests

| Command | What it proves |
| --- | --- |
| `dotnet test tests/Ekin.Templates.Tests` | The generated files match the snapshots. Run with `HOME` set to a writable folder that is not `/root`. |
| `dotnet test tests/Ekin.Cli.Tests` | The catalog, the template and the schema agree; `ek new`, `ek update` and `ek matrix` work. |
| `bash scripts/acceptance.sh <options>` | One combination builds, passes its own tests and leaves nothing of the options that are off. |

An option combination is supported only if the acceptance test passes for it
([ADR 0006](decisions/0006-an-acceptance-test-defines-supported.md)). Never skip or quarantine a test
to make CI green: fix it, or say in the pull request that it is flaky and open an issue.

## Writing

- Docs say what something does and why, in plain sentences. No marketing words.
- Old `CHANGELOG.md` entries keep the names that were true at the time.
- Guidance for coding agents lives in `AGENTS.md` files; adapters for one tool (`CLAUDE.md`,
  `.github/copilot-instructions.md`) point to them or copy them, never say something different
  ([ADR 0013](decisions/0013-agentsmd-is-the-source-of-agent.md)).
