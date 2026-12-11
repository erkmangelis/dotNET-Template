# Security policy

## Reporting a vulnerability

Please do not open a public issue. Report it privately through GitHub:
**Security > Report a vulnerability** on this repository
([direct link](https://github.com/erkmangelis/dotNET-Template/security/advisories/new)).

Include what is affected (the `ek` tool, the template, or code it generates, with the options
used), how to reproduce it, and what an attacker gains. You will get an answer within seven days.
Fixes are released as a new version with a GitHub security advisory; reporters are credited
unless they ask not to be.

## Supported versions

| Version | Supported |
| --- | --- |
| 1.x | Yes: fixes are released as 1.x patches |
| 0.x | No: update with `ek update` (see [docs/upgrading.md](docs/upgrading.md)) |

## Generated projects

A project generated from the template is yours once it exists: a fix in the template reaches it
only when you run `ek update`. Security fixes say in `CHANGELOG.md` which options they affect, so
you can tell whether your project needs the update. The generated project's own security checks
(vulnerable packages, secrets, CodeQL) are described in its `docs/security-scanning.md`.
