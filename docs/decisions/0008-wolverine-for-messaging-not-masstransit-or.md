# 0008. Wolverine for messaging, not MassTransit or NServiceBus

- Date: 2026-11-28
- Status: accepted
- Why, at length: [r09-architectures-messaging.md](../learning/r09-architectures-messaging.md)

## Context

Messaging needs an outbox, an inbox, retries and sagas. MassTransit 9 and NServiceBus need commercial licences.

## Decision

`--messaging rabbitmq` uses Wolverine (MIT) with its EF Core outbox and inbox in the app's database.

## Consequences

Wolverine has a smaller community. Handlers are written to be safe twice whatever the library.
