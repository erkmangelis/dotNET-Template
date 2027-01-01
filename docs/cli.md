# The `ek` tool

`ek` is a dotnet tool that generates projects from the Ekin templates (`ek-api` and `ek-session`)
and keeps them up to date with newer template versions. It carries the template package of its own version, so you do not
need to install the template first, and it never changes the templates installed in `dotnet new`.

```bash
dotnet tool install --global Ekin
ek version
```

Everything `ek` does can be done with plain `dotnet new` too. `ek` adds the questions, the presets,
clear errors for unsupported combinations, and `ek update`.

## Create a project

```bash
ek new                                       # asks for the name, a preset or each option
ek new Garage --preset saas-api -y           # a preset, no questions
ek new Garage --auth identity --db sqlite    # asks only for the options you left out
ek new Garage --preset api-worker --aspire false -y   # a preset with one option changed
```

`-y` (or input that is not a terminal) answers nothing and takes the defaults. Each question only
offers values the rules accept with your earlier answers, so the result is always a supported
combination. Before generating, `ek new` prints the equivalent `dotnet new` command:

```text
Same as: dotnet new ek-api -n Garage -o Garage --auth identity --db postgres --email smtp --jobs hangfire --worker false --aspire false --agents claude
```

The name becomes the root namespace: `Garage` gives `Garage.Api`, `Garage.Api.Features.Notes` and
so on. Name the product, not a thing inside it: in a project named `Quiz`, a `Quiz` folder or class
clashes with the namespace, and every `Quiz.X` reference has to be written `global::Quiz.X`.

Running that command gives the same files (CI checks this for every preset). Other `ek new` flags:

| Flag | Does |
| --- | --- |
| `-t <template>` | The template: `api` (`ek-api`, the default) or `session` (`ek-session`). Asked when nothing else is given. |
| `-o <dir>` | Where to generate. Default: a folder named after the project. |
| `--spec <file>` | Read the name, preset and options from a spec file. Flags given next to it win. |
| `--save-spec <file>` | Also write the resolved spec to a file, for example to review or reuse it. |
| `--dry-run` | Print the spec and the `dotnet new` command, generate nothing. |
| `--package <nupkg>` | Generate from another template package instead of the one `ek` carries. |

## Templates

```bash
ek templates                                  # the templates and how to pick each
ek new Arena --template session -y            # a real-time session server
ek list --template session                    # its options and presets
```

| Template | Alias | What it makes |
| --- | --- | --- |
| `ek-api` | `api` | A hardened HTTP API, with options for sign-in, databases, jobs, files, real-time, tenancy, billing, search, AI and deployment. The default. |
| `ek-session` | `session` | A real-time session server: WebSocket sessions with resume, rooms on a fixed tick, limits and draining. Options: `--agents` (more come in 1.3). |

A template is named by its short name, its alias or its identity (`Ekin.Templates.Session`). Without
`--template`, `ek new --spec` uses the template the spec names, `ek check` the one its spec names,
and `ek update` the one the project's `template-origin.json` names; anything else is `ek-api`. Each
template has its own options, rules and presets, so `--auth` is an unknown option for `ek-session`.

## Presets

The `ek-api` presets:

| Preset | For | Options |
| --- | --- | --- |
| `minimal` | The hardened API alone, notes in memory | everything `none`/`false` |
| `saas-api` | A product sold to organizations | `--auth identity --db postgres --email smtp --jobs hangfire --storage s3 --documents --notifications --webhooks --tenancy shared --fulltext postgres --cache redis --monitoring --helm --agents claude` |
| `api-worker` (alias `ek-worker`) | An API plus a worker that runs its jobs | `--db postgres --jobs hangfire --monitoring --worker --aspire` |
| `sso-api` | Accounts in your identity provider | `--auth oidc --db postgres` |
| `single-box` | One small machine such as a Raspberry Pi | `--auth identity --db sqlite --email smtp --jobs hosted --storage s3 --cache memory` |
| `realtime` | Live updates and notifications for signed-in users | `--auth identity --db postgres --jobs hosted --realtime --notifications --cache memory` |
| `service` | One independently deployed service among several | `--architecture layered --auth oidc --db postgres --messaging rabbitmq --grpc --cache redis --monitoring --aspire` |
| `telemetry` | Devices that report where they are and what they measure | `--auth identity --db postgres --jobs hosted --fulltext postgres --geo --timeseries --cache memory --monitoring` |
| `assistant` | An app with an AI assistant over its users' own notes | `--auth identity --db postgres --jobs hosted --fulltext postgres --ai ollama --rag --cache memory` |

The `ek-session` presets: `minimal` (`--agents none`) and `assisted` (`--agents all`).

