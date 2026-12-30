# Account security

What protects the accounts in this API beyond passwords and MFA, and what a client and an operator
need to do about it. Each section names the OWASP ASVS 5.0 Level 2 requirement it meets.

## Who may make an account (ASVS 6.4)

`SignUp:Mode` decides it, in `SignUpPolicy`, for `POST /v1/auth/register` and for the first sign-in
with an external provider alike: `Open` (the default) lets anyone register,
<!--#if (UseTenancy) -->
`InviteOnly` only an email with a pending invitation,
<!--#endif -->
and `Closed` nobody. A refused sign-up answers 403 with the code `sign_up_closed`; it says nothing
about whether the email already has an account.

In every mode an admin with `users.create` adds a person with `POST /v1/admin/users`. The account is
made with the email confirmed, and the person gets a reset code by email to choose their own
password: no admin ever knows it, and nothing is sent in a link that could be forwarded.

## Breached passwords are refused (ASVS 6.2.12)

Every new password (registration, password change, reset) is checked against the
[Have I Been Pwned](https://haveibeenpwned.com/Passwords) list of passwords from data breaches
(`Features/Auth/BreachedPasswords.cs`). Only the first five characters of the password's SHA-1 hash
leave the server, and the answer is padded, so the service never learns the password.

- A breached password gets 400 with the error code `BreachedPassword`.
- If the list cannot be reached within a few seconds, the password is accepted and a warning logged:
  an outage elsewhere never stops people signing up.
- Turn it off with `BreachedPasswords:Enabled=false` (for example on a network with no internet
  access). The client's timeouts are under `OutboundHttp:PwnedPasswords`.

## Sensitive changes ask who you are again (ASVS 7.5.1)

A stolen token or an unlocked laptop must not be enough to take an account over. These changes need
a sign-in, or a re-authentication, within the last five minutes:

- a new email (`POST /v1/auth/manage/info` with `newEmail`),
- turning two-factor sign-in on or off, or resetting its key or recovery codes (`/v1/auth/manage/2fa`),
- adding or removing a passkey, linking or unlinking an external provider,
- creating or rotating an API key,
- deleting the account or an organization, where those exist.

Otherwise they answer 403 with `"code": "reauthentication_required"`. The client then asks for the
password (and a code when two-factor sign-in is on), or a passkey, and posts it:

```http
POST /v1/auth/reauthenticate
{ "password": "...", "twoFactorCode": "123456" }
```

`204` means the session is confirmed for the next five minutes; retry the change. Wrong answers count
towards lockout like failed sign-ins. For a passkey, call `POST /v1/auth/passkeys/request-options`
with the user's email, pass the result to `navigator.credentials.get()` and send the result as
`passkeyCredential`. An account with neither a password nor an authenticator (passkeys or external
sign-in only) signs in again instead. Changing the password itself already asks for the old one.

To protect a new endpoint the same way, add `.RequireRecentSignIn()` to it.

## Sessions can be listed and ended (ASVS 7.4, 7.5.2)

Every sign-in, whatever its method, becomes a row in `UserSessions` (`Features/Auth/UserSessions.cs`),
and its id goes into the bearer token, the refresh token and the cookie. A revoked session's tokens
and cookie stop working on their very next request, not when they expire.

| Request | What it does |
| --- | --- |
| `GET /v1/auth/sessions` | The user's active sessions: method, user agent, IP address, sign-in time, last seen, and which is this one |
| `DELETE /v1/auth/sessions/{id}` | End one session |
| `DELETE /v1/auth/sessions` | End every session but this one |
| `POST /v1/auth/logout` | End this session (cookie or bearer) |

A password change or reset ends every other session at once. A refresh keeps the session; a session
unused for 14 days (the refresh token's and cookie's lifetime) is over and is removed at the user's
next sign-in. Tokens issued before sessions existed keep working and become a session at their next
refresh.

## The keys behind tokens and cookies are encrypted (ASVS 11)

Bearer tokens, refresh tokens, cookies and Identity's email and reset codes are protected with
ASP.NET Core Data Protection keys. They are stored in the database (table `DataProtectionKeys`) so
every instance shares them, and outside Development they are encrypted with a certificate
(`Features/Auth/DataProtectionKeys.cs`): someone with a database backup alone cannot forge a sign-in.

Make the certificate once per environment and keep it secret, next to the database password:

```bash
bash scripts/dataprotection-certificate.sh        # prints one base64 line
```

On Windows without OpenSSL, the same in PowerShell 7:

```powershell
$rsa = [System.Security.Cryptography.RSA]::Create(3072)
$request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new("CN=MyProject Data Protection", $rsa, "SHA256", [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
$certificate = $request.CreateSelfSigned([DateTimeOffset]::UtcNow, [DateTimeOffset]::UtcNow.AddYears(10))
[Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($certificate.ExportCertificatePem() + "`n" + $rsa.ExportPkcs8PrivateKeyPem()))
```

Set it as `DataProtection__Certificate` (`DATAPROTECTION_CERTIFICATE` in `.env` for compose; a key of
the app's settings Secret on a cluster). PEM text works too. Outside Development and the tests the app
refuses to start without it; `DataProtection:AllowUnencryptedKeys=true` runs without one, which you
should only do knowingly.

- **Losing the certificate** signs everyone out and breaks email and reset links in flight; nothing
  else is lost. Back it up.
- **Rotating it**: move the old value to `DataProtection:PreviousCertificates:0`, set the new one as
  `Certificate`, and deploy. New keys use the new certificate; old ones stay readable. Remove the
  old certificate after 90 days, when every key it encrypted has expired.
- **Keys made before the certificate** stay readable as they are until they expire (90 days).

## One security log (ASVS 16.3)

Security events are written under one log category, `MyProject.Security`
(`Features/Auth/SecurityLog.cs`), with a fixed event id each. Every event has the user id, the
session id where there is one and the caller's IP address, and never an email, password, token or code.

| Id | Event | Level |
| --- | --- | --- |
| 1000 | `SignedIn` (with the method: pwd, mfa, passkey, a provider) | Information |
| 1001 | `SignInFailed` (wrong password or code, locked out, unconfirmed, unknown account) | Warning |
| 1002 | `SignedOut` | Information |
| 1003 | `SessionRevoked` (by the user, or by a password change) | Information |
| 1004 / 1005 | `Reauthenticated` / `ReauthenticationFailed` | Information / Warning |
| 1010 | `PasswordChanged` (changed, reset, added, removed) | Information |
| 1011 | `BreachedPasswordRefused` | Information |
| 1012 | `EmailChanged` | Information |
| 1013 | `TwoFactorChanged` (enabled, disabled, key reset, recovery codes) | Information |
| 1014 | `PasskeyChanged` | Information |
| 1015 | `LoginChanged` (external provider linked or unlinked) | Information |
| 1016 | `AccountDeleted` | Information |

The events go wherever the app's logs go (the console, and OpenTelemetry when it is configured).
Route the category to a store of its own and keep it longer than the rest; alert on bursts of
`SignInFailed` from one address. Changes to data, and admin, support and billing actions, are in the
audit history instead (`docs/database.md`).
