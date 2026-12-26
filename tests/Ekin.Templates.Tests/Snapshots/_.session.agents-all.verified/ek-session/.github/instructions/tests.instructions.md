---
applyTo: "tests/**"
---

# AGENTS.md: tests

Rules for the test projects. The root `AGENTS.md` still applies.

## Projects

- `tests/Acme.Live.Server.UnitTests`: logic without a network: games, the codec, the rate limit,
  the replay buffer, settings checks. Fast.
- `tests/Acme.Live.Server.IntegrationTests`: the real server through `ServerFactory` (one running
  server per test run) and WebSocket clients (`TestClient`), as a real client would connect.
- `tests/Acme.Live.Analyzers.Tests`: the project's own analyzers (EK0001 and on), each with code that
  must and must not trigger it. See `docs/analyzers.md`.

## Writing tests

- Test behaviour through the public surface: messages over a WebSocket in integration tests, public
  methods in unit tests. Do not test private methods.
- Tests share one server, so give every room a unique name (`Guid.NewGuid()`) and never assume a
  room or the server is empty.
- Wait for a message with `TestClient.ReceiveAsync(type)`, which skips the others (state ticks,
  mostly). Never wait with `Task.Delay`.
- Control time through `TimeProvider` (`FakeTimeProvider` in unit tests), never through the clock.
  Games get the elapsed time as an argument; test them by calling `Tick` directly.
- A test that stops the server makes a server of its own with `WithWebHostBuilder`.
- A bug fix starts with a test that fails without the fix.
- Never skip, disable or delete a failing test to get a green build. Fix the cause, or stop and say
  what is failing.
