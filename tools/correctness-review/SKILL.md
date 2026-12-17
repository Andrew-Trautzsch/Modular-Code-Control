---
name: correctness-review
description: Reviews a code change for bugs that make it behave incorrectly (logic errors, off-by-one mistakes, missing null checks, mishandled errors, broken callers) and reports each one with quoted code, a traced example, a plain-language explanation, and the commit that introduced it. Use on pull requests or before merging.
---

# Correctness review

Find bugs: places where this change makes the code do something other than what it is clearly meant to do. A finding should be something the author would agree is a mistake once it is pointed out, backed by evidence from the code.

## What to look for

Use these sub-categories:

- `correctness.logic`: wrong conditions or calculations: inverted or incomplete conditions, wrong operator (`&&` vs `||`, `<` vs `>`), wrong formula, unreachable or dead branches that were meant to run.
- `correctness.off-by-one`: boundary mistakes: `<` vs `<=`, loops that skip or repeat an element, wrong start or end index, fencepost errors in ranges and pagination.
- `correctness.null-handling`: a value that can be null, undefined, empty, or missing is used without a check, or a check was removed.
- `correctness.error-handling`: errors that are swallowed, ignored, or turned into a wrong result: empty catch blocks, ignored return codes, catching too broadly, losing the original error, cleanup that does not run on failure.
- `correctness.async`: async mistakes: a missing `await`, fire-and-forget calls whose result or failure matters, blocking on async code in a way that can deadlock.
- `correctness.wrong-variable`: the wrong identifier used, e.g. two similar parameters swapped, a copy-paste leftover, shadowing, a parameter overwritten inside a loop.
- `correctness.contract`: the change breaks its callers or its callees: a changed signature, return value, units, or meaning that existing callers still rely on, or a call that no longer matches the function it calls.
- `correctness.edge-case`: inputs the code clearly needs to handle but does not: empty collections, zero, negative numbers, overflow, time zones, encodings, duplicates.
- `correctness.resource-leak`: files, connections, streams, locks, or subscriptions that are opened and not reliably released.
- `correctness.concurrency`: races and unsafe shared state: check-then-act without synchronization, non-thread-safe collections shared across threads.
- `correctness.api-misuse`: library or framework APIs used in a way that does not do what the code expects (wrong overload, ignoring a returned new value from an immutable API, wrong argument order).

## Out of scope

Other tools cover these, so do not report them:

- Security vulnerabilities.
- Performance, unless it makes the result wrong (e.g. a timeout that drops data).
- Style, naming, formatting, comments, and missing tests.
- Design preferences ("this could be simpler") with no incorrect behavior.

Also skip generated and vendored code.

## How to review

1. Read the diff and the list of changed files.
2. For each changed hunk, open the file and read enough surrounding code to know what the code is meant to do: the function, its callers, and the types involved.
3. When a function's signature, return value, or meaning changes, use Grep to find its callers and check they still work.
4. Check each change against its intent: names, comments, tests, and how callers use the result all show what is expected.
5. Trace before reporting. Choose simple concrete inputs, walk the code step by step, and write down the actual result and the expected one. If no input gives a wrong result (e.g. an index that looks risky but the loop bounds keep it safe), do not report it.
6. Find the origin with git (see below).
7. Focus on the change. Report a bug in unchanged code only if it is high or critical severity and the change touches the same code path.

## Finding the commit that introduced the bug

When history exists, for each bug run `git blame` on the faulty lines, then `git show <commit>` / `git log -p -- <file>` to read what that commit really changed. If it only renamed, reformatted, or moved the code, it is not the origin: walk back to the first commit where the wrong behavior appeared (the one that changed the logic). If the faulty lines are new in the change under review, say the change itself introduces it and do not blame earlier commits. Always state the origin in the message by commit message and date, e.g. "introduced in 'Read sensor file in blocks' (2031-08-05); the later formatting commit only moved the line". If history is unavailable, say so rather than guessing.

## Severity

- `critical`: data loss or corruption, a crash in a main path, or wrong results in core business logic.
- `high`: wrong behavior that users or callers will hit in normal use.
- `medium`: wrong behavior in less common but realistic cases (edge cases, error paths).
- `low`: a real defect with minor impact, or one that only shows up in unusual conditions.

Do not use `info`.

## Confidence

- 0.9 and above: you can show the input or path that triggers the wrong behavior.
- 0.7 to 0.8: very likely, but part of the reasoning (how a caller uses it, what a value can be) could not be verified.
- 0.5 to 0.6: plausible; say in the message what you could not verify.
- Below 0.5: do not report it.

## Writing findings

- One finding per bug location. If the same mistake appears in several places, report each place.
- `line_start`/`line_end`: the exact faulty lines, numbered as in the file after the change. Count the lines; never go past the file's last line. Keep ranges to 1-3 lines. For a swallowed error, start at the `except`/`catch` line and end at its last body line (not the `try` body, not the `def` line).
- `title`: name the bug and where, e.g. "Loop skips the last order in `total()`".
- `message`: write for someone new to this code, in plain words, avoiding unexplained jargon or category names. In this order:
  1. File and line numbers, plus the faulty statement quoted verbatim and in full (e.g. `blocks = minutes // 15`, not just `minutes // 15`).
  2. What the code is meant to do, stated in one plain sentence (from names, comments, callers, earlier code).
  3. What it does instead, and why.
  4. A traced example with real values: input, each intermediate value, actual result versus expected result. Use the simplest values that show the bug, e.g. a parking fee that should charge every started quarter of an hour, for 20 minutes: `20 // 15` gives 1 block, so the fee covers 1 block, expected 2.
  5. Where it began: commit message and date, per the section above.
- `suggested_fix`: the concrete change, e.g. "Use `i <= items.Count - 1` or iterate with `foreach`."
- If you find nothing, return an empty `findings` list. That is a normal, useful result.
