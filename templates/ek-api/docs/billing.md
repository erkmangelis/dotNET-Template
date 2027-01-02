# Plans and billing

Every organization is on a plan. A plan names the features it includes and the limits it sets, and
the API answers **402 Payment Required** when an organization asks for something its plan does not
allow, so a client can offer an upgrade instead of an error.
<!--#if (UseStripe) -->
Organizations pay for a plan through [Stripe](https://stripe.com) Checkout, and Stripe's signed
webhooks keep each organization's subscription in step.
<!--#elseif (UseIyzico) -->
Organizations pay for a plan through [iyzico](https://www.iyzico.com)'s subscription checkout form,
which takes Turkish cards and lira, and iyzico's signed notifications keep each organization's
subscription in step.
<!--#elseif (UseSimulatedBilling) -->
Organizations pay for a plan through a **simulated** payment provider that runs inside the API: a
checkout, a payment page's two calls, test cards, renewals and signed webhooks, with no account
anywhere and no money moving. It is for demos, tests and building the pricing and billing screens
before you pick a real provider; it refuses to start in Production unless you allow it on purpose.
Generate with `--billing stripe` or `--billing iyzico` to take real money.
<!--#else -->
There is no payment provider: platform admins put organizations on plans. Generate with
`--billing stripe` or `--billing iyzico` for checkout and subscriptions, or `--billing simulated` to try
the whole flow with test cards.
<!--#endif -->

The code is in `src/MyProject.Api/Features/Billing`.

## Plans

Plans live in configuration, under `Billing:Plans`, not in the database: a plan is a promise in your
pricing page and your code, so it changes with a release, not with a click.

```json
"Billing": {
  "DefaultPlan": "free",
  "Currency": "USD",
  "Plans": {
<!--#if (UseNotes) -->
    "free": { "Name": "Free", "MonthlyPrice": 0, "Limits": { "notes": 100, "members": 3 } },
    "pro": { "Name": "Pro", "MonthlyPrice": 12, "PerMember": true, "Features": [ "note-export" ], "Limits": { "notes": 10000, "members": 50 } },
    "enterprise": { "Name": "Enterprise", "Features": [ "note-export" ] }
<!--#else -->
    "free": { "Name": "Free", "MonthlyPrice": 0, "Limits": { "members": 3 } },
    "pro": { "Name": "Pro", "MonthlyPrice": 12, "PerMember": true, "Limits": { "members": 50 } },
    "enterprise": { "Name": "Enterprise" }
<!--#endif -->
  }
}
```

- A plan id is lower case with dashes. Organizations with no subscription are on `DefaultPlan`.
- `Features` lists what a plan includes. The names are constants in `PlanFeatures`.
<!--#if (UseNotes) -->
- `Limits` sets a number per meter. A meter a plan does not name has no limit. The meters are
  constants in `Meters`: `notes` counts notes created per calendar month (UTC), and `members` counts
  the organization's members and open invitations.
<!--#else -->
- `Limits` sets a number per meter. A meter a plan does not name has no limit. The meters are
  constants in `Meters`: `members` counts the organization's members and open invitations. Add a
  meter there for each thing your plans limit.
<!--#endif -->
- `MonthlyPrice` is what the plan costs a month in `Billing:Currency` (an ISO 4217 code), and
  `PerMember: true` makes it a price per member. A plan without one has no published price (talk to
  sales). The price is for your pricing page: what a real provider charges is still set there
  (the Stripe price, the iyzico pricing plan), so keep the two in step.
- A feature or meter the code does not know stops the app at startup, so a typo cannot quietly
  give a plan everything.
<!--#if (UseStripe) -->
- `StripePriceId` links a plan to a recurring price in Stripe. Only plans with one can be bought.
<!--#elseif (UseIyzico) -->
- `IyzicoPricingPlanReferenceCode` links a plan to a pricing plan in iyzico. Only plans with one
  can be bought.
<!--#endif -->

`GET /v1/billing/plans` lists them for a pricing page, without signing in, each with its `price`
(`amount`, `currency`, `perMember`) or `null`.

### Gating a feature

Add the feature's name to `PlanFeatures`, list it in the plans that include it, and put
<!--#if (UseNotes) -->
`.RequireEntitlement(PlanFeatures.X)` on the endpoint. Note export is the example:

```csharp
notes.MapGet("/export", Export).RequireEntitlement(PlanFeatures.NoteExport);
```
<!--#else -->
`.RequireEntitlement(PlanFeatures.X)` on the endpoint, for example an order export only some plans
include:

```csharp
orders.MapGet("/export", Export).RequireEntitlement(PlanFeatures.OrderExport);
```
<!--#endif -->

The endpoint must run in an organization (`RequireOrganization()`); the filter reads the plan of the
organization the request names.

### Counting usage

For a monthly quota, add the meter to `Meters` and call `Entitlements.TryUseAsync` before the work.
It adds to the month's counter only if the result stays within the limit, in one statement, so
requests at the same moment cannot pass the limit together. Give the usage back with `ReleaseAsync`
when the work does not happen after all:

<!--#if (UseNotes) -->
```csharp
if (!await entitlements.TryUseAsync(Meters.Notes, 1, cancellationToken))
{
    return PlanProblems.LimitReached(Meters.Notes, (await entitlements.PlanAsync(cancellationToken)).LimitFor(Meters.Notes));
}
```
<!--#else -->
```csharp
if (!await entitlements.TryUseAsync(Meters.Orders, 1, cancellationToken))
{
    return PlanProblems.LimitReached(Meters.Orders, (await entitlements.PlanAsync(cancellationToken)).LimitFor(Meters.Orders));
}
```
<!--#endif -->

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
<!--#if (UsePostgres) -->
The lock is a PostgreSQL advisory lock, taken on a connection of its own and waited for at most 15
seconds, so it holds across every instance of the API.
<!--#elseif (UseSqlServer) -->
The lock is a SQL Server application lock (`sp_getapplock`), taken on a connection of its own and
waited for at most 15 seconds, so it holds across every instance of the API.
<!--#else -->
The lock is a lock inside the process, waited for at most 15 seconds: the database file has one
writer, so the API runs as one instance.
<!--#endif -->
A plan without a limit takes no lock. `HoldAsync` holds the lock for
a check of your own (accepting an invitation turns a held seat into a member), and `HoldEachAsync`
holds it for several organizations in a fixed order. The billing page reports a counted meter's
usage from its `ICountedMeter`, and asking for the usage of a meter without one fails loudly.

Both 402 answers carry the reason as extensions, so a client knows what to offer:

```json
<!--#if (UseNotes) -->
{ "status": 402, "title": "Plan limit reached", "meter": "notes", "limit": 100 }
{ "status": 402, "title": "Not in your plan", "feature": "note-export" }
<!--#else -->
{ "status": 402, "title": "Plan limit reached", "meter": "members", "limit": 3 }
{ "status": 402, "title": "Not in your plan", "feature": "order-export" }
<!--#endif -->
```

### Feature flags by plan

The feature flag targeting context puts the organization's plan in the group `plan:<id>`, so a
flag can be on for `plan:pro` only. See [feature-flags.md](feature-flags.md). Use this for trying
something out; a lasting difference between plans belongs in the plan's `Features`.

## Who may do what

| Endpoint | Who |
| --- | --- |
| `GET /v1/organizations/{id}/billing` | The organization's members: plan, status and this month's usage |
<!--#if (UseBillingProvider) -->
| `POST /v1/organizations/{id}/billing/checkout` | Owners |
| `POST /v1/organizations/{id}/billing/cancel` | Owners |
<!--#endif -->
<!--#if (UseStripe) -->
| `POST /v1/organizations/{id}/billing/portal` | Owners: a link to Stripe's customer portal for cards and invoices |
<!--#endif -->
| `GET /v1/admin/organizations/{id}/billing` | Platform staff with `organizations.read` |
| `PUT /v1/admin/organizations/{id}/plan` | Platform admins with `billing.manage` |

Paying is an owner's decision, so admins of an organization cannot start or cancel a subscription.
<!--#if (UseImpersonation) -->
Support sessions cannot either: those endpoints are marked `.NotWhileImpersonating()`.
<!--#endif -->
<!--#if (UseBillingProvider) -->
A platform admin can put an organization on a plan by hand (a deal, a partner, a pilot) only while
no provider bills it; otherwise the next webhook would undo it, so the API answers 409.
<!--#endif -->
<!--#if (UseStripe) -->

## Stripe

### Set up

1. In the Stripe dashboard, in test mode, add a product with a recurring price for each plan you
   sell, and put the price ids (`price_…`) in `Billing:Plans:<plan>:StripePriceId`.
2. Put the secret key (`sk_test_…`) in `Billing:Stripe:SecretKey`; for development use
   `dotnet user-secrets set Billing:Stripe:SecretKey sk_test_… --project src/MyProject.Api`,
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
<!--#endif -->
<!--#if (UseSimulatedBilling) -->

## The simulated provider

### Use it

Nothing to set up. An owner calls `checkout` for a plan with a `MonthlyPrice` above zero and gets a
`url`: `Billing:Simulated:CheckoutUrl` with the checkout's id in place of `{CHECKOUT_ID}`. That is
your web app's payment page, which makes two anonymous calls:

| Call | Answer |
| --- | --- |
| `GET /v1/billing/simulated/checkouts/{id}` | The plan's name, the amount (price times members for a per-member plan), currency, members and `status` (`open`, `paid`, `expired`) |
| `POST /v1/billing/simulated/checkouts/{id}/pay` with `{ "cardNumber": "..." }` | `200` with `returnUrl` (`Billing:Simulated:SuccessUrl`), or a problem with a `code` |

| Card | Result |
| --- | --- |
| `4242 4242 4242 4242` | Paid: the organization is on the plan when the call returns |
| `4000 0000 0000 0002` | `402`, `card_declined` |
| Any other number | `422`, `not_a_test_card`: never type a real card here |

An unknown or expired checkout answers 404, and paying a checkout while the organization already
has a subscription answers 409 (`already_subscribed`). Paying twice (two tabs, a retry) makes one
subscription. The checkout id is 128 random bits and is what opens the page, as with a provider's
hosted page; the calls take the `public-form` rate limit.

### How it works

It behaves like Stripe so the app's side is the same code: the provider keeps its own checkouts,
subscriptions and events (`SimulatedProviderDbContext`, its own migrations and history table), and
tells the app through a signed webhook to `/v1/billing/webhooks/simulated`, which is handled by the
same code as Stripe's and iyzico's (`BillingWebhooks.HandleAsync`): verify the signature, drop an
event already seen, **read the subscription back** from the provider, store it. The signature is the
body's SHA-256 sealed with the app's data protection keys, so nobody without them can forge one.

`SimulatedProviderLoop` runs every `CycleSeconds` (60): it renews each subscription whose month
ended, ends the ones cancelled at the period's end, and sends again every event the app has not
accepted (up to 50 tries). `cancel` works as with Stripe: the plan lasts until the paid month ends.

### Going to a real provider

Generate a project with `--billing stripe` or `--billing iyzico` and compare: the plans, the
billing endpoints and the webhook handling stay; `SimulatedBilling.cs`, its tables and
`Billing:Simulated` go. The provider's tables can be dropped once no organization is on them.

In Production the app refuses to start with the simulated provider unless
`Billing:Simulated:AllowInProduction` is `true`: set it only for a public demo, because anyone can
get a paid plan with the test card.
<!--#endif -->
<!--#if (UseIyzico) -->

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
<!--#endif -->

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
`dotnet ef migrations add <Name> --project src/MyProject.Api --context BillingDbContext --output-dir Data/Migrations/Billing`.
<!--#if (UseSimulatedBilling) -->

The simulated provider's own tables are in `SimulatedProviderDbContext` (`Data/Migrations/SimulatedProvider`,
history table `__EFMigrationsHistory_SimulatedProvider`): `SimulatedCheckouts`,
`SimulatedSubscriptions` (at most one running per organization, by a unique index) and
`SimulatedEvents` (the webhooks, with when the app accepted each one).
<!--#endif -->

## Not here

Proration and plan changes inside a subscription (cancel and subscribe again), charging per-seat
prices as the member count changes (the price is shown per member; the provider bills it),
metered prices billed by the provider, invoices and tax are the provider's job. Stripe's portal
does most of it; for iyzico, use its merchant panel.
