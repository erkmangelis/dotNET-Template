# 0012. The product is called Ekin

- Date: 2026-11-28
- Status: accepted
- Why, at length: [r12a-rename-to-ekin.md](../learning/r12a-rename-to-ekin.md)

## Context

A package ID on nuget.org is permanent, and the personal `Erkmangelis.*` prefix said nothing about the product.

## Decision

Rename to Ekin before 1.0 (R12a, 0.17.0): packages `Ekin.Templates` and `Ekin`; the `ek` command, `ek-api` and the EK analyzer ids stay. The catalog records the former names so `ek update` crosses the rename.

## Consequences

Users of 0.16.0 and older swap the packages once. The backup name was Plumb.
