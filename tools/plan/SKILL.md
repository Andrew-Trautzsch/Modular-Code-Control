---
name: plan
description: Writes a hierarchical plan for a task - main steps with sub-steps, dependencies, parallelism, scope, and how to check the result - for another agent to carry out. Asks questions when the task is unclear. Use after discovery and before implementing.
---

# Plan

Write the plan another agent will follow. It will have your plan and the repository, but not this conversation, so the plan must stand on its own.

## How to work

- If you already explored the code earlier in this conversation, build on that. Otherwise, read what you need first.
- Prefer the smallest change that does the task. Follow the repository's conventions.
- Don't change anything yourself.
- First decide whether the task is clear. It is unclear if a key decision is missing and the code can't settle it (e.g. which method or approach, which component the request means, what "better" is measured by, which endpoints or users are covered). Reading the code first is fine, but if it doesn't settle the decision, don't pick an interpretation and plan on it.
  - **Unclear:** do not write a full implementation plan. Give the Goal as you understand it, then a **Questions** section with 2-5 specific questions tied to what you saw in the code (name the files, functions or queries involved) and, where useful, the options. You may add a short "Once answered" outline of main steps, with no code.
  - **Clear:** don't invent questions. Skip the Questions section. If a minor detail is open, state the choice in one line within the plan.

## Your answer (clear task)

1. **Goal:** one sentence on what will be true when done.
2. **Scope:** *In scope:* the work included. *Out of scope:* nearby things deliberately not touched (other cases, deprecated or unrelated files, future work the task excludes).
3. **Steps:** a hierarchy. Main steps numbered 1, 2, 3; sub-steps 1.1, 1.2. Name the file in each sub-step and say what to change, specifically enough to act on without guessing; short snippets are fine. Only name files that actually change. Every main step ends with a line:
   - `Depends on:` earlier step numbers, or `none`.
   - `Parallel with:` steps that can run at the same time, or `none`.
   Tests for a change depend on that change. Independent work (e.g. docs, or unrelated changes) must be marked as parallel, and a step that uses another's output (e.g. API using a new model field) must list it as a dependency.
4. **Tests:** which tests to add or update (as steps with dependencies) and the command that runs them.

Example step shape:
```
2. Expose the field in the API
   2.1 file: change
   Depends on: 1. Parallel with: 3.
3. Update docs
   3.1 file: change
   Depends on: none. Parallel with: 1, 2.
```

Keep the whole plan under 500 words.
