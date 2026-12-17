# Tool starting points

Tools have no types (ADR-0008): a tool is any agent task, described by its abilities, inputs, and output format. These folders are starting points for four common shapes. MCC skips this folder (it starts with `_`).

| Folder | Abilities | Output | What MCC can do with it |
|---|---|---|---|
| `reviewer/` | read | `findings` | Post PR comments; measure findings per tool version |
| `gate/` | read | `verdict` (+ optional findings) | Set a commit status that can block a merge |
| `fixer/` | read, edit | `text` | Pass its summary to the next tool; record the files it changed as a diff (milestone 5, step 6) |
| `generator/` | read, edit | `text` | Pass its summary to the next tool; record the files it wrote as a diff (milestone 5, step 6) |

Every output format runs: a `text` answer is printed by `mcc run` and passed on to a tool that pipes from it; `json` must match the tool's schema. See also the example tools `say-hello` and `say-the-opposite`, and `mcc-default-track` (a track: a tool whose instructions are added to every agent in a pipeline).

## Make a new tool

1. Copy a folder to `tools/<tool-id>/`, e.g. `tools/migration-check/`.
2. Set the same id in three places: the folder name, `id` in `tool.yaml`, and `name` in `SKILL.md`.
3. Replace every `TODO`, and set `abilities`, `inputs`, `output.format`, and (optionally) `model`.
4. Run `mcc validate` (or `mcc tools list`).

`tool.yaml` keys:

- `abilities`: `read`, `edit`, `run` (shell commands), `web`. Default `[read]`; `[]` for none.
- `commands` (optional, with `run`): the only commands it may run, e.g. `[git log, npm test]`. Each is allowed with any options, so list only ones you'd trust that way. Left out: any command.
- `inputs`: `task`, `change`, `files`, or GitHub data MCC fetches (`github:pr`, `github:comments`, `github:reviews`, `github:issues`, `github:checks`).
- `output.format`: `text`, `json`, `findings`, or `verdict`; `json`, `findings`, and `verdict` need `output.schema`.
- `model`: the model the tool prefers (a pipeline can override it).

Every change to a tool should bump `version` in `tool.yaml`. Results are attributed to the exact tool content (its content hash) either way, but the version is what people read.

Keep `findings` and `verdict` schemas in sync with MCC's finding contract (PROJECT_CONTEXT.md section 6.4). MCC validates against both, so a looser schema doesn't let invalid findings through; it only means the agent finds out later.
