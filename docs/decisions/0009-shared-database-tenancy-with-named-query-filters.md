# 0009. Shared-database tenancy with named query filters that fail closed

- Date: 2026-12-01
- Status: accepted
- Why, at length: [r10a-organizations-tenant-isolation.md](../learning/r10a-organizations-tenant-isolation.md)

## Context

Multi-tenant SaaS needs isolation that holds when someone forgets a `where` clause.

## Decision

`--tenancy shared` puts an organization on every tenant-owned row with an EF Core named query filter that matches nothing when no organization is named. `--tenancy database` (R10b) adds a database per organization on the same model.

## Consequences

Code that serves every organization must opt out of the filter by name. Tests prove isolation with one user in two organizations.
