# Tool templates

Starting points for the four tool types. MCC skips this folder (it starts with `_`).

| Template | Output | Runner support |
|---|---|---|
| `reviewer/` | `findings` | yes |
| `gate/` | `verdict` (+ optional findings) | yes |
| `fixer/` | `patch` | format only, not executed yet |
| `generator/` | `artifact` | format only, not executed yet |

## Make a new tool

1. Copy a template folder to `tools/<tool-id>/`, e.g. `tools/migration-check/`.
2. Set the same id in three places: the folder name, `id` in `tool.yaml`, and `name` in `SKILL.md`.
3. Replace every `TODO`.
4. Run `mcc validate` (or `mcc tools list`).

Every change to a tool should bump `version` in `tool.yaml`. Results are attributed to the exact tool content (its content hash) either way, but the version is what people read.

Keep reviewer and gate `output.schema.json` files in sync with MCC's finding contract (PROJECT_CONTEXT.md section 6.4). MCC validates against both, so a looser schema doesn't let invalid findings through; it only means the agent finds out later.
