# 0006. An acceptance test defines supported

- Date: 2026-10-29
- Status: accepted
- Why, at length: [r01-core-api.md](../learning/r01-core-api.md)

## Context

A template with dozens of options has more combinations than anyone can try by hand.

## Decision

A combination is supported when `scripts/acceptance.sh` passes for it: generate, build with warnings as errors, check formatting, run every test, check no leftovers of unchosen options, and run it in Docker Compose. CI runs every preset plus a pairwise set of combinations.

## Consequences

Adding an option makes CI longer. Pairwise coverage finds most interaction bugs, not all of them.
