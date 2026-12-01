# R10a, Organizations and tenant isolation (0.10.0): why many customers share one database safely

Through R09 the template served people. A note belonged to a user, and the owner check stopped one
user from reading another's notes. A paid product usually sells to **organizations** instead: a
company signs up, invites its staff, and everything they make belongs to the company. That is
**multi-tenancy**, and its one hard rule is that a tenant's data never reaches another tenant, through
any path.

R10 (Tenancy and SaaS) is big, so it ships in four parts. This first part, 0.10.0, adds:

- `--tenancy none|shared`: organizations in **one shared database**.
- **Organizations, memberships and invitations**, with owner, admin and member roles, and a
  platform-admin list of every organization.
- A **tenant context** for each request, picked from the `X-Organization-Id` header or the caller's
  personal organization.
- **Isolation** across queries, writes, the cache, jobs, files and idempotency keys, enforced by an
  EF Core query filter and the save interceptor, and proven by tests that put the same user in two
  organizations.

One idea runs through the release: **isolation must not depend on remembering**. If every query has
to say `WHERE OrganizationId = @tenant`, one of them will forget, and nothing will tell you until a
customer sees another customer's data. So the filter is added by the model, the stamp by the save,
and code that forgets to name a tenant sees nothing rather than everything.

## Contents

