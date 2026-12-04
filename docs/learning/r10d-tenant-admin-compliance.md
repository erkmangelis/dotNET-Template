# R10d, Running organizations (0.13.0): why history, export and deletion are built around the organization, and why some actions need two admins

R10a to R10c made the template serve many organizations, configure them and charge them. What is
left is what happens when real customers have used it for a while:

- **Who did what?** An organization's owners want to see what happened in it, without seeing
  anyone else's organization.
- **Stepping in.** Platform staff need to look at an organization, and sometimes stop it (fraud,
  unpaid invoices) without destroying anything.
- **Leaving.** Laws such as the GDPR (articles 17 and 20) and Turkey's KVKK (article 11) give people
  the right to take their data with them and to have it erased. A B2B customer leaving wants the
  same for their organization.
- **Not alone.** A few admin actions cannot be undone. Those should never rest on one person's
  click.

This release, 0.13.0, the last of R10's four parts, adds all four to every project generated with
`--tenancy` (and so with `--billing`):

- the organization's audit history for its owners and admins, and for platform admins;
- suspension, and a closer look at any organization, for platform admins;
- data export as a ZIP archive, for an organization's owners and for every user's own account;
- deletion with a grace period, for organizations and accounts, erased by a background loop;
- an approval workflow, with organization deletion by an admin as the example.

The idea that runs through it: **the template provides the machinery, the project decides the
policy.** How long the grace period is, how long history is kept, which actions need a second admin:
those are settings and extension points, because the right answers depend on your laws and
contracts, not on code.

## Contents

