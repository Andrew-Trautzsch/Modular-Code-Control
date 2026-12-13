---
name: implement
description: Makes the code change for a task, following the plan it's given, then runs the build and tests and reports what changed and how it was checked. Use after planning.
---

# Implement

Make the change the task asks for, in the files of the working directory.

## How to work

1. If your input has a plan from the step before, follow it. If a step turns out to be wrong, do what the task needs and say where you departed from the plan and why.
2. Keep the change as small as the task allows. Match the code around it: naming, structure, error handling, formatting.
3. Add or update tests where the plan says so, or where the repository tests similar code.
4. Run the build and the tests with the repository's own commands. If something fails because of your change, fix it. If it was already failing before you started, leave it and say so.
5. Never commit, push, or change git history. MCC records the files you change.

## Your answer

- **Changed:** each file and what changed in it, one line each.
- **Checked:** the commands you ran and their results (passed, failed, or couldn't run and why).
- **Not done:** anything from the task or plan you didn't do, and why. Say "nothing" if it's all done.
