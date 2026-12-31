# Upgrading a generated project

A project made from `ek-api` or `ek-session` records its template version and options in `template-origin.json`.
`ek update` uses that to bring in a newer template's changes while keeping yours. This guide covers
how to run an update and what to check after each version.

## How to update

```bash
dotnet tool update --global Ekin   # the tool carries the newest template
cd MyProject
git status                         # start clean, so the update is one reviewable diff
ek update --dry-run                # see which files change
ek update
git diff                           # review
dotnet build && dotnet test
git commit -am "Update to Ekin 1.1.0"
```

How the merge works, the flags and offline use: [cli.md](cli.md#update-a-project).

Advice that saves time:

- **Update one minor version at a time** when you are several behind (`ek update --to 0.12.0`, then
  `--to 0.13.0`). Each step is a smaller diff with fewer conflicts. CI checks that every released
  version from 0.1.0 on (except 0.2.0) updates straight to the current one, so skipping is supported; it is just harder to
  review.
- **Conflicts** are marked `<<<<<<< your project` … `>>>>>>> template <version>`. `ek update` exits
  with 1 and lists the files. Resolve them as you would a git merge.
- **Migrations:** the update adds the template's new migrations to your migration folder. If you
  added your own migrations since the last update, check the order (`dotnet ef migrations list`) and
  that the model snapshot merged cleanly; when it did not, take the template's snapshot and run
  `dotnet ef migrations add <Name>` for your own changes again.
- **New options** take their defaults. To turn one on later, bring the project to the version `ek`
  carries, commit, and run `ek update --set <option>=<value>` (see [cli.md](cli.md#turn-an-option-on)).
  It merges what the option adds, adds a migration for its tables and lists the docs to read.
  Turning an option off, or changing the database or sign-in, is refused with a guide: do it by hand
  from two scratch copies (`ek new --spec template-origin.json -o ../before`, then the same with
  `--<option> <value> -o ../after`) and copy the difference across.

## What to check, version by version

Only changes that may need something from you are listed. Everything else is in
[CHANGELOG.md](../CHANGELOG.md).

| Version | Check |
| --- | --- |
| 1.8.0 | No action. `ek update` records `web: false`. With `--realtime` and accounts, events whose `AppEvent` sets the new `OrganizationId` or `Permission` go only to that audience; existing events (with or without a user) reach the same people as before. `compose.yaml`'s database health check changes to TCP; if you changed that file, check the merge. To drop the sample now, run `ek remove-example`. |
| 1.9.0 | No action. With `--messaging`, `AppEvents` from the notes sample now go through the outbox: listeners get them after the commit, also after a crash, and `compose.yaml` gives the worker the broker. With `--tenancy database`, reading a main-database table (organizations, memberships, accounts) after `TenantContext.Enter` now throws instead of returning nothing: read it before entering. With `--web`, a missing file (a path with a dot, or under `/assets`) answers 404 instead of the page. `ek update` now refuses flags it does not use. |
| 1.9.1 | No action. With `--messaging` and no `--tenancy`, `AppEvents.cs` loses a stray `;` and an empty `{ }`. `ek update` now builds a copy of the project when there are conflicts and lists its errors, notes lines both sides added in files with conflicts and setup calls the template adds that your project has in another file, and leaves out starter files in `web/src/` when you have your own. If you removed the sample by hand and `ek remove-example` refused, run it again: it marks the project so updates leave the sample out. |
| 1.7.0 | `ek update` records `example: notes` (`dots` for `ek-session`), so the sample stays. With `--auth oidc` and `--tenancy`, accepting an invitation now needs the access token's `email_verified` claim: check that your provider sends it. Member responses gain `email` and `displayName`. `Program.cs` migrates the database right after `builder.Build()`; if you changed that file, check the merge. `ek update` may now list merged files "to check by hand": read the notes under each. |
| 1.6.0 | Enums in JSON responses are now names, not numbers: check clients that read them as numbers (requests still accept both). `ek-session`: `/presence` lists room names only with `Rooms:ListNames=true`, and one address may have opened at most 10 running rooms (`Rooms:MaxOpenedPerAddress`; raise it where many people share one address, or set 0 for the old behaviour). With `--messaging`, startup fails if a message has both a saga and a plain handler: give each message one handler. With `--billing`, `Entitlements` takes the registered `ICountedMeter`s: a meter you added that is not monthly needs one. Generated CI writes more secrets to `.env`; if you changed that step, merge by hand. |
| 1.5.0 | No action. With `--aspire`, `ek update` rewrites `MyProject.AppHost.csproj` to `Microsoft.NET.Sdk` with the `Aspire.Hosting.AppHost` and `Aspire.Hosting.Dotnet` packages and `AppHost.cs` to `AddDotnetProject`; if you added your own resources there, check the merge. CI gains the image scan, the ZAP scan (`ek-api`), `api-compatibility` (`ek-api` pull requests) and a coverage summary; a scan finding on your own code may need a fix or an entry in `.trivyignore` or `.zap/rules.tsv`. |
| 1.4.0 | No action unless you turn on `--media`, which an update does not do. With `--storage s3`, a file refused for its type now keeps a rejection reason of at most 200 characters (a long list of accepted types is cut instead of failing the save). The generated CI writes the storage keys to `.env` for the container job. |
| 1.3.0 | No action for `ek-api` projects. For `ek-session` projects, `ek update` gives the new options their defaults, so the server behaves as before; it adds `/presence`, per-connection codecs and the blank-origin fix. To use a new option, generate a project with it and compare. |
| 1.2.0 | No action for `ek-api` projects. `ek` now also generates `ek-session` projects (`ek new --template session`). |
| 1.1.0 | With `--auth identity` or `external`: outside Development the app needs `DataProtection__Certificate` (from `bash scripts/dataprotection-certificate.sh`) or it refuses to start; `DataProtection__AllowUnencryptedKeys=true` is the opt-out. The `AccountSecurity` migration adds `UserSessions`. Clients should answer 403 `reauthentication_required` by calling `POST /v1/auth/reauthenticate`. The API now calls `api.pwnedpasswords.com` when a password is set (`BreachedPasswords__Enabled=false` turns it off). |
| 1.0.0 | No action. |
| 0.18.0 | `--agents` gains `copilot` and `all`. With any value but `none`, the project gets scoped `AGENTS.md` files, `.ai/workflows/` and an `AgentGuidanceTests` unit test that fails when the guidance names a file that does not exist. If you moved folders, fix the paths the test reports. |
| 0.17.0 | The packages are renamed: install `Ekin`, uninstall `Erkmangelis.Ek`. See [Moving from the Erkmangelis packages](cli.md#moving-from-the-erkmangelis-packages). The update itself only rewrites `template-origin.json`. |
| 0.16.0 | Microsoft.* packages move to 10.0.16 (advisories on 10.0.15). Projects with `--auth oidc` or `external`, or Aspire with SQL Server, pin `Microsoft.Bcl.Cryptography` 10.0.16. |
| 0.15.0 | Packages move within the 10.x line. No code changes needed. |
| 0.14.0 | `AuditableEntityInterceptor` stamps the organization through `ITenantDbContext`: feature `DbContext`s you wrote with tenancy on must implement it. |
| 0.13.0 | Organization responses gain `suspended` and `deletionScheduledFor`; clients that reject unknown fields need updating. Support sessions can no longer export or delete. |
| 0.12.0 | No action. |
| 0.11.0 | No action. |
| 0.10.0 | No action unless you turn tenancy on, which an update does not do. |
| 0.9.0 | Many package updates at once (OpenTelemetry 1.21, MailKit and others): build and run the full test suite. |
| 0.8.0 | Microsoft.* packages move to 10.0.15 (advisory on System.Formats.Cbor 10.0.14). |
| 0.6.0 | `template-origin.json` records `storage` and `documents`. |
| 0.5.0 | `template-origin.json` becomes a full spec with `specVersion` and the project `name`. `ek update` reads the name from the solution for older projects. |
| 0.3.0 | Notes gain `PUT` and `DELETE`, and responses gain `updatedAt` and `version`. `/v1` routes go through Asp.Versioning. Migrations move under `.migrations/<provider>/` in the template; in your project they stay where they were. |
| 0.2.0 | Every `--auth` mode turns PostgreSQL on. `template-origin.json` records `email`. |

## When an update goes wrong

- `git checkout -- . && git clean -fd` returns to where you started, which is why the tree must be
  clean first.
- `ek update --from <version>` overrides the version in `template-origin.json` if it was edited by
  hand.
- If a file you changed heavily conflicts on every update, consider whether that file is still the
  template's: delete the template's version and keep yours as your own file. `ek update` then lists
  it as "changed by the template, deleted by you" and leaves it alone.
