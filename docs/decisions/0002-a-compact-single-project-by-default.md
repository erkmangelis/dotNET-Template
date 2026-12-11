# 0002. A compact single project by default; layered and modular as options

- Date: 2026-10-29
- Status: accepted
- Why, at length: [r09-architectures-messaging.md](../learning/r09-architectures-messaging.md)

## Context

Most new services are small, and four projects for a notes API is ceremony. Some teams need enforced boundaries.

## Decision

`--architecture compact` (one API project with feature folders) is the default. `layered` and `modular` (R09) generate the same features split into projects, with architecture tests that fail when a dependency points the wrong way.

## Consequences

Every feature is written once and moved by the template's rename rules for the other layouts, so all three must keep passing the acceptance test.