`ek list` prints the options, rules and presets of a template (`--template` for another one). Presets
live in [catalog/presets.json](../catalog/presets.json) and [catalog/session/presets.json](../catalog/session/presets.json);
options given next to a preset win over its values.

## Specs

A spec is a JSON file that says what to generate. Its schema is
[schemas/ek-spec.schema.json](../schemas/ek-spec.schema.json):

```json
{
  "specVersion": 1,
  "template": "ek-api",
  "name": "Garage",
  "preset": "saas-api",
  "options": { "db": "sqlite" }
}
```

Every generated project has its full, resolved spec in `template-origin.json` (template, version,
name and every option), so `ek new --spec template-origin.json -o copy` generates the same project
again. `ek check <spec>` validates a spec and prints what it resolves to.

## Rules and unsupported combinations

The rules between options live in [catalog/modules.json](../catalog/modules.json). An option you
leave out takes the value a rule needs, or its default; a value you set that breaks a rule is
rejected, with the reason:

```text
$ ek new Garage --worker --jobs hosted -y
error: This combination is not supported:
  worker true needs jobs hangfire, but jobs is hosted. The worker runs the API's Hangfire jobs in its own process. [worker-needs-hangfire]
```

| Rule | When | Needs |
| --- | --- | --- |
| `auth-needs-database` | `--auth identity`, `external` or `oidc` | a database; PostgreSQL if you chose none |
| `hangfire-needs-database` | `--jobs hangfire` | a database; PostgreSQL if you chose none |
| `worker-needs-hangfire` | `--worker` | `--jobs hangfire`, set for you if you chose none |
| `storage-needs-database` | `--storage s3` | a database; PostgreSQL if you chose none |
| `notifications-need-accounts` | `--notifications` | sign-in; local accounts (`--auth identity`) if you chose none |
| `webhooks-need-database` | `--webhooks` | a database; PostgreSQL if you chose none |
| `postgres-search-needs-postgres` | `--fulltext postgres` | `--db postgres`, set for you if you chose none |
| `meilisearch-needs-database` | `--fulltext meilisearch` | a database; PostgreSQL if you chose none |
| `geo-needs-postgres` | `--geo` | `--db postgres`, set for you if you chose none |
| `timeseries-needs-postgres` | `--timeseries` | `--db postgres`, set for you if you chose none |
| `docstore-needs-postgres` | `--docstore marten` | `--db postgres`, set for you if you chose none |
| `ai-needs-database` | `--ai openai\|ollama` | a database; PostgreSQL if you chose none |
| `rag-needs-ai` | `--rag` | `--ai openai\|ollama`; Ollama if you chose none |
| `rag-needs-postgres` | `--rag` | `--db postgres`, set for you if you chose none |
| `graphql-needs-database` | `--graphql` | a database; PostgreSQL if you chose none |
| `helm-without-sqlite` | `--helm` | a database server or none: a SQLite file can't be shared by several pods |
| `iac-needs-helm` | `--iac hetzner` | `--helm`, set for you |
| `hetzner-runs-postgres` | `--iac hetzner` | `--db postgres`, set for you if you chose none, and no `--timeseries` (CloudNativePG's images have no TimescaleDB) |
| `hetzner-one-postgres-image` | `--iac hetzner` with `--geo` | no `--rag`: CloudNativePG has no image with both PostGIS and pgvector |

Plain `dotnet new` applies the same rules through the template's computed symbols but cannot reject
anything: `dotnet new ek-api --auth identity --db none` quietly generates PostgreSQL. Tests check
that the catalog's options are the template's symbols, and that for every option value the rules
pick the same effective options the template writes to `template-origin.json`.

## Update a project

```bash
cd Garage
git status            # must be clean
ek update             # to the version ek carries
git diff              # review, then build, test and commit
```

`ek update` works like [Copier](https://copier.readthedocs.io/en/latest/updating/). It reads
`template-origin.json`, generates the project again at the version it came from and at the new
version (with the same name and options), and applies the difference to your project file by file:

- a file you never changed takes the new version, and a new template file is added;
- a file you changed and the template changed is merged line by line; where both changed the same
  lines it gets conflict markers (`<<<<<<< your project` ... `>>>>>>> template 0.6.0`), and
  `ek update` exits with 1 and lists them;
- a file you changed that the template removed, and a file you deleted that the template changed,
  are left as they are and listed for you to check;
- files the template does not know, such as your own features, are never touched.

A merge without conflict markers can still be wrong: when both sides added the same class or the
same line, a line-by-line merge keeps both. `ek update` checks every file it merged and lists the
ones to check by hand ("merged with your changes, but check by hand"), with a note for each: a type
declared more often than on either side, a line both sides added that now appears twice, or a doc
whose text the template replaced while you had changed it. The exit code stays 0 for these.

Files with conflict markers get the same check on the lines outside the markers: a line both sides
added is noted when the file has it twice whichever side of each conflict you keep. Every
"your project" side is also compared with your file; one that is not your text as it is gets a
note. And a line merge sees one file at a time, so `ek update` looks across files too: a setup call
(`app.UseWebApp();`, `options.AssertNoCombinedHandlers();`) that the template adds to one file and
that your project already added to another is noted on the file the template changed.

The check knows a few patterns; the compiler knows the rest. When the merge leaves no conflict
markers, `ek update` runs `dotnet build` in the project and lists the compiler errors, so a merge
that no longer compiles shows at once, with the file and line. It exits with 1 when the build fails.
With conflict markers the compiler stops at the first marker, so `ek update` builds a copy of the
project (in a temporary folder, without `bin`, `obj` and `node_modules`) with your side of every
conflict kept, and lists that build's errors: a line that merged cleanly but does not fit your code
shows before you resolve anything. A few errors can come from the template's side of a conflict
that other new lines need; they go once you take it. Build again once the markers are resolved.
`--no-build` skips both builds, for example in a script that builds next anyway.

Some files are left out on purpose and listed as "left out": nothing to do for them. The web app's
starter files (`web/src/`) stay out when your project has files of its own there, so turning on
`--web` in a project with its own React app adds no second entry point. And after
`ek remove-example` marked the project (see [Remove the example](#remove-the-example)), the sample's
files stay out.

User secrets ids are kept: every generation gets fresh GUIDs, and `ek update` aligns them with your
project's before comparing.

Options added since your version take their defaults (turn one on afterwards with `--set`); `template-origin.json` then records them, so
the next update knows them. With `--to` an older version than `ek` itself, options that version does
not have yet are left out (at their default they change nothing, and `ek` warns about any other value). Projects from before 0.5 do not record their name; `ek update` reads it
from the solution file.

### Turn an option on

```bash
ek update                       # first bring the project to the version ek carries, then commit
ek update --set web=true        # turn one option on
ek update --set storage=s3,webhooks=true
```

`--set` changes options of a project that is already at the version `ek` carries (run a plain
`ek update` and commit first). It makes the template twice at that version, once with the
project's options and once with the new ones, and merges the difference like an update: new files
are added, files you never changed take the new version, files you changed are merged and listed
when they need a look. Options the rules turn on with yours are named and changed too, and a value
the rules refuse is refused before anything is written.

The database keeps its history: migration folders you have are not rewritten. After the build,
`ek update` adds a migration per database context for the new tables (`EnableStorage`,
`EnableStorageAndWebhooks`), or prints the `dotnet ef migrations add` command when it skipped the
build. It also lists new settings from `.env.example` and the docs to read for each option.

Only turning options on, and moving between values that store nothing (`cache`, `ai`, `agents`,
the session `codec`), is merged. Turning an option off or changing the database, sign-in, jobs,
billing, search or messaging would leave data behind, so `ek update` refuses it with a note on what
happens to the data and a guide for doing it by hand. `architecture`, `tenancy` and the session
`transport` shape the whole project and cannot change after `ek new`. To drop the sample, use
`ek remove-example`.

| Flag | Does |
| --- | --- |
| `--to <version or nupkg>` | The version to update to. Default: the version `ek` carries. |
| `--from <version or nupkg>` | The version the project came from. Default: `template-origin.json`. |
| `--source <dir>` | A folder of template packages to find versions in. Can be repeated. |
| `--dry-run` | List what would change, write nothing. |
| `--allow-dirty` | Run on a working tree with uncommitted changes, or outside git. |
| `--set <name=value>` | Change options (see above). Can be repeated or comma-separated; a bool alone means `true`. |
| `--no-build` | Do not build after the merge (the project, or with conflicts a copy of it). |

Versions are looked up in the `--source` folders, then `~/.ek/packages`, then downloaded into that
cache: from nuget.org for versions published as `Ekin.Templates`, and from the repository's GitHub
releases, which have every version. Offline, pass `--from` with the old `.nupkg` (from the release
page) or a `--source` folder holding it.

CI generates projects with every released minor version from 0.1.0 on, adds a file of the team's
own, runs `ek update` to the current version and runs the full acceptance test on the result.

### Moving from the Erkmangelis packages

Up to 0.16.0 the packages were `Erkmangelis.Templates` (template identity
`Erkmangelis.Templates.Api`) and `Erkmangelis.Ek` (the tool). From 0.17.0 they are
`Ekin.Templates` (`Ekin.Templates.Api`) and `Ekin`. The `ek` command, the `ek-api` short name, the
options and the analyzer ids (`EK0001` on) are unchanged. To move:

```bash
dotnet tool uninstall --global Erkmangelis.Ek
dotnet tool install --global Ekin
dotnet new uninstall Erkmangelis.Templates   # only if you installed the templates in dotnet new
cd MyProject && ek update
```

`ek update` knows the old names: it finds versions up to 0.16.0 as `Erkmangelis.Templates.<version>.nupkg`,
accepts the old identity in `template-origin.json`, and the update rewrites that file to the new
names. Nothing in a generated project's code carries the package name, so the rename itself changes
no code in your project.

## Remove the example

A project made with the sample feature (`--example notes`, or `dots` for `ek-session`) can drop it
later, once it has served as a guide, the way Expo's `reset-project` clears a new app:

```bash
cd Garage
git status              # must be clean
ek remove-example --dry-run
ek remove-example
git diff                # review, then build, test and commit
```

It works like `ek update` at the version the project already has: it generates the project with its
recorded options and again with `example: none`, and applies the difference. Files you never
changed are removed or replaced, files you changed are merged (conflicts are marked and listed),
and your own files are never touched. `template-origin.json` then records `example: none`, so later
updates know.

Migrations stay: the database already has the sample's table, and a migration folder that loses
migrations no longer matches it. With `ek-api` and a database, `ek remove-example` instead runs
`dotnet ef migrations add RemoveExample`, which drops the sample's table on the next migrate (or
prints the command when it cannot run it). Read it before applying it where the table holds data.

The project must be on 1.7.0 or later (the first release with `--example`); run `ek update` first.

Options that show themselves on the sample (`--documents`, `--messaging`, `--graphql` and others,
see the catalog rule `no-example-standalone-options`) cannot be generated without it, so a merge
cannot take it out. Take the sample out by hand instead (its feature or module folder, its
configuration, tests and load test, and whatever of yours uses them), then run `ek remove-example`:
when none of the sample's own files are left, it writes `"exampleRemoved": true` into
`template-origin.json` and changes nothing else. From then on `ek update` leaves out what the
template adds or changes for the sample (its files, and new docs or tests about it) and lists
them as "left out". While sample files are still there it lists them and stops. A file of yours
that the template also changed for the sample (a doc comment naming it, say) is still merged.

| Flag | Does |
| --- | --- |
| `--dry-run` | List what would change, write nothing. |
| `--allow-dirty` | Run on a working tree with uncommitted changes, or outside git. |
| `--no-build` | Do not build the project (and add the migration) afterwards. |
| `--source <dir>` | A folder of template packages to find the project's version in. |

## Report a problem

```bash
ek feedback             # a bug report
ek feedback --suggest   # an idea
ek feedback --print     # print the link instead of opening a browser
```

`ek feedback` opens the repository's GitHub issue form in your browser with the versions filled in:
Ekin's, .NET's, the operating system, and, inside a generated project, the template and the options
from `template-origin.json` (not the project's name). You read it, add what happened and submit it
yourself; nothing is sent before that, and `ek` collects no telemetry. When `ek` stops on an
unexpected error, or `ek update` leaves a project that does not build, it ends with a line pointing
to `ek feedback`; the error text is not put in the form, so you decide what to paste.

## Maintainers

- [catalog/templates.json](../catalog/templates.json) lists the templates, the first being the
  default. Each has its options and rules (`modules`), presets and checked-in spec schema. A test
  fails when a folder under `templates/` has no entry.
- `ek schema [-t <template>]` prints a template's spec schema generated from its catalog. A test fails
  when the checked-in one is stale: `dotnet run --project src/Ekin.Cli -- schema > schemas/ek-spec.schema.json`
  and `dotnet run --project src/Ekin.Cli -- schema -t session > schemas/ek-session-spec.schema.json`.
- `ek matrix [-t <template>]` prints a template's CI acceptance matrix: every preset, plus
  combinations that cover every pair of option values the rules allow together, plus a row for any
  value still uncovered (a template with one option has no pairs). CI reads it, so a new option or
  value is tested without editing the workflow. `ek-api` rows run `scripts/acceptance.sh`,
  `ek-session` rows `scripts/acceptance-session.sh`.
- A new template option needs a symbol in `template.json`, an entry in the template's modules file
  (with any rules), a line in `template-origin.json`, a regenerated schema and, where it changes code,
  snapshot tests.
- A new template needs a folder under `templates/` (its `template.json` with a `TemplateVersion`
  symbol and a `template-origin.json`), an entry in `catalog/templates.json` with its modules,
  presets and schema, an acceptance script, a CI job reading `ek matrix -t <alias>`, and snapshot tests.
