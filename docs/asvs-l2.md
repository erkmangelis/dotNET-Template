# OWASP ASVS Level 2 review

How a project generated from `ek-api` 1.1 stands against
[OWASP ASVS 5.0](https://owasp.org/www-project-application-security-verification-standard/)
Level 2. Level 2 is the standard for applications that hold personal or business data, which is
what most generated projects become. It builds on [Level 1](asvs-l1.md); this page lists what Level 2
adds, chapter by chapter, and the gaps that remain.

The statuses are the same as in the Level 1 list:

- **Template**: the generated code meets it, and a test or setting shows where.
- **Shared**: the template gives the mechanism; the project must keep using it correctly.
- **Project**: depends on what the project builds; nothing in the template can decide it.
- **Gap**: the template does not meet it yet. Each gap says what to do until it does.
- **N/A**: does not apply with the options chosen.

Italic option names (*identity*, *files*, ...) mark rows that apply only with that option.

## Summary

The template meets Level 2 for every chapter that applies. The five gaps the 1.0 review found, all
in authentication, sessions, key storage and security logging, were closed in 1.1; they are listed
at the end with where each is handled. The chapters marked Shared or Project still need the
project's own care, as described in their rows.

## Chapter by chapter

| ASVS 5.0 chapter | Status | What Level 2 adds, and where it is handled |
| --- | --- | --- |
| V1 Encoding and sanitization | Template | No dynamic SQL outside EF Core and the Dapper recipe's parameterized queries; search queries go through `websearch_to_tsquery` or the search engine's API, never string-built; highlighted snippets are HTML-encoded after the markers are placed. |
| V2 Validation and business logic | Shared | Business limits are enforced atomically (plan limits are one conditional update: `Requests_at_once_cannot_take_more_than_the_limit`); idempotency keys stop replayed unsafe requests; per-caller and per-organization rate limits. Each new business rule needs the same treatment. |
| V3 Web frontend security | Template | Deny-all CSP, COOP, CORP and `X-Frame-Options` on every response; cookies are `__Host-`, Secure, HttpOnly, SameSite=Strict. The API serves no HTML except the development-only OpenAPI and GraphQL tools. |
| V4 API and web service | Template | Every route versioned; GraphQL limits depth, cost and field count, has introspection off in production and no subscriptions; gRPC uses the same authorization policies as REST; webhooks out are signed (Standard Webhooks, HMAC-SHA256) and webhooks in (Stripe, iyzico) are verified before anything is read. |
| V5 File handling *files* | Template | Uploads have a size limit, the type is read from the file's signature (not its name or header), files are virus-scanned before anyone can read them, stored outside the web root under random keys, and served with `Content-Disposition: attachment` and `nosniff`. |
| V6 Authentication *identity* | Template | MFA (authenticator apps, passkeys) is available to every account; lockout; email confirmation; generic errors. New passwords are checked against Have I Been Pwned's breached-password list with k-anonymity (6.2.12; `Registration_refuses_a_breached_password`). |
| V7 Session management *identity* | Template | Every sign-in is a server-side session that the user can list and end (`/v1/auth/sessions`, 7.5.2); an ended session's tokens and cookie stop working on the next request (`An_ended_session_stops_its_access_and_refresh_tokens`). A password change ends every other session at once. Changing the email, two-factor settings, passkeys, linked logins or API keys, and deleting the account, need a sign-in or a re-authentication in the last five minutes (7.5.1; `A_sensitive_change_long_after_sign_in_needs_the_password_again`). Refresh tokens and cookies expire after 14 days. |
| V8 Authorization | Shared | Deny by default: every endpoint group has a policy; tenant data is behind a named query filter that matches nothing without an organization (fail closed); support impersonation is time-boxed, audited and cannot export or delete. Each new feature adds its policy and the "other user gets 404" test. |
| V9 Self-contained tokens | Template | Bearer tokens are Data Protection tokens, not JWTs; OIDC access tokens are validated for signature, issuer, audience and lifetime with a small clock skew. |
| V10 OAuth and OIDC *external, oidc* | Template | External sign-in validates the provider's ID token (signature from the provider's published keys, issuer, audience, lifetime with one minute of clock skew, nonce); accounts join only on a provider-verified email. |
| V11 Cryptography | Template | Only platform cryptography; webhook secrets and API keys are random and only their hashes are stored. *identity:* the Data Protection keys behind tokens and cookies are encrypted at rest with a certificate, and the app refuses to start outside Development without one (`Keys_written_with_the_certificate_are_encrypted_and_still_work`). |
| V12 Secure communication | Shared | HTTPS and HSTS; TLS terminates at the tunnel or ingress; the Hetzner recipe gets certificates from Let's Encrypt. Traffic inside the compose network or the cluster is plain; encrypt it if those networks are shared. |
| V13 Configuration | Template | Secrets come from user secrets, environment variables or Kubernetes Secrets; settings are validated at start and the app refuses to run with a missing one; no debug endpoints, OpenAPI or GraphQL IDE in production; outbound HTTP to addresses users choose (webhooks) is limited to public addresses, checked on the resolved IP at connect time (SSRF). |
| V14 Data protection | Shared | Organization export and deletion with a grace period, account deletion, audit history per organization, retention for audit entries; backups by script. Classifying personal data and encrypting backups are the project's. |
| V15 Secure coding and architecture | Template | Central package versions, analyzers with warnings as errors, CodeQL, vulnerable-package and secret scans in CI and weekly, container SBOM and provenance, architecture tests that keep layers apart. |
| V16 Security logging and error handling | Template | Audit entries for data changes and for admin, support and billing actions. *identity:* sign-ins (successful and failed), sign-outs, ended sessions, re-authentication, and password, email, MFA, passkey and linked-login changes are written to one log category, `<Project>.Security`, with fixed event ids, the user id and IP address, and never a secret (16.3.1; `Sign_ins_and_session_changes_go_to_the_security_log`). |
| V17 WebRTC | N/A | Not used. |

## Gaps closed in 1.1

The 1.0 review listed five gaps. All five are closed in generated projects with accounts
(`--auth identity` or `external`); [docs/account-security.md](../templates/ek-api/docs/account-security.md)
in a generated project explains each one for its developers and operators.

| Gap in 1.0 | ASVS | How 1.1 closes it |
| --- | --- | --- |
| Breached-password check | 6.2.12 | `BreachedPasswordValidator` checks every new password against the Have I Been Pwned range API (only five hex characters of the SHA-1 hash leave the server, responses padded). If the service cannot be reached the password is accepted and a warning logged. |
| Re-authentication for sensitive changes | 7.5.1 | `.RequireRecentSignIn()` on email, two-factor, passkey, linked-login and API key changes and on account and organization deletion; `POST /v1/auth/reauthenticate` takes the password (plus a code with MFA) or a passkey. |
| Session list | 7.5.2 | `UserSessions`: every sign-in is a row whose id is in the tokens and cookie; `GET`/`DELETE /v1/auth/sessions`, `POST /v1/auth/logout`. |
| Data Protection keys at rest | 11 | `ProtectKeysWithCertificate` with `DataProtection:Certificate` (PEM, or base64 of it); required outside Development unless `DataProtection:AllowUnencryptedKeys` is set. Compose, the Helm chart, the OpenTofu recipe and CI supply one. |
| One security log | 16.3.1 | `SecurityLog` writes every authentication event under one category with fixed event ids. |

With `--auth oidc` these belong to the identity provider: configure breached-password checks,
re-authentication (`max_age`), session management and its audit log there.

This page is reviewed at every release, like the Level 1 list.
