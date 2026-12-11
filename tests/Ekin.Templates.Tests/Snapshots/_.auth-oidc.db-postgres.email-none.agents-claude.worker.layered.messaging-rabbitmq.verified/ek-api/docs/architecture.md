# Architecture

This project is **layered**: the business code lives in three projects whose dependencies point
inward, and the Api project is the host that wires them up and serves them over HTTP.

```text
Acme.Notes.Api ──► Acme.Notes.Infrastructure ──► Acme.Notes.Application ──► Acme.Notes.Domain
 (host, HTTP)      (EF Core and other adapters)  (use cases, ports)        (entities, rules)
```

| Project | Holds | May use |
| --- | --- | --- |
| `Acme.Notes.Domain` | entities and the rules that belong to them (`Note`, record metadata, soft delete) | nothing but .NET |
| `Acme.Notes.Application` | contracts, use cases and **ports**: interfaces such as `INoteStore` | Domain |
| `Acme.Notes.Infrastructure` | adapters that implement the ports: `EfNoteStore`, `InMemoryNoteStore`, table mappings | Domain, Application, EF Core; never ASP.NET Core or the host |
| `Acme.Notes.Api` | endpoints, auth, files, jobs, `AppDbContext`, `Program.cs` | everything |

The platform pieces (sign-in, files, jobs, notifications and the rest) stay in the Api project: they are
the host's concerns, and splitting them would only move code around. The layers are for your business
features.

Storage reaches the layers through a small port: `INotesDbContext` in Infrastructure is what
`EfNoteStore` needs (the `Notes` set and `SaveChangesAsync`), and the Api's `AppDbContext` implements it.
So Infrastructure never references the Api, and there is still one database, one context and one set
of migrations.

## Add a feature

1. Entity and rules in `Acme.Notes.Domain/<Feature>/`.
2. Contracts and the store interface in `Acme.Notes.Application/<Feature>/`.
3. The store and the table mapping in `Acme.Notes.Infrastructure/<Feature>/`; add the set to a small
   context interface and implement it on `AppDbContext`, as `INotesDbContext` does.
4. Endpoints in `Acme.Notes.Api/Features/<Feature>/`, registered in `Program.cs`.

## The tests that keep it that way

`tests/Acme.Notes.ArchitectureTests` reads each project's compiled references and fails when one
points the wrong way, for example Domain using EF Core, or a module using ASP.NET Core or another
module. The failure message names the reference (`~` stands for `Acme.Notes`) and says why the rule exists:

```text
~.Domain uses Microsoft.AspNetCore.Http.Abstractions. The domain holds the business rules and depends on nothing but .NET itself.
```

The rules are plain data at the top of each test class, so changing one is a reviewed code change.
The acceptance test of the template proves they bite: it adds an ASP.NET Core reference to the
innermost project and expects these tests to fail.

Only references that the compiled code actually uses count. A `PackageReference` nobody uses is not
caught here; `dotnet build` warnings and review catch those.
