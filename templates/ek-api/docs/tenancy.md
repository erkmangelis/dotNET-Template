# Tenancy

<!--#if (UseTenantDatabases) -->
The API serves many **organizations** (tenants). Every organization people create gets a **database of
its own**; personal organizations share the main database. Every row an organization owns also
carries its `OrganizationId`, and EF Core keeps the other organizations' rows out of every query, in
whichever database it runs. The code is in `src/MyProject.Api/Features/Tenancy`.
<!--#else -->
The API serves many **organizations** (tenants) from one shared database. Every row an organization
owns carries its `OrganizationId`, and EF Core keeps the other organizations' rows out of every query.
The code is in `src/MyProject.Api/Features/Tenancy`.
<!--#endif -->

| Piece | Where | What it does |
| --- | --- | --- |
| Organizations | `Organization.cs` | an organization, its members (`Membership`) and pending `Invitation`s |
| Roles | `OrganizationRoles` | `owner`, `admin`, `member`, inside one organization; separate from the app-wide admin and auditor roles |
| The request's organization | `TenantContext.cs` | `TenantResolution` picks it from the `X-Organization-Id` header, or the caller's personal organization |
| The filter | `AppDbContext` | the `Tenant` query filter on every `ITenantOwned` entity |
| Stamping | `AuditableEntityInterceptor` | fills `OrganizationId` on new rows and refuses rows of another organization |
| Settings | `OrganizationSettings` | each organization's language, time zone and more, as `ITenantContext.Settings` |
<!--#if (UseTenantDatabases) -->
| Databases | `TenantDatabases.cs` | names, creates, migrates and routes to each organization's database |
<!--#endif -->
<!--#if (UseImpersonation) -->
| Support sessions | `Features/Auth/Impersonation.cs` | platform admins act as a user, with a short-lived, audited token |
<!--#endif -->
| Endpoints | `OrganizationEndpoints.cs` | `/v1/organizations`, `/v1/invitations/accept` and `/claim`, `/v1/admin/organizations` |

## Working in an organization

Every user gets a **personal organization** the first time a request needs one, so a single user
never has to create one first. To work in another organization, name it:

```http
<!--#if (UseNotes)-->
GET /v1/notes
<!--#else-->
GET /v1/organizations/current
<!--#endif-->
Authorization: Bearer <token>
X-Organization-Id: 0193c7a8-5b1e-7c4d-9f2a-6e8d1b3c4a5f
```

A caller who is not a member gets 403. A malformed header gets 400. `GET /v1/organizations` lists the
caller's organizations with their role in each, so a client can offer a switcher, and
`GET /v1/organizations/current` answers which one a request works in (with the header or without),
the caller's role there and its language and time zone.

## Members and invitations

| Request | Who may |
| --- | --- |
| `POST /v1/organizations` | anyone signed in; they become its owner |
| `PUT /v1/organizations/{id}` (rename) | owners and admins |
| `GET /v1/organizations/{id}/members` | members |
| `PUT /v1/organizations/{id}/members/{userId}` (change role) | owners and admins; only owners give or take the owner role |
| `DELETE /v1/organizations/{id}/members/{userId}` | owners and admins, or the member themselves to leave |
| `POST /v1/organizations/{id}/invitations` | owners and admins |
| `POST /v1/invitations/accept` | the account whose email the invitation was sent to |
| `POST /v1/invitations/claim` | the same, for every pending invitation to the caller's verified email, with no token |
| `GET /v1/organizations/{id}/settings` | members |
| `PUT /v1/organizations/{id}/settings` | owners and admins |

An organization always keeps one owner: removing or demoting the last one answers 409. An
invitation's token is returned once, and only its SHA-256 hash is stored. It works for 7 days, once,
and only for a signed-in account with the invited email, so a forwarded or leaked token is useless to
anyone else. With `--email smtp` the token is also emailed to the person invited.

