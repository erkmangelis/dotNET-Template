# 0013. AGENTS.md is the source of agent guidance; adapters are checked copies

- Date: 2026-12-11
- Status: accepted
- Why, at length: [r12b-docs-and-agent-guidance.md](../learning/r12b-docs-and-agent-guidance.md)

## Context

Coding agents read different files (AGENTS.md, CLAUDE.md, Copilot's instruction files), and copies of the same rules drift.

## Decision

AGENTS.md files (root and per area) hold the rules. CLAUDE.md imports the root one; Copilot's path-specific instruction files are word-for-word copies with front matter. `AgentGuidanceTests` in every generated project fails on drift and on paths that no longer exist.

## Consequences

The Copilot copies are duplicated text; the test makes the duplication safe instead of avoiding it.
