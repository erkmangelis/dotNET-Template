# 0011. Hot Chocolate for GraphQL, with its Nitro licence named

- Date: 2026-12-10
- Status: accepted
- Why, at length: [r11c-api-styles-and-deployment.md](../learning/r11c-api-styles-and-deployment.md)

## Context

Hot Chocolate is the most complete GraphQL server for .NET, but every server package depends on ChilliCream.Nitro.App (ChilliCream License 1.0: free, not OSI-approved), which cannot be removed.

## Decision

`--graphql` uses Hot Chocolate 16. The Nitro IDE is served in Development only, and `docs/graphql.md` names the licence.

## Consequences

An exception to 0003 in spirit, made openly. GraphQL.NET is the fallback if the licence changes.
