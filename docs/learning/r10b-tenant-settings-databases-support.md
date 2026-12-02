# R10b, Tenant settings, a database per organization and support sessions (0.11.0): why tenants get their own knobs, their own databases and a safe way in for support

R10a made the template serve many organizations from one shared database, with a query filter that
keeps each organization's rows apart. That is the right start for most products. Three things are
missing before a SaaS product can sell to real companies:

- **Settings per organization.** One customer works in Turkish, another in English. One wants
  support to be able to look at their data, another does not.
- **A database per organization**, for the customer who pays for it, or whose regulator asks for it:
  their own backups, their own restore, data that can be moved or deleted as one piece.
- **Support access.** "It doesn't work for me" is answered fastest by seeing what the user sees. The
  unsafe way is asking for their password; the safe way is a short, audited session that says who
  is really behind it.

This release, 0.11.0, the second of R10's four parts, adds:

- **Organization settings**: language, time zone and support access, read once per request and
  handed to code as `ITenantContext.Settings`. Feature flags can also target organizations.
- `--tenancy database`: every organization people create gets a **database of its own**, created and
  migrated by the app; personal organizations share the main database. No code picks a database.
- **Support sessions** (with Identity): a platform admin gets a short-lived, non-refreshable token for
  a user, which can be ended at once, cannot touch credentials, and stamps the admin's id on every
  change it makes.

One idea runs through the release, the same as R10a's: **the safe path must be the default path**.
Code should not have to remember which database to open, a support token should not be able to
become a normal one, and an organization should not have to opt out of something it never agreed to.

## Contents

