---
name: example-gate
description: TODO one sentence on what this gate checks and when it fails.
---

# TODO: Gate name

TODO: the rule this gate enforces, stated so a reviewer could apply it by hand.

## Fail when

- TODO: each condition that fails the gate. Be specific: a gate that fails on vague grounds gets ignored.

## Pass when

- TODO: what a passing change looks like. When in doubt, pass and explain in `reason`.

## Output

- `verdict`: `pass` or `fail`.
- `reason`: one or two sentences a developer can act on.
- `findings`: the specific lines that caused a fail (optional for a pass).
