# R12c, the public release (1.0.0): publishing without secrets, scoring the supply chain, and testing the docs on a stranger

R12a gave Ekin its name and R12b wrote the docs. This release, 1.0.0, the last of R12's three
parts, puts the packages on nuget.org and makes the promises a public 1.0 implies: a licence, a way
to report vulnerabilities, a security review at the level most real projects need, and docs that
work for someone who has never seen the project.

The idea that runs through it: **a public release is a set of promises, so make each one checkable.**
The publish needs a person's approval and leaves a provenance record; the supply chain gets a score
anyone can see; the security review lists its gaps instead of claiming a level; and the getting
started guide was run, step by step, on a clean machine.

## Contents

1. [Trusted Publishing instead of an API key](#1-trusted-publishing-instead-of-an-api-key)
2. [A person approves every publish](#2-a-person-approves-every-publish)
3. [MIT](#3-mit)
4. [OpenSSF Scorecard](#4-openssf-scorecard)
5. [ASVS Level 2: a review that lists its gaps](#5-asvs-level-2-a-review-that-lists-its-gaps)
6. [The stranger test](#6-the-stranger-test)
7. [A template repository that regenerates itself](#7-a-template-repository-that-regenerates-itself)
8. [What 1.0 promises](#8-what-10-promises)
9. [Gotchas worth remembering](#9-gotchas-worth-remembering)

---

## 1. Trusted Publishing instead of an API key

**The choice.** The release workflow gets a nuget.org key for one hour from GitHub's OIDC token
(`NuGet/login`), then pushes. No API key is stored anywhere.

**Why.** A stored API key is a long-lived secret that can publish any version of the package from
anywhere. If it leaks (a log, a fork's workflow, a compromised laptop) an attacker can ship code to
everyone who installs Ekin. Since August 2026 nuget.org also caps new keys at 30 days, so a stored
key means a monthly chore. With Trusted Publishing nuget.org trusts a claim GitHub signs: *this
token came from workflow `release.yml` in repository `erkmangelis/dotNET-Template`, in environment
`nuget`*. A copy of the workflow elsewhere gets a token nuget.org refuses.

**Alternatives.** A scoped API key in a GitHub secret (the old way: works, but long-lived and
monthly); publishing by hand from a laptop (no provenance, depends on one machine).

**Trade-off.** The policy is set up once on nuget.org by the account owner, and the first publish
must happen within a week of creating it for a private repository (this one is public, so the
window does not apply).

## 2. A person approves every publish

**The choice.** The publish job runs in a GitHub environment, `nuget`, with the maintainer as a
required reviewer. The GitHub release is created first, automatically; nuget.org waits for a click.

**Why.** A nuget.org version cannot be deleted, only unlisted. A tag pushed by mistake, or a
release whose notes are wrong, should be catchable before it is permanent. The GitHub release is
the rehearsal: its packages are the exact bytes that go to nuget.org, with signed provenance, so the
reviewer approves something they can inspect.

**Also.** The job pushes with `--skip-duplicate`, so re-running it after a partial failure finishes
the job instead of failing on the package that already went through. Versions before 1.0 are
skipped: they stay GitHub-only, and `ek update` still finds them there.

## 3. MIT

**The choice.** MIT, chosen by the maintainer over Apache-2.0.

**Why.** It is what most of the .NET template and tool ecosystem uses, it is short enough to read,
and it puts no conditions on how a generated project is licensed or sold. Apache-2.0 adds an
explicit patent grant, which matters more for libraries with novel algorithms than for a template.
Without any licence, nobody else may legally use the code, which would make publishing pointless.

## 4. OpenSSF Scorecard

**The choice.** `scorecard.yml` runs the OpenSSF Scorecard on every push to main and weekly, uploads
the findings to code scanning and publishes the score.

**Why.** Scorecard checks the practices that decide whether a project's releases can be trusted:
branch protection, code review, token permissions in workflows, pinned dependencies, signed
releases, a security policy, dependency updates, SAST. Some are settings only the owner can change
(branch protection), and a public score keeps them from drifting. This release fixes the findings
that are code: the release workflow's tokens are now granted per job and read-only by default, and
`SECURITY.md` exists.

**Actions pinned by commit SHA.** Every `uses:` in the repository's workflows names a commit SHA,
with the tag it came from as a comment (`actions/checkout@fbc6…09 # v5`). A tag can be moved to other
code by whoever controls the action's repository; a SHA cannot. Dependabot's github-actions updates
understand this form and bump the SHA and the comment together, so pinning costs no upkeep.

**Known findings left.** The Dockerfiles stored as snapshot test output (`tests/.../Snapshots`) name
images by tag, and Scorecard counts each one as an unpinned dependency: about 300 alerts that are
test fixtures, never built. Dismiss them as "used in tests". The template's own Dockerfile also uses
tags on purpose, so a generated project gets base-image updates without editing digests.
Branch protection and required reviews are repository settings for the owner.

## 5. ASVS Level 2: a review that lists its gaps

**The choice.** [docs/asvs-l2.md](../asvs-l2.md) goes through ASVS 5.0 chapter by chapter for what
Level 2 adds, and marks five requirements as gaps: breached-password checks, re-authentication for
sensitive account changes, a session list, encrypted Data Protection keys, and one security log for
authentication events.

**Why not just close them.** Each is a real design decision, not a missing line. A breached-password
check means calling a third party on every registration; encrypting keys needs a certificate or a
vault the template cannot provide; a session list changes the token model. Rushing them into the
release that also changes how packages are published would make both worse. Listing them, with what
a project does meanwhile, is honest and useful: a team can close the ones that matter to them today.

**What the review confirmed.** The things that are hard to add later are already there: fail-closed
tenant isolation, SSRF protection checked on the resolved address, signature-based file type
detection with virus scanning, signed webhooks both ways, GraphQL depth and cost limits.

## 6. The stranger test

**The choice.** Follow [getting-started.md](../getting-started.md) exactly, in a fresh container, as
someone who has never seen the project, and fix whatever trips.

**What it found.**

- The confirmation link in the development log had `&amp;` where `&` belongs: Identity encodes the
  link for an HTML email, and the development sender logged it as it was. Pasted into a browser, the
  code was lost.
- That broken link then answered **500**: in Development, ASP.NET Core throws for a missing required
  query value instead of answering 400, and the exception handler turned it into a server error.
  The handler now maps `BadHttpRequestException` to its own status code.
- The install steps pointed at a downloaded `.nupkg`. From 1.0 they use nuget.org.

Everything else (compose, user secrets, the API calls, the checks CI runs, adding a migration)
worked as written. Integration tests run in the `Testing` environment, where the framework answers
400 by itself, which is why no test caught the second bug: some problems only show up on the path a
newcomer takes.

## 7. A template repository that regenerates itself

**The choice.** A separate public repository, `ekin-api-template`, ticked as a GitHub *template
repository*, holding one generated project: the getting-started one (Identity accounts on
PostgreSQL). After every approved publish, the release workflow generates it again from the
released package and pushes it with the release's tag.

**Why.** "Use this template" is the shortest path from curiosity to running code: no SDK tool to
install, no options to understand. But a template repository written by hand goes stale the day
after it is made. Generating it from the released package means it is always exactly what
`dotnet new` would give, and its `template-origin.json` lets `ek update` carry a project made from
it forward like any other.

**Why a deploy key.** The workflow needs to push to another repository. `GITHUB_TOKEN` cannot,
and a personal access token would reach everything its owner can. A deploy key reaches one
repository; if it leaks, that is all it can write to.

**Trade-off.** The code is named `MyService`, because a template repository cannot ask for a
name. Renaming a .NET solution by hand is tedious, so the README points people who care about the
name to `ek new`.

## 8. What 1.0 promises

Semantic versioning from here: a 1.x release does not remove an option or value, or change what an
existing option generates in a way `ek update` cannot carry across. Security fixes are released as
1.x patches; 0.x versions get no fixes, because `ek update` moves any of them to the current version.

## 9. Gotchas worth remembering

- **`id-token: write` belongs on the job that needs it.** The release job signs provenance and the
  nuget job exchanges a token; nothing else should be able to mint OIDC tokens.
- **Scorecard's own job must stay simple.** With `publish_results: true`, the job may only use a
  few known actions and must not have other jobs that write; keep it in its own workflow.
- **nuget.org signs every package it accepts**, so the bytes on nuget.org differ from the ones the
  provenance attestation covers. Verify provenance on the GitHub release's copy.
- **A version cannot be re-published to nuget.org.** If a publish goes wrong, fix forward with the
  next patch version.
- **In bash, `&` in a `${var//pattern/replacement}` replacement means the matched text** (bash 5.2).
  Decoding `&amp;` that way silently does nothing; use `sed`.

## Try it

```bash
dotnet new install Ekin.Templates
dotnet tool install --global Ekin
ek new Garage --preset saas-api

# Provenance: check the GitHub release's copy. nuget.org adds its own repository signature to a
# package, which changes its bytes, so the nuget.org copy does not match the attestation.
gh release download v1.0.0 --repo erkmangelis/dotNET-Template --pattern 'Ekin.Templates.*'
gh attestation verify Ekin.Templates.1.0.0.nupkg --repo erkmangelis/dotNET-Template
```

## Further reading

- [Trusted Publishing on nuget.org](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing).
- [Shorter nuget.org API key lifetimes](https://devblogs.microsoft.com/dotnet/strengthening-nuget-supply-chain-security-reducing-api-key-lifetime/).
- [OpenSSF Scorecard checks](https://github.com/ossf/scorecard/blob/main/docs/checks.md).
- [OWASP ASVS 5.0](https://owasp.org/www-project-application-security-verification-standard/).
- [GitHub deployment environments and required reviewers](https://docs.github.com/actions/deployment/targeting-different-environments/using-environments-for-deployment).
