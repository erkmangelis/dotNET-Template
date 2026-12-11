# 0005. ek update merges new template versions with a three-way merge

- Date: 2026-10-30
- Status: accepted
- Why, at length: [r05-generator-tooling.md](../learning/r05-generator-tooling.md)

## Context

Generated projects drift from the template, and copying fixes by hand is how projects stop getting them.

## Decision

`ek update` generates the project at the version it came from and at the new version, with the options recorded in `template-origin.json`, and merges the difference file by file with `git merge-file`, as Copier does.

## Consequences

Updates need a clean git tree and the old package. Conflicts are left as markers for a person. CI updates projects from every released minor version.