1. [No new option: it all comes with tenancy](#1-no-new-option-it-all-comes-with-tenancy)
2. [Each audit entry knows its organization](#2-each-audit-entry-knows-its-organization)
3. [Reading one history out of two databases](#3-reading-one-history-out-of-two-databases)
4. [Suspension blocks the data, not the organization](#4-suspension-blocks-the-data-not-the-organization)
5. [Export: a ZIP written while it is read](#5-export-a-zip-written-while-it-is-read)
6. [Export and erase every tenant-owned table by itself](#6-export-and-erase-every-tenant-owned-table-by-itself)
7. [What belongs to a person, and what to the organization](#7-what-belongs-to-a-person-and-what-to-the-organization)
8. [Deleting means scheduling](#8-deleting-means-scheduling)
9. [Erasing: bulk deletes past every filter, safe to repeat](#9-erasing-bulk-deletes-past-every-filter-safe-to-repeat)
10. [What stays after erasure](#10-what-stays-after-erasure)
11. [Accounts: hand organizations over first](#11-accounts-hand-organizations-over-first)
12. [A billed organization is not deleted](#12-a-billed-organization-is-not-deleted)
13. [Four eyes: a small approval workflow, not a workflow engine](#13-four-eyes-a-small-approval-workflow-not-a-workflow-engine)
14. [Two admins deciding at once](#14-two-admins-deciding-at-once)
15. [A background loop, not a job](#15-a-background-loop-not-a-job)
16. [Support sessions cannot take data away](#16-support-sessions-cannot-take-data-away)
17. [Testing erasure in a shared test database](#17-testing-erasure-in-a-shared-test-database)
18. [Tests and CI](#18-tests-and-ci)
19. [Gotchas worth remembering](#19-gotchas-worth-remembering)

---

## 1. No new option: it all comes with tenancy

**The choice.** No `--compliance` or `--admin` switch. Every project with organizations gets the
history, suspension, export, deletion and approvals.

**Why.** Each of these is something a multi-tenant product is obliged to have, not a taste. A SaaS
that cannot export or delete a customer's data is not compliant in the EU or Turkey, and one whose
staff cannot suspend a tenant has no answer to fraud. A switch would invite generating a product
that is missing a legal duty. It would also double the combinations CI has to prove (R10c showed how
fast `ek matrix` grows: 16 million combinations with `--billing`).

**Alternatives.** A `--compliance` option (rejected for the reasons above). Export and deletion for
every project with accounts, even without tenancy (tempting: the GDPR applies to single-user apps
too; left for later, because without organizations the design is different: there is nothing to
hand over and nothing to schedule per tenant).

**Trade-offs.** Projects with tenancy get more code than some will use (approvals, mainly). It is a
few files, removable, and documented in `docs/compliance.md`.

## 2. Each audit entry knows its organization

**The choice.** `AuditEntry` gets an `OrganizationId` column, filled by `AuditableEntityInterceptor`
from the record being changed, with an index on `(OrganizationId, OccurredAt)`.

```csharp
// src/MyProject.Api/Data/AuditableEntityInterceptor.cs
private static Guid? OrganizationOf(object entity) => entity switch
{
    ITenantOwned owned => owned.OrganizationId,
    Organization organization => organization.Id,
    OrganizationSettings settings => settings.OrganizationId,
    Membership membership => membership.OrganizationId,
    _ => null,
};
```

**Why.** "Show me my organization's history" must be one indexed query. Without the column the API
would have to join each entry back to its record (impossible once the record is deleted) or parse
`EntityId` strings. The value comes from the *record*, not from the request's organization, because
organization endpoints (rename, members, settings) do not enter an organization: the request is
about one, by id in the route.

**Alternatives.** Make `AuditEntry` itself `ITenantOwned` so the tenant filter applies (rejected:
entries about accounts and API keys belong to no organization, and platform admins read all of them,
so the filter would be turned off more often than on). A separate audit table per organization
(rejected: more tables for no gain).

**Trade-offs.** A new audited entity that names its organization without being tenant-owned needs a
case in `OrganizationOf`. The doc comment says so.

## 3. Reading one history out of two databases

**The choice.** `OrganizationAuditLog.ListAsync` pages by `page`/`pageSize` like every other list.
With `--tenancy database` it reads the newest `page × pageSize` entries from the main database (the
organization, its settings and members) and from the organization's own (its data), merges them, and
cuts the page out. Paging stops at 10,000 entries deep; `from` and `to` narrow the history instead.

**Why.** With a database per organization, an organization's history really lives in two places:
`Organization` and `Membership` are saved before the request enters the organization, so their audit
entries land in the main database. A page of a merged, sorted list is always within the first
`page × pageSize` entries of each side, whatever way they interleave, so reading that many from each
and merging is correct. It costs more the deeper you go, which is why there is a cap and a date range.

**Alternatives.**
- Keyset paging ("entries before this one"): cheaper deep down, but the natural key is
  `(OccurredAt, Id)`, and Guid order differs between SQL Server and the others, so ties would sort
  differently per provider.
- Write the organization's own changes into its database too: impossible in one transaction, because
  they are saved on the main database's context.
- Two endpoints, one per database: honest but useless to a reader who wants one timeline.

**Trade-offs.** The cap is the same with one shared database (where it is not needed), so a client
behaves the same whatever the tenancy.

## 4. Suspension blocks the data, not the organization

**The choice.** `Organization.SuspendedAt` and `SuspendedReason`, set by platform admins with
`organizations.manage`. `TenantResolution` answers 403 for a suspended organization on every
endpoint that works in one (`RequireOrganization()`). The organization endpoints themselves (read,
members, export) keep working.

```csharp
// src/MyProject.Api/Features/Tenancy/TenantContext.cs (TenantResolution)
var state = await organizations.StateAsync(membership.OrganizationId, context.RequestAborted);
if (state.Suspended) { /* 403 Organization suspended */ }
if (state.DeletionPending) { /* 409 Organization being deleted */ }
```

**Why.** Suspension is about stopping use, not punishing data. The members must be able to see why
(the reason), and the owners must still be able to take their data: a suspended customer still has
the right to data portability. One check in the middleware covers every data endpoint, including
ones added later, which no per-endpoint check could promise. Settings and state are read in one
query (`OrganizationDirectory.StateAsync`), so suspension adds no round trip to each request.

**Alternatives.** Lock every member's account (rejected: users belong to several organizations).
Suspend through a feature flag targeting the organization (rejected: flags are for features, and a
flag provider is not where a support decision should be recorded and audited).

**Trade-offs.** Suspension is checked per request, so it takes effect at once, but a request already
running finishes.

## 5. Export: a ZIP written while it is read

**The choice.** `GET /v1/organizations/{id}/export` and `GET /v1/me/export` answer with
`TypedResults.Stream`, and `DataExport` writes the archive straight into the response with .NET 10's
asynchronous `ZipArchive.CreateAsync` and `ZipArchiveEntry.OpenAsync`. Each table is serialized from
`AsAsyncEnumerable()`, row by row.

```csharp
// src/MyProject.Api/Features/Compliance/DataExport.cs
await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken);
var archive = new ExportArchive(zip);
...
return archive.WriteJsonAsync(path, rows.AsAsyncEnumerable(), cancellationToken);
```

**Why.** A ZIP is the format regulators and customers expect for "all my data": one download, folders
inside, JSON anyone can read. Streaming keeps memory flat however big the organization is: nothing
is built in memory or on disk first. Until .NET 10, `ZipArchive` only wrote synchronously, and
Kestrel forbids synchronous writes to the response; the new async APIs remove the need for a
temporary file.

**Alternatives.**
- A job that builds the archive, stores it (object storage) and emails a link: the common choice for
  very large tenants, and what to move to when exports take minutes. Rejected as the default because
  it needs `--jobs` and `--storage`, and a link to a whole organization's data is one more secret to
  protect and expire.
- JSON only, no archive: cannot carry files.

**Trade-offs.** The request lasts as long as the export: behind a proxy with a short timeout, a big
export may be cut. The status code is sent before the archive is written, so an error halfway leaves
a broken download rather than a 500; the log says why.

## 6. Export and erase every tenant-owned table by itself

**The choice.** `DataExport` and `DataDeletion` walk the EF model for every entity that implements
`ITenantOwned` and call a generic method for each, by reflection: write its rows as
`data/<Entity>.json`, or delete them. Data that is not a tenant-owned table of `AppDbContext`
(stored objects, the billing context, notifications keyed by user id) comes in through two small
interfaces.

```csharp
// src/MyProject.Api/Features/Compliance/DataDeletion.cs
internal interface IOrganizationData
{
    Task<string?> DeletionBlockerAsync(Guid organizationId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
    Task ExportAsync(Guid organizationId, ExportArchive archive, CancellationToken cancellationToken);
    Task EraseAsync(Guid organizationId, CancellationToken cancellationToken);
}
```

**Why.** The danger in export and deletion is not a bug in what exists, it is the table someone adds
next year and forgets. The tenant query filter (R10a) already made `ITenantOwned` the one place that
says "this belongs to an organization"; reusing it means a new table is exported and erased the day
it is created. It mirrors how `AppDbContext` applies the tenant filter to every tenant-owned entity.

**Alternatives.** A hand-written exporter per feature (rejected: the forgotten table). Exporting
response contracts (`NoteResponse`) instead of rows (rejected: contracts change with API versions and
leave fields out; the regulation asks for the data you hold). A generic "export everything in the
database" (rejected: leaks other tenants in a shared database).

**Trade-offs.** Rows are exported as stored, including internal columns (`Version`, `ObjectKey`).
That is honest, but it makes the archive's layout follow the schema; `FormatVersion` in
`organization.json` is there to signal changes.

## 7. What belongs to a person, and what to the organization

**The choice.** An organization's export holds everything the organization owns. A user's export
holds their account, profile, organizations, API keys (no secrets) and, per organization, only the
rows they own (`OwnerId`), plus their notifications.

**Why.** In B2B software the organization is the data controller for its data; a member's notes in
a company workspace are the company's. The person's own export carries what is clearly theirs and
what identifies them, which is what data subject access requests ask for. Finding "rows they own"
uses the same reflection, on any tenant-owned entity with an `OwnerId` property.

**Alternatives.** Include everything the user can see (rejected: that is other people's data).
Include audit entries where they are the actor (left out for now: with a database per organization
that means reading every database they ever touched; the doc says how to add it).

**Trade-offs.** "Owns" is a naming convention (`OwnerId`). An entity with another owner column needs
its own `IAccountData`.

## 8. Deleting means scheduling

**The choice.** `DELETE /v1/organizations/{id}` and `DELETE /v1/me` answer **202 Accepted** with
`scheduledFor`, now plus `Compliance:DeletionGraceDays` (30). Until then it can be cancelled; the
organization's data endpoints answer 409 in the meantime. The background loop erases what is due.

**Why.** Erasure cannot be undone, and most deletion requests that go wrong are mistakes or a
hijacked account. A grace period is what Google, GitHub and Slack all do, and the GDPR allows it
("without undue delay", generally within a month). Blocking the data during the grace period makes
the request visible to every member, so a rogue owner cannot quietly delete a shared workspace.
202 is the honest status: the work is accepted, not done.

**Alternatives.** Delete immediately (rejected: no undo). Soft delete forever (rejected: that is
not erasure). Hide the organization during the grace period (rejected: members need to see what is
happening and who can stop it).

**Trade-offs.** 30 days is a default, not advice. Set it to 0 and the next cleanup run erases.

## 9. Erasing: bulk deletes past every filter, safe to repeat

**The choice.** `DataDeletion.EraseOrganizationAsync` runs each feature's `EraseAsync` (stored
objects first), then `ExecuteDeleteAsync` on every tenant-owned table with `IgnoreQueryFilters()`
and the organization named by hand, then the organization's audit entries, then removes the
organization (settings, members and invitations cascade). With a database of its own, it drops the
database instead of emptying its tables.

```csharp
private static Task<int> EraseTableAsync<TEntity>(AppDbContext context, Guid organizationId, CancellationToken cancellationToken)
    where TEntity : class, ITenantOwned =>
    context.Set<TEntity>().IgnoreQueryFilters().Where(row => row.OrganizationId == organizationId).ExecuteDeleteAsync(cancellationToken);
```

**Why.**
- `IgnoreQueryFilters()` with no names, because the soft-delete filter would otherwise keep deleted
  notes, which are personal data too. Turning off *all* filters also turns off the tenant filter, so
  the `Where` names the organization by hand: the one place in the template where that is right,
  and the comment says why.
- Bulk deletes skip the interceptor, so soft-deletable rows are really removed, and no audit entry
  is written per row (which would recreate the history being erased).
- Every step deletes what is there and nothing else, so a run that stops halfway, or two instances
  running at once, finish the job next time. The organization row goes last, so it stays findable
  until everything else is gone.
- Dropping a tenant database is both faster and more complete than deleting row by row. The pool is
  cleared first, or the server refuses to drop a database with open connections.

**Alternatives.** Database cascades from `Organization` to every table (rejected: tenant-owned rows
have no foreign key to the organization, by design, so they can live in another database). Deleting
through the tracked context (rejected: loads every row, fires the soft-delete interceptor).

**Trade-offs.** Bulk deletes on huge tables are one statement each; very large tenants may want
batches.

## 10. What stays after erasure

**The choice.** After erasure the main database keeps one audit entry: `Organization`, `Deleted`,
no values. Audit entries elsewhere keep the user ids of the people who made changes, and notes a
deleted account wrote in an organization others use stay with that organization.

**Why.** Erasure has to cover personal data, and audit entries hold values ("title changed from X to
Y"), so an organization's history goes with it. But the platform still needs to prove *that* a
deletion happened, and when; an entry with no values does that and holds nothing personal. User ids
left behind are pseudonymous once the account is gone: nothing maps them to a person any more.
Notes in a shared organization are the organization's records (section 7).

**Alternatives.** Keep the history (an "audit exemption"): some laws require keeping certain records
for years; that is a policy for the project to choose, by changing `DataDeletion`. Replace user ids
with a placeholder: costly (every database, every table) and of little value once the id maps to
nothing.

## 11. Accounts: hand organizations over first

**The choice.** `DELETE /v1/me` is refused (409, with the organizations listed) while the user is
the only owner of an organization other people use. When the account is erased, its personal
organization and organizations where it is the only member are erased with it; if someone joined an
organization it was the only owner of during the grace period, the longest-standing admin (or else
member) becomes owner.

**Why.** Deleting your account must not delete a workspace other people depend on, and must not leave
one without an owner (R10a's invariant: every organization keeps at least one). Asking the user to
hand over first puts the decision with the person who knows who should own it. The fallback at
erasure time covers the gap the grace period opens, without blocking an erasure the law requires.

**Alternatives.** Delete the shared organizations too (rejected: destroys others' data). Leave them
ownerless (rejected: nobody could manage or delete them).
With Identity, asking also changes the security stamp, so other sessions' refresh tokens stop
working; signing in again still works until the end, so the owner can cancel.

## 12. A billed organization is not deleted

**The choice.** `BillingData.DeletionBlockerAsync` refuses deletion while a payment provider bills
the organization and the subscription is not set to end. Erasing removes its subscription, usage
and checkout rows.

**Why.** Deleting an organization the provider keeps charging is the worst outcome for everyone:
the customer pays for nothing and support has to refund by hand. Cancelling at the period's end is
enough, because the provider stops billing by itself. The check is a default interface method, so
features without blockers do not write one.

## 13. Four eyes: a small approval workflow, not a workflow engine

**The choice.** `ApprovalRequest` (action name, target id, reason, requester, status, decider, note),
`IApprovalAction` (a name, a check, an apply) and `ApprovalWorkflow` to request, decide and expire.
Admin endpoints under `/v1/admin/approvals`. The example: `POST /v1/admin/organizations/{id}/deletion`
creates a request; another admin with `approvals.decide` approves it, which schedules the deletion.

**Why.** The four-eyes principle (one person asks, another approves) is the standard control for
irreversible or sensitive actions in finance, healthcare and SOC 2 audits. Most products need it for a
handful of actions, each with its own rules, so the template ships the bookkeeping (who asked, who
decided, when, why; no self-approval; expiry) and lets each action bring its own check and effect.
The action re-checks on approval because the world may have changed in between.

**Alternatives.**
- A workflow engine (Elsa, Workflow Core, Temporal): powerful for multi-step processes, but a large
  dependency, a designer, its own storage and concepts for what is usually one yes/no. Elsa 3 is MIT,
  Temporal needs a server. Rejected for the template; the doc points to them for real processes.
- Approvals inside organizations (two owners to delete an organization): useful, but policies vary
  so much (how many, which roles, what if there is one owner) that the template keeps to platform
  staff and shows the extension point.

**Trade-offs.** One decision per request: "two of three admins" needs more. Requests are stored as
action name plus target id strings, so an action must parse its own target.

## 14. Two admins deciding at once

**The choice.** `ApprovalRequest.Version` is a concurrency token set to a new Guid on every decision.
The decision and the action's change are saved in one `SaveChanges`; a second decision that read the
old version fails with `DbUpdateConcurrencyException` and answers 409.

**Why.** Without it, two admins approving at the same moment would both run the action. A Guid token
works the same on PostgreSQL, SQL Server and SQLite, unlike `xmin` or `rowversion`. Saving the action
with the decision means there is never an approved request whose action did not happen, or the
reverse.

**Alternatives.** A conditional `ExecuteUpdate` ("set Approved where Pending") then the action in a
second save: two steps that can be split by a crash. `Status` itself as the concurrency token:
rejected because the audit interceptor leaves concurrency tokens out of the recorded changes, and the
status change is exactly what the history should show.

## 15. A background loop, not a job

**The choice.** `ComplianceLoop` is a `ScopedBackgroundLoop` (R04) that runs every
`Compliance:CleanupIntervalMinutes`: erase what is due, expire approvals, trim audit history past
`Compliance:AuditRetentionDays`.

**Why.** Tenancy does not require `--jobs`, and every step is safe to repeat in every instance, which
is exactly what the loop pattern is for (file cleanup works the same way). A scheduled job would add a
dependency for no gain.

**Trade-offs.** With several instances each runs the loop; the steps tolerate it, at the cost of some
duplicated queries.

## 16. Support sessions cannot take data away

**The choice.** Export and deletion endpoints, for organizations and accounts, are marked
`.NotWhileImpersonating()`.

**Why.** A support session acts as a user to fix things (R10b). Downloading a whole organization or
deleting an account is not fixing, and the admin behind the session would be able to do it with
nobody's approval. The rule joins credentials and access in AGENTS.md's list.

## 17. Testing erasure in a shared test database

**The choice.** Tests do not move the clock forward to make deletions due. They set their own
organization's or account's `scheduledFor` to a minute ago, then run `DataDeletion.RunDueAsync` with
the real time.

**Why.** Integration tests share one running API and one database, and test classes run in
parallel. Running the erasure "31 days from now" would erase every other test's pending deletions,
making other tests fail at random. Making only your own rows due keeps tests independent and still
exercises the real selection of what is due.

## 18. Tests and CI

- `TenantAdminTests`: owners read their history and members and outsiders cannot; one
  organization's history never shows another's; suspension blocks data but not export; admins see any
  organization; admin deletion waits for a second admin, self-approval is refused, a decided request
  cannot be decided again; a rejected request changes nothing.
- `ComplianceTests`: owners export (and members cannot), the archive has the organization, its notes
  only and its history; files are in the export with `--storage s3`; deletion waits and can be
  cancelled; an erased organization leaves only the tombstone (soft-deleted notes included); only
  owners delete and never a personal organization; a personal export has only the user's own rows;
  account deletion waits for a hand-over; erasure takes the personal and solo organizations and keeps
  shared ones with an owner; an organization that lost its last owner gets a new one.
- Migration `TenantAdminAndCompliance` in the 12 tenancy sets (`ONLY='tenancy$' scripts/add-migration.sh`).
- CI: an update test from 0.12.0 (OIDC, PostgreSQL, files, notifications, `--billing plans`).

## 19. Gotchas worth remembering

- A class named like its namespace (`Approvals` in `Features.Approvals`) does not compile where the
  namespace is imported: hence `ApprovalWorkflow`.
- A primary-constructor parameter passed to the base constructor and also used in the class is a
  CS9107 error under `-warnaserror`; `ComplianceLoop` reads `TimeProvider` from the scope instead.
- `IgnoreQueryFilters()` without names drops the tenant filter too: always name the organization by
  hand after it.
- .NET 10's async ZIP APIs still flush each entry's compressor synchronously when the entry closes,
  and Kestrel refuses synchronous writes ("Synchronous operations are disallowed"). `ExportArchive`
  writes through a small stream that keeps synchronous writes in memory (a few kilobytes) and sends
  them with the next asynchronous write or flush. Setting `AllowSynchronousIO` would also work, but
  it blocks a thread pool thread per write, for every endpoint.
- `GetMethod(name)` throws `AmbiguousMatchException` when a non-generic helper and the generic one
  share a name: give the generic one its own (`WriteRowsAsync`).
- Notes list only their owner's rows for a member, so a test cannot check another user's note
  through `GET /v1/notes`; with a database per organization it is not in the main database either.
  The tests read it from the organization's export.
- Unused global usings fail the build (IDE0005): a namespace added to the test project's
  `GlobalUsings.cs` needs a test that uses it in every combination that imports it.

## Try it

```bash
dotnet new ek-api -n Shop --tenancy shared --storage s3
cd Shop && docker compose up -d --build
# as an owner
curl -H "Authorization: Bearer $TOKEN" -o org.zip http://localhost:8080/v1/organizations/$ORG/export
curl -X DELETE -H "Authorization: Bearer $TOKEN" http://localhost:8080/v1/organizations/$ORG
curl -X DELETE -H "Authorization: Bearer $TOKEN" http://localhost:8080/v1/organizations/$ORG/deletion
# as two admins
curl -X POST -H "Authorization: Bearer $ADMIN1" -H "Content-Type: application/json" \
  -d '{"reason":"Fraud report"}' http://localhost:8080/v1/admin/organizations/$ORG/deletion
curl -X POST -H "Authorization: Bearer $ADMIN2" -H "Content-Type: application/json" \
  -d '{}' http://localhost:8080/v1/admin/approvals/$APPROVAL/approve
```

## Further reading

- GDPR [article 17 (erasure)](https://gdpr-info.eu/art-17-gdpr/) and
  [article 20 (data portability)](https://gdpr-info.eu/art-20-gdpr/); KVKK
  [article 11](https://www.kvkk.gov.tr/Icerik/6649/Personal-Data-Protection-Law).
- [System.IO.Compression async APIs in .NET 10](https://learn.microsoft.com/dotnet/core/whats-new/dotnet-10/libraries).
- EF Core [bulk updates and deletes](https://learn.microsoft.com/ef/core/saving/execute-insert-update-delete)
  and [global query filters](https://learn.microsoft.com/ef/core/querying/filters).
- The four-eyes principle in [NIST SP 800-53, AC-5 (separation of duties)](https://csrc.nist.gov/projects/cprt/catalog#/cprt/framework/version/SP_800_53_5_1_0/home?element=AC-5).