1. [Splitting R10 into four releases](#1-splitting-r10-into-four-releases)
2. [One shared database, a tenant column on every row](#2-one-shared-database-a-tenant-column-on-every-row)
3. [Organizations are entities, and every user gets a personal one](#3-organizations-are-entities-and-every-user-gets-a-personal-one)
4. [Organization roles are not app roles](#4-organization-roles-are-not-app-roles)
5. [Naming the tenant: a header, not a subdomain, path or token claim](#5-naming-the-tenant-a-header-not-a-subdomain-path-or-token-claim)
6. [Middleware, not an endpoint filter](#6-middleware-not-an-endpoint-filter)
7. [EF Core named query filters, and failing closed](#7-ef-core-named-query-filters-and-failing-closed)
8. [The filter is applied by interface, and a test proves it](#8-the-filter-is-applied-by-interface-and-a-test-proves-it)
9. [The save interceptor is the second line](#9-the-save-interceptor-is-the-second-line)
10. [Crossing tenants on purpose, by name](#10-crossing-tenants-on-purpose-by-name)
11. [Caches sit in front of the filter](#11-caches-sit-in-front-of-the-filter)
12. [Jobs carry their tenant](#12-jobs-carry-their-tenant)
13. [Files: the row decides, not the storage key](#13-files-the-row-decides-not-the-storage-key)
14. [Idempotency keys per organization](#14-idempotency-keys-per-organization)
15. [Invitations: hashed, one-time, bound to an email](#15-invitations-hashed-one-time-bound-to-an-email)
16. [404 for strangers, 403 for members who may not](#16-404-for-strangers-403-for-members-who-may-not)
17. [Testing isolation with the same user in two organizations](#17-testing-isolation-with-the-same-user-in-two-organizations)
18. [Twelve new migration sets](#18-twelve-new-migration-sets)
19. [Catalog: a choice option, a rule and a preset change](#19-catalog-a-choice-option-a-rule-and-a-preset-change)
20. [Package updates by hand](#20-package-updates-by-hand)
21. [Gotchas worth remembering](#21-gotchas-worth-remembering)

---

## 1. Splitting R10 into four releases

**The choice.** The roadmap's R10 has seven items. They ship as four releases, each usable alone:

| Part | Version | Contents |
| --- | --- | --- |
| R10a | 0.10.0 | Organizations, memberships, invitations, tenant isolation (this doc) |
| R10b | 0.11.0 | Per-tenant settings, `--tenancy database` (a database per tenant) and its lifecycle, support impersonation |
| R10c | 0.12.0 | Plans, quotas and usage metering, then Stripe and iyzico billing |
| R10d | 0.13.0 | Audit-log API, data export, account deletion, approval workflows |

**Why.** Everything else in R10 hangs off "which organization is this?", so that goes first. The
split follows the dependencies: database-per-tenant needs a tenant to route by; billing needs an
organization to bill; data export needs to know whose data it is. Each part is small enough to
review, and each leaves the template releasable.

**Alternatives.** One big R10, as R09 was. It would have meant one review of several thousand lines
mixing security-critical isolation with billing adapters, and nothing usable until all of it was done.

**Trade-offs.** R11 onward move one minor version each. Four learning docs instead of one.

## 2. One shared database, a tenant column on every row

**The choice.** `--tenancy shared` keeps every organization in the same tables. Each tenant-owned row
has an `OrganizationId` column, and indexes start with it.

**Why.** There are three classic models:

| Model | Isolation | Cost per tenant | Operations |
| --- | --- | --- | --- |
| **Shared tables, tenant column** | logical (code must filter) | almost nothing | one schema, one migration |
| Schema per tenant | stronger | a schema each | migrate N schemas |
| Database per tenant | strongest, per-tenant backup and restore | a database each | migrate, back up, monitor N databases |

Most SaaS products start with shared tables: thousands of small tenants cost nothing extra, a
migration runs once, and reporting across tenants is a plain query. Its weak spot is that isolation
is only as good as the code, which is why the rest of this release is about making the code unable
to forget. A database per tenant is the right answer for large customers who pay for it, or for
regulation, and it comes in R10b as `--tenancy database`. That is also why the option is a **choice**,
not a bool (see section 19).

**Alternatives.** Schema per tenant: EF Core handles it badly (the model is cached per context type,
so the schema has to be switched by connection or interceptor), and it has most of the operational
cost of separate databases without their main benefit. PostgreSQL row-level security: strong, but
PostgreSQL only, and the template supports three databases.

**Trade-offs.** A noisy tenant slows everyone. A bug in the filter leaks across tenants, so the filter
is tested directly (section 17). Deleting one tenant's data is a set of deletes, not dropping a
database.

## 3. Organizations are entities, and every user gets a personal one

**The choice.** `Organization`, `Membership` (organization, user, role) and `Invitation` live in
`AppDbContext`. The first time a request needs an organization and names none, the caller gets a
**personal organization** that they own.

```csharp
// templates/ek-api/src/MyProject.Api/Features/Tenancy/OrganizationDirectory.cs
var organization = new Organization { Id = Guid.CreateVersion7(now), Name = PersonalName, PersonalOwnerId = userId };
db.Organizations.Add(organization);
db.Memberships.Add(new Membership { OrganizationId = organization.Id, UserId = userId, Role = OrganizationRoles.Owner, JoinedAt = now });
try { await db.SaveChangesAsync(cancellationToken); return membership; }
catch (DbUpdateException exception) when (DatabaseErrors.IsUniqueViolation(exception))
{
    db.ChangeTracker.Clear();          // another request made it first: use theirs
    return await FindPersonalAsync(userId, cancellationToken) ?? throw ...;
}
```

**Why.** Without a personal organization, a new user would have to create one before doing anything,
and every existing test and client that posts a note without a header would break. With it, the
single-user experience of R01–R09 carries on unchanged, and teams appear when someone creates an
organization and invites people. Slack, Notion and GitHub all work this way.

The unique index on `PersonalOwnerId` makes creation safe under a race: two first requests both
try, the database lets one win, and the other reads the winner. This is the same "let the unique
index decide" pattern as note titles in R03.

Organizations are not themselves tenant-owned: they are what **decides** the tenant, so memberships
must be readable across organizations ("which organizations is this user in?").

**Alternatives.** Making the user pick or create an organization at sign-up (forces a UI step the
template cannot know). Treating the user id as the tenant id for personal work (two code paths for
"my notes" and "our notes").

**Trade-offs.** Every user has at least one organization row, even if they never collaborate.

## 4. Organization roles are not app roles

**The choice.** `owner`, `admin` and `member` live on the membership, per organization. The app-wide
`admin` and `auditor` roles from R02 stay as they were, and mean platform staff.

**Why.** Alice can own her company's organization and be a plain member in a client's. That is a
role **per pair** of user and organization, which a role claim on the user cannot express. Keeping
the two apart also stops a classic escalation: an organization owner is not an admin of the whole
app. Platform admins get a new permission, `organizations.read`, for the cross-tenant list.

Rules worth noting: only owners give or take the owner role; an organization always keeps one owner
(409 otherwise); a member may always leave.

**Alternatives.** Roles as claims in the token per organization (tokens grow with memberships, and
go stale when a role changes until the token expires). A general policy engine (more than a template
needs; it can be added on top).

**Trade-offs.** Each organization-scoped endpoint loads the caller's membership. It is one indexed
lookup.

## 5. Naming the tenant: a header, not a subdomain, path or token claim

**The choice.** A request names its organization in `X-Organization-Id`. With no header it works in
the caller's personal organization. The caller must be a member: otherwise 403.

**Why.** The four common ways, compared:

| Way | Good | Bad |
| --- | --- | --- |
| **Header** | works with every route, every client, no DNS | invisible in URLs and logs unless logged |
| Subdomain (`acme.app.com`) | natural for browser apps | needs wildcard DNS and TLS, unusable for a local API |
| Path (`/orgs/{id}/notes`) | explicit, cacheable | every route doubles, and R01–R09 routes change |
| Token claim | nothing to send | a token per organization, switching means signing in again |

The header leaves every existing route alone, works for mobile apps and scripts, and switching
organizations is just a different header value. Stripe's API switches accounts the same way, with
its `Stripe-Account` header.

**Alternatives.** As in the table. A front end on subdomains can still map the subdomain to the
header in one place.

**Trade-offs.** A client that forgets the header silently works in the personal organization. The
response bodies make that visible quickly, and the organization list says which one is personal.

## 6. Middleware, not an endpoint filter

**The choice.** `TenantResolution` is middleware, after authorization and rate limiting. Endpoints
opt in with `RequireOrganization()`, which only adds metadata.

```csharp
// templates/ek-api/src/MyProject.Api/Features/Tenancy/TenantContext.cs
if (context.GetEndpoint()?.Metadata.GetMetadata<OrganizationScopedMetadata>() is null || ...)
{
    await next(context);
    return;
}
```

**Why.** An endpoint filter was the first idea, but endpoint filters run only for route handlers
(`MapGet(..., handler)`). Resumable uploads are mapped with `MapTus`, a plain request delegate, so a
filter would never run for them and their file records would be saved with no organization. Middleware
sees every endpoint, and endpoint metadata still lets each group decide. Running after the rate
limiter means a rejected request costs no membership lookup.

**Alternatives.** An endpoint filter plus special handling for tus (two mechanisms for one rule).
Resolving the tenant for every request (organization endpoints themselves must not need one).

**Trade-offs.** Middleware order matters: it must come after authentication, and before the
idempotency middleware, which reads the tenant (section 14).

## 7. EF Core named query filters, and failing closed

**The choice.** A named query filter, `Tenant`, on every tenant-owned entity, comparing with the
context's current organization:

```csharp
// templates/ek-api/src/MyProject.Api/Data/AppDbContext.cs
internal Guid? OrganizationId => tenant.OrganizationId;

private void ApplyTenantFilter<TEntity>(ModelBuilder modelBuilder)
    where TEntity : class, ITenantOwned =>
    modelBuilder.Entity<TEntity>().HasQueryFilter(TenantFilter.Name, entity => entity.OrganizationId == OrganizationId);
```

**Why.** A global query filter is added by EF Core to every query on the entity, including `Find`,
includes and navigations. Nothing has to remember it. EF Core caches the model once, but a filter that
reads a **property of the context** is re-evaluated for each context instance, so each request's
context filters by its own organization. Since EF Core 10 filters can be **named**, so the soft-delete
filter from R03 and the tenant filter sit side by side, and code can switch one off without the other.

When no organization was named, `OrganizationId` is null and `entity.OrganizationId == null` matches
nothing. That is **failing closed**: a background service or a new endpoint that forgot
`RequireOrganization()` sees an empty table, which shows up in the first test, instead of every
tenant's rows, which shows up in a breach report.

**Alternatives.** A repository that adds the condition (only as safe as everyone using the
repository). Passing the tenant to every store method (the R09 store signature would change
everywhere, and a forgotten parameter is still a leak). PostgreSQL row-level security (section 2).

**Trade-offs.** Raw SQL and Dapper (R03's recipe) bypass query filters: such queries must add the
condition themselves. And fail-closed has its own danger, which section 10 is about.

## 8. The filter is applied by interface, and a test proves it

**The choice.** Entities opt in by implementing `ITenantOwned`. `OnModelCreating` finds every such
entity and applies the filter. A test asserts that every `ITenantOwned` entity in the model has it.

```csharp
// TenantIsolationTests.cs
var owned = model.GetEntityTypes().Where(entity => typeof(ITenantOwned).IsAssignableFrom(entity.ClrType)).ToList();
Assert.All(owned, entity => Assert.NotNull(entity.FindDeclaredQueryFilter(TenantFilter.Name)));
```

**Why.** In layered and modular projects the note configuration lives in another project, which
cannot see the tenant context. Applying the filter centrally in `AppDbContext` keeps the business
projects free of tenancy plumbing: `Note` only gains an `OrganizationId` property and the interface.
`ITenantOwned` moves with `SoftDelete` into the Domain or SharedKernel, so the architecture tests
from R09 still pass.

**Alternatives.** Calling `HasQueryFilter` in each entity's configuration (one place to forget per
entity). A base class (C# has single inheritance, and entities already implement several interfaces).

**Trade-offs.** One reflection call per tenant-owned entity, once, when the model is built.

## 9. The save interceptor is the second line

**The choice.** `AuditableEntityInterceptor` (R03) also stamps new tenant-owned rows with the current
organization, and throws when a row belongs to another organization or is moved to one.

**Why.** The filter protects reads. Writes need their own guard: a client cannot set
`OrganizationId` (request contracts never carry it), and code that builds an entity by hand for the
wrong tenant fails loudly. A job may name an organization explicitly on a new row, which is why an
explicit value is kept rather than overwritten. Defence in depth means a single bug is not enough
for a leak.

**Alternatives.** Database constraints (a database cannot know the request's tenant without session
variables, which again means one provider).

**Trade-offs.** An exception in a save is a 500, not a friendly error. That is intended: it marks a
bug, not a user mistake.

## 10. Crossing tenants on purpose, by name

**The choice.** Code that serves every organization at once switches the filter off by name:
`IgnoreQueryFilters([TenantFilter.Name])`. That is the deleted-notes purge, the platform-admin note
list, the development seed check, and file cleanup.

**Why.** Fail-closed has a sharp edge, and file cleanup shows it. `FileJanitor.RemoveOrphansAsync`
lists objects in storage and deletes those **no file record points to**. Running outside a request,
with the filter on, it would see no records at all, decide every object is an orphan, and delete
every tenant's files. Failing closed for reads can mean failing open for deletes. So each place that
crosses tenants says so, by name, in one greppable form, and file cleanup goes through one property:

```csharp
// templates/ek-api/src/MyProject.Api/Features/Files/FileCleanup.cs
private IQueryable<StoredFile> AllFiles => db.Files.IgnoreQueryFilters([TenantFilter.Name]);
```

`FileCleanupTests` keeps a file and checks it survives the orphan sweep, which now covers this.

**Alternatives.** A "system" tenant context that disables the filter when no tenant is set (fails
open everywhere a tenant is forgotten). Unnamed `IgnoreQueryFilters()` (also drops soft delete).

**Trade-offs.** Reviewers must treat every `IgnoreQueryFilters([TenantFilter.Name])` as a
security-relevant line. AGENTS.md says so.

## 11. Caches sit in front of the filter

**The choice.** `NoteCache` keys include the organization: `notes:{organization}:{id}`, and the cache
is scoped instead of a singleton so it can read the request's tenant.

**Why.** R08's cache answers `GET /notes/{id}` without touching the database. The query filter never
runs on a hit. With a key of the note id alone, a note cached for organization A would be served to
the same user working in organization B, because the owner check (same user) passes. Any cache, of
any kind, sits in front of whatever the database enforces, so its key must carry everything the
query would have filtered by. `A_cached_note_is_not_served_to_another_organization` checks it.

**Alternatives.** Checking the organization on the cached value, as R08 checks the owner (works, but
two checks to keep in step; the key is simpler and also keeps tenants from evicting each other's
entries). Not caching tenant data (gives up R08's gain).

**Trade-offs.** None worth naming: the same note cannot be in two organizations.

## 12. Jobs carry their tenant

**The choice.** `NoteImport` gains `OrganizationId`. `ImportNotesJob` calls `TenantContext.Enter`
with it before touching data. `Enter` refuses to switch a scope to a second organization.

**Why.** A job runs later, in another scope, possibly in the worker process: there is no request
and no header. R04 already said job arguments are plain values, so the tenant becomes one more
value. Entering it at the top of the job means the filter, the stamp and the cache all work in the
job exactly as in a request. Refusing a second organization per scope stops a loop over tenants from
reusing one context, whose change tracker would mix rows.

**Alternatives.** Ambient context flowing into the job framework (Hangfire filters can do it, the
in-process queue cannot; two mechanisms). One job per tenant fan-out for recurring work (the purge
crosses tenants on purpose instead, section 10).

**Trade-offs.** A job written later that forgets `Enter` sees nothing and creates nothing; the
interceptor throws on its first insert. Loud, as intended.

## 13. Files: the row decides, not the storage key

**The choice.** `StoredFile` is tenant-owned. Object keys stay `files/{id}`, with no tenant prefix.

**Why.** Every file download, link and thumbnail already goes through the file record (R06: "this
row is what the API checks before handing it out"). With the record filtered, another organization's
file is a 404 on every route, tus included (section 6). Storage keys are never built from client
input, so a prefix would add no access control.

**Alternatives.** `files/{organization}/{id}` keys. They make deleting a whole tenant's files one
prefix delete, and allow per-tenant bucket policies. That matters for tenant deletion and data
export, so it is a candidate for R10d.

**Trade-offs.** Deleting a tenant's files today means going through its records.

## 14. Idempotency keys per organization

**The choice.** The idempotency scope (R03) becomes `{user}@{organization}` when a tenant is set.

**Why.** An `Idempotency-Key` replays the first response for the same key. If a client reused a key
in two organizations, the second request would get the first organization's response, which is
both wrong and a small leak. The tenant middleware runs before the idempotency middleware, so the
scope can use the resolved organization rather than parsing the header again.

**Trade-offs.** None; keys are meant to be unique anyway.

## 15. Invitations: hashed, one-time, bound to an email

**The choice.** An invitation has a 256-bit random token, shown once and stored only as its SHA-256
hash. It expires after 7 days, works once, and only for a signed-in account whose email matches the
invited one. With `--email smtp` it is also emailed.

**Why.** Each property closes a real attack:

- **Hash only**: a database leak does not hand out working invitations. A plain hash is enough
  because the token is long and random; slow password hashes are for low-entropy secrets.
- **Bound to the email**: a token forwarded, pasted in a chat, or logged by a proxy is useless to
  anyone else. Without this, an invitation link is a bearer credential to your organization.
- **Expiry and one use**: limits the window.

The email comparison is upper-cased and ordinal, as R08's localization doc demands for identifiers
(the Turkish i).

**Alternatives.** Accept-by-link with no sign-in (token is a bearer credential). Matching on a user
id instead of an email (the invitee may not have an account yet).

**Trade-offs.** With `--auth oidc`, the provider must put an `email` claim in the access token.
Keycloak does by default; some providers need a mapper.

## 16. 404 for strangers, 403 for members who may not

**The choice.** For `/v1/organizations/{id}...` a non-member gets 404. A member without the right
role gets 403. A request naming an organization in the header that the caller is not a member of
gets 403.

**Why.** R02's rule: answer 404 for another user's resource, so ids reveal nothing. A member already
knows the organization exists, so 403 with a reason ("Owners and admins only") is more useful. The
header case is 403 because the client explicitly asked to act as that organization, and a clear
refusal is easier to debug than every route answering 404.

## 17. Testing isolation with the same user in two organizations

**The choice.** `TenantIsolationTests` creates **one** user with two organizations and checks that a
note in one is invisible, unchangeable and undeletable from the other; that titles are per
organization; and, when the options are on, that the cache, jobs and files keep tenants apart. Unit
style tests check that a scope with no organization reads nothing, that a row of another
organization never saves, and that a new row needs an organization.

**Why.** Two users in two organizations prove little: R02's owner check would already keep them
apart. The same user in both is the case only tenant isolation catches. This is the test that would
have failed for the cache key and the janitor before they were fixed.

**Trade-offs.** The existing tests that read straight from the database or a store (job, audit,
cache, file cleanup tests) now name an organization or switch the filter off, which adds a few
`#if (UseTenancy)` lines to them.

## 18. Twelve new migration sets

**The choice.** `.migrations/<db>/{identity,oidc}{,-files}-tenancy`, three databases each, each a
single `InitialCreate`. `scripts/add-migration.sh` generates them.

**Why.** R03 and R06 set the rule: each combination of options that changes the model gets its own
migration set, so a generated project starts with one clean history and no "add column if exists"
tricks. Tenancy changes the notes and files tables and adds three tables, so it multiplies the
`AppDbContext` sets. Tenancy always means sign-in, so there is no `notes-tenancy` set.

**Alternatives.** A separate `TenancyDbContext` like R07's modules. The organization tables could live
there, but the `OrganizationId` columns on notes and files cannot, so the sets would multiply anyway,
and one context lets a single save change both.

**Trade-offs.** Turning tenancy on in an existing project is a hand-written migration: add the
column, backfill every row with an organization (each user's personal one), then make it required.
`ek update` does not do this, because the option did not exist before.

## 19. Catalog: a choice option, a rule and a preset change

**The choice.** `tenancy` is a choice, `none|shared`, placed after `messaging`. A new rule,
`tenancy-needs-accounts`, turns `--auth none` into `identity`, which in turn turns PostgreSQL on.
The `saas-api` preset now has `tenancy: shared`.

**Why.** A choice leaves room for `database` in R10b without renaming the switch, which `ek update`
and every saved spec depend on. The rule follows R07's notifications rule: organizations are made of
users. `saas-api` is exactly the product tenancy is for, and putting it in a preset puts it in CI
with every other option that preset turns on.

**Trade-offs.** CI's acceptance matrix grows by however many pairwise rows `ek matrix` picks. CI now
also updates projects from 0.9.0.

## 20. Package updates by hand

As decided after the Dependabot experiment, packages are bumped in the release, with the snapshots:
AWSSDK.S3 4.1.3.1, Scalar.AspNetCore 2.21.0, WolverineFx 6.67.0 and TemplateVerifier 10.0.404.
The .NET 11 packages (`Microsoft.*` 11.0) stay out: moving to .NET 11 is a release of its own.

## 21. Gotchas worth remembering

- **Fail-closed reads can fail open for deletes.** Any "delete what nothing points to" sweep must
  see every tenant's rows (section 10).
- **Endpoint filters skip non-handler endpoints** such as `MapTus`; use middleware with metadata.
- **A cache key must hold everything the query filtered by.**
- **EF Core named filters**: `IgnoreQueryFilters()` with no names drops soft delete too. Name what you
  switch off.
- **Raw SQL bypasses query filters.** Add the organization condition by hand in a Dapper query.

## Try it

```bash
dotnet new ek-api -n Acme --auth identity --db postgres --tenancy shared
# or: ek new Acme --preset saas-api
```

1. Register and sign in, then `POST /v1/notes`. `GET /v1/organizations` shows your personal one.
2. `POST /v1/organizations {"name":"Acme"}`, then post a note with `X-Organization-Id` set to its id.
   List notes with and without the header and see two different lists.
3. Invite a second account by email, accept the token as that account, and try it as a third account.
4. In a test, open a scope without naming an organization and query `db.Notes`: nothing comes back.

## Further reading

- Microsoft, *Multi-tenancy with EF Core*: https://learn.microsoft.com/ef/core/miscellaneous/multitenancy
- Microsoft, *Global query filters* (named filters in EF Core 10): https://learn.microsoft.com/ef/core/querying/filters
- Azure Architecture Center, *Tenancy models for SaaS*: https://learn.microsoft.com/azure/architecture/guide/multitenant/considerations/tenancy-models
- OWASP, *Multi-tenant security cheat sheet*: https://cheatsheetseries.owasp.org/cheatsheets/Multi_Tenant_Security_Cheat_Sheet.html
