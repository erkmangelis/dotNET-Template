# Load testing

<!--#if (UseExample) -->
`loadtest/sessions.js` is a [k6](https://grafana.com/docs/k6/latest/) script. Each virtual user opens
a session, joins one of a few rooms, steers its dot ten times a second and chats once a second, then
closes and starts again.
<!--#else -->
`loadtest/sessions.js` is a [k6](https://grafana.com/docs/k6/latest/) script. Each virtual user opens
a session, joins one of a few rooms and chats once a second, then closes and starts again. Add your
game's inputs beside the chat timer once there is a game.
<!--#endif --> It fails when:

- fewer than 99% of sessions get a `welcome`,
- the 95th percentile time for a chat line to come back through the room is over 250 ms,
- any reliable message goes missing (a gap in `seq`), or
- the server answers any message with an error.

CI runs it against the production container on every push (`container` job, 20 users for 20
seconds), so a change that breaks the server under load or makes it much slower fails the build.

## Run it

Start the server the way production runs it, with a higher connection limit per address (every
connection comes from one machine, and the production limit is 20):

```bash
echo "MAX_CONNECTIONS_PER_ADDRESS=1000" >> .env
docker compose up -d --build
docker run --rm -i --network host grafana/k6:2.4.0 run - < loadtest/sessions.js
```

Change the load with `-e`: `VUS` (users, 20), `DURATION` (30s), `ROOMS` (rooms they spread over, 5),
`SESSION_SECONDS` (how long each session lasts, 10) and `BASE_URL` (`ws://localhost:8080`). For
example `-e VUS=500 -e ROOMS=50`. Put the limit back when you are done.

The script closes with code 1000 on purpose: that ends the session at once. A close without a code
would keep each session for `Server:ResumeSeconds`, and the rooms would fill with the users of
earlier iterations (`room-full`).

## A measured number

On a 4 vCPU cloud machine, with the Release build and k6 on the same machine, 500 users over 50
rooms (10 per room), 15-second sessions, for 30 seconds:

| Messages received | Messages sent | Chat p95 | Lost reliable messages | Errors |
| --- | --- | --- | --- | --- |
| about 14,700 a second | about 5,400 a second | 37 ms | 0 | 0 |

Treat it as a starting point, not a promise: k6 on the same machine takes much of the CPU, and your
game's tick work and state size change everything. Measure on your own hardware with your own game.

## Reading the result

- `chat_latency` p(95): the round trip through a room; it includes waiting for the room's loop.
- `reliable_gaps`: must be 0. Anything else means messages were lost; that is a bug.
- `state_messages`: state ticks received. Fewer than users × tick rate means ticks with no change
  were skipped, which is expected.
- `ws_connecting`: time to open a connection. It climbs first when the server is saturated.

The server's own metrics (meter `MyProject.Server`) say where time goes: `server.room.tick.duration`,
`server.room.tick.skipped`, `server.messages.dropped` by reason, `server.connections`.

## Tips

- Run k6 on a different machine from the server for numbers that matter.
- Increase `VUS` in steps and watch where chat p95 starts to climb; that is the server's capacity for
  this game.
- Never point a load test at a server you do not own, or at production without warning the team.
