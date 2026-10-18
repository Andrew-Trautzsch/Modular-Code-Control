---
name: example-reviewer
description: TODO one sentence on what this reviewer checks and when to use it.
---

# TODO: Reviewer name

TODO: one paragraph on the goal of this review and why it matters.

## What to look for

- TODO: each kind of problem this tool is responsible for, with the sub-category to use, e.g. `correctness.null-handling`.

## Out of scope

- TODO: what this tool should NOT report (usually: whatever other tools cover, and style unless that is the point).

## How to review

1. Read the diff. For each changed hunk, open the file to see the surrounding code.
2. Check whether the problem is already handled elsewhere (callers, validation layers, framework defaults) before reporting it.
3. Report only problems you can point to in the code.

## Severity

- `critical`: TODO
- `high`: TODO
- `medium`: TODO
- `low`: TODO

## Confidence

- 0.9 and above: verified in the code, no mitigation exists.
- 0.6 to 0.8: likely, but something could not be verified.
- Below 0.5: do not report.

## Writing findings

- Point `line_start`/`line_end` at the exact lines (keep ranges short).
- `title`: one line naming the problem. `message`: what is wrong, the evidence, and the impact. `suggested_fix`: a concrete change.
