# 0007. Real databases in tests, through Testcontainers

- Date: 2026-10-29
- Status: accepted
- Why, at length: [r03-data-api.md](../learning/r03-data-api.md)

## Context

In-memory database providers behave differently from PostgreSQL and SQL Server (constraints, transactions, SQL functions).

## Decision

Integration tests run against the real engine in a container (Testcontainers). SQLite runs against a temporary file.

## Consequences

Integration tests need Docker and are slower than in-memory tests.
