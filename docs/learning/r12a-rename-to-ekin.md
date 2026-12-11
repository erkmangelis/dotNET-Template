# R12a, the rename to Ekin (0.17.0): why the name changes before 1.0, what a rename must not break, and how old projects follow

Up to 0.16.0 everything was published under the author's name: the template package
`Erkmangelis.Templates`, the tool `Erkmangelis.Ek`. That was fine while the project had one user.
R12 makes it public on nuget.org, and a name there is close to permanent, so the rename comes first,
before the docs, the signed packages and the GitHub template repository are built on top of it.

This release, 0.17.0, the first of R12's three parts, does only the rename:

- the template package is `Ekin.Templates`, its identity `Ekin.Templates.Api`;
- the tool package is `Ekin` (the command is still `ek`);
- the repository's projects and namespaces are `Ekin.*`;
- `ek update` carries projects made under the old names across the rename.

The idea that runs through it: **rename the label, not the interface.** Everything a user types or
a generated project depends on (`ek`, `ek-api`, every option, the `EK0001` analyzer ids) stays the
same. Only the names on the packages change, and the tool remembers the old ones.

## Contents

1. [Why rename at all, and why now](#1-why-rename-at-all-and-why-now)
2. [Why "Ekin", and how a name gets checked](#2-why-ekin-and-how-a-name-gets-checked)
3. [The package IDs: Ekin and Ekin.Templates](#3-the-package-ids-ekin-and-ekintemplates)
4. [What does not change](#4-what-does-not-change)
5. [Former names as data in the catalog](#5-former-names-as-data-in-the-catalog)
6. [Downloads: nuget.org first, GitHub releases always](#6-downloads-nugetorg-first-github-releases-always)
7. [History stays as it happened](#7-history-stays-as-it-happened)
8. [Gotchas worth remembering](#8-gotchas-worth-remembering)

---

## 1. Why rename at all, and why now

**The choice.** Rename from a personal name to a product name, and do it in the last minor release
before 1.0, as a release of its own.

**Why.** A package ID on nuget.org cannot be renamed. You can deprecate a package and point to a
new one, but every blog post, README and `dotnet tool install` line out there keeps the old ID
forever. Before the first nuget.org upload the cost of a rename is one pull request; after it, the
cost is a migration for every user. A personal name also says nothing about what the package does
and makes it look like a one-person side project, which matters when someone is deciding whether to
build a company's service on it.

Doing the rename alone, with nothing else in the release, keeps the diff reviewable: almost every
changed line is a mechanical substitution, and the few that are not (the `ek update` logic, the
README's opening) stand out.

**Alternatives.**

- *Rename at 1.0, together with everything else.* The docs, the GitHub template repository and the
  publishing workflow would be written against the old names and then rewritten in the same release.
- *Keep `Erkmangelis.*` forever.* Many solid packages carry a person's or company's prefix
  (`Ardalis.*` is one). It works, but it is the brand of the author, not of the tool, and the
  roadmap has more templates (R14) that want a family name.

**Trade-offs.** Anyone who installed the old packages has to swap them once (section 4 keeps that to
four commands). Old GitHub releases keep the old file names, so the tool has to know both (section 5).

## 2. Why "Ekin", and how a name gets checked

**The choice.** *Ekin*, Turkish for "a sown field" (from *ekmek*, "to sow"; *ek!* is "sow!"). The
template is the seed you plant with `ek new`, and `ek update` tends the field each season. The name
keeps the `ek` command and the `EK` analyzer prefix that already existed, which is why it won over
other candidates. The backup was *Plumb*.

**How it was checked.** A name for a developer tool has to be free in the places people will type
it, not only in a dictionary:

| Where | Why it matters | Result |
| --- | --- | --- |
| nuget.org package IDs | `dotnet tool install` and `dotnet new install` use them | `Ekin`, `Ekin.Templates`, `Ekin.Analyzers` free (December 2026) |
| A domain | the R13 website | `ekin.dev` taken; `ekin.sh` and `getekin.dev` to check |
| A GitHub organization | a home for the repository and the template repository | to check |
| Existing products | confusion and trademark risk in the same space | nothing in .NET tooling |

You can check a NuGet ID yourself without an account: `https://api.nuget.org/v3-flatcontainer/<id
in lower case>/index.json` answers 404 when no package has it. (The short ID `ek` is taken, which is
one reason the tool package is not called `ek`.)

**Trade-offs.** English speakers will not know the meaning, so the README opens with it in one line.
That is a small cost next to a name that is short, free on NuGet and already matches the command.

## 3. The package IDs: Ekin and Ekin.Templates

**The choice.** The tool is the package `Ekin`; the templates are `Ekin.Templates`. In the
repository the tool's project and namespace are `Ekin.Cli`, because a project named only `Ekin`
would read like a library.

```xml
<!-- src/Ekin.Cli/Ekin.Cli.csproj (trimmed) -->
<RootNamespace>Ekin.Cli</RootNamespace>
<PackAsTool>true</PackAsTool>
<ToolCommandName>ek</ToolCommandName>
<PackageId>Ekin</PackageId>
```

**Why.** The tool is what most people install, so it gets the shortest line:
`dotnet tool install --global Ekin`. It also claims the bare product ID, so nobody else publishes
a package called `Ekin` that people mistake for this one. `Ekin.Templates` follows the convention of
template packs (`Microsoft.DotNet.Web.ProjectTemplates`, `Ardalis.CleanArchitecture.Template`):
the product name, then what the package holds.

**Alternatives.**

- *`Ekin.Cli` or `Ekin.Tool` as the tool's package ID.* Clear, but longer to type for the package
  people install most. Cake calls its global tool `Cake.Tool`, because it has several packages
  under the `Cake` name.
- *`dotnet-ek`.* The old convention for tools (`dotnet-ef`, `dotnet-outdated`) from when tools were
  run as `dotnet ek`. Global tools with their own command made it unnecessary.
- *One package holding both.* A tool package cannot be installed with `dotnet new install`, and the
  templates must stay usable without the tool.

**Trade-offs.** A future `Ekin` library would need another ID. NuGet's ID prefix reservation (requested
from the nuget.org team by the account that owns the packages) can reserve `Ekin.*` and `Ekin` together, so
other people's packages under the prefix show as unverified; that is part of the nuget.org step in
R12c.

## 4. What does not change

**The choice.** The command `ek`, the short name `ek-api`, every option and value, the
`template-origin.json` format and the analyzer ids `EK0001`–`EK0003` all stay. Only package IDs,
the template identity (`Ekin.Templates.Api`), namespaces in this repository and the human-readable
names change.

**Why.** Each of those is an interface somebody depends on: scripts that run `dotnet new ek-api`,
CI files that pass `--auth identity`, `.editorconfig` lines that set `dotnet_diagnostic.EK0001.severity`.
Changing them buys nothing and breaks things silently. The template identity has to change, because
`dotnet new` would otherwise treat the new package as the same template from a different package;
but nothing in a generated project names it except `template-origin.json`, and `ek update` rewrites
that file. You can see this by searching the template's output: the old name appears nowhere but
that file.

**Alternatives.** *Keep the old identity `Erkmangelis.Templates.Api` inside the new package.* It
would avoid one rewrite, at the cost of the old name living inside the product forever.

**Trade-offs.** A user with the old templates installed in `dotnet new` has two packages that both
offer `ek-api` until they run `dotnet new uninstall Erkmangelis.Templates`; `dotnet new` then asks
which one they mean. The move takes four commands, listed in
[docs/cli.md](../cli.md#moving-from-the-erkmangelis-packages).

## 5. Former names as data in the catalog

**The choice.** `catalog/modules.json` records the names the template had before, with the last
version published under each. The tool reads them like every other rule.

```json
// catalog/modules.json
"template": {
  "identity": "Ekin.Templates.Api",
  "shortName": "ek-api",
  "package": "Ekin.Templates",
  "formerNames": [
    { "identity": "Erkmangelis.Templates.Api", "package": "Erkmangelis.Templates", "lastVersion": "0.16.0" }
  ]
}
```

```csharp
// src/Ekin.Cli/Catalog.cs (trimmed)
public string PackageFor(string version) =>
    FormerNames.FirstOrDefault(former => Versions.Compare(version, former.LastVersion) <= 0)?.Package ?? Package;
```

With that, `ek update` on a 0.12.0 project looks for `Erkmangelis.Templates.0.12.0.nupkg`,
generates the old version from it, generates 0.17.0 from `Ekin.Templates`, and three-way merges the
difference as always. The identity check accepts the old name too, and the JSON schema lists both,
so an editor does not flag an old `template-origin.json` as invalid.

**Why.** `ek update` regenerates the project at the version it came from, so it must be able to find
that exact package, under the name it really had. Keeping the mapping as data means the next rename
(or a split of the package in R14) is one more entry, not new code, and a test pins the mapping
(`tests/Ekin.Cli.Tests/RenameTests.cs`).

**Alternatives.**

- *Republish every old version under the new name.* The old packages carry signed build
  provenance for their real file names; re-uploading them as something else breaks that, and
  re-packing from old tags would not give byte-identical packages.
- *Ask users to pass `--from <old .nupkg>` by hand.* It works (and still does), but it makes the
  common case fiddly exactly when users are already dealing with a rename.
- *Match any file that ends in `.<version>.nupkg`.* Simple, but it would happily treat an unrelated
  package as the template.

**Trade-offs.** The tool carries a little history forever. That is the normal price of a rename:
nuget.org, npm and Maven all keep deprecated IDs around for the same reason.

## 6. Downloads: nuget.org first, GitHub releases always

**The choice.** When a version is not in a `--source` folder or the `~/.ek/packages` cache, the
tool tries nuget.org's flat container for versions published as `Ekin.Templates`, then the GitHub
release. Versions under the old name only come from GitHub.

```csharp
// src/Ekin.Cli/TemplatePackages.cs (trimmed)
public const string NuGetUrl = "https://api.nuget.org/v3-flatcontainer/{1}/{0}/{1}.{0}.nupkg";

public IEnumerable<string> DownloadUrls(string version)
{
    var package = catalog.Template.PackageFor(version);
    if (package == catalog.Template.Package)
        yield return string.Format(culture, NuGetUrl, version.ToLowerInvariant(), package.ToLowerInvariant());
    yield return string.Format(culture, ReleaseUrl, version, package);
}
```

**Why.** nuget.org is where 1.0 and later will live, it is served from a CDN, and it is reachable
from networks that block github.com downloads. The flat container is the simplest NuGet endpoint:
a plain URL per package version, no API client needed. IDs and versions are lower case in it, which
is easy to get wrong. GitHub stays as the fallback because it has every version, including 0.17.0
before anything is on nuget.org.

**Alternatives.** *Use the NuGet client libraries (`NuGet.Protocol`).* They handle sources,
credentials and `nuget.config`, which matters for private feeds, but they add several packages to
a tool that only needs one file. `--source` already covers private folders.

**Trade-offs.** A company with an internal NuGet mirror has to use `--source` or the cache rather
than its feed. If that comes up, reading `nuget.config` is the next step.

## 7. History stays as it happened

**The choice.** `CHANGELOG.md` entries before 0.17.0 keep the old names, old tags and releases are
untouched, and CI still packs the old tags as `Erkmangelis.Templates.<version>.nupkg` to test
updates from them (now from 0.16.0 too). The changelog's release dates were filled in from the
GitHub releases while at it.

**Why.** A changelog is a record. If the entry for 0.5.0 said "the `Ekin` tool", someone reading it
next to the 0.5.0 release files would find no such package. The rename is itself an entry, at
0.17.0, which says what the old names were.

**Trade-offs.** Reading old entries needs the 0.17.0 entry as a key. The learning docs, by contrast,
were updated to the new paths (`src/Ekin.Cli/...`), because they point at code you open today.

## 8. Gotchas worth remembering

- **A blind find-and-replace changes history too.** Excluding `CHANGELOG.md` from the replace took
  two tries; check `git diff --stat` for files that should not appear.
- **Partly qualified names break when a namespace's last part changes.** Tests in namespace
  `Erkmangelis.Ek.Tests` referred to `Ek.Catalog`; after the rename the namespace is
  `Ekin.Cli.Tests` and the same reference must be `Cli.Catalog`. The compiler finds these; a grep
  does not.
- **The old tags must still build with their own file names.** CI checks out `v0.16.0` and packs
  `Erkmangelis.Templates.csproj` from it, so the replace must not touch those lines in `ci.yml`.
- **The tag check in the release workflow reads the project files.** After moving
  `Erkmangelis.Templates.csproj` and `src/Erkmangelis.Ek/` the paths in `release.yml` must move
  too, or the first tag after the rename fails before packing.

## Try it

```bash
# A project made with 0.16.0, updated across the rename
dotnet new install Erkmangelis.Templates.0.16.0.nupkg
dotnet new ek-api -n Garage --auth identity --db postgres
cd Garage && git init -q && git add -A && git commit -qm "0.16.0"
dotnet tool install --global Ekin --add-source <folder with Ekin.0.17.0.nupkg>
ek update --from ../Erkmangelis.Templates.0.16.0.nupkg
git diff template-origin.json      # the only file that names the package

# The same, as the repository's acceptance test does it
scripts/acceptance.sh --update-from Erkmangelis.Templates.0.16.0.nupkg --auth identity --db postgres
```

## Further reading

- [NuGet package ID prefix reservation](https://learn.microsoft.com/nuget/nuget-org/id-prefix-reservation).
- [Deprecating packages on nuget.org](https://learn.microsoft.com/nuget/nuget-org/deprecate-packages),
  the tool for pointing an old ID at a new one.
- [The NuGet flat container (package content) API](https://learn.microsoft.com/nuget/api/package-base-address-resource).
- [Template identity and groupIdentity](https://github.com/dotnet/templating/wiki/Reference-for-template.json)
  in the `dotnet new` reference.
- [Keep a Changelog](https://keepachangelog.com/), on why a changelog is a record, not a summary.
