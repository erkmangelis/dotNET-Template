# 0004. The catalog is the single source of option rules

- Date: 2026-10-30
- Status: accepted
- Why, at length: [r05-generator-tooling.md](../learning/r05-generator-tooling.md)

## Context

Options depend on each other (`--billing` needs `--tenancy`, `--graphql` needs a database). The rules were spread over docs, the CLI and the acceptance script.

## Decision

`catalog/modules.json` holds every option and rule (requires, excludes, fallback, reason) and `catalog/presets.json` the presets. `ek` applies them, the schema is generated from them, and CI's acceptance matrix is computed from them (`ek matrix`).

## Consequences

A test fails when the catalog and template.json disagree. A new option is not done until it is in both.
