# People without accounts

Many apps let someone in without an account: a contact or order form, a booking they change later
through a link in their email, a ticket a customer answers, a payment page. This page is the recipe
for those endpoints. Everything else in the API requires authorization, and these are the only
places a stranger can write, so they get a few guards of their own.

## A public form

An anonymous `POST` that creates something (a message, an order, a booking):

```csharp
var form = routes.MapGroup("/contact").WithTags("Contact").AllowAnonymous();
form.MapPost("/", SendAsync)
    .RequireRateLimiting(RateLimitPolicies.PublicForm)
    .WithIdempotency();
```

- **`RateLimitPolicies.PublicForm`**: 10 requests a minute per address (`RateLimiting:PublicForm`),
  on top of the global limit. The global limit is per caller; this one is per address whoever is
  signed in, because these are the endpoints strangers reach.
- **`.WithIdempotency()`**: a phone on a train sends the form twice. The client makes a UUID when the
  form opens and sends it as `Idempotency-Key`; the second request gets the first answer. Anonymous
  callers share one space of keys, so a key shorter than 32 characters answers 400 (a short one could
  be guessed).
- **Validate everything** with DataAnnotations on a `public` request record: lengths on every string,
  an `[EmailAddress]`, ranges on numbers. A form is where junk arrives first.
- **Send nothing the caller typed to anyone else unchecked.** If the form sends an email to its
  sender, send it to the address they typed only as a receipt, rendered through `EmailLayout`, and
  never let the form choose a recipient: that makes an open relay.
- **Add a challenge** (Cloudflare Turnstile, hCaptcha) when a form is worth spamming. Check its token
  on the server through a client registered with `AddOutboundClient`; a challenge checked only in
  the browser stops nobody.

## A secret link

Someone who booked, ordered or wrote in gets a link that lets them back to that one thing:
`https://example.com/b/Xq3…` (43 characters). `SecretLinks` makes and checks them:

```csharp
// When the booking is made:
var link = secretLinks.New("bookings.manage");
booking.ManageTokenHash = link.Hash;          // [NotAudited], unique index
booking.ManageTokenSealed = link.Sealed;      // [NotAudited]; only if you must repeat the link later
await db.SaveChangesAsync(cancellationToken);
// Put link.Token in the email. It is never stored in the clear and never logged.

// When the link is opened:
if (!SecretLinks.TryHash(token, out var hash))
{
    return TypedResults.NotFound();
}

var booking = await db.Bookings.FirstOrDefaultAsync(item => item.ManageTokenHash == hash, cancellationToken);
if (booking is null)
{
    return TypedResults.NotFound();
}
```

- The token is 256 random bits, so nobody guesses one, and the database keeps only its SHA-256: a
  leaked backup opens nothing.
- A token that cannot be one (wrong length, a character outside base64url) is turned away before
  any query, and an unknown token answers **404**, exactly like a malformed one, so a guess learns
  nothing. Never answer 403 or "expired" to a stranger.
- `Sealed` is the token encrypted with the app's data protection keys, for a feature that must put
  the link in a later email (a reminder). `secretLinks.Reveal(purpose, sealed)` opens it; the purpose
  keeps one feature's sealed tokens from opening as another's. If you never repeat the link, do not
  store it.
- Give a link what it needs and no more: a booking link changes that booking, it does not list the
  customer's other bookings. Show the caller only their own details, and never another customer's.
- Revoke a link by replacing the hash (`secretLinks.New` again and send the new link); expire it by
  storing an `ExpiresAt` beside it and answering 404 after it.
- Put links in the path or a fragment, not in a query string that ends up in logs and `Referer`
  headers, and send `Referrer-Policy: no-referrer` from the page that opens them (the API already
  does for its own answers).
- The rate limit still applies: add `RateLimitPolicies.PublicForm` to the endpoints that open a link.

When the link names its row by id and carries the token beside it (`/tickets/{id}?key=…`), load the
row and compare with `SecretLinks.Matches(token, row.TokenHash)`, which compares in constant time.

## Rate limits by credential

The global rate limit (`RateLimiting:PermitLimit` per `WindowSeconds`) belongs to the credential a
request came with, not to an address:

| The caller | Its budget |
| --- | --- |
| An API key, or any credential that is not a person | That key's own, by its id |
| A signed-in person | Their account's, on every device |
| Nobody signed in | The address's |

So fifty devices behind one router, each with a key of its own, never share one budget, and one busy
key does not throttle its owner's other keys or the owner. A credential of your own (a device key, a
kiosk's key) gets the same by adding a `CallerCredential.ClaimType` claim, such as `device:{id}`, in
its authentication handler; the API key handler is the example.
