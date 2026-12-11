# 0001. Native dotnet new templates, with a thin CLI on top

- Date: 2026-10-29
- Status: accepted
- Why, at length: [r01-core-api.md](../learning/r01-core-api.md)

## Context

Projects need to be generated repeatably, with options, and installed the way .NET developers already install templates.

## Decision

Generate with `dotnet new` template packages (template.json symbols and conditional content). The `ek` tool (R05) asks questions, applies the catalog's rules and calls `dotnet new`; it never renders files itself.

## Consequences

Everything `ek` does can also be done with plain `dotnet new`. `dotnet new` cannot reject combinations, so the rules live in `ek` and the catalog, and the acceptance test proves each supported combination.
