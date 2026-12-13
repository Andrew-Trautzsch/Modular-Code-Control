---
name: plan
description: Writes a step-by-step plan for a task - which files to change, what to change in each, and how to check the result - for another agent to carry out. Use after discovery and before implementing.
---

# Plan

Write the plan another agent will follow to do the task. It will have your plan and the repository, but not this conversation, so the plan has to stand on its own.

## How to work

- If you already explored the code earlier in this conversation, build on that. Otherwise, read what you need first.
- Prefer the smallest change that does the task. Follow the conventions already in the repository.
- Don't change anything yourself.

## Your answer

1. **Goal:** one sentence on what will be true when the task is done.
2. **Steps:** numbered. Each names a file and says what to change in it, specifically enough to carry out without guessing. Short code snippets are fine where they remove doubt.
3. **Tests:** which tests to add or update, and the command that runs them.
4. **Risks and assumptions:** what could break, and anything you assumed about the task.

Keep it under about 500 words.
