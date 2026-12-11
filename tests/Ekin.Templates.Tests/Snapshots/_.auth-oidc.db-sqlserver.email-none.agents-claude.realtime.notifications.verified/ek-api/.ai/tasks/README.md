# Task handoffs

When work stops before it is finished (a session ends, a person takes over, another agent picks it
up), leave a handoff here so the next one does not start from nothing. One file per task:
`.ai/tasks/<yyyy-mm-dd>-<short-name>.md`. Delete it when the task is done; permanent decisions
belong in `docs/`, not here.

A handoff holds:

```markdown
# <task>

- Date and commit: 2026-01-31, abc1234
- Goal: what was asked, and how we know it is done.
- Changed: the files and behaviour changed so far.
- Checked: the commands run and their results (failures too).
- Left: what is not done, what blocks it, and the exact next step.
```

Read the open handoffs before starting related work, and check them against the code: they say
what someone believed at the time, not what is true now. Never put secrets, credentials or copied
conversations in a handoff.
