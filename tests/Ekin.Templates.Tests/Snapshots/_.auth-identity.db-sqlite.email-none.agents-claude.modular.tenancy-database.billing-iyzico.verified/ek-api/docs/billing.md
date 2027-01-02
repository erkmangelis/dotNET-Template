# Plans and billing

Every organization is on a plan. A plan names the features it includes and the limits it sets, and
the API answers **402 Payment Required** when an organization asks for something its plan does not
allow, so a client can offer an upgrade instead of an error.
Organizations pay for a plan through [iyzico](https://www.iyzico.com)'s subscription checkout form,
which takes Turkish cards and lira, and iyzico's signed notifications keep each organization's
subscription in step.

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
- `IyzicoPricingPlanReferenceCode` links a plan to a pricing plan in iyzico. Only plans with one
  can be bought.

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
The lock is a lock inside the process, waited for at most 15 seconds: the database file has one
writer, so the API runs as one instance.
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
| `POST /v1/organizations/{id}/billing/checkout` | Owners |
| `POST /v1/organizations/{id}/billing/cancel` | Owners |
| `GET /v1/admin/organizations/{id}/billing` | Platform staff with `organizations.read` |
| `PUT /v1/admin/organizations/{id}/plan` | Platform admins with `billing.manage` |

Paying is an owner's decision, so admins of an organization cannot start or cancel a subscription.
Support sessions cannot either: those endpoints are marked `.NotWhileImpersonating()`.
A platform admin can put an organization on a plan by hand (a deal, a partner, a pilot) only while
no provider bills it; otherwise the next webhook would undo it, so the API answers 409.

## iyzico

### Set up

1. Open a sandbox merchant account at [sandbox-merchant.iyzipay.com](https://sandbox-merchant.iyzipay.com).
   In Subscriptions, add a product and a pricing plan for each plan you sell, and put the pricing
   plan reference codes in `Billing:Plans:<plan>:IyzicoPricingPlanReferenceCode`.
2. Put the API key, the secret key and your merchant id (Settings, Company settings) in
   `Billing:Iyzico` (`ApiKey`, `SecretKey`, `MerchantId`); for development use `dotnet user-secrets`,
   and in compose `IYZICO_API_KEY`, `IYZICO_SECRET_KEY` and `IYZICO_MERCHANT_ID` in `.env`.
   Development already points `BaseUrl` at `https://sandbox-api.iyzipay.com`.
3. In the merchant panel, set the notification URL (Settings, Merchant notifications) to
   `https://<your API>/v1/billing/webhooks/iyzico`, and turn on subscription notifications.
4. Set `CallbackUrl` to this API's `/v1/billing/iyzico/callback`, reachable by the person's browser,
   and `ReturnUrl` to a page of your web app.

Pay with the test cards in [iyzico's documentation](https://docs.iyzico.com) in the sandbox.
Without keys, checkout answers 503 and notifications are refused; plans and quotas still work.

### How it works

1. An owner calls `checkout` with a plan id and the customer iyzico needs to bill (name, email,
   phone, Turkish identity number, billing address). The API starts iyzico's subscription checkout
   form and returns its `token` and `checkoutFormContent`, a script the client puts on its page.
2. After payment, the form posts its token to `/v1/billing/iyzico/callback`. The API only accepts a
   token it issued, asks iyzico for the result, stores the subscription, and sends the browser to
   `ReturnUrl?status=success` (or `failure`).
3. iyzico sends a notification for each renewal and failure. The API checks the
   `X-IYZ-SIGNATURE-V3` header (HMAC-SHA256 of the merchant id, secret key, event type and
   reference codes), drops one it has seen, then **reads the subscription from iyzico again** and
   stores what iyzico says now.
4. The organization is on the plan while the subscription is `ACTIVE` or `UNPAID` (iyzico is
   retrying the card). Otherwise it is back on the default plan.
5. `cancel` cancels the subscription at iyzico straight away; iyzico has no "at the end of the
   period".

Every request to iyzico is signed the `IYZWSv2` way (HMAC-SHA256 of a random key, the path and the
body), which `IyzicoBilling.Authorization` builds.

Before going live, run one checkout, one renewal and one cancellation in the sandbox and compare the
notification and subscription bodies with `IyzicoBilling`: the tests use a fake of iyzico's API
built from its documentation, which does not spell out every field.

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
