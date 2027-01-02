# Plans and billing

Every organization is on a plan. A plan names the features it includes and the limits it sets, and
the API answers **402 Payment Required** when an organization asks for something its plan does not
allow, so a client can offer an upgrade instead of an error.
There is no payment provider: platform admins put organizations on plans. Generate with
`--billing stripe` or `--billing iyzico` for checkout and subscriptions, or `--billing simulated` to try
the whole flow with test cards.

The code is in `src/Acme.Notes.Api/Features/Billing`.

## Plans

Plans live in configuration, under `Billing:Plans`, not in the database: a plan is a promise in your
pricing page and your code, so it changes with a release, not with a click.

```json
"Billing": {
  "DefaultPlan": "free",
  "Currency": "USD",
  "Plans": {
    "free": { "Name": "Free", "MonthlyPrice": 0, "Limits": { "notes": 100, "members": 3 } },
    "pro": { "Name": "Pro", "MonthlyPrice": 12, "PerMember": true, "Features": [ "note-export" ], "Limits": { "notes": 10000, "members": 50 } },
    "enterprise": { "Name": "Enterprise", "Features": [ "note-export" ] }
  }
}
```

- A plan id is lower case with dashes. Organizations with no subscription are on `DefaultPlan`.
- `Features` lists what a plan includes. The names are constants in `PlanFeatures`.
- `Limits` sets a number per meter. A meter a plan does not name has no limit. The meters are
  constants in `Meters`: `notes` counts notes created per calendar month (UTC), and `members` counts
  the organization's members and open invitations.
- `MonthlyPrice` is what the plan costs a month in `Billing:Currency` (an ISO 4217 code), and
  `PerMember: true` makes it a price per member. A plan without one has no published price (talk to
  sales). The price is for your pricing page: what a real provider charges is still set there
  (the Stripe price, the iyzico pricing plan), so keep the two in step.
- A feature or meter the code does not know stops the app at startup, so a typo cannot quietly
  give a plan everything.

`GET /v1/billing/plans` lists them for a pricing page, without signing in, each with its `price`
(`amount`, `currency`, `perMember`) or `null`.

### Gating a feature

Add the feature's name to `PlanFeatures`, list it in the plans that include it, and put
`.RequireEntitlement(PlanFeatures.X)` on the endpoint. Note export is the example:

```csharp
notes.MapGet("/export", Export).RequireEntitlement(PlanFeatures.NoteExport);
```

The endpoint must run in an organization (`RequireOrganization()`); the filter reads the plan of the
organization the request names.

### Counting usage

For a monthly quota, add the meter to `Meters` and call `Entitlements.TryUseAsync` before the work.
It adds to the month's counter only if the result stays within the limit, in one statement, so
requests at the same moment cannot pass the limit together. Give the usage back with `ReleaseAsync`
when the work does not happen after all:

```csharp
if (!await entitlements.TryUseAsync(Meters.Notes, 1, cancellationToken))
{
    return PlanProblems.LimitReached(Meters.Notes, (await entitlements.PlanAsync(cancellationToken)).LimitFor(Meters.Notes));
}
```

A limit on how many of something exist at once (like `members`, "3 projects") is a count, not a
counter. Give each such meter an `ICountedMeter` that counts it from the data (`MemberSeats` in
`Plans.cs` is the one for `members`) and register it with
`services.AddScoped<ICountedMeter, YourMeter>()`. Then check and add under
`Entitlements.TryUseCountedAsync`, which holds the organization's lock on that meter until you
dispose it:

```csharp
await using var use = await entitlements.TryUseCountedAsync(Meters.Projects, 1, cancellationToken);
if (!use.Allowed)
{
    return PlanProblems.LimitReached(Meters.Projects, use.Limit);
}

db.Projects.Add(project);
await db.SaveChangesAsync(cancellationToken);
```

Counting and then saving without the lock lets two requests at once both see the last free place
and both take it (before 1.10.0 eight invitations sent at once to a plan with one free seat all
went through).
The lock is a SQL Server application lock (`sp_getapplock`), taken on a connection of its own and
waited for at most 15 seconds, so it holds across every instance of the API.
A plan without a limit takes no lock. `HoldAsync` holds the lock for
a check of your own (accepting an invitation turns a held seat into a member), and `HoldEachAsync`
holds it for several organizations in a fixed order. The billing page reports a counted meter's
usage from its `ICountedMeter`, and asking for the usage of a meter without one fails loudly.

Both 402 answers carry the reason as extensions, so a client knows what to offer:

```json
{ "status": 402, "title": "Plan limit reached", "meter": "notes", "limit": 100 }
{ "status": 402, "title": "Not in your plan", "feature": "note-export" }
```

### Feature flags by plan

The feature flag targeting context puts the organization's plan in the group `plan:<id>`, so a
flag can be on for `plan:pro` only. See [feature-flags.md](feature-flags.md). Use this for trying
something out; a lasting difference between plans belongs in the plan's `Features`.

## Who may do what

| Endpoint | Who |
| --- | --- |
| `GET /v1/organizations/{id}/billing` | The organization's members: plan, status and this month's usage |
| `GET /v1/admin/organizations/{id}/billing` | Platform staff with `organizations.read` |
| `PUT /v1/admin/organizations/{id}/plan` | Platform admins with `billing.manage` |

Paying is an owner's decision, so admins of an organization cannot start or cancel a subscription.
Support sessions cannot either: those endpoints are marked `.NotWhileImpersonating()`.

## Data

Billing has its own context, `BillingDbContext`, with its own migrations
(`Data/Migrations/Billing`) and history table, in the main database whatever the tenancy:

| Table | Holds |
| --- | --- |
| `Subscriptions` | One row per organization that has one: plan, status, provider ids, period end |
| `UsageCounters` | One row per organization, meter and month |
| `BillingEvents` | The provider events already handled, so a retry does nothing |
| `CheckoutSessions` | Checkouts the API started, so a callback can only finish one of them |

Add a migration to it with
`dotnet ef migrations add <Name> --project src/Acme.Notes.Api --context BillingDbContext --output-dir Data/Migrations/Billing`.

## Not here

Proration and plan changes inside a subscription (cancel and subscribe again), charging per-seat
prices as the member count changes (the price is shown per member; the provider bills it),
metered prices billed by the provider, invoices and tax are the provider's job. Stripe's portal
does most of it; for iyzico, use its merchant panel.
