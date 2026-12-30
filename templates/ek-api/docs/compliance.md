# Running organizations: audit, export, deletion and approvals

What a SaaS needs once real customers use it: owners can see what happened in their organization,
take their data with them and delete it; every user can do the same with their own account; and
platform staff can step in without being able to do anything drastic alone. The code is in
`src/MyProject.Api/Features/Compliance`, `src/MyProject.Api/Features/Approvals` and
`src/MyProject.Api/Features/Tenancy/TenantAdminEndpoints.cs`.

The template gives you the machinery. The policy (how long a grace period is, how long history is
kept, who must approve what) is yours: check what the laws you answer to (GDPR, KVKK) and your
contracts require, and set it in configuration.

## An organization's history

Every audit entry records the organization its record belongs to. Owners and admins read their
organization's history, newest first:

```http
GET /v1/organizations/{id}/audit?from=2026-01-01T00:00:00Z&to=2026-02-01T00:00:00Z&page=1&pageSize=50
```

It has renames, settings and member changes as well as the organization's data, with who made each
change and, in a support session, the admin behind it. Members get 403, everyone else 404. Platform
admins with `audit.read` read any organization's at `GET /v1/admin/organizations/{id}/audit`.
<!--#if (UseTenantDatabases) -->

With a database per organization, changes to the organization itself are in the main database and
changes to its data in its own, so each page is read from both and merged. That is why paging stops
at 10,000 entries deep: narrow with `from` and `to` to read further back.
<!--#else -->

Paging stops at 10,000 entries deep, because each page reads the ones before it; narrow with `from`
and `to` to read further back.
<!--#endif -->

## Suspending an organization

Platform admins with `organizations.manage` suspend an organization, with a reason its members read:

```http
PUT /v1/admin/organizations/{id}/suspension
{ "reason": "Unpaid invoices" }
```

While it is suspended its data endpoints (everything that works in an organization) answer 403. Its
members still see it (`suspended: true`), its owners can still export it, and nothing is deleted.
`DELETE /v1/admin/organizations/{id}/suspension` lifts it. `GET /v1/admin/organizations/{id}` shows
an organization's state and members.

## Exporting data

Owners download everything their organization holds as one ZIP archive:

```http
GET /v1/organizations/{id}/export
```

| Entry | What |
|---|---|
| `organization.json` | The organization, its settings, members and invitations (never invitation tokens) |
| `data/<Entity>.json` | Every row of every tenant-owned table, such as `data/Note.json` |
<!--#if (UseStorage) -->
| `files/<id>` | The content of every available file; `data/StoredFile.json` has its name and type |
<!--#endif -->
<!--#if (UseBilling) -->
| `billing.json` | The subscription and monthly usage |
<!--#endif -->
| `audit.json` | The organization's whole history, oldest first |

Every user downloads what they hold with `GET /v1/me/export`: `account.json` (account, profile,
organizations, API keys without their secrets) and, for each organization, the rows they own, such as
`organizations/<id>/Note.json`.
<!--#if (UseNotifications) -->
`notifications.json` has their notifications, preferences and devices (without push tokens).
<!--#endif -->
The rest of an organization's data belongs to the organization, not to them.

The archive is written while it is read, so a large export never sits in memory. A new tenant-owned
table goes into the export by itself. Data kept anywhere else (object storage, another database
context, rows keyed by user id) joins by implementing `IOrganizationData` or `IAccountData` and
registering it in `AddCompliance`.
<!--#if (UseImpersonation) -->

Support sessions cannot export or delete anything.
<!--#endif -->

## Deleting an organization

An owner asks for the deletion; nothing is erased yet:

```http
DELETE /v1/organizations/{id}
202 Accepted
{ "scheduledFor": "2026-03-01T10:00:00+00:00" }
```

For `Compliance:DeletionGraceDays` (30 by default) the organization's data endpoints answer 409, its
members see `deletionScheduledFor`, and an owner can cancel with
`DELETE /v1/organizations/{id}/deletion`. A personal organization is deleted with its account, never
on its own.
<!--#if (UseBilling) -->
An organization a payment provider still bills cannot be deleted: its owners cancel the
subscription first (cancelling at the period's end is enough).
<!--#endif -->

Once the time is up, the cleanup run erases it: every feature's data, every row of every tenant-owned
table (soft-deleted rows too), its history, settings, members and invitations, and the organization.
<!--#if (UseTenantDatabases) -->
An organization with a database of its own has that database dropped.
<!--#endif -->
What remains is one audit entry saying the organization was deleted, with no values.

The tenant-owned tables are emptied in one transaction, in foreign-key order: a table that points
at another tenant-owned table goes first, whatever the key's delete behaviour (EF Core makes an
optional relationship `NoAction`, which refuses the other table's delete). A failure rolls the
tables back, is logged, and the next run starts again. A cycle of required keys between two tables
cannot be emptied one table at a time: make one of the keys `Cascade` or `SetNull`.
`ErasureOrderTests` shows the order. Before 1.6.0 the tables went in name order, one statement at a
time, so a key between them could stop the erase for good.

## Deleting an account

Every user can ask for their account to be deleted with `DELETE /v1/me`. It waits for the same grace
period; `GET /v1/me/deletion` shows when it happens and `DELETE /v1/me/deletion` cancels it.
<!--#if (UseIdentity) -->
Asking signs out the account's other sessions; signing in again still works until it is erased, so
its owner can cancel.
<!--#endif -->

It is refused (409, with the organizations listed) while the user is the only owner of an
organization other people use: they make someone else an owner first. When the time is up, the
cleanup run erases the account's personal organization and organizations where it is the only
member, its profile, API keys and memberships,
<!--#if (UseNotifications) -->
its notifications,
<!--#endif -->
<!--#if (UseIdentity) -->
and the account itself.
<!--#else -->
and what this API knows about it. The account itself lives at your OpenID Connect provider: delete
it there too.
<!--#endif -->
If someone joined an organization it was the only owner of during the grace period, the
longest-standing admin, or else member, becomes its owner.

What stays is pseudonymous: audit entries keep the user id of who made each change, and notes the
user wrote in an organization others use stay with that organization. Change `DataDeletion` if your
policy says otherwise.

## Approvals

Some admin actions should not rest on one person. A platform admin asks to delete an organization:

```http
POST /v1/admin/organizations/{id}/deletion
{ "reason": "Fraud report 42" }
202 Accepted
{ "id": "…", "action": "organization.delete", "status": "Pending", … }
```

Another admin with `approvals.decide` approves (`POST /v1/admin/approvals/{id}/approve`) or rejects
(`…/reject`) it, with an optional note. Nobody decides their own request; of two admins deciding at
once, only the first counts; a request nobody decides expires after `Compliance:ApprovalLifetimeDays`.
Approving the deletion schedules it with the same grace period an owner's would have.
`GET /v1/admin/approvals?status=pending` lists what is waiting.

To make another action need approval, implement `IApprovalAction`: a stable `Name`, a `CheckAsync`
that says why the action cannot happen now, and an `ApplyAsync` that makes the change without saving
(it is saved together with the decision). Register it with
`services.AddScoped<IApprovalAction, YourAction>()` and ask for it with `ApprovalWorkflow.RequestAsync`.

## Settings

```json
"Compliance": {
  "DeletionGraceDays": 30,
  "AuditRetentionDays": 0,
  "ApprovalLifetimeDays": 7,
  "CleanupIntervalMinutes": 60
}
```

`AuditRetentionDays` removes older audit entries on each cleanup run; 0 keeps them forever. The
cleanup run (`ComplianceLoop`) runs in every instance; each step is safe to repeat.
