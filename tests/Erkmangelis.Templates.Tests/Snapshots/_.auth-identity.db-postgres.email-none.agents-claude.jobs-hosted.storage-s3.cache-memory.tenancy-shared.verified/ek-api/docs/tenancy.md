# Tenancy

The API serves many **organizations** (tenants) from one shared database. Every row an organization
owns carries its `OrganizationId`, and EF Core keeps the other organizations' rows out of every query.
The code is in `src/Acme.Notes.Api/Features/Tenancy`.

| Piece | Where | What it does |
| --- | --- | --- |
| Organizations | `Organization.cs` | an organization, its members (`Membership`) and pending `Invitation`s |
| Roles | `OrganizationRoles` | `owner`, `admin`, `member`, inside one organization; separate from the app-wide admin and auditor roles |
| The request's organization | `TenantContext.cs` | `TenantResolution` picks it from the `X-Organization-Id` header, or the caller's personal organization |
| The filter | `AppDbContext` | the `Tenant` query filter on every `ITenantOwned` entity |
| Stamping | `AuditableEntityInterceptor` | fills `OrganizationId` on new rows and refuses rows of another organization |
| Endpoints | `OrganizationEndpoints.cs` | `/v1/organizations`, `/v1/invitations/accept`, `/v1/admin/organizations` |

## Working in an organization

Every user gets a **personal organization** the first time a request needs one, so a single user
never has to create one first. To work in another organization, name it:

```http
GET /v1/notes
Authorization: Bearer <token>
X-Organization-Id: 00000000-0000-0000-0000-000000000000
```

A caller who is not a member gets 403. A malformed header gets 400. `GET /v1/organizations` lists the
caller's organizations with their role in each, so a client can offer a switcher.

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

An organization always keeps one owner: removing or demoting the last one answers 409. An
invitation's token is returned once, and only its SHA-256 hash is stored. It works for 7 days, once,
and only for a signed-in account with the invited email, so a forwarded or leaked token is useless to
anyone else. With `--email smtp` the token is also emailed to the person invited.

People outside an organization get 404 for its organization endpoints, so ids tell them nothing.

## How the data stays apart

- **Queries.** `AppDbContext` adds a named query filter, `Tenant`, to every entity that implements
  `ITenantOwned`. It compares rows with the request's organization; with no organization named it
  matches **nothing**, so code that forgets to name one reads no one's data rather than everyone's.
- **Writes.** On save, a new tenant-owned row gets the current organization. A row of another
  organization, or one moved to another organization, throws instead of saving.
- **Cache.** Note cache keys include the organization, because the cache sits in front of the filter.
- **Jobs.** A job has no request, so its arguments carry the organization id and it calls
  `TenantContext.Enter` before it touches data (see `ImportNotesJob`).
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

## Not here yet

One shared database suits most products. A database per organization, per-tenant settings, support
impersonation, billing and plans come in later template versions.
