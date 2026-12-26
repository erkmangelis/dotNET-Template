# Workflow: review a change

A checklist for reviewing a change before it merges, whether you wrote it or not. Report findings
with the file and line, most serious first; do not rewrite the change unless asked.

1. **Does it do what was asked?** Compare the diff with the request. Anything unrelated is a finding.
2. **Trust.** Every value from a client is checked (sizes, names, text, numbers in range) and an
   unknown field is refused. No resume tokens, chat text or personal data in logs or errors.
3. **Protocol.** Message changes only add optional fields; a change that breaks clients needs a new
   protocol version, and `docs/protocol.md` says what changed.
4. **Concurrency.** Room state is touched only by the room's loop. Nothing on a receive loop waits on
   another client; sends use `TrySend` and a full queue closes the slow client.
5. **Limits.** Anything a client can grow (rooms, members, queues, text) has a configured limit.
6. **Tests.** New behaviour has tests that would fail without it. No test was skipped or weakened.
7. **Rules.** The root `AGENTS.md` and the scoped AGENTS.md files for the folders it touches.
8. **Checks.** The commands in the root `AGENTS.md` pass. Say which ones you ran.