The member list gives each member's email and profile display name where the app knows them.
<!--#if (UseOidc) -->
The provider keeps the accounts, so the email is the one the member's invitation went to; someone who
made the organization has none.
<!--#endif -->

`POST /v1/invitations/claim` is for "invite by email, in on first sign-in": a frontend calls it once
after each sign-in, and the caller joins every organization that invited their email. Only a verified
email counts
<!--#if (UseIdentity) -->
(a confirmed account), for claiming and accepting alike.
<!--#else -->
(the token's `email_verified` claim is `true`), for claiming and accepting alike.
<!--#endif -->

People outside an organization get 404 for its organization endpoints, so ids tell them nothing.

### Endpoints for some roles only

Endpoints of your own that only some roles of an organization may use (an owner's report, a
setting of the app's) call `.RequireOrganizationRole(OrganizationRoles.Owner, OrganizationRoles.Admin)`,
or `.RequireOrganizationManager()` for those two. It makes the endpoint organization-scoped like
`RequireOrganization()`, takes the caller's role from the request's organization, and answers 403
to the others. Never check the role by hand in the handler.

## How the data stays apart

- **Queries.** `AppDbContext` adds a named query filter, `Tenant`, to every entity that implements
  `ITenantOwned`. It compares rows with the request's organization; with no organization named it
  matches **nothing**, so code that forgets to name one reads no one's data rather than everyone's.
- **Writes.** On save, a new tenant-owned row gets the current organization. A row of another
  organization, or one moved to another organization, throws instead of saving.
- **Cache.** Cache keys for tenant data include the organization, because the cache sits in front
  of the filter.
- **Jobs.** A job has no request, so its arguments carry the organization id and it calls
<!--#if (UseNotes) -->
  `TenantContext.Enter` before it touches data (see `ImportNotesJob`).
<!--#else -->
  `TenantContext.Enter` before it touches data.
<!--#endif -->
- **Files.** File records are tenant-owned, so another organization's files answer 404 like any row.
- **Idempotency keys** belong to the caller within one organization.
- **Cross-tenant work** (cleanup, purges, platform admin lists) turns the filter off by name,
  `IgnoreQueryFilters([TenantFilter.Name])`, so each place that crosses tenants is easy to find.

`TenantIsolationTests` proves each of these with the same user in two organizations, because owner
checks alone would let that user through.

## Add a tenant-owned feature

1. Implement `ITenantOwned` on the entity. The filter and the stamping apply on their own;
   `Every_tenant_owned_entity_has_the_tenant_filter` fails if one is missed.
2. Start the organization's index columns with `OrganizationId`: every query filters by it.
3. Call `RequireOrganization()` on the endpoints' group.
4. Carry the organization id in job arguments and in cache keys.
5. Add a test like those in `TenantIsolationTests`.

## Settings

Each organization has its own settings, in the `OrganizationSettings` table (one row, made the first
time an owner or admin saves them; until then every setting has its default):

| Setting | Default | What it does |
| --- | --- | --- |
| `language` | the app's (`Localization:DefaultLanguage`) | the language of responses to requests that send no `Accept-Language`; one of `Localization:Languages`. A caller's own `Accept-Language` always wins |
| `timeZone` | UTC | an IANA zone such as `Europe/Istanbul`, for clients and for dates you render for the organization (emails, exports) |
<!--#if (UseImpersonation) -->
| `allowSupportAccess` | `true` | whether a support session may work in the organization (see below) |
<!--#endif -->

`TenantResolution` reads them with the membership, once per request, and hands them to code as
`ITenantContext.Settings`. A job has no request, so it gets the defaults: read them with
`OrganizationDirectory.SettingsAsync` when a job needs them. To add a setting, add it to
`OrganizationSettings`, `TenantSettings` and the settings request and response, then add a migration.

Feature flags can also differ by organization without a setting: the request's organization is the
targeting group `organization:<id>`, so a flag can be on for named organizations only:

```json
"FeatureManagement": {
<!--#if (UseNotes) -->
  "NoteExport": {
<!--#else -->
  "NewCheckout": {
<!--#endif -->
    "EnabledFor": [
      { "Name": "Microsoft.Targeting", "Parameters": { "Audience": { "Groups": [ { "Name": "organization:0193c7a8-5b1e-7c4d-9f2a-6e8d1b3c4a5f", "RolloutPercentage": 100 } ] } } }
    ]
  }
}
```
<!--#if (UseTenantDatabases) -->

## A database per organization

`POST /v1/organizations` makes the new organization's database before the organization itself, and
applies every migration to it. Personal organizations stay in the main database, so a sign-up costs
no database; an organization someone creates, typically a customer, gets its own.

| Database | Holds |
| --- | --- |
| Main (`ConnectionStrings:Default`) | accounts, roles, API keys, organizations, memberships, invitations, settings, support sessions, background jobs, and the data of personal organizations |
<!--#if (UseNotes) -->
| An organization's own | its notes, files, audit history and idempotency records |
<!--#else -->
| An organization's own | its feature data, files, audit history and idempotency records |
<!--#endif -->

<!--#if (UseModuleContexts || UseMarten) -->
**What stays in the main database.** Only `AppDbContext` is routed to an organization's database.
Every other store keeps the rows of every organization in the main database:

<!--#if (UseModuleContexts) -->
- the feature modules' own contexts (`ModuleDatabase.Add`), each on the main connection string:
<!--#if (UseAi) -->
  AI usage and costs,
<!--#endif -->
<!--#if (UseRag) -->
  retrieval chunks, which hold the text of the notes they were cut from,
<!--#endif -->
<!--#if (UseMedia) -->
  media records,
<!--#endif -->
<!--#if (UseBilling) -->
  plans, subscriptions and usage counters,
<!--#endif -->
<!--#if (UseSearch) -->
  the search table,
<!--#endif -->
<!--#if (UseNotifications) -->
  notifications and devices,
<!--#endif -->
<!--#if (UseWebhooks) -->
  webhook subscriptions and deliveries,
<!--#endif -->
<!--#if (UseTimeseries) -->
  readings,
<!--#endif -->
  and their outboxes;
<!--#endif -->
<!--#if (UseMarten) -->
- Marten's documents, conjoined: one table per document type with a tenant column.
<!--#endif -->

The rows still carry their organization and every query filters by it, so no organization sees
another's, and erasing an organization removes them through each feature's `IOrganizationData`. But
the promise "your data has a database of its own" covers the table above only. Say exactly this to a
customer whose security review asks; routing the modules per organization is not built yet.

<!--#endif -->
**Connections.** Each database gets a connection pool of its own in every instance of the app, so
the number of open connections grows with the number of organizations in use, not with the load.
<!--#if (UsePostgres) -->
Mind the server's `max_connections`: put PgBouncer in front, or cap each pool with
`Maximum Pool Size` in `ConnectionStrings:Tenants` (Npgsql's default is 100 per database).
<!--#elif (UseSqlServer) -->
Mind the server's connection limit: cap each pool with `Max Pool Size` in `ConnectionStrings:Tenants`
(the default is 100 per database).
<!--#endif -->

Each organization's database has every migration the main one has, so a new tenant-owned table
needs nothing special; the tables it does not use just stay empty. It is named after the main
database and the organization's id (`<main database>_<id without dashes>`).
<!--#if (UseSqlite) -->
Each one is a file next to the main database file, or in the folder of `ConnectionStrings:Tenants`
when you set it.
<!--#else -->
It lives on the server of `ConnectionStrings:Tenants` when you set it, or else of the main database.
The database user needs the right to create databases.
<!--#endif -->

**Routing.** No code picks a database. `TenantConnectionInterceptor` sends each `AppDbContext`
connection to the database of the organization its scope works for: until `TenantContext.Enter`
runs, that is the main database, where the organization, its membership and its settings are looked
up; from then on it is the organization's. A request names its organization in `TenantResolution`
and a job calls `TenantContext.Enter`, exactly as with one shared database. So read what lives in the
main database before entering an organization, or in a scope of its own. A query that names a main-database table
(organizations, memberships, settings, accounts) after `TenantContext.Enter` throws an
`InvalidOperationException` that says so (`MainDatabaseGuard` in `TenantDatabases.cs`), because the
organization's database has the same tables, empty, and would quietly answer nothing.

**Migrations.** With `Database:MigrateOnStartup` on, the app migrates the main database and then
every organization's. In production, where the migration bundle runs instead, run it on the main
database, then call `POST /v1/admin/organizations/databases/migrate` (permission
`organizations.databases.manage`). `GET /v1/admin/organizations/databases` lists every
organization's database with its applied and pending migrations. Migrations run one database after
another; with hundreds of organizations, move this to a deployment job. Migrating never makes a
database that is gone: an organization's database is made before its row and dropped before the row
is removed, so a listed organization without one is being erased. Before 1.6.0, an instance that
started while another erased an organization could bring back its database, empty.

<!--#if (UseNotes) -->
**Work across organizations.** The note purge and file cleanup run once per database through
`TenantDatabases.ForEachDatabaseAsync`, and the orphan sweep only deletes an object no database has a
record of. `GET /v1/admin/notes` lists one database's notes: the main one, or with `organizationId`,
that organization's.
<!--#else -->
**Work across organizations.** Cleanup jobs (the file cleanup, for one) run once per database
through `TenantDatabases.ForEachDatabaseAsync`, and the orphan sweep only deletes an object no
database has a record of. An admin list over tenant data reads one database: the main one, or with
`organizationId`, that organization's.
<!--#endif --> The audit history of an organization with its own database is in that database.

**Backups.** Each database is backed up and restored on its own: that is the point of the model.
`scripts/backup.sh` covers the main database; add one line per organization's database, or back up
the whole server.
<!--#endif -->
<!--#if (UseImpersonation) -->

## Support sessions

A platform admin (permission `users.impersonate`) can work as a user to see what they see:

```http
POST /v1/admin/impersonation
Authorization: Bearer <admin token>

{ "userId": "<the user's id>", "reason": "Ticket 4711", "minutes": 30 }
```

The answer holds a bearer token for the user, valid for the minutes asked (at most 60) and never
refreshable. It carries the user's own roles and two extra claims, `impersonator` and
`impersonation_session`. Then:

- **Ended at once.** `DELETE /v1/admin/impersonation/{sessionId}` ends a session; every request made
  with its token is checked against the session, so the next one gets 401. Expired sessions too.
- **Audited.** The session is stored with its reason (`GET /v1/admin/impersonation`, for auditors
  too), and every change made with the token records the user as the actor and the admin as
  `impersonatorId` in the audit history.
- **No credentials.** A session cannot use `/v1/auth` (passwords, MFA, passkeys, linked logins), make
  API keys, accept invitations, change an organization's settings or start another session: those
  answer 403. Mark your own endpoints that change credentials or contact channels with
  `.NotWhileImpersonating()`.
- **No staff.** Users with a platform role (admin, auditor) cannot be impersonated.
- **The organization decides.** An organization whose owners turned `allowSupportAccess` off answers
  403 to support sessions.
<!--#endif -->
<!--#if (UseOidc) -->

## Support sessions

Accounts live in your OpenID Connect provider, so acting as a user is the provider's job: Keycloak
and Entra ID both offer impersonation or token exchange with an `act` claim. This API has no
support session endpoints of its own.
<!--#endif -->

<!--#if (UseBilling) -->
## Plans and billing

Each organization is on a plan, which decides its features and limits; see [billing.md](billing.md).
The plan lives in the main database whatever the tenancy, because it is about the organization,
not its data.

<!--#endif -->
## Running organizations

Owners and admins read their organization's audit history, owners export or delete it, and platform
admins suspend organizations or ask for their deletion, which a second admin approves. All of it is
in [compliance.md](compliance.md).
