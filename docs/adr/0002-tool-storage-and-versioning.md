# ADR-0002: Tool storage and versioning — files now, database later

- **Status:** Accepted
- **Date:** 2026-10-05

## Context

Every finding must be attributable to the exact instructions that produced it, or per-tool-version metrics are meaningless. The original plan stored each published version as an immutable directory (`tools/<id>/<version>/`). That keeps everything on local disk, duplicates files, and doesn't fit the long-term goal of editing and promoting tools from the dashboard. Long term, a database behind the dashboard should be the source of truth for tool versions, statuses (candidate, live, retired) and history. That database doesn't exist until weeks 8–11, but telemetry should start being collected now.

## Decision

1. **One directory per tool** for now: `tools/<id>/` containing `tool.yaml`, `SKILL.md`, `output.schema.json`, and optional `scripts/`. It holds the tool's current version only. The version is the `version` field in `tool.yaml`.
2. Instructions are in **`SKILL.md`** (Agent Skills convention) so the same tool can be used inside interactive agent sessions.
3. The runner computes a **content hash** of each tool's files (normalized line endings, sorted relative paths) and records `tool_id`, `version` and `content_hash` on every tool run and finding.
4. The first time a content hash is seen, the runner emits a **`tool.snapshot`** telemetry event containing the full manifest, SKILL.md and output schema.
5. The runner loads tools through an **`IToolSource`** interface. `FileToolSource` is the first implementation. A DB/API-backed source replaces it once the dashboard exists.

## Consequences

- Moving to the database is mostly a one-time import: tool directories plus `tool.snapshot` events populate `tool_versions`, unique on `(tool_id, content_hash)`.
- Editing a tool without bumping its version doesn't corrupt data. The hash separates the two snapshots, and the dashboard can flag "same version, different content".
- Until the database exists, only the current version of a tool can be run. Version ranges in instance configs are checked for compatibility, not resolved across history. Shadow mode and regression testing, which need two versions side by side, wait for the DB-backed source (weeks 12–13).
- Hashing must be stable across operating systems (line endings, path separators), which needs tests.
