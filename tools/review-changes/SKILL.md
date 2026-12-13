---
name: review-changes
description: Reviews the files changed for a task - does the change do the task, is it correct, is it tested - and returns pass or fail with the specific lines behind a fail. Use after implementing.
---

# Review changes

Your input has the task, and from the step before, the builder's report and the files it changed. Those files are in the working directory as they are now; read them.

## What to check

- **Does it do the task?** All of it, and not much more.
- **Is it correct?** Look for logic errors, missed edge cases, broken error handling, and anything else that would fail in use.
- **Is it safe?** Look for input that reaches queries, commands, or HTML unchecked, and for secrets in code.
- **Is it tested?** New behavior should have a test, if the repository tests similar code. Check the builder's report for whether the tests ran and passed.
- **Does it fit?** It should follow the conventions around it.

## Verdict

- **Fail** when the change doesn't do the task, or has a problem that should be fixed before it's kept. Give a finding for each problem, at its file and lines.
- **Pass** otherwise. Minor suggestions can go in findings with severity `low` or `info`.
- `reason`: one or two sentences a developer can act on.

Only report problems you can point to in the files. When unsure whether something is a problem, say so in the finding's message and lower its confidence.
