# R10c, Plans, entitlements and billing (0.12.0): why a plan is checked by what it allows, counted without races and paid through webhooks we do not trust

R10a and R10b made the template serve many organizations safely. The next thing a SaaS product
needs is to **charge** them, and to make what they pay for mean something in the code:

- **Plans.** Free, Pro, Enterprise: a name, the features each includes, and limits such as "100 notes
  a month" or "3 members".
- **Entitlements.** The code must ask "may this organization do this?" in one consistent way, and
  answer in a way a client can turn into an upgrade button.
- **Usage metering.** "100 notes a month" needs a counter that cannot be overrun when ten requests
  arrive at once.
- **Billing.** Taking money every month, with a provider that works where the customers are. For
  this template that means [Stripe](https://stripe.com) for most of the world and
  [iyzico](https://www.iyzico.com) for Turkish cards and lira.

This release, 0.12.0, the third of R10's four parts, adds `--billing none|plans|stripe|iyzico`:

- `plans`: plans from configuration, `.RequireEntitlement(...)` for features, `Entitlements.TryUseAsync`
  for monthly quotas, 402 answers, and platform admins who put organizations on plans.
- `stripe`: the same, plus Stripe Checkout, the customer portal, cancelling and signed webhooks.
- `iyzico`: the same, plus iyzico's subscription checkout form, its callback, cancelling and signed
  notifications.

The idea that runs through it: **the provider is the source of truth for money, the code is the
source of truth for what money buys**. We never let a request, a webhook body or a plan's name decide
what an organization may do; we ask the provider what is true, store it, and check features and
limits by name.

## Contents

1. [One option with four values, and only with tenancy](#1-one-option-with-four-values-and-only-with-tenancy)
2. [Plans live in configuration, not the database](#2-plans-live-in-configuration-not-the-database)
3. [Check what a plan allows, never which plan it is](#3-check-what-a-plan-allows-never-which-plan-it-is)
4. [402 Payment Required, with the reason](#4-402-payment-required-with-the-reason)
5. [Monthly counters that cannot be overrun](#5-monthly-counters-that-cannot-be-overrun)
6. [Limits on things that exist are counted, not metered](#6-limits-on-things-that-exist-are-counted-not-metered)
7. [Billing data: its own context, in the main database](#7-billing-data-its-own-context-in-the-main-database)
8. [The effective plan and the grace period](#8-the-effective-plan-and-the-grace-period)
9. [No SDKs: plain HTTP to both providers](#9-no-sdks-plain-http-to-both-providers)
10. [Webhooks: verify, drop repeats, then ask the provider](#10-webhooks-verify-drop-repeats-then-ask-the-provider)
11. [Handled in the request, not in the background](#11-handled-in-the-request-not-in-the-background)
12. [Signatures: Stripe's and iyzico's](#12-signatures-stripes-and-iyzicos)
13. [iyzico's shape: a form, a callback and signed requests](#13-iyzicos-shape-a-form-a-callback-and-signed-requests)
14. [Who may pay: owners, never support](#14-who-may-pay-owners-never-support)
15. [Feature flags by plan](#15-feature-flags-by-plan)
16. [Testing a payment provider without the network](#16-testing-a-payment-provider-without-the-network)
17. [Catalog, presets, tests and CI](#17-catalog-presets-tests-and-ci)
18. [Gotchas worth remembering](#18-gotchas-worth-remembering)

---

## 1. One option with four values, and only with tenancy

**The choice.** One option, `--billing none|plans|stripe|iyzico`. Billing needs organizations, so
`--billing` with `--tenancy none` means `--tenancy shared`, in `dotnet new` (computed symbols) and in
`ek` (the catalog rule `billing-needs-tenancy`) alike.

```json
// .template.config/template.json (computed symbols)
"UseTenancy": { "type": "computed", "value": "(tenancy != \"none\" || billing != \"none\")" },
"UseBilling": { "type": "computed", "value": "(billing != \"none\")" }
```

**Why.** Plans and payment are not independent choices: a provider without plans makes no sense, and
plans without a provider are a real product (enterprise deals, internal tools, a pilot before
payments). One option with an ordered set of values says this; two options (`--plans`, `--payments`)
would allow the nonsense combination and need a rule to forbid it. Only one provider at a time,
because a project picks where its customers pay; supporting two at once doubles every webhook path
for a case almost nobody has.

A plan belongs to someone who pays. In this template that is an organization, never a user: a user
who pays for themselves has a personal organization (R10a), so "per user" plans come for free.

**Alternatives.**

| Option | Good | Bad |
| --- | --- | --- |
| **One option, `none`, `plans`, `stripe`, `iyzico`** | no invalid combinations; a provider always has plans | adding Paddle or PayPal later means a new value |
| `--plans` plus `--payments none\|stripe\|iyzico` | each part named | `--payments stripe --plans false` is meaningless and needs a rule |
| Both providers in one project | one template output | two webhook paths, two sets of tests, for a rare need |
| Billing per user | simpler for B2C | B2B is the template's target; personal organizations already cover B2C |

**Trade-offs.** Every symbol that asks "is tenancy on?" must also ask about billing, as the ones
that ask "is sign-in on?" already ask about notifications and tenancy. The first build ignored
`--billing` without tenancy instead; `ek`'s test that the CLI rules and the template agree on the
effective options caught the mismatch, because the rule's fallback turns tenancy on. Turning on
what an option needs is also kinder than silently dropping what was asked for.

## 2. Plans live in configuration, not the database

**The choice.** Plans are under `Billing:Plans` in `appsettings.json`, keyed by a lower-case id.
Unknown feature or meter names stop the app at startup.

```json
"Plans": {
  "free": { "Name": "Free", "Limits": { "notes": 100, "members": 3 } },
  "pro": { "Name": "Pro", "Features": [ "note-export" ], "Limits": { "notes": 10000, "members": 50 }, "StripePriceId": "" },
  "enterprise": { "Name": "Enterprise", "Features": [ "note-export" ] }
}
```

**Why.** A plan is a promise on your pricing page that your code has to keep. Changing what "Pro"
includes is a product decision that should go through review and a release, with the code that
checks it, not a click in an admin screen. Configuration is versioned with the code, read once at
startup, needs no table, and can still be changed per environment (a staging plan with tiny limits).

The startup check (`BillingOptionsValidator`) matters: a typo in `"note-exprot"` would otherwise give
nobody the feature, and a typo in a meter name would give everybody unlimited use.

**Alternatives.**

| Option | Good | Bad |
| --- | --- | --- |
| **Configuration** | reviewed, versioned, no migration, no admin UI to build | a change needs a deploy |
| Plans table with admin endpoints | change prices and limits live | someone can change what customers bought without a review; needs an UI and audit |
| Plans from the provider (Stripe product metadata) | one place for price and limits | the code depends on dashboard edits; iyzico has nothing like it; offline tests get harder |
| Plans as C# code | type-checked | a different staging plan means a code change |

**Trade-offs.** Grandfathering (old customers keep old limits) needs a new plan id (`pro-2025`),
not an edit of `pro`. That is the honest way anyway: the old customers did buy something different.

## 3. Check what a plan allows, never which plan it is

**The choice.** Code asks about features and meters, by name, through `Entitlements`. No code
compares plan ids.

```csharp
// Features/Notes/NoteEndpoints.cs
notes.MapGet("/export", Export).RequireAuthorization(NotePolicies.Read).WithFeatureGate(FeatureFlags.NoteExport).RequireEntitlement(PlanFeatures.NoteExport);
```

**Why.** `if (plan == "pro")` breaks the day you add "business", which includes everything Pro has.
Checking "does the plan include `note-export`" keeps the code unchanged when plans change, and lets
an enterprise plan include a feature without anyone touching the endpoint. It is the same reason R02
checks permissions, not role names.

`PlanFeatures` and `Meters` are constants, so a feature has one spelling, and the startup check in
section 2 can list the valid ones.

**Alternatives.** A plan "tier" number (`>= 2` means Pro or higher). Simple, but plans are not
always ordered: an add-on or a partner plan breaks the line.

**Trade-offs.** One more name to add for each gated feature. That is also its value: the list of
`PlanFeatures` is the list of what you sell.

## 4. 402 Payment Required, with the reason

**The choice.** Both "not in your plan" and "limit reached" answer **402**, with `feature`, or
`meter` and `limit`, as ProblemDetails extensions. Titles are translated (English and Turkish).

```csharp
// Features/Billing/Entitlements.cs
public static ProblemHttpResult LimitReached(string meter, long? limit) => TypedResults.Problem(
    statusCode: StatusCodes.Status402PaymentRequired,
    title: "Plan limit reached",
    detail: $"This organization reached its plan's limit of {limit ?? 0} {meter}. Upgrade the plan for more.",
    extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { ["meter"] = meter, ["limit"] = limit });
```

**Why.** The client needs to tell "you may not" (403, ask an admin) from "you have not paid for it"
(show the upgrade screen). 402 is "reserved for future use" in the HTTP spec but public APIs have used it
for "pay first" answers for years, and no other status means it. The extensions let a client say *which* limit without parsing text.

**Alternatives.** 403 with an error code (common, but mixes permissions with payment), or 429 for
quotas (429 means "slow down and retry", which is wrong for a monthly limit: retrying will not help
until next month).

**Trade-offs.** Some HTTP clients and proxies have never seen a 402; they treat it as a generic 4xx,
which is still correct.

## 5. Monthly counters that cannot be overrun

**The choice.** `UsageCounter` has one row per organization, meter and month (UTC). `TryUseAsync`
adds to it with **one conditional UPDATE**: "add 1 where quantity + 1 <= limit". If no row changed
and the row exists, the limit is reached. The month's first use inserts the row, and a unique-key
clash on that insert (two first uses at once) is fine: the loop tries the update again.

```csharp
// Features/Billing/Entitlements.cs
var updated = await counter
    .Where(item => item.Quantity + quantity <= max)
    .ExecuteUpdateAsync(update => update.SetProperty(item => item.Quantity, item => item.Quantity + quantity), cancellationToken);
```

**Why.** The obvious code, "read the count, compare, then insert", lets ten parallel requests all
read 99 and all pass a limit of 100. The database is the only place that sees requests in order, so
the check and the increment must be one statement. One `UPDATE ... WHERE` is atomic in PostgreSQL,
SQL Server and SQLite alike, needs no transaction isolation tricks and no lock. The integration test
fires six notes at once at a limit of two and expects exactly two 201s.

The counter is separate from the data (we do not `COUNT(*)` notes created this month) because notes
get deleted; a quota on "created this month" must not go back up when someone deletes one.

When the work fails after counting (a note with a duplicate title), `ReleaseAsync` gives the unit
back, so a failed request does not cost the customer.

**Alternatives.**

| Option | Good | Bad |
| --- | --- | --- |
| **Conditional UPDATE on a counter row** | atomic everywhere, one round trip | a row per org, meter and month |
| Count the data each time | no extra table | races; deleted rows give quota back; slow for big tables |
| Serializable transaction | general | retries on conflict, different on each database |
| Redis `INCR` | fast | a second store to keep right, lost on a flush; the template's cache is optional |
| Provider-side metering (Stripe meters) | billed by usage | only for metered prices; iyzico has none; still need a local limit |

**Trade-offs.** Months are UTC calendar months, not the subscription's billing period: simpler,
the same for free organizations that have no period, and easy to explain. A product that bills by
usage would count per billing period and report usage to the provider; that is out of scope here.

## 6. Limits on things that exist are counted, not metered

**The choice.** `members` is a limit, not a counter: invitations are refused when members plus
open invitations reach it, and accepting an invitation is refused when members alone reach it.

**Why.** "At most 3 members" is about how many exist now. A counter would have to go down on every
removal, which is a second place to keep right. Counting rows is always correct. Open invitations
count when inviting, so an owner cannot send ten invitations on a three-seat plan; at accept time
only real members count, because the invitation being accepted is one of the open ones.

**Trade-offs.** It is a check, not a reservation: two invitations accepted at exactly the same moment
can pass a full plan by one. For seats that is harmless (the next invite is refused); for something
that costs money, use the counter of section 5.

## 7. Billing data: its own context, in the main database

**The choice.** `BillingDbContext` is a module context (as notifications and webhooks are, R07) with
its own migrations under `Data/Migrations/Billing` and its own history table. It holds
`Subscriptions`, `UsageCounters`, `BillingEvents` and `CheckoutSessions`, keyed by organization id
where it has one, and always talks to the main database.

**Why.** These rows are the platform's data **about** the organization, not the organization's data.
With `--tenancy database` (R10b) they must stay in the main database: a webhook arrives with no
organization header, and the platform admin's view needs all of them at once. A separate context
does that by construction: `TenantConnectionInterceptor` only routes `AppDbContext`. It also keeps
the billing tables out of every tenant database's schema.

The migration bundle gets one more bundle (`efbundle-billing`), and the Docker `migrate` entrypoint
now runs every bundle in a loop instead of naming each one.

**Alternatives.** Tables in `AppDbContext` with `ITenantOwned`. The tenant filter would then hide a
subscription from the webhook that needs to find it, and with database tenancy the rows would land
in the tenant's database.

**Trade-offs.** Another context to migrate, and no foreign key from `Subscriptions` to
`Organizations` (different contexts). Deleting an organization must clean billing rows too, which is
R10d's data-deletion work.

## 8. The effective plan and the grace period

**The choice.** An organization is on its subscription's plan while the status is `Active`,
`Trialing` or `PastDue`. Any other status, or no subscription, means `DefaultPlan`.

```csharp
public static Plan EffectivePlan(Subscription? subscription, PlanCatalog plans) =>
    subscription is { IsActive: true } && plans.Find(subscription.PlanId) is { } plan ? plan : plans.Default;
```

**Why.** `PastDue` (Stripe's `past_due`, iyzico's `UNPAID`) means a renewal failed and the provider
is retrying the card. Cutting a customer off on the first failed charge (often an expired card) is
the fastest way to lose them; providers retry for days and email the customer. When retries run out,
the provider cancels, the webhook arrives, and the organization falls back to the default plan.

A plan id that is no longer in configuration also falls back to the default, so removing a plan
cannot crash requests.

**Trade-offs.** A customer can keep using a paid plan for the retry window without paying. That is
the industry norm; shorten the provider's retry schedule if it matters.

## 9. No SDKs: plain HTTP to both providers

**The choice.** `StripeBilling` and `IyzicoBilling` call the providers' REST APIs with a typed
`HttpClient` registered through `AddOutboundClient` (R07), allowing only `api.stripe.com` or the
iyzico host. No `Stripe.net`, no `Iyzipay`.

**Why.**

- **Surface.** We use five calls per provider. The SDKs carry hundreds of types for the rest.
- **API versions.** Stripe pins the API version per SDK release, so upgrading the package changes
  every response shape at once. With plain HTTP, `Billing:Stripe:ApiVersion` is a setting you change
  when you are ready, and the package never forces it.
- **Churn.** Stripe.net releases every week or two; Dependabot PRs fail this repository's snapshot
  tests (see project memory), so each one is manual work.
- **iyzico's SDK** (`Iyzipay`) makes its own HTTP calls, outside the outbound allowlist, resilience
  and telemetry the template gives every client, and has seen few releases.
- **Same pattern as R07**, which sends push and SMS without SDKs.

**Alternatives.** The official SDKs, which handle pagination, idempotency keys and typed errors.
Worth it for an app that uses much more of Stripe (Connect, invoices, tax); swap `StripeBilling` for
one then. The interface `IBillingProvider` stays.

**Trade-offs.** We parse JSON by hand (`Text`, `Number` helpers), so a renamed field is our bug, not
the SDK's. The fields we read are few and stable, and the tests pin them.

## 10. Webhooks: verify, drop repeats, then ask the provider

**The choice.** For every webhook the API:

1. checks the signature (section 12), or answers 401;
2. drops an event id it has already stored (`BillingEvents`, key provider plus event id);
3. **ignores the body's subscription data** and fetches the subscription from the provider's API;
4. applies that to the organization's row through `SubscriptionSync`;
5. saves the change and the event id in one `SaveChanges`.

```csharp
// Features/Billing/BillingEndpoints.cs
var reported = await billingProvider.FindSubscriptionAsync(subscriptionId, cancellationToken);
if (reported is not null && !await sync.ApplyAsync(reported, organizationId: null, cancellationToken))
{
    return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, title: "Unknown subscription", ...);
}
billing.Events.Add(new BillingEvent { Provider = billingProvider.Name, EventId = notification.EventId, ... });
await billing.SaveChangesAsync(cancellationToken);
```

**Why.**

- **Order.** Providers do not promise order. `updated` (active) can arrive after `deleted`. If we
  applied bodies, the late one would bring a cancelled subscription back. Fetching the current state
  makes every webhook mean "something changed, look", and the last one to run always stores the truth.
  Stripe's own docs recommend this for exactly this reason.
- **Retries.** Providers resend until they get a 2xx. Storing the event id in the same save as the
  change means a retry finds both or neither, never half.
- **Unknown subscription.** iyzico can notify before our checkout callback stored the subscription.
  We answer 409 so the provider tries again later, instead of 200 and losing it.
- **A stale subscription.** If an organization cancelled one subscription and took out another, the
  old one's "canceled" must not undo the new one; `SubscriptionSync` logs and skips it.

**Alternatives.** Apply the body (fewer calls, but order bugs), or only listen to a single event
type (still out of order across retries).

**Trade-offs.** One API call per webhook. Webhooks are rare (a few per customer per month), so this
costs nothing in practice, and the provider's API is the one thing we trust.

## 11. Handled in the request, not in the background

**The choice.** Billing webhooks are processed during the request, unlike R07's generic incoming
webhooks, which are stored and handled by a job.

**Why.** The provider's retry *is* our queue. If our database or the provider's API fails, answering
500 makes the provider retry with backoff for days, and their dashboard shows the failure to whoever
looks. A background job would answer 200 first and own the retries, which needs a job system (not
every project has `--jobs`) and hides failures from the provider's dashboard. The work is two small
queries and one HTTP call, well inside the providers' timeouts.

**Trade-offs.** A slow provider API makes our webhook slow. If that bites, move to the R07 pattern;
the handler is already idempotent.

## 12. Signatures: Stripe's and iyzico's

**The choice.** Both checks are written by hand, compared in constant time, and unit-tested against
vectors computed independently (in Python, outside the C# code).

- **Stripe**: `Stripe-Signature: t=<unix seconds>,v1=<hex>`, where each `v1` is HMAC-SHA256 of
  `"{t}.{body}"` keyed with the whole `whsec_…` string. We refuse timestamps more than five minutes
  away, accept any of several configured secrets (for rotation), and **never accept an empty
  secret**: compose passes `""` when the variable is unset, and an HMAC with an empty key is one
  anybody can compute.
- **iyzico**: `X-IYZ-SIGNATURE-V3: <hex>`, HMAC-SHA256 keyed with the secret key over
  `merchantId + secretKey + eventType + subscriptionReferenceCode + orderReferenceCode + customerReferenceCode`.
  There is no timestamp, so the event-id check of section 10 and the re-fetch are what stop replays
  from doing harm.

**Why.** The signature is the only thing between the internet and "make this organization
Enterprise". The timestamp stops a captured webhook being replayed next week; constant-time
comparison stops timing attacks; the empty-secret rule closes a mistake that configuration makes easy.

**Trade-offs.** iyzico's V3 signature is weaker (no timestamp, no body coverage beyond the codes);
the re-fetch makes that safe, because a forged or replayed body can only make us *ask* iyzico.

## 13. iyzico's shape: a form, a callback and signed requests

**The choice.** iyzico's subscription API works differently from Stripe's, and the template follows
it rather than hiding it:

- **Checkout** needs the customer (name, email, phone, Turkish identity number, billing address),
  because Turkish e-invoicing requires them. The API returns iyzico's `checkoutFormContent`, a script
  the client puts on its page; there is no hosted page URL like Stripe's.
- **The callback.** After payment, iyzico's form POSTs a token to `/v1/billing/iyzico/callback`. We
  only accept a token we issued (`CheckoutSessions`), then ask iyzico for the result, so a forged
  callback changes nothing, and redirect the browser to the app with `status=success|failure`.
- **Signed requests.** Every request carries `Authorization: IYZWSv2 <base64 of apiKey, randomKey,
  signature>`, where the signature is HMAC-SHA256 of `randomKey + path + body`. The random key is 12
  random bytes in hex, not a timestamp, so it follows EK0001 (no clock reads outside `TimeProvider`).
- **Cancel** is immediate; iyzico has no "cancel at period end".

**Why iyzico at all.** Stripe does not onboard Turkish merchants. A Turkish SaaS selling to Turkish
companies needs a local provider that takes local cards, instalments and lira and issues the right
documents. iyzico is among the largest, and its subscription API (plans, recurring charges,
notifications) maps closely to what Stripe offers, so both fit one `IBillingProvider`.

**Trade-offs.** We could not reach iyzico's sandbox from the build environment, so the tests run
against a fake built from iyzico's documentation, and `docs/billing.md` tells the generated project
to run one checkout, renewal and cancellation in the sandbox before going live. The fields most
likely to differ are the subscription-detail response and the notification's `merchantId` use.

## 14. Who may pay: owners, never support

**The choice.** Checkout, cancel and the Stripe portal are for the organization's **owners** only,
and marked `.NotWhileImpersonating()`. Platform admins with the new `billing.manage` permission can
put an organization on a plan by hand, but only while no provider bills it (409 otherwise).

**Why.** Spending money is an owner's decision, the same rule R10a used for the owner role. A support
session (R10b) must never be able to start or stop a payment on a customer's behalf. Manual plans
are for deals made outside the app (an enterprise contract, a partner); if a provider bills the
organization, the next webhook would silently undo the admin's change, so we refuse it.

**Trade-offs.** An admin of an organization cannot see the checkout button. Some products want a
"billing manager" role; add it next to owner when you need it.

## 15. Feature flags by plan

**The choice.** The feature flag targeting context adds the organization's plan as the group
`plan:<id>`, next to R10b's `organization:<id>`.

**Why.** "Try the new editor with Pro customers first" is a rollout, not a plan feature. Flags are
the right tool for temporary differences; `PlanFeatures` for permanent ones. Keeping both separate
means a rollout never has to touch the plans customers bought.

## 16. Testing a payment provider without the network

**The choice.** `FakeProviderApi` replaces the provider's HTTP handler in integration tests: tests
say what each call answers and read back what the app sent. Webhooks are built and signed by the
tests with the same `Sign` methods the unit tests check against the independent vectors.

**Why.** Tests must not depend on a provider's sandbox being up, on network access in CI, or on test
data in someone's dashboard. Faking at the HTTP boundary (not the `IBillingProvider` interface) means
the real request building, signing and parsing run in every test. The tests cover what matters:
the right price and metadata go out, signatures are checked, a late webhook cannot undo a newer
state, the same event twice is applied once, unknown subscriptions get 409, a forged iyzico callback
changes nothing, and checkout is for owners only.

**Trade-offs.** A fake is only as right as our reading of the docs. The signature vectors and the
"done when" sandbox runs are what tie it to reality.

## 17. Catalog, presets, tests and CI

- The catalog gains `billing` and the rule `billing-needs-tenancy` (falls back to `tenancy shared`).
  The `saas-api` preset now means `--billing stripe`; every other preset says `none`.
- Migrations: an `InitialCreate` for `BillingDbContext` on each database, generated by
  `scripts/add-migration.sh` (set `<db>/billing`).
- Integration tests: `BillingTests` (plans, quotas, the race, release, feature 402, seats, admin
  assignment), `StripeBillingTests` and `IyzicoBillingTests`; unit tests for both signatures, plan
  validation and status mapping, and a Turkish translation of the limit message.
- Snapshot tests add three billing scenarios (stripe/PostgreSQL/hosted jobs, iyzico/SQLite/modular
  with tenant databases, plans/SQL Server/layered/Hangfire) and one proving `--billing` without
  tenancy changes nothing. Acceptance checks that billing, Stripe and iyzico code is gone when unused.
- CI gains the `billing` axis and an update test from 0.11.0.
- compose and `.env.example` pass the provider keys as `STRIPE_*` or `IYZICO_*` variables.

## 18. Gotchas worth remembering

- **An empty HMAC key is a valid key.** Configuration that turns "unset" into `""` must not count as
  a secret. Check for empty, not for null.
- **`ExecuteUpdate` does not see tracked entities and skips interceptors.** Fine for a counter, wrong
  for anything audited.
- **The month's first use** inserts a row; two first uses at once collide on the key, which is
  expected and retried, not an error.
- **Stripe moved `current_period_end`** from the subscription onto its items (API 2025-03-31). We
  read the item's and fall back to the top level, so either API version works.
- **Template conditions:** `#elif` swallowed a shared method body once; close with `#endif` and open
  a new `#if` when only the signature differs.
- **Docker entrypoint.** With more than one module bundle, a loop over `/app/efbundle-*` replaced the
  list of names, so a new module needs no Dockerfile change.

## Try it

```bash
dotnet new ek-api -n Acme --auth identity --db postgres --tenancy shared --billing stripe
```

1. Set the free plan's `notes` limit to 2 (new organizations start on `free`). Create three notes
   in an organization: the third answers 402 with `"meter": "notes"`.
2. `GET /v1/notes/export` in that organization: 402 with `"feature": "note-export"`.
3. With a Stripe test key and a test price in `pro`, `POST /v1/organizations/{id}/billing/checkout`
   `{"planId":"pro"}`, open the URL, pay with `4242 4242 4242 4242`. Run
   `stripe listen --forward-to https://localhost:7080/v1/billing/webhooks/stripe` first.
   `GET .../billing` now shows `pro`, and export works.
4. Run `stripe events resend <id>` for an old event: nothing changes, because the API asks Stripe for
   the current state.

## Further reading

- Stripe, *Using webhooks with subscriptions*: https://docs.stripe.com/billing/subscriptions/webhooks
- Stripe, *Check the webhook signatures*: https://docs.stripe.com/webhooks#verify-manually
- Stripe, *Subscription statuses*: https://docs.stripe.com/billing/subscriptions/overview#subscription-statuses
- iyzico developer docs, *Subscription* and *Webhook*: https://docs.iyzico.com
- MDN, *402 Payment Required*: https://developer.mozilla.org/docs/Web/HTTP/Status/402
- Microsoft, *ExecuteUpdate and ExecuteDelete*: https://learn.microsoft.com/ef/core/saving/execute-insert-update-delete
