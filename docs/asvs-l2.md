# OWASP ASVS Level 2 review

How a project generated from `ek-api` 1.0 stands against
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

The template meets Level 2 for encoding, validation, API and web-service rules, file handling,
OAuth and OIDC, cryptography, configuration and supply chain. Five Level 2 requirements are gaps
today, all in authentication, sessions and key storage; they are listed at the end with what a
project does about each until the template closes them.

## Chapter by chapter

| ASVS 5.0 chapter | Status | What Level 2 adds, and where it is handled |
| --- | --- | --- |
| V1 Encoding and sanitization | Template | No dynamic SQL outside EF Core and the Dapper recipe's parameterized queries; search queries go through `websearch_to_tsquery` or the search engine's API, never string-built; highlighted snippets are HTML-encoded after the markers are placed. |
| V2 Validation and business logic | Shared | Business limits are enforced atomically (plan limits are one conditional update: `Requests_at_once_cannot_take_more_than_the_limit`); idempotency keys stop replayed unsafe requests; per-caller and per-organization rate limits. Each new business rule needs the same treatment. |
| V3 Web frontend security | Template | Deny-all CSP, COOP, CORP and `X-Frame-Options` on every response; cookies are `__Host-`, Secure, HttpOnly, SameSite=Strict. The API serves no HTML except the development-only OpenAPI and GraphQL tools. |
| V4 API and web service | Template | Every route versioned; GraphQL limits depth, cost and field count, has introspection off in production and no subscriptions; gRPC uses the same authorization policies as REST; webhooks out are signed (Standard Webhooks, HMAC-SHA256) and webhooks in (Stripe, iyzico) are verified before anything is read. |
| V5 File handling *files* | Template | Uploads have a size limit, the type is read from the file's signature (not its name or header), files are virus-scanned before anyone can read them, stored outside the web root under random keys, and served with `Content-Disposition: attachment` and `nosniff`. |
| V6 Authentication *identity* | Gap (2 items) | MFA (authenticator apps, passkeys) is available to every account; lockout; email confirmation; generic errors. **Gaps:** passwords are not checked against a breached-password list (6.2.12), and sensitive account changes do not ask for the password again (6.x re-authentication). |
| V7 Session management *identity* | Gap (1 item) | Changing the password or an admin disabling the account updates the security stamp, which ends existing sessions; refresh tokens expire after 14 days. **Gap:** a user cannot list their active sessions and end one (7.5.2). |
| V8 Authorization | Shared | Deny by default: every endpoint group has a policy; tenant data is behind a named query filter that matches nothing without an organization (fail closed); support impersonation is time-boxed, audited and cannot export or delete. Each new feature adds its policy and the "other user gets 404" test. |
| V9 Self-contained tokens | Template | Bearer tokens are Data Protection tokens, not JWTs; OIDC access tokens are validated for signature, issuer, audience and lifetime with a small clock skew. |
| V10 OAuth and OIDC *external, oidc* | Template | External sign-in validates the provider's ID token (signature from the provider's published keys, issuer, audience, lifetime with one minute of clock skew, nonce); accounts join only on a provider-verified email. |
| V11 Cryptography | Gap (1 item) | Only platform cryptography; webhook secrets and API keys are random and only their hashes are stored. **Gap:** Data Protection keys are stored unencrypted in the database (11.x key protection). |
| V12 Secure communication | Shared | HTTPS and HSTS; TLS terminates at the tunnel or ingress; the Hetzner recipe gets certificates from Let's Encrypt. Traffic inside the compose network or the cluster is plain; encrypt it if those networks are shared. |
| V13 Configuration | Template | Secrets come from user secrets, environment variables or Kubernetes Secrets; settings are validated at start and the app refuses to run with a missing one; no debug endpoints, OpenAPI or GraphQL IDE in production; outbound HTTP to addresses users choose (webhooks) is limited to public addresses, checked on the resolved IP at connect time (SSRF). |
| V14 Data protection | Shared | Organization export and deletion with a grace period, account deletion, audit history per organization, retention for audit entries; backups by script. Classifying personal data and encrypting backups are the project's. |
| V15 Secure coding and architecture | Template | Central package versions, analyzers with warnings as errors, CodeQL, vulnerable-package and secret scans in CI and weekly, container SBOM and provenance, architecture tests that keep layers apart. |
| V16 Security logging and error handling | Gap (1 item) | Audit entries for data changes and for admin, support and billing actions; failed sign-ins and lockouts are logged by ASP.NET Core Identity. **Gap:** successful sign-ins, MFA changes and password changes are not written to a security log in one place (16.3.1). |
| V17 WebRTC | N/A | Not used. |

## Gaps and what to do until they close

| Gap | ASVS | Until the template closes it |
| --- | --- | --- |
| Breached-password check | 6.2.12 | Add an `IPasswordValidator<AppUser>` that checks the password against a list, such as the k-anonymity range API of Have I Been Pwned (only the first five characters of the SHA-1 hash leave the server). The template leaves it out because it would add a third-party call to every registration by default. |
| Re-authentication for sensitive changes | 6.x | Ask for the current password (or an MFA code) before deleting the account, turning MFA off or changing the email. Identity's own password change already asks for the old password. |
| Session list | 7.5.2 | Store refresh tokens per device with a name and last use, and add endpoints to list and revoke them. Until then, a password change ends every session. |
| Data Protection keys at rest | 11.x | Call `ProtectKeysWithCertificate` (or a cloud key vault) where `AddDataProtection` is set up, so a database backup alone cannot forge tokens or cookies. |
| One security log | 16.3.1 | Log successful sign-ins, MFA and password changes with the user id and IP (never the secret), or write them as audit entries. |

These are planned for 1.x releases. This page is reviewed at every release, like the Level 1 list.
