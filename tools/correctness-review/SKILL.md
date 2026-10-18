---
name: correctness-review
description: Reviews a code change for bugs that make it behave incorrectly (logic errors, off-by-one mistakes, missing null checks, mishandled errors, broken callers) and reports each one with evidence. Use on pull requests or before merging.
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
- `correctness.wrong-variable`: the wrong identifier used, e.g. two similar parameters swapped, a copy-paste leftover, shadowing.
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
5. Before reporting, make sure the problem can actually happen: the null can really reach this point, the boundary is really hit, the error is really swallowed.
6. Focus on the change. Report a bug in unchanged code only if it is high or critical severity and the change touches the same code path.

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
- Point `line_start`/`line_end` at the line(s) with the mistake. Keep ranges to the few lines that matter.
- `title`: name the bug and where, e.g. "Loop skips the last order in `total()`".
- `message`: what the code does, what it should do, and an example input or path that shows the difference.
- `suggested_fix`: the concrete change, e.g. "Use `i <= items.Count - 1` or iterate with `foreach`."
- If you find nothing, return an empty `findings` list. That is a normal, useful result.
