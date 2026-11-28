# Architecture

<!--#if (UseLayered) -->
This project is **layered**: the business code lives in three projects whose dependencies point
inward, and the Api project is the host that wires them up and serves them over HTTP.

```text
MyProject.Api ──► MyProject.Infrastructure ──► MyProject.Application ──► MyProject.Domain
 (host, HTTP)      (EF Core and other adapters)  (use cases, ports)        (entities, rules)
```

| Project | Holds | May use |
| --- | --- | --- |
| `MyProject.Domain` | entities and the rules that belong to them (`Note`, record metadata, soft delete) | nothing but .NET |
| `MyProject.Application` | contracts, use cases and **ports**: interfaces such as `INoteStore` | Domain |
| `MyProject.Infrastructure` | adapters that implement the ports: `EfNoteStore`, `InMemoryNoteStore`, table mappings | Domain, Application, EF Core; never ASP.NET Core or the host |
| `MyProject.Api` | endpoints, auth, files, jobs, `AppDbContext`, `Program.cs` | everything |

The platform pieces (sign-in, files, jobs, notifications and the rest) stay in the Api project: they are
the host's concerns, and splitting them would only move code around. The layers are for your business
features.

<!--#if (UseDatabase) -->
Storage reaches the layers through a small port: `INotesDbContext` in Infrastructure is what
`EfNoteStore` needs (the `Notes` set and `SaveChangesAsync`), and the Api's `AppDbContext` implements it.
So Infrastructure never references the Api, and there is still one database, one context and one set
of migrations.
<!--#endif -->

## Add a feature

1. Entity and rules in `MyProject.Domain/<Feature>/`.
2. Contracts and the store interface in `MyProject.Application/<Feature>/`.
<!--#if (UseDatabase) -->
3. The store and the table mapping in `MyProject.Infrastructure/<Feature>/`; add the set to a small
   context interface and implement it on `AppDbContext`, as `INotesDbContext` does.
<!--#else -->
3. The store in `MyProject.Infrastructure/<Feature>/`, as `InMemoryNoteStore` is.
<!--#endif -->
4. Endpoints in `MyProject.Api/Features/<Feature>/`, registered in `Program.cs`.
<!--#elif (UseModular) -->
This project is a **modular monolith**: one deployable app, with the business code split into modules
under `src/Modules/`. Each module owns its data and rules, and the others may use only what it makes public.

```text
                    MyProject.Api (host: HTTP, auth, files, jobs, AppDbContext)
                      │                │
          MyProject.Modules.Notes   MyProject.Modules.<Next>
                      │                │
                    MyProject.SharedKernel (paging, sorting, record metadata)
```

| Project | Holds | May use |
| --- | --- | --- |
| `MyProject.SharedKernel` | types every module needs: paging, sorting, record metadata, soft delete | nothing but .NET |
| `src/Modules/<Module>/MyProject.Modules.<Module>` | the module's entity, use cases, store and table mapping, all `internal` | SharedKernel, EF Core, other modules' `.Contracts` |
<!--#if (UseMessaging) -->
| `src/Modules/<Module>/MyProject.Modules.<Module>.Contracts` | what other modules and services may see: integration events | nothing but .NET |
<!--#endif -->
| `MyProject.Api` | endpoints, platform features, `AppDbContext`, `Program.cs` | everything |

A module's types are `internal`, and `InternalsVisibleTo` opens them only to the host and the tests.
A module never references another module or the host. When Notes needs something from another module,
it uses that module's contracts project (a public interface or an event), never its insides. That keeps
each module small enough to understand, and makes cutting one out into its own service a move rather
than a rewrite.

The platform pieces (sign-in, files, jobs, notifications and the rest) stay in the host: they serve
every module.

## Add a module

1. Copy `src/Modules/Notes` to `src/Modules/<Module>` and rename the projects and namespaces.
2. Add the projects to `MyProject.slnx`, reference them from the Api project, and add a
   `COPY` line for each `.csproj` to the `Dockerfile`.
<!--#if (UseDatabase) -->
3. Give the module its own small context interface (like `INotesDbContext`) and implement it on
   `AppDbContext`; its table mappings stay in the module.
<!--#else -->
3. Keep the module's store inside the module, as `InMemoryNoteStore` is.
<!--#endif -->
4. Put the module's endpoints in `MyProject.Api/Features/<Module>/` and register them in `Program.cs`.

The architecture tests find modules by name (`MyProject.Modules.*`), so a new module is checked
without changing them.
<!--#endif -->

## The tests that keep it that way

`tests/MyProject.ArchitectureTests` reads each project's compiled references and fails when one
points the wrong way, for example Domain using EF Core, or a module using ASP.NET Core or another
module. The failure message names the reference (`~` stands for `MyProject`) and says why the rule exists:

```text
~.Domain uses Microsoft.AspNetCore.Http.Abstractions. The domain holds the business rules and depends on nothing but .NET itself.
```

The rules are plain data at the top of each test class, so changing one is a reviewed code change.
The acceptance test of the template proves they bite: it adds an ASP.NET Core reference to the
innermost project and expects these tests to fail.

Only references that the compiled code actually uses count. A `PackageReference` nobody uses is not
caught here; `dotnet build` warnings and review catch those.