1. [Settings as a typed row, not a key-value bag](#1-settings-as-a-typed-row-not-a-key-value-bag)
2. [Settings are read with the membership, once per request](#2-settings-are-read-with-the-membership-once-per-request)
3. [The organization's language yields to the caller's](#3-the-organizations-language-yields-to-the-callers)
4. [IANA time zones only](#4-iana-time-zones-only)
5. [Feature flags by organization: a targeting group, not a setting](#5-feature-flags-by-organization-a-targeting-group-not-a-setting)
6. [Database per tenant as a choice of the same option](#6-database-per-tenant-as-a-choice-of-the-same-option)
7. [Hybrid: personal organizations stay shared](#7-hybrid-personal-organizations-stay-shared)
8. [One schema everywhere: the same migrations for every database](#8-one-schema-everywhere-the-same-migrations-for-every-database)
9. [Routing with a connection interceptor](#9-routing-with-a-connection-interceptor)
10. [Main database first, organization's database after Enter](#10-main-database-first-organizations-database-after-enter)
11. [Provisioning: database first, organization second](#11-provisioning-database-first-organization-second)
12. [Migrating many databases](#12-migrating-many-databases)
13. [Work across databases](#13-work-across-databases)
14. [Not with messaging, for now](#14-not-with-messaging-for-now)
15. [Support sessions: a token we mint, not a sign-in](#15-support-sessions-a-token-we-mint-not-a-sign-in)
16. [Every request checks the session](#16-every-request-checks-the-session)
17. [What a support session may not do](#17-what-a-support-session-may-not-do)
18. [The audit names both people](#18-the-audit-names-both-people)
19. [The organization can say no](#19-the-organization-can-say-no)
20. [One migration on top of R10a's](#20-one-migration-on-top-of-r10as)
21. [Catalog, tests and CI](#21-catalog-tests-and-ci)
22. [Gotchas worth remembering](#22-gotchas-worth-remembering)

---

## 1. Settings as a typed row, not a key-value bag

**The choice.** `OrganizationSettings` is an entity with one column per setting (`Language`,
`TimeZone`, `AllowSupportAccess`), keyed by the organization's id. No row means every default.

```csharp
// templates/ek-api/src/MyProject.Api/Features/Tenancy/Organization.cs
internal sealed class OrganizationSettings : IAudited
{
    public Guid OrganizationId { get; init; }
    public string? Language { get; set; }
    public string? TimeZone { get; set; }
    public bool AllowSupportAccess { get; set; } = true;
}
```

**Why.** Each setting has a type, a length and a rule. Columns let the database and EF Core enforce
the first two, and the request record enforces the third. `IAudited` puts every change in the audit
history for free. A setting is code: something reads it and does something, so adding one is a code
change anyway, with a migration next to it.

**Alternatives.**

| Option | Good | Bad |
| --- | --- | --- |
| **Typed columns** | types, lengths, defaults in one place; audited per field | a migration per new setting |
| Key-value table (`OrganizationId, Key, Value`) | add settings without a migration | every value is a string; validation and defaults live in code anyway; harder to query |
| JSON column | flexible, one column | provider differences (SQLite), partial updates are awkward, audit shows one big blob |
| Columns on `Organization` | one fewer table | the organization row changes for every setting tweak; settings and identity mixed |

**Trade-offs.** A new setting costs a migration. That is cheap with `scripts/add-migration.sh`, and it
makes a setting visible in review.

## 2. Settings are read with the membership, once per request

**The choice.** `TenantResolution` reads the settings right after it checks membership, and passes
them to `TenantContext.Enter`. Code reads `ITenantContext.Settings`.

**Why.** The middleware already makes one database round trip for the membership; one more small
primary-key read keeps settings consistent for the whole request, and no endpoint has to look them
up. It also has to happen **before** `Enter` for `--tenancy database` (section 10), because settings
live in the main database.

**Alternatives.** A cached lookup (HybridCache) on demand. Faster under load, but settings would be
stale for up to the cache's lifetime, and `allowSupportAccess` is a security decision that should
take effect at once. Add a cache when a profile says the read matters.

**Trade-offs.** Jobs have no request, so they see the defaults unless they read the settings
themselves (`OrganizationDirectory.SettingsAsync`). That is documented in `docs/tenancy.md`.

## 3. The organization's language yields to the caller's

**The choice.** When a request sends no `Accept-Language`, responses use the organization's language.
A caller's own header always wins.

```csharp
// templates/ek-api/src/MyProject.Api/Features/Tenancy/TenantContext.cs
if (settings.Language is not { } language || context.Request.Headers.ContainsKey(HeaderNames.AcceptLanguage))
{
    return;
}

CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
context.Response.Headers.ContentLanguage = language;
```

**Why.** The person reading the response knows best what they can read; the organization's choice is
a better default than the app's. Only the UI culture changes, as in R08: formatting stays invariant.

**Alternatives.** A custom `RequestCultureProvider`. Request localization runs before authentication
and tenant resolution, so a provider would have to resolve the tenant itself. Setting the culture
after resolution is simpler and runs only for organization endpoints.

**Trade-offs.** Errors written before tenant resolution (401, 403 from authorization) use the app's
default language. Those answers do not depend on the organization anyway.

## 4. IANA time zones only

**The choice.** `timeZone` must be an IANA id such as `Europe/Istanbul`, checked with
`TimeZoneInfo.TryFindSystemTimeZoneById` and `HasIanaId`.

**Why.** Clients in every language understand IANA ids; Windows ids (`Turkey Standard Time`) mean
nothing to a browser or a phone. Since .NET 6, `TimeZoneInfo` accepts IANA ids on every OS.

**Trade-offs.** On Windows, `TryFindSystemTimeZoneById` also accepts Windows ids, which is why the
check adds `HasIanaId`. The test includes a Windows id to keep that honest.

## 5. Feature flags by organization: a targeting group, not a setting

**The choice.** The targeting context's groups now include `organization:<id>`, so configuration can
turn a flag on for named organizations. No database table of per-tenant flags.

**Why.** Microsoft.FeatureManagement (R08) already does gradual rollout by user and group. Adding the
organization as a group costs three lines and covers the common case: "turn the beta on for these
three customers". It is operations' decision, made in configuration, like every other flag.

**Alternatives.** A per-organization flag table with an admin UI: self-service toggles for customers.
That is closer to *entitlements*, which arrive with plans in R10c.

## 6. Database per tenant as a choice of the same option

**The choice.** `--tenancy none|shared|database`. `database` is `shared` plus a database for each
organization people create.

**Why.** R10a made `--tenancy` a choice for exactly this. Everything about organizations (members,
invitations, settings, the filter, the stamp) is the same in both; only *where the rows live*
changes. One option keeps `ek update` and every saved spec working.

**Alternatives.** A separate `--tenant-databases` switch. Its only valid value with `--tenancy none`
would be off, which is what a choice expresses without a rule.

## 7. Hybrid: personal organizations stay shared

**The choice.** Organizations created through `POST /v1/organizations` get their own database. The
personal organization made for every user stays in the main database.

**Why.** A database per sign-up is the classic way database-per-tenant goes wrong: thousands of empty
databases from people who tried the product once. The organizations someone deliberately creates
are the customers worth isolating. This is the "hybrid" or "tiered" model the Azure SaaS guidance
describes: shared for the many small tenants, dedicated for the few that need it.

**Alternatives.**

| Option | Good | Bad |
| --- | --- | --- |
| **Created organizations dedicated, personal shared** | no database per sign-up; customers isolated | two places data can be |
| Every organization dedicated | one rule | a database per sign-up |
| Dedicated on request (an admin moves a tenant) | pay for isolation only where sold | needs a data move tool; a later release |

**Trade-offs.** Code must not assume all data is in one database. That is why the filter stays on in
every database, and why cross-tenant work runs per database (section 13).

## 8. One schema everywhere: the same migrations for every database

**The choice.** Every organization's database is migrated with the app's own `AppDbContext`
migrations. The tables it does not use (accounts, organizations) stay empty there.

**Why.** One model, one migration history, one `scripts/add-migration.sh`. A new tenant-owned entity
needs nothing special. A separate "tenant context" with only the tenant tables would mean two model
snapshots, two migration folders per database provider and per option set, and a split of
`AppDbContext` that every architecture (compact, layered, modular) would feel.

**Alternatives.** Split `CatalogDbContext` and `TenantDbContext`. Cleaner in theory and it would make
reading accounts from a tenant database impossible rather than merely empty. It would double the
migration sets (already 12 for tenancy) and break the single `INotesDbContext` port from R09.

**Trade-offs.** A query for accounts in a scope that has entered an organization with its own
database finds empty tables instead of failing. Section 10 is the rule that prevents it, and the
tests cover the paths the template ships.

## 9. Routing with a connection interceptor

**The choice.** `TenantConnectionInterceptor`, an EF Core `DbConnectionInterceptor`, points each
`AppDbContext` connection at the right database **as the connection opens**.

```csharp
// templates/ek-api/src/MyProject.Api/Features/Tenancy/TenantDatabases.cs
public override async ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
{
    if (eventData.Context is AppDbContext { Tenant: var tenant } context)
    {
        Route(context, tenant.Database ?? (tenant.OrganizationId is { } organizationId ? await databases.ForOrganizationAsync(organizationId, cancellationToken) : null));
    }

    return result;
}
```

**Why.** It is the same idea as R10a's filter: isolation must not depend on remembering. Every
request and job already names its organization with `TenantContext.Enter`; routing follows from that
alone. A job written for one shared database works unchanged with a database per organization. The
organization's database name is looked up once per process and cached, because it never changes.

**Alternatives.**

| Option | Why not |
| --- | --- |
| Pick the connection string when the context is created | the scope's context is often created before the organization is known (authentication, API keys), and would stay on the main database |
| `IDbContextFactory` with a tenant parameter | every store and endpoint would ask for a factory instead of the context; easy to forget |
| A library such as Finbuckle.MultiTenant | solid, but it brings its own tenant model and resolution, and R10a already has both; a library for 150 lines is not worth the dependency |

**Trade-offs.** One cached lookup per organization per process, and a string comparison per
connection open.

## 10. Main database first, organization's database after Enter

**The choice.** A scope's context talks to the main database until the organization is named, and to
that organization's database from then on. `TenantResolution` reads the membership and the settings
**before** it calls `Enter`; the impersonation check also runs before it.

**Why.** Deciding *which* organization (and whether the caller may use it) needs the main database,
and everything after is the organization's work. A scope works for one organization, which R10a
already enforced; this adds "and one database".

**Trade-offs.** The rule is a convention for reads of main-database data *after* entering. `AGENTS.md`
states it, and work that serves every organization uses `ForEachDatabaseAsync` instead.

## 11. Provisioning: database first, organization second

**The choice.** `POST /v1/organizations` creates and migrates the database, then saves the
organization that points to it.

**Why.** If the save fails, the leftover is an empty database no organization points to: harmless, and
easy to find. The other order would leave an organization whose database does not exist, which
fails every request. EF Core's `MigrateAsync` creates the database when it is missing on all three
providers, so provisioning is one call.

**Alternatives.** A background provisioning job with a `Provisioning`/`Ready` state: needed when
creating a database takes minutes (managed cloud databases). Here it takes a second or two, so a
synchronous call is simpler and the client gets a usable organization immediately.

**Trade-offs.** Creating an organization is slower (one database creation plus migrations). The
database user needs permission to create databases; the guide says so.

## 12. Migrating many databases

**The choice.** With `Database:MigrateOnStartup`, the app migrates the main database and then every
organization's. Production uses the migration bundle for the main database and then calls
`POST /v1/admin/organizations/databases/migrate`. `GET /v1/admin/organizations/databases` shows each
database's applied and pending migrations.

**Why.** The bundle takes one connection string; looping it over databases needs the list of
databases, which lives in the main database. The app already knows how to read that list and migrate
each one, and reporting per database turns "did every tenant migrate?" into a GET.

**Alternatives.** A deployment script that queries the main database and runs the bundle per
database: better for hundreds of tenants and long migrations. The guide points to it.

**Trade-offs.** Databases migrate one after another; one that fails is logged and reported, and does
not stop the rest.

## 13. Work across databases

**The choice.** `TenantDatabases.ForEachDatabaseAsync` runs work once per database (main first), each
in its own scope whose context is pointed there. The note purge and file cleanup use it. The orphan
sweep asks **every** database before deleting an object.

**Why.** R10a learned that "delete what nothing points to" must see every tenant's rows, or it
deletes every tenant's files. With several databases the same rule means asking every database.
`FileCleanupTests` uploads a file into an organization with its own database and runs the sweep.

**Trade-offs.** Cleanup cost grows with the number of databases. The platform-admin note list shows
one database at a time (`organizationId` picks it), because paging across many databases means
reading all of them for every page.

## 14. Not with messaging, for now

**The choice.** A catalog rule, `tenant-databases-without-messaging`: `--tenancy database` needs
`--messaging none`.

**Why.** Wolverine's transactional outbox keeps its envelopes in the same database and transaction as
the change. With a database per organization, each one would need Wolverine's tables and a durability
agent polling it. Wolverine has multi-tenancy support for this, but wiring and testing it properly is
its own piece of work. A rule with a reason is honest; a combination that half works is not.

**Trade-offs.** Products that need both wait for a later release, or use `shared`.

## 15. Support sessions: a token we mint, not a sign-in

**The choice.** `POST /v1/admin/impersonation` builds the user's principal, adds two claims
(`impersonator`, `impersonation_session`) and protects it with Identity's own bearer-token protector,
with the session's expiry and **no refresh token**.

```csharp
// templates/ek-api/src/MyProject.Api/Features/Auth/Impersonation.cs
var principal = await signIn.CreateUserPrincipalAsync(user);
identity.AddClaim(new Claim(ImpersonatorClaim, adminId));
identity.AddClaim(new Claim(SessionClaim, session.Id.ToString()));
var ticket = new AuthenticationTicket(principal, new AuthenticationProperties { ExpiresUtc = session.ExpiresAt }, $"{IdentityConstants.BearerScheme}:AccessToken");
var token = bearer.Get(IdentityConstants.BearerScheme).BearerTokenProtector.Protect(ticket);
```

**Why.** Identity's normal sign-in issues a refresh token too, and its `/refresh` endpoint builds a
fresh principal from the user, **dropping the impersonation claims**. A support token refreshed once
would become an ordinary, unmarked session of the user's for 14 days. Minting the access token
ourselves gives it the session's lifetime and nothing to refresh. The existing bearer handler
validates it like any other token.

**Alternatives.**

| Option | Why not |
| --- | --- |
| Sign in normally and block `/refresh` for marked tokens | works, but one forgotten path turns support into the user |
| A second bearer scheme for support | the default policy scheme would need to try both; every policy with explicit schemes would need it too |
| An `X-Impersonate` header on the admin's own token | every endpoint would run with two identities; ownership checks would need to know which one counts |
| RFC 8693 token exchange with an `act` claim | the right answer with an OpenID Connect provider, which is why `--auth oidc` points to the provider instead |

**Trade-offs.** The token is opaque like other Identity bearer tokens; clients cannot read its expiry,
so the response includes `expiresIn` and `expiresAt`.

## 16. Every request checks the session

**The choice.** `UseImpersonationChecks`, right after authorization, looks up the session for every
request whose principal carries `impersonation_session`. Ended or expired: 401.

**Why.** "End it now" must mean now. A bearer token cannot be revoked by itself, so its session row is
the switch. Only support requests pay the lookup.

**Why after authorization.** Policies with more than one scheme (the user-or-key policies from R02)
authenticate again and replace the principal. A check before authorization would be undone by them.

## 17. What a support session may not do

**The choice.** Endpoints marked `.NotWhileImpersonating()` answer 403 to support sessions: all of
`/v1/auth` (password, MFA, passkeys, linked logins), API keys, accepting invitations, changing
organization settings and starting another session. Users with a platform role cannot be
impersonated at all.

**Why.** A support session is for **seeing and fixing data**, not for **taking over an account**. Each
blocked endpoint is a way to outlive the session (an API key, a new password, a linked login) or to
widen it (granting support access, joining an organization, chaining into an admin). Refusing staff
targets stops one admin from becoming another.

**Trade-offs.** It is an allow-by-default list: a new endpoint that changes credentials must be marked
by hand. `AGENTS.md` says so, and the tests show the pattern.

## 18. The audit names both people

**The choice.** `AuditEntry` gets `ImpersonatorId`. Changes made in a support session record the user
as `ActorId` and the admin as `ImpersonatorId`; the session itself, with its reason, is an audited
row too, listed at `GET /v1/admin/impersonation`.

**Why.** "Who changed this?" has two true answers during support: whose account, and which person.
Losing either is a compliance problem: the user did not do it, and the admin must be accountable.

## 19. The organization can say no

**The choice.** The `allowSupportAccess` setting, default on. When an organization's owners turn it
off, support sessions get 403 in that organization.

**Why.** The customer owns the data. Many contracts require customer consent for vendor access; a
setting gives the customer the switch without a support ticket. A support session cannot change it
(section 17).

**Alternatives.** Default off, with consent per request. Safer, but it makes support slow for every
small customer. On by default, off by choice, is what most SaaS products ship.

## 20. One migration on top of R10a's

**The choice.** `TenantSettingsAndSupport`, added to the twelve tenancy migration sets: the
`OrganizationSettings` table and `Organizations.DatabaseName` everywhere, plus the
`ImpersonationSessions` table and `AuditEntries.ImpersonatorId` where Identity is on.

**Why.** Projects made from 0.10.0 already applied R10a's `InitialCreate`; `ek update` must bring them
forward with a migration, never by rewriting a merged one. `DatabaseName` exists in `shared` too
(always null), so `shared` and `database` share one migration set and a project can switch later.

## 21. Catalog, tests and CI

- The catalog's `tenancy` option gains `database`; `tenancy-needs-accounts` covers it; the new
  messaging rule is section 14.
- Integration tests: `OrganizationSettingsTests` (defaults, roles, validation, language),
  `TenantDatabaseTests` (own database, personal stays main, isolation, admin status, purge across
  databases), `ImpersonationTests` (audit, blocked endpoints, ending, staff, consent), and a file
  cleanup test across databases. They ran on PostgreSQL, SQL Server and SQLite before release.
- Snapshot tests add three `tenancy-database` scenarios; acceptance checks that database and support
  code is gone when the options are off.
- Package update by hand: tusdotnet 2.13.0. Everything else was current within its major version.

## 22. Gotchas worth remembering

- **Refresh tokens rebuild the principal.** Any claim you add at sign-in disappears on `/refresh`.
  Never mark a session only with claims on a refreshable token.
- **Multi-scheme policies re-authenticate.** Checks that replace `HttpContext.User` before
  authorization can be undone; check after it.
- **An interceptor that opens a connection must not route itself.** The database lookup runs in a
  scope of its own, with no organization, so it reads the main database.
- **Template conditions:** `A && (B || C)` still evaluates wrong; `UseImpersonation` is written as
  `tenancy != "none" && auth != "oidc"`.
- **SQLite tests** put every database in one temporary folder, so the run deletes them together.

## Try it

```bash
dotnet new ek-api -n Acme --auth identity --db postgres --tenancy database
```

1. Register, sign in, `POST /v1/organizations {"name":"Acme"}`. Look at the server: a new database
   named after the main one and the organization's id.
2. Post a note with `X-Organization-Id` set to the new organization. It is in the new database, not
   the main one; a note without the header lands in the main one.
3. `PUT /v1/organizations/{id}/settings {"language":"tr"}`, then call an endpoint in that organization
   without `Accept-Language`: `Content-Language: tr`.
4. As an admin, `POST /v1/admin/impersonation` for your test user, use the token, then `DELETE` the
   session and use it again: 401. Read `/v1/admin/audit` for the note you made: `impersonatorId`.

## Further reading

- Azure Architecture Center, *Tenancy models for SaaS* (hybrid and tiered models): https://learn.microsoft.com/azure/architecture/guide/multitenant/considerations/tenancy-models
- Microsoft, *Multi-tenancy with EF Core* (database per tenant): https://learn.microsoft.com/ef/core/miscellaneous/multitenancy
- Microsoft, *EF Core interceptors*: https://learn.microsoft.com/ef/core/logging-events-diagnostics/interceptors
- RFC 8693, *OAuth 2.0 Token Exchange* (the `act` claim): https://www.rfc-editor.org/rfc/rfc8693
- OWASP, *Multi-tenant security cheat sheet*: https://cheatsheetseries.owasp.org/cheatsheets/Multi_Tenant_Security_Cheat_Sheet.html
