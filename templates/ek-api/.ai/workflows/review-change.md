# Workflow: review a change

A checklist for reviewing a change before it merges, whether you wrote it or not. Report findings
with the file and line, most serious first; do not rewrite the change unless asked.

1. **Does it do what was asked?** Compare the diff with the request. Anything unrelated is a finding.
2. **Access.** Every new endpoint requires the right authorization, checks ownership, and has a
   test for forbidden access. No secrets, tokens or personal data in logs, responses or commits.
3. **Contracts.** Requests bind only fields a client may set. Response and event changes only add
   fields; a breaking change needs a new API version.
<!--#if (UseDatabase) -->
4. **Data.** Schema changes follow `.ai/workflows/add-migration.md`. Queries are bounded (paged,
   filtered), and writes that belong together are in one transaction.
<!--#else -->
4. **Data.** Lists are bounded (paged, filtered), and state stays behind its interface.
<!--#endif -->
5. **Failure.** Retried work is safe to run twice. Outbound calls go through a registered client
   with timeouts. Cancellation tokens are passed on.
6. **Tests.** New behaviour has tests that would fail without it. No test was skipped or weakened.
7. **Rules.** The root `AGENTS.md` and the scoped AGENTS.md files for the folders it touches.
8. **Checks.** The commands in the root `AGENTS.md` pass. Say which ones you ran.
