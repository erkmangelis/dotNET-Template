# R09, Architectures and messaging (0.9.0): why the code is split, guarded and connected like this

Through R08 every project had the same shape: one API project with a folder per feature. That is
the right start for most APIs, but not for all of them. Some teams want the business rules kept
apart from the framework. Some apps grow into many features that must not tangle. And some apps are
one service among several, which talk through messages and not only HTTP. R09 adds those shapes,
plus the guards that keep them honest:

- `--architecture compact|layered|modular`: one project, three layers, or a modular monolith.
- **Architecture tests** that fail when a dependency points the wrong way.
- A **`service` preset** for an independently deployed service.
- `--messaging rabbitmq`: integration events over RabbitMQ with **Wolverine**.
- A **transactional outbox and inbox**, so events are never lost and never handled twice.
- **Workflow orchestration** with a saga (a small state machine kept in the database).
- **Custom Roslyn analyzers** with a code fix: the project's own rules, checked by the compiler.

One idea runs through the release: **a rule nobody checks is a wish**. A layered diagram in a wiki
does not stop a developer from calling EF Core from the domain on a Friday afternoon. A test that
fails does. The same goes for "always publish events through the outbox" and "never read
`DateTime.UtcNow`": each rule in R09 comes with something that fails when it is broken, and each of
those failures is itself tested.

## Contents

