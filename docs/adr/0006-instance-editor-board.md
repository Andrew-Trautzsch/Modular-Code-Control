# ADR-0006: The instance editor is a board (dnd-kit) that edits the YAML in place

- **Status:** Accepted; the board's layout was updated for pipelines v2 on 2026-12-13
- **Date:** 2026-11-09

> **Update (milestone 5, step 5).** Pipelines are now cars of steps ([ADR-0008](0008-pipelines-v2.md)). The board keeps this decision (dnd-kit, the YAML as the source of truth, edits in place), with cars as columns and steps stacked inside each car. A step with several tools shows them side by side. The editing code is `web/dashboard/src/lib/pipelineYaml.ts`, with shared helpers in `yamlEdit.ts`.

## Context

The dashboard plan called for a drag-and-drop instance editor built with React Flow: stages as lanes, tools dragged in from the library. An instance's pipeline is not a free-form graph, though. Stages run in order, and each stage holds an ordered list of tools (run in parallel or one after another). Its layout is fixed by that order.

Instance configs are also YAML files that people write by hand and comment (`model: sonnet  # pinned so local and CI runs match`). A saved config becomes a pull request against that file, so it should change only what the person changed.

## Decision

- **Board instead of graph.** Stages are columns, left to right, and tools are cards in them. Dragging uses [dnd-kit](https://dndkit.com) (`@dnd-kit/core` and `@dnd-kit/sortable`): tools from the library into a stage, between stages, and within a stage, and stages into a new order. React Flow's canvas, with free positioning, pan, zoom, and edges, would hide the order the runner uses and make it harder to change. dnd-kit also supports dragging with the keyboard. Every drag also has a button: an "add to stage" menu, and a "move to stage" option on each tool.
- **The YAML text is the single source of truth.** The board and the settings form show a view parsed from it. Every edit changes the parsed document in place with the [`yaml`](https://eemeli.org/yaml/) library, which keeps comments, key order, quoting, and list style. The aligned spacing before trailing comments is restored on lines that didn't change. A YAML tab edits the text directly, and a Changes tab diffs it against the version the edit started from.
- **The server stays the judge.** The page sends the YAML to `POST /api/instance-configs/validate` (the runner's own parser) after typing pauses, and shows errors on the stage or tool they point to. The browser only reads YAML for display and doesn't re-implement the rules.

## Consequences

- Pull requests from the dashboard change only the lines the person changed, apart from comments the person moved along with a tool.
- Rearranging comments by hand still needs the YAML tab.
- Shadow pairs aren't on the board yet; they stay editable in the YAML tab.
- If pipelines ever become graphs (branches, or tools that depend on other tools' output), this decision needs revisiting. React Flow would fit that better.
