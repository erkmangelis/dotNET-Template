---
applyTo: "tests/**"
---

# AGENTS.md: tests

Rules for the test projects. The root `AGENTS.md` still applies.

## Projects

- `tests/MyProject.Api.UnitTests`: logic without HTTP or a database. Fast; no Docker.
- `tests/MyProject.Api.IntegrationTests`: the real API through `ApiFactory` (one running API per
  test run) and HTTP calls, as a client would make them.
<!--#if (UsePostgres) -->
  Needs Docker: Testcontainers starts PostgreSQL.
<!--#elif (UseSqlServer) -->
  Needs Docker: Testcontainers starts SQL Server.
<!--#elif (UseSqlite) -->
  Runs against a temporary SQLite file; no Docker.
<!--#endif -->
<!--#if (UseMedia) -->
  The media tests need FFmpeg on the PATH: they make their clips with it at run time.
<!--#endif -->
<!--#if (!UseCompact) -->
- `tests/MyProject.ArchitectureTests`: fails when a project references one it must not. Never
  weaken a rule to make a change pass; move the code instead. See `docs/architecture.md`.
<!--#endif -->
- `tests/MyProject.Analyzers.Tests`: the project's own analyzers (EK0001 and on), each with code that
  must and must not trigger it. See `docs/analyzers.md`.

## Writing tests

- Test behaviour through the public surface: HTTP calls in integration tests, public methods in
  unit tests. Do not test private methods or EF Core itself.
- Tests share one API and one database, so make every name, email and title unique
  (`Guid.NewGuid()`) and never assume a table is empty.
- Wait for background work with `Eventually.HoldsAsync`, never with `Task.Delay`.
- Control time through `TimeProvider` (`FakeTimeProvider` in unit tests), never through the clock.
<!--#if (UseAuth) -->
- Every feature that touches user data gets a test proving another user cannot read or change it
<!--#if (UseNotes) -->
  (`NoteOwnershipTests` is the example). Sign users in with `TestUsers`.
<!--#else -->
  Sign users in with `TestUsers`.
<!--#endif -->
<!--#endif -->
<!--#if (UseTenancy) -->
<!--#if (UseNotes) -->
- Every tenant-owned feature gets a test proving another organization cannot see it, with the same
  user in both (`Tenancy/TenantIsolationTests.cs` is the example).
<!--#else -->
- Every tenant-owned feature gets a test proving another organization cannot see it, with the same
  user in both (`OrganizationClient` signs a user into two organizations).
<!--#endif -->
<!--#endif -->
- A bug fix starts with a test that fails without the fix.
- Never skip, disable or delete a failing test to get a green build. Fix the cause, or stop and say
  what is failing.