1. [Three architectures behind one switch, compact by default](#1-three-architectures-behind-one-switch-compact-by-default)
2. [Only the business code moves; the platform stays in the host](#2-only-the-business-code-moves-the-platform-stays-in-the-host)
3. [One DbContext and one migration history, reached through a port](#3-one-dbcontext-and-one-migration-history-reached-through-a-port)
4. [How the template moves files without copying them](#4-how-the-template-moves-files-without-copying-them)
5. [Architecture tests with plain reflection, not a library](#5-architecture-tests-with-plain-reflection-not-a-library)
6. [Proving the guards bite](#6-proving-the-guards-bite)
7. [Module boundaries: internal types, InternalsVisibleTo and contracts](#7-module-boundaries-internal-types-internalsvisibleto-and-contracts)
8. [An independently deployed service is a preset, not a new template](#8-an-independently-deployed-service-is-a-preset-not-a-new-template)
9. [Wolverine, not MassTransit, NServiceBus or the raw client](#9-wolverine-not-masstransit-nservicebus-or-the-raw-client)
10. [RabbitMQ as the broker](#10-rabbitmq-as-the-broker)
11. [The transactional outbox](#11-the-transactional-outbox)
12. [The inbox, and why handlers must still be idempotent](#12-the-inbox-and-why-handlers-must-still-be-idempotent)
13. [Workflows as sagas](#13-workflows-as-sagas)
14. [Integration events are a public contract](#14-integration-events-are-a-public-contract)
15. [Our own Roslyn analyzers](#15-our-own-roslyn-analyzers)
16. [Two analyzer projects, release tracking and an offline test harness](#16-two-analyzer-projects-release-tracking-and-an-offline-test-harness)
17. [Catalog: two new options, one rule, one preset](#17-catalog-two-new-options-one-rule-one-preset)
18. [Package updates by hand](#18-package-updates-by-hand)
19. [Gotchas worth remembering](#19-gotchas-worth-remembering)

---

## 1. Three architectures behind one switch, compact by default

**The choice.** `--architecture` takes `compact` (the default, the one-project layout from R01),
`layered` (Domain, Application, Infrastructure and the Api host) or `modular` (a SharedKernel and
modules under `src/Modules/`).

```text
compact:  MyProject.Api/Features/Notes/{Note, INoteStore, EfNoteStore, NoteEndpoints}.cs
layered:  MyProject.Domain/Notes/Note.cs
          MyProject.Application/Notes/{INoteStore, NoteContracts}.cs
          MyProject.Infrastructure/Notes/{EfNoteStore, InMemoryNoteStore}.cs
          MyProject.Api/Features/Notes/NoteEndpoints.cs
modular:  MyProject.SharedKernel/{Paging, Sorting, RecordMetadata, SoftDelete}.cs
          src/Modules/Notes/MyProject.Modules.Notes/{Note, INoteStore, EfNoteStore, ...}.cs
          MyProject.Api/Features/Notes/NoteEndpoints.cs
```

**Why.** These are the three shapes real .NET teams actually choose between, and each one is right
somewhere:

- **Compact** (vertical slices in one project) has the least ceremony. A feature is one folder, and
  you can read it top to bottom. For a small team and a few features nothing beats it, which is why
  it stays the default. R01 chose it for exactly that reason.
- **Layered** (often called Clean or Onion architecture) keeps the business rules free of the
  framework. The domain compiles without EF Core or ASP.NET Core, so it can be unit-tested with no
  database and outlives a framework change. Teams coming from Jason Taylor's or Ardalis's templates
  expect it.
- **Modular monolith** splits by business area instead of by technical layer. Each module owns its
  data and talks to others only through public contracts. It is the usual answer to "our monolith is
  a big ball of mud, but microservices are too much": you get most of the separation of services
  with none of the network calls, and a module can later be cut out into a service.

**Alternatives.**

- *Separate templates* (`ek-api-layered`, `ek-api-modular`): every fix would need applying three
  times, and `ek update` could not move a project between shapes. One switch keeps one source.
- *Layered as the default*: it costs four projects and a port for every feature before the app has
  earned it. Most APIs never need it.
- *Modules inside layered* (layers per module): possible, but it multiplies projects (four per
  module). If a team wants it, the modular layout lets them split a module internally.

**Trade-offs.** Three shapes means three times the combinations to test. CI picks them up through
`ek matrix`'s pairwise selection, and the snapshot tests have scenarios for each. Moving an existing
project from compact to layered with `ek update` works, but the three-way merge will show conflicts
for every moved file you have changed; it is a one-time move, best done early.

## 2. Only the business code moves; the platform stays in the host

**The choice.** In layered and modular, only the business feature (Notes, and the shared types it
uses) moves out of the Api project. Sign-in, files, jobs, notifications, webhooks, caching, the
`AppDbContext` and all HTTP endpoints stay in the Api host.

**Why.** The point of layers or modules is to protect *business* rules: what a note is, who may
change it, what must be true after a save. The platform is not business logic. It is the host's
plumbing, and every module uses it. Moving ASP.NET Core Identity into an "Infrastructure" project
would only scatter framework code across more projects and make the template harder to read, with
nothing protected. Endpoints stay in the host because they are HTTP: the use case is in Application
or the module, and the endpoint translates HTTP to and from it.

**Alternatives.** FullStackHero and ABP move nearly everything into layers or modules, including
identity. That is consistent, but it doubles the number of projects and makes the first hour with
the template much harder. We would rather the reader sees the business code move and the platform
stay put.

**Trade-offs.** A purist will say "Identity is infrastructure". That is true, and nothing stops a team
from moving it. The architecture tests guard the projects that exist; they do not demand more.

## 3. One DbContext and one migration history, reached through a port

**The choice.** `EfNoteStore` (in Infrastructure or the module) does not depend on `AppDbContext`.
It depends on a small interface, `INotesDbContext`, which `AppDbContext` implements:

```csharp
// templates/ek-api/src/MyProject.Api/Features/Notes/INotesDbContext.cs (moved per architecture)
internal interface INotesDbContext
{
    DbSet<Note> Notes { get; }
    ChangeTracker ChangeTracker { get; }
    EntityEntry<TEntity> Entry<TEntity>(TEntity entity) where TEntity : class;
    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
    bool IsUniqueViolation(DbUpdateException exception);
}
```

**Why.** Infrastructure must not reference the Api (that would point outward), but `AppDbContext`
lives in the Api, next to Identity, audit and everything else. An interface flips the dependency:
Infrastructure says what it needs, and the host provides it. That way there is still **one
DbContext, one database connection, one transaction and one migration history**. The generated
migrations are byte-for-byte the same in all three shapes, so a project can move between them
without a migration.

**Alternatives.**

- *A DbContext per module* (as R07 did for notifications and webhooks): right for features that own
  separate tables and do not share transactions, but Notes takes part in the audit log, the outbox
  transaction and owner checks. Splitting its context would split those transactions.
- *Move `AppDbContext` into Infrastructure*: then Identity, audit and every platform feature would
  move with it. See section 2.
- *A generic repository*: hides EF Core behind a lowest-common-denominator API and loses `Include`,
  projections and change tracking. The port lists exactly what this store uses, nothing more.

**Trade-offs.** One more interface per feature. It is small and only grows when the store needs a
new member, which makes the store's real dependencies visible.

## 4. How the template moves files without copying them

**The choice.** Each moved file exists **once** in the template, under its compact path. The
template's `rename` modifiers move it for layered or modular, and an `#if` picks the namespace:

```csharp
// templates/ek-api/src/MyProject.Api/Features/Notes/Note.cs
#if (UseLayered)
namespace MyProject.Domain.Notes;
#elif (UseModular)
namespace MyProject.Modules.Notes;
#else
namespace MyProject.Api.Features.Notes;
#endif
```

The namespaces that other code imports are added as MSBuild `<Using Include="..." />` items in the
project files, under the same conditions, not as `global using` lines in C#.

**Why.** Three copies of every file would drift within a month. One file with a conditional
namespace cannot. `<Using>` items instead of `global using` because of IDE0005 (unnecessary using):
with warnings as errors, a `global using MyProject.Domain.Common;` in a project that does not happen
to use it fails the build, and which projects use which namespace changes with the other options.
MSBuild `Using` items are not checked by IDE0005.

**Alternatives.** Copying files per architecture (simple, but drifts). Generating files with a
source generator (overkill, and invisible to the reader).

**Trade-offs.** Template files now carry namespace `#if` blocks the generated project never sees.
Contributors to the template must remember that a file may live in three places; `template.json`'s
`rename` lists are the map.

## 5. Architecture tests with plain reflection, not a library

**The choice.** `tests/MyProject.ArchitectureTests` loads each project's assembly, reads
`GetReferencedAssemblies()`, and checks it against a rule that lists what is allowed or forbidden:

```csharp
// templates/ek-api/tests/MyProject.ArchitectureTests/LayerTests.cs (trimmed)
["Application"] = new Rule("Use cases depend on the domain only; storage and HTTP stay behind ports such as INoteStore.")
{
    OnlyAllowed = ["~.Domain"],
},
["Infrastructure"] = new Rule("Adapters implement the application's ports and never call back into the host or HTTP.")
{
    Forbidden = ["~.Api", "~.Worker", "Microsoft.AspNetCore"],
},
```

`~` stands for the solution's prefix, and .NET's own base library is always allowed.

**Why.** The questions we need answered are about *assemblies*: does Domain use EF Core? does a
module use another module? `GetReferencedAssemblies()` answers exactly that, and the compiler only
records a reference when code actually uses it, so it reflects what the code does rather than what
the csproj claims. The whole helper is about 60 lines, needs no package, and the failure message
says *why* the rule exists, which a reader needs more than the rule itself.

**Alternatives.**

- *NetArchTest*: a fluent API over Mono.Cecil, good for type-level rules ("classes ending in
  Handler must be sealed"). It is barely maintained (last release 2021 for the original package), and
  our rules are assembly-level, where it adds little.
- *ArchUnitNET*: the most powerful option, ported from Java's ArchUnit. It is Apache-2.0 and active,
  but its rule language is a lot to learn for four rules.
- *Project reference checks in MSBuild*: would catch a `ProjectReference` but not a package such as
  EF Core, and fail with an MSBuild error rather than a readable test.

**Trade-offs.** Assembly-level only. A rule like "endpoints must not use DbContext directly" (type
level, inside one assembly) would need NetArchTest or ArchUnitNET. If such rules come, switch then.

## 6. Proving the guards bite

**The choice.** The guards are tested twice. `RuleTests.cs` feeds the `Rule` class lists of
references and checks it flags the wrong ones. And the template's acceptance test breaks a generated
project on purpose: it gives the innermost project (Domain, or the Notes module) a framework
reference to ASP.NET Core and a use of `HttpContext`, and expects the architecture tests to fail:

```bash
# scripts/acceptance.sh (trimmed)
sed -i 's|</Project>|  <ItemGroup><FrameworkReference Include="Microsoft.AspNetCore.App" /></ItemGroup>\n</Project>|' "$csproj"
cat > "$inner/ArchitectureViolation.cs" <<'CS'
internal static class ArchitectureViolation
{
    public static Type Context => typeof(Microsoft.AspNetCore.Http.HttpContext);
}
CS
if dotnet test --project "tests/$NAME.ArchitectureTests" ...; then fail "...did not fail the architecture tests"; fi
```

The same is done for the analyzers: a file reading `DateTime.UtcNow` must fail the build with EK0001.

**Why.** A test that has never failed might never fail. A bug in `Rule` (say, a prefix match that
treats `Microsoft.AspNetCore` as part of the base library) would make every architecture test pass
forever, silently. Breaking the rule on purpose, in CI, is the only proof the guard is alive. R01
did the same for the style rules (a field without `_` must fail the build).

Note `typeof(...)` and not, say, `StatusCodes.Status200OK`: a `const` is copied into the caller at
compile time and leaves no assembly reference behind, so it would not be a violation at all. That
is the "only references code actually uses" rule from section 5, seen from the other side.

**Trade-offs.** The acceptance step adds a few seconds per layered or modular combination.

## 7. Module boundaries: internal types, InternalsVisibleTo and contracts

**The choice.** In the modular layout every type in a module is `internal`. The module's csproj opens
its internals only to the host and the test projects. When another module (or service) needs
something from Notes, it goes in `MyProject.Modules.Notes.Contracts`, a project that may reference
nothing but .NET. With `--messaging` the integration events live there.

```xml
<!-- templates/ek-api/src/Modules/Notes/MyProject.Modules.Notes/MyProject.Modules.Notes.csproj -->
<InternalsVisibleTo Include="MyProject.Api" />
<InternalsVisibleTo Include="MyProject.Api.UnitTests" />
<InternalsVisibleTo Include="MyProject.Api.IntegrationTests" />
```

`ModuleTests` checks four things: the shared kernel uses nothing but .NET; a module uses no other
module (only contracts) and not the host; a contracts project uses nothing but .NET; and a module
opens its internals only to those friends.

**Why.** Without `internal`, "modules talk through contracts" is a convention, and conventions erode:
someone references `Modules.Billing` to reuse one helper, and the boundary is gone. With `internal`,
the compiler refuses. The InternalsVisibleTo test closes the last loophole: adding
`<InternalsVisibleTo Include="MyProject.Modules.Billing" />` would otherwise reopen everything.

A contracts project that depends on nothing means referencing it gives you the contract and nothing
else: no EF Core, no other module dragged in.

**Alternatives.** Separate solutions or repositories per module (true isolation, but then it is not a
monolith any more). Public types and a naming convention (no enforcement).

**Trade-offs.** `internal` everywhere means tests need InternalsVisibleTo, and a type that truly must
be shared has to move into contracts, which is deliberate friction.

## 8. An independently deployed service is a preset, not a new template

**The choice.** The plan listed "an independently deployed service preset". It is a catalog preset
named `service`: layered, OpenID Connect tokens (`--auth oidc`), its own PostgreSQL, RabbitMQ
messaging, a Redis cache, monitoring and Aspire.

**Why.** Everything a microservice needs already exists as options by R09: token validation from a
shared identity provider (R02), its own database (R03), events to other services (this release),
telemetry (R01, R08), a container (R01). What makes a service "independently deployed" is a
combination of choices, and that is exactly what a preset is. `ek new --preset service` gives it in
one line, and CI tests the combination because every preset is in `ek matrix`.

**Alternatives.** A separate `ek-service` template (two codebases again). Calling `modular` the
microservice option (a modular monolith is the opposite: one deployable).

**Trade-offs.** None we found that a separate template would fix. R14 ("specialized templates") is
where genuinely different shapes, such as a pure worker with no HTTP, can come.

## 9. Wolverine, not MassTransit, NServiceBus or the raw client

**The choice.** Messaging uses **Wolverine 6** (WolverineFx, MIT) with its RabbitMQ, EF Core and
PostgreSQL, SQL Server or SQLite packages.

**Why.** The plan required the library choice be made in R09, because the obvious default is gone:

- **MassTransit** was the .NET default for a decade. From v9 it is commercial; v8 stays open source
  but gets security fixes only through 2026. The standing rule (no default dependency with a
  commercial licence) rules it out.
- **NServiceBus** is excellent and commercial. Same rule.
- **Wolverine** is MIT, actively developed (by the Marten authors), supports RabbitMQ, Azure Service
  Bus, Kafka, SQS and more, and has the three things R09 needs built in: a **transactional outbox
  with EF Core**, a **durable inbox**, and **sagas** with scheduled messages. Handlers are plain
  methods (`Handle(NoteCreated e)`) found by convention, with no interface or base class.

**Alternatives.**

- *Rebus* (MIT): mature and simple, with an outbox, but its EF Core integration and saga timeouts
  need more wiring.
- *Brighter* (MIT): strong outbox and inbox support, a command-processor style that is more
  ceremony for this size of example.
- *RabbitMQ.Client directly*: no outbox, no retries, no inbox, no sagas; we would be writing a worse
  Wolverine.
- *CAP* (MIT): outbox-first and popular in China, less flexible routing.

**Trade-offs.** Wolverine generates and compiles code for each handler at startup
(`WolverineFx.RuntimeCompilation`, required in v6), costing a second or two of cold start and making
stack traces show generated classes. `docs/messaging.md` explains generating it ahead of time. Its
conventions (a handler is found by method name) are less explicit than an interface. And there is a
company behind it selling support (JasperFx), which is the same model MassTransit had before
v9; if the licence changes, the handler code is plain methods and would port easily.

## 10. RabbitMQ as the broker

**The choice.** RabbitMQ 4.2 (MPL 2.0), in compose with the management UI on loopback, in Aspire,
and in the integration tests through Testcontainers. Events go to a fanout exchange named after the
app; the app's own queue is bound to it like any other subscriber's.

**Why.** RabbitMQ is the broker most teams already know, runs comfortably on a Raspberry Pi or a small
VPS (the template's deployment target since R01), and fits *commands and events between services*:
routing, per-message acknowledgment, dead-lettering. Publishing to an exchange (not a queue) means
other services subscribe by binding their own queue; the publisher does not know or care who listens.

**Alternatives.** *Kafka* is a log, not a queue: right for event streaming and replay at high volume,
heavy for a small deployment. *Azure Service Bus* or *SQS*: cloud-only, which the template avoids by
default (Wolverine supports both, so switching is a configuration change). *PostgreSQL as the queue*
(Wolverine can do this): fine inside one service, but other services would need your database.

**Trade-offs.** One more container to run and secure. The password comes from `RABBITMQ_PASSWORD`,
the ports bind to loopback, and the queue and exchange are created at startup unless
`Messaging:AutoProvision` is off for brokers that operations manage.

## 11. The transactional outbox

**The choice.** The note endpoints save the change and publish the event in **one database
transaction**. Wolverine stores the event in its outbox table, then sends it after the commit:

```csharp
// templates/ek-api/src/MyProject.Api/Features/Notes/NoteEndpoints.cs (trimmed)
await using var transaction = await outbox.DbContext.Database.BeginTransactionAsync(cancellationToken);
if (!await store.TryAddAsync(note, cancellationToken)) { return DuplicateTitle(); } // rolls back
await outbox.PublishAsync(Created(note));
await outbox.SaveChangesAndFlushMessagesAsync(cancellationToken);
```

**Why.** This is the **dual-write problem**: a database and a broker cannot commit together. Save then
send, and a crash between them loses the event (other services never hear about the note). Send then
save, and a failed save leaves an event about a note that does not exist. The outbox makes the event
part of the database transaction, so both happen or neither does, and a background sender delivers
it, retrying until the broker accepts it. `MessagingTests` proves it: stop RabbitMQ, create a note
(the API answers 201), start RabbitMQ, and the event still arrives.

The outbox tables are Wolverine's own, mapped into `AppDbContext` with `MapWolverineEnvelopeStorage`
and **excluded from EF Core migrations**: Wolverine creates and upgrades them itself at startup, and
two owners of one table is a recipe for a broken migration.

**Alternatives.** *Change data capture* (Debezium reading the write-ahead log): no code in the app,
but a whole extra system to run. *Publishing domain events in `SaveChanges`*: neat, but hides when
messages go out.

**Trade-offs.** Delivery is **at least once**: the sender can crash after the broker accepted a message
but before marking it sent, and will send it again. That is why section 12 exists. Every write
endpoint opens an explicit transaction, which is a little more code than `SaveChangesAsync`.

## 12. The inbox, and why handlers must still be idempotent

**The choice.** `UseDurableInboxOnAllListeners()`: every incoming message is written to the database
before its handler runs, and a message with an id already seen is dropped. Local queues (scheduled
messages, saga steps) are durable too.

**Why.** At-least-once delivery means duplicates *will* happen. The inbox removes the exact
duplicates (same message id, redelivered by the broker or re-sent by an outbox). It also means a
message the app has accepted survives an app crash: it is in the database, not only in memory.

**Trade-offs.** The inbox does not make handlers idempotent in general. A *different* message with
the same meaning (a client retrying a request that published twice) still arrives twice. So the rule
in `AGENTS.md` stays: handlers must be safe to run twice, the same rule R04 set for jobs.

## 13. Workflows as sagas

**The choice.** "Workflow orchestration" is shown with a Wolverine saga, `NoteFollowUp`: a note
nobody updates for a day is due a follow-up. The saga's state is a row in the database.

```csharp
// templates/ek-api/src/MyProject.Api/Features/Notes/NoteFollowUp.cs (trimmed)
public static (NoteFollowUp, FollowUpDue) Start(NoteCreated created, IOptions<MessagingOptions> options) =>
    (new NoteFollowUp { Id = created.NoteId, Title = created.Title },
     new FollowUpDue(created.NoteId, TimeSpan.FromSeconds(options.Value.FollowUpAfterSeconds)));

public void Handle([SagaIdentityFrom(nameof(NoteUpdated.NoteId))] NoteUpdated _) => MarkCompleted();

public NoteFollowUpDue Handle(FollowUpDue _)
{
    MarkCompleted();
    return new NoteFollowUpDue(Id, Title);
}
```

**Why.** A saga is a state machine driven by messages: started by one, moved along by others, with
timeouts as scheduled messages. It covers the workflows most APIs actually have (an order waiting for
payment, a trial ending, a reminder) without another system. The example is tiny on purpose, but it
has every part: a start, a completion by another event, a timeout, and an output event.

**Alternatives.** *Temporal* or *Elsa*: real workflow engines with history, visual designers and
long-running code. Worth it for complex business processes; a separate server for this. *Hangfire
continuations* (R04): job chains, but no reacting to events. *MassTransit's state machines*: the
best-known .NET saga DSL, excluded by the licence.

**Trade-offs.** Saga logic spread over handler methods is harder to see at a glance than a state
diagram. Keep sagas small, and when one grows past a handful of states, draw it in the doc comment.

## 14. Integration events are a public contract

**The choice.** `NoteCreated`, `NoteUpdated` and `NoteDeleted` are public records with ids and plain
values, never the `Note` entity. The docs and `AGENTS.md` say to change them like an HTTP API: add
fields, never rename or remove one, and publish a new type for a breaking change.

**Why.** Other services deploy on their own schedule. A renamed field breaks a consumer you do not
control, possibly days later when it deploys. Records with primitive fields serialize predictably and
cannot leak lazy-loaded navigation properties or internal state.

**Trade-offs.** Some duplication between the entity and its events. That is the cost of a contract.

## 15. Our own Roslyn analyzers

**The choice.** Every project gets `src/MyProject.Analyzers`, referenced as an analyzer by all
projects through `Directory.Build.props`, with three rules:

| Id | Rule |
| --- | --- |
| EK0001 | Use `TimeProvider`, not `DateTime.Now/UtcNow/Today` or `DateTimeOffset.Now/UtcNow` |
| EK0002 | Do not block on `Task`/`ValueTask` with `.Result`, `.Wait()` or `.GetAwaiter().GetResult()` |
| EK0003 | No `async void` except event handlers, with a code fix to `async Task` |

```csharp
// templates/ek-api/src/MyProject.Analyzers/TimeProviderAnalyzer.cs (trimmed)
start.RegisterOperationAction(operation =>
{
    var property = ((IPropertyReferenceOperation)operation.Operation).Property;
    if (property.IsStatic && _clockProperties.Contains(property.Name)
        && (SymbolEqualityComparer.Default.Equals(property.ContainingType, dateTime) || ...))
    {
        operation.ReportDiagnostic(Diagnostic.Create(Rules.UseTimeProvider, ...));
    }
}, OperationKind.PropertyReference);
```

**Why these three.** Each is a rule the template already followed and wrote down in `AGENTS.md`, and
each causes real damage when broken:

- `DateTime.UtcNow` cannot be faked, so time-based code (expiry, schedules, sagas) cannot be tested
  without sleeping. R04 moved everything to `TimeProvider`; EK0001 keeps it there. Tests may use the
  static clock to build fixtures, so `.editorconfig` turns EK0001 off for `tests/`.
- Blocking on async code wastes a thread-pool thread per request and, under load, starves the server.
- An exception in `async void` cannot be caught by the caller and crashes the process.

A written rule is read once; an analyzer runs on every build, in the IDE as you type, and in CI with
warnings as errors.

**Why operations, not syntax.** The analyzer looks at the compiler's *operations* (resolved symbols),
not at text. `DateTime.UtcNow`, `System.DateTime.UtcNow` and `using static System.DateTime; ... UtcNow`
all resolve to the same property, so all are caught, and a user's own `Clock.UtcNow` is not.

**Alternatives.** *BannedApiAnalyzers* (Microsoft, `BannedSymbols.txt`) can ban `DateTime.UtcNow` with
no code at all. It is a fine choice for EK0001 alone, but it cannot express EK0002 or EK0003, has no
code fixes, and a project with its own analyzer project has a place for the next rule. *Meziantou
or Roslynator* already have rules like EK0002 and EK0003 among hundreds; adding a big package for two
rules brings many others we would need to tune.

**Trade-offs.** Analyzer code is compiler-API code, unfamiliar to most app developers. The template
keeps each rule in one short file, and `docs/analyzers.md` walks through adding one.

## 16. Two analyzer projects, release tracking and an offline test harness

**The choice.** Rules live in `MyProject.Analyzers` (netstandard2.0, Microsoft.CodeAnalysis.CSharp);
the code fix lives in `MyProject.Analyzers.CodeFixes` (adds CSharp.Workspaces). Each project has
`AnalyzerReleases.Shipped.md` and `Unshipped.md`. `tests/MyProject.Analyzers.Tests` compiles snippets
with a 40-line harness that uses the running runtime's own assemblies.

**Why.**

- **netstandard2.0**: analyzers run inside the compiler, which may be .NET Framework (Visual Studio)
  or .NET (the CLI). netstandard2.0 loads in both.
- **Two projects**: Roslyn's own meta-analyzer RS1038 forbids an analyzer assembly from referencing
  the Workspaces package, because the command-line compiler does not load it. Code fixes need
  Workspaces, so they get their own project.
- **Release tracking files**: RS2008 asks every rule to be listed with its id, category and severity,
  so a rule's default severity never changes silently between releases.
- **Own harness**: the standard `Microsoft.CodeAnalysis.Testing` packages download reference
  assemblies from NuGet *at test time*. That fails offline and in locked-down CI. Using
  `TRUSTED_PLATFORM_ASSEMBLIES` (the assemblies the test process already runs on) needs no network.

**Trade-offs.** The harness checks diagnostics, not code-fix output; the code fix is small and its
effect is described in the doc. If the fixes grow, adopting `Microsoft.CodeAnalysis.Testing` is the
upgrade path.

## 17. Catalog: two new options, one rule, one preset

**The choice.** `architecture` is the first option in the catalog (it shapes the whole project), and
`messaging` sits after `webhooks`. One new rule: **messaging needs a database** (it turns PostgreSQL
on when `--db none`, the same way jobs and notifications do), because the outbox, inbox and saga
state live in the database. Every existing preset says `architecture: compact, messaging: none`
explicitly, and `service` is new.

**Why.** An outbox without a database is not an outbox. Turning PostgreSQL on (rather than refusing)
follows the R04 precedent: the user asked for a feature, give them its prerequisite and say so.
Presets spell out every option so that adding an option never changes what an existing preset
generates.

## 18. Package updates by hand

**The choice.** Dependabot version-update PRs are off (PR #49); security updates stay on. R09 folded
in the seven closed Dependabot PRs (#42 to #48) and every other pending update by hand.

**Why.** Dependabot changes one version at a time, and the template's snapshot tests, migrations and
acceptance test often need a matching change (MailKit 5 changed `SendAsync`; new image tags change
test files). Its PRs failed and were closed. A release, where everything is regenerated and tested
anyway, is the cheap moment to update.

**Trade-offs.** Updates wait for the next release. Security advisories still come immediately, and
the weekly vulnerable-package scan from R08 still fails the build.

## 19. Gotchas worth remembering

- **`#elif` does not work in a Dockerfile** in the template engine's hash-comment style, though `#if`,
  `#else` and `#endif` do. A layered Dockerfile got the modular `COPY` lines and a literal `#elif`.
  Use two `#if` blocks. (YAML files with `#elif` work.)
- **IDE0005 and conditional `global using`**: a using that some option combinations do not need fails
  the build under warnings as errors. Use MSBuild `<Using Include>` items.
- **A `cref` from Domain to Infrastructure** (`<see cref="EfNoteStore"/>`) is CS1574 in layered,
  because Domain cannot see Infrastructure. Use `<c>EfNoteStore</c>` for a name across layers.
- **Wolverine 6 needs `WolverineFx.RuntimeCompilation`**, or the app fails at startup with a missing
  code generation service.
- **Saga handler parameters only used for routing** trip IDE0060 (unused parameter); name them `_`.
- **Tests that start a second app** (`WithWebHostBuilder`) need `DisableAllExternalWolverineTransports`
  and `RunWolverineInSoloMode`, or two apps fight over the same queue and the durability lock.
- **The broker-restart test needs a fixed host port**: Testcontainers picks a new random port on
  every start, and the app's connection string would point at the old one.
- **Parallel listeners reorder messages.** The first CI run caught `NoteUpdated` handled before
  `NoteCreated` had started the saga, so a changed note still came due. The queue is now `.Sequential()`.
- **Test apps sharing one database also share Wolverine's stored messages.** A second app started by a
  test (solo mode, transports off) still ran the durability agent and handled the shared app's inbox,
  starting sagas twice (a unique-key error). Secondary apps turn `DurabilityAgentEnabled` off.
- **MailKit 5** replaced `SendAsync(MimeMessage)` with `SendAsync(SendRequest)`.
- **A `const` leaves no assembly reference** (see section 6): an architecture violation that only uses
  constants is invisible to reference checks.

## Try it

```bash
# A layered service with messaging
dotnet new ek-api -n Orders --architecture layered --db postgres --messaging rabbitmq -o Orders && cd Orders
dotnet test                       # includes the architecture tests and the RabbitMQ tests

# Break a layer on purpose and watch the architecture tests fail
echo 'namespace Orders.Domain; static class Bad { static System.Type T => typeof(Microsoft.EntityFrameworkCore.DbContext); }' > src/Orders.Domain/Bad.cs
dotnet add src/Orders.Domain package Microsoft.EntityFrameworkCore
dotnet test tests/Orders.ArchitectureTests   # "~.Domain uses Microsoft.EntityFrameworkCore. The domain holds..."

# Break an analyzer rule
echo 'namespace Orders.Api; static class Clock { public static DateTime Now() => DateTime.UtcNow; }' > src/Orders.Api/Clock.cs
dotnet build -warnaserror         # error EK0001

# Run it and watch events flow
cp .env.example .env              # set POSTGRES_PASSWORD and RABBITMQ_PASSWORD
docker compose up -d --build
curl -s -X POST localhost:8080/v1/notes -H 'Content-Type: application/json' -d '{"title":"a","content":"b"}'
# RabbitMQ UI at http://localhost:15672 (app / RABBITMQ_PASSWORD): see the exchange, the queue and the message rate

# The outbox at work: stop the broker, write, start it again
docker compose stop broker
curl -s -X POST localhost:8080/v1/notes -H 'Content-Type: application/json' -d '{"title":"c","content":"d"}'
docker compose exec db psql -U app -c 'select count(*) from wolverine.wolverine_outgoing_envelopes'
docker compose start broker       # the count drops to 0 as the event goes out

# Or generate the whole service preset
ek new Orders --preset service
```

## Further reading

- Modular monoliths: Kamil Grzybek, "Modular Monolith: A Primer": https://www.kamilgrzybek.com/blog/posts/modular-monolith-primer
- Clean Architecture in .NET: Jason Taylor's template https://github.com/jasontaylordev/CleanArchitecture and Ardalis's https://github.com/ardalis/CleanArchitecture
- Vertical slices: Jimmy Bogard, "Vertical Slice Architecture": https://www.jimmybogard.com/vertical-slice-architecture/
- ArchUnitNET: https://github.com/TNG/ArchUnitNET · NetArchTest: https://github.com/BenMorris/NetArchTest
- Wolverine: https://wolverinefx.net (outbox: /guide/durability/, sagas: /guide/durability/sagas)
- MassTransit's licence change: https://masstransit.io/introduction/v9-announcement
- The transactional outbox pattern: https://microservices.io/patterns/data/transactional-outbox.html
- Pat Helland, "Idempotence Is Not a Medical Condition": https://queue.acm.org/detail.cfm?id=2187821
- RabbitMQ exchanges and queues: https://www.rabbitmq.com/tutorials/amqp-concepts
- Writing Roslyn analyzers: https://learn.microsoft.com/dotnet/csharp/roslyn-sdk/tutorials/how-to-write-csharp-analyzer-code-fix
- Analyzer release tracking (RS2008): https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md
- `TimeProvider`: https://learn.microsoft.com/dotnet/standard/datetime/timeprovider-overview
