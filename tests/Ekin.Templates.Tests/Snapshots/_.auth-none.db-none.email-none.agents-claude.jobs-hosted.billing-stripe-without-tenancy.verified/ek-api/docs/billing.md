# Plans and billing

Every organization is on a plan. A plan names the features it includes and the limits it sets, and
the API answers **402 Payment Required** when an organization asks for something its plan does not
allow, so a client can offer an upgrade instead of an error.
Organizations pay for a plan through [Stripe](https://stripe.com) Checkout, and Stripe's signed
webhooks keep each organization's subscription in step.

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
- `StripePriceId` links a plan to a recurring price in Stripe. Only plans with one can be bought.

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
The lock is a PostgreSQL advisory lock, taken on a connection of its own and waited for at most 15
seconds, so it holds across every instance of the API.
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
| `POST /v1/organizations/{id}/billing/portal` | Owners: a link to Stripe's customer portal for cards and invoices |
| `GET /v1/admin/organizations/{id}/billing` | Platform staff with `organizations.read` |
| `PUT /v1/admin/organizations/{id}/plan` | Platform admins with `billing.manage` |

Paying is an owner's decision, so admins of an organization cannot start or cancel a subscription.
Support sessions cannot either: those endpoints are marked `.NotWhileImpersonating()`.
A platform admin can put an organization on a plan by hand (a deal, a partner, a pilot) only while
no provider bills it; otherwise the next webhook would undo it, so the API answers 409.

## Stripe

### Set up

1. In the Stripe dashboard, in test mode, add a product with a recurring price for each plan you
   sell, and put the price ids (`price_…`) in `Billing:Plans:<plan>:StripePriceId`.
2. Put the secret key (`sk_test_…`) in `Billing:Stripe:SecretKey`; for development use
   `dotnet user-secrets set Billing:Stripe:SecretKey sk_test_… --project src/Acme.Notes.Api`,
   and in compose `STRIPE_SECRET_KEY` in `.env`.
3. Add a webhook endpoint for `https://<your API>/v1/billing/webhooks/stripe` with the events
   `checkout.session.completed`, `customer.subscription.created`, `customer.subscription.updated`
   and `customer.subscription.deleted`. Put its signing secret (`whsec_…`) in
   `Billing:Stripe:WebhookSecrets:0` (`STRIPE_WEBHOOK_SECRET` in compose).
4. Set `SuccessUrl`, `CancelUrl` and `PortalReturnUrl` to pages of your web app. Turn on the
   customer portal in the dashboard (Settings, Billing, Customer portal).

On your machine, the [Stripe CLI](https://docs.stripe.com/stripe-cli) forwards test-mode events to
the API and prints the signing secret to use:

```bash
stripe listen --forward-to https://localhost:7080/v1/billing/webhooks/stripe
stripe trigger customer.subscription.updated
```

Without keys, checkout answers 503 and webhooks are refused; plans and quotas still work.

### How it works

1. An owner calls `checkout` with a plan id. The API creates a Checkout Session for the plan's price,
   with the organization's id in the subscription's metadata, and returns its `url`. The client
   sends the person there.
2. Stripe calls the webhook. The API checks the `Stripe-Signature` header (HMAC-SHA256, at most five
   minutes old), drops an event it has seen before, then **reads the subscription from Stripe again**
   and stores what Stripe says now. Webhooks arrive out of order and get retried; reading the current
   state makes the order not matter.
3. The organization is on the plan whose price the subscription has while it is `active`,
   `trialing` or `past_due` (Stripe is retrying the card). Otherwise it is back on the default plan.
4. `cancel` sets `cancel_at_period_end`: the plan lasts until the paid period ends, then Stripe
   sends `customer.subscription.deleted`.

Rotate the webhook secret by adding the new one as `WebhookSecrets:1`, then removing the old one
once Stripe signs with the new one. Pin `Billing:Stripe:ApiVersion` to the version your webhook
endpoint uses so field names do not change under you.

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
