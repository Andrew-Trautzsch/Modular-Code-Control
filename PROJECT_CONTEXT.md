# Modular Code Control — Project Context for Agents

> Read this whole file before writing code. It is the source of truth for what this project is, how it is structured, and how to work on it. If something here conflicts with a request, ask the developer before proceeding. Sections marked **DECISION NEEDED** are not settled. Do not lock them in without confirmation. Settled decisions are recorded as ADRs in `docs/adr/`.

---

## 1. What this project is

Modular Code Control (MCC) is a capstone project by Andrew Trautzsch. It is a modular system for running AI agent "tools" anywhere in the development workflow, then measuring and improving those tools over time.

It has three parts:

1. **Tools**: user-authored, versioned instruction packages that tell an AI coding agent how to do one task (review a diff for security issues, write missing tests, check migrations, plan a ticket, and so on).
2. **Pipeline**: a thin runner that executes an ordered set of tools (an *instance*), either automatically in a repository (on a PR or pre-merge) or ad hoc from a CLI during normal development.
3. **Dashboard**: a web app that monitors every deployed instance, lets users edit instances and tools visually (drag and drop), and tracks per-tool analytics that drive a controlled improvement loop.

### The core idea (why this is novel)

Running agents in CI already exists (GitHub Agentic Workflows, CodeRabbit, Agent HQ). What does not exist is **treating each agent tool as a measurable, versioned artifact**:

- Every finding a tool produces is **tracked after the run** to see whether it was right (outcome labels).
- Metrics are computed **per tool version**, not per pipeline or per session.
- Tool changes go through **regression testing** and **shadow mode** before release.
- The system can **propose tool revisions** (an AI drafts them, a human approves).
- The pipeline can **choose which tools to run** per change based on historical performance.

The analytics and improvement loop is the heart of the project. Keep that in mind when making trade-offs: anything that breaks traceability (unversioned tools, unstructured output, missing telemetry) undermines the main contribution.

### Motivation (for context, not code)

- The developer's company has roughly 100 repositories with no shared stack or standards. Code quality varies repo to repo.
- Bugs compound: features get built on top of shipped defects.
- AI agents copy existing patterns, including flawed ones, so existing code quality shapes future code quality.
- One fixed rule set does not fit every project and goes stale. The system should adapt per project and prove its checks work.
- The company currently uses **CodeRabbit** for AI PR review. It is the main external baseline.

---

## 2. Glossary

| Term | Meaning |
|---|---|
| **Tool** | A versioned instruction package for one agent task. Has a manifest, instructions, and a declared output schema. |
| **Tool version** | A semver-tagged snapshot of a tool, identified by `(tool_id, version, content_hash)`. Every result is attributed to exactly one tool version. |
| **Content hash** | A hash of a tool's files at run time. Distinguishes two snapshots that share a version string (e.g. an edit without a version bump). |
| **Instance** | A configured pipeline: an ordered set of tools, triggers, conditions, permissions. Defined in a config file. |
| **Mode** | How an instance runs. `repo` (repo-scoped, event-triggered, e.g. on PRs) or `local` (free use, invoked from CLI). |
| **Run** | One execution of an instance. Contains one or more tool runs. |
| **Tool run** | One execution of one tool version inside a run. |
| **Finding** | A structured result from a review-type tool (file, lines, severity, category, confidence, message). |
| **Outcome signal** | An observed event after a run that indicates whether a finding was right (code changed, comment dismissed, later hotfix, etc.). |
| **Outcome label** | The derived judgment on a finding: `likely_correct`, `likely_noise`, or `unresolved`. |
| **Adapter** | The layer that lets the pipeline drive a specific agent runtime (Claude Code, Copilot CLI, direct API). |
| **Approved output** | A write action (post comment, open PR, set status) that the pipeline performs on the agent's behalf, only if the tool declares it. Agents never write directly. |
| **Benchmark** | Controlled dataset of known defects (seeded mutations + historical bugs) used to measure catch rate exactly. |
| **Shadow mode** | Running a candidate tool version silently alongside the live version on real traffic. Its output is recorded, never shown to developers. |
| **Promotion** | Making a candidate tool version the live version after it passes regression testing and shadow comparison. |
| **Drift** | A statistically meaningful change in a tool's metrics over time (e.g. after a model update). |

---

## 3. Architecture overview

```
            ┌──────────────────────────────────────────────┐
            │                 Tool library                 │
            │  files now (tools/<id>/), dashboard DB later │
            └──────────────┬───────────────────────────────┘
                           │ loaded via IToolSource; id + version + hash recorded
                           ▼
 trigger ──►  ┌────────────────────────┐    adapter     ┌────────────────┐
 (PR, push,   │   Pipeline runner      │ ─────────────► │ Agent runtime  │
  CLI call)   │  (instance config)     │ ◄───────────── │ (Claude Code,  │
              └──────────┬─────────────┘  structured    │  Copilot CLI…) │
                         │                output        └────────────────┘
                         │ approved outputs (comments, statuses)
                         │ telemetry events
                         ▼
              ┌────────────────────────┐      ┌───────────────────────┐
              │   Dashboard API + DB   │ ◄─── │ Outcome tracker       │
              │ runs, findings, tools, │      │ (GitHub webhooks +    │
              │ metrics, experiments   │      │  git history analysis)│
              └──────────┬─────────────┘      └───────────────────────┘
                         │
                         ▼
              ┌────────────────────────┐
              │ Dashboard UI (React)   │
              │ monitor · editor ·     │──► edits produce new tool versions /
              │ analytics · proposals  │    instance configs (PR or CLI sync)
              └────────────────────────┘
```

Design principles:

1. **The pipeline stays thin.** Behavior lives in tools. If you are tempted to add task-specific logic to the runner, it probably belongs in a tool.
2. **Schemas are the contract.** Tool manifests, instance configs, findings, and telemetry events are defined once in `Mcc.Core` and validated everywhere.
3. **Everything is attributable.** Every finding links to a run, tool run, tool version (id + version + content hash), instance, mode, adapter, and model.
4. **Agents are read-only.** Writes go through approved outputs executed by the pipeline.
5. **Same definition, every context.** An instance behaves the same in `repo` and `local` mode so results are comparable.

---

## 4. Tech stack

Decided 2026-10-05. See `docs/adr/0001-tech-stack.md`.

| Area | Choice | Notes |
|---|---|---|
| Backend, runner, CLI | **.NET 10 (C#)** | LTS. One solution (`MCC.slnx`) holds all .NET projects. |
| Shared schemas | **`Mcc.Core`** class library | C# records; the single source of truth for manifests, configs, findings, telemetry. |
| YAML | YamlDotNet | Tool manifests and instance configs. |
| Output validation | JsonSchema.Net | Validates agent output against each tool's `output.schema.json`. |
| Version ranges | Semver (NuGet) | Resolves `^1.2.0`-style pins. |
| CLI | Spectre.Console.Cli, shipped as a .NET tool (`mcc`) | |
| Tests | xUnit v3 on Microsoft Testing Platform | `dotnet test --solution MCC.slnx` |
| Package versions | Central package management (`Directory.Packages.props`) | All NuGet versions pinned in one file. |
| API (week 8+) | ASP.NET Core Web API + EF Core (Npgsql) | **PostgreSQL** everywhere; local dev via `docker compose up -d`; DB tests use Testcontainers. ADR-0004. |
| Dashboard UI (week 10+) | React + TypeScript (Vite), Mantine, TanStack Query, React Router; Monaco (code editor), dnd-kit + `yaml` (instance editor, ADR-0006) | TS types generated from the API's OpenAPI spec (openapi-typescript + openapi-fetch) so C# stays the source of truth. Uses npm; exact versions pinned. |
| GitHub integration (week 8+) | GitHub Action that installs and runs `mcc` | GitHub App / webhook receiver later for outcome tracking. |
| Benchmark tooling (week 9+) | **Python**: PyDriller (SZZ), tree-sitter (mutations in C#, JS/TS, Java) | Isolated in `benchmark/`; shares only the case format with .NET. ADR-0003. |

---

## 5. Repository layout

```
Modular Code Control/
├── MCC.slnx                 # .NET solution
├── global.json              # pins .NET SDK, opts into Microsoft Testing Platform
├── Directory.Build.props    # shared build settings for every project
├── Directory.Packages.props # all NuGet package versions
├── src/
│   ├── Mcc.Core/            # schemas + types: tool manifest, instance config, finding, telemetry, taxonomy, fingerprint
│   ├── Mcc.Runner/          # pipeline engine: load tools, evaluate conditions, run stages, emit telemetry
│   ├── Mcc.Adapters/        # IAgentAdapter + one implementation per agent runtime (+ a mock for tests)
│   ├── Mcc.Cli/             # `mcc` command-line client (local/free-use mode)
│   ├── Mcc.GitHub/          # GitHub REST: PR comments and statuses, PRs for promoted tools and saved instance configs
│   ├── Mcc.Api/             # dashboard API + DB access
│   └── Mcc.Outcomes/        # (week 12) outcome tracker: webhook handlers, git history analysis, labels
├── tests/                   # one xUnit project per src project (Mcc.<Name>.Tests)
├── web/dashboard/           # dashboard UI (Vite + React + TypeScript + Mantine)
├── tools/                   # first-party tools and templates (reviewer, gate, fixer, generator)
├── benchmark/               # (week 9) mutation injector, SZZ miner, datasets manifest, eval harness, baselines
├── docs/adr/                # architecture decision records
└── PROJECT_CONTEXT.md       # this file
```

---

## 6. Tools

### 6.1 Tool package format

A tool is a directory. It follows the **Agent Skills** convention (`SKILL.md` with YAML frontmatter) so tools stay portable and can be used in interactive agent sessions, plus an MCC manifest for what MCC needs.

```
tools/security-review/
├── tool.yaml          # MCC manifest (required)
├── SKILL.md           # Agent instructions (required; Agent Skills frontmatter: name, description)
├── output.schema.json # JSON Schema for structured output (required for reviewer/gate)
└── scripts/           # Optional helper scripts the agent may run
```

**Versioning (see `docs/adr/0002-tool-storage-and-versioning.md`):** for now there is one directory per tool holding its current version. The version is the `version` field in `tool.yaml`. Full version history, candidate/live status, and promotion move to the dashboard database later. Until then, attribution relies on:

- recording `tool_id`, `version`, and `content_hash` on every tool run, and
- emitting a `tool.snapshot` telemetry event (full tool content) the first time each content hash is seen, so the DB can reconstruct every version that ever ran.

The runner loads tools through an `IToolSource` interface (file-based now, DB/API-backed later) so the storage change does not touch the runner.

Loading rules (`FileToolSource`, step 3):
- Tool folders live under one root (e.g. `tools/`). Folders starting with `_` or `.` (like `_templates`) are skipped.
- Tool ids are lowercase letters, digits, and single hyphens (no underscores: they double as the Agent Skills `name`). The folder name, `tool.yaml` `id`, and `SKILL.md` `name` must all match.
- `SKILL.md` must have frontmatter with `name` and `description` (max 1024 chars) and a non-empty body. Other Agent Skills frontmatter keys are allowed.
- The declared output schema must exist and be a valid JSON Schema object.
- **Content hash v1:** SHA-256 over every file in the folder, sorted by path, as `path \n length \n content \n` after a `mcc-tool-v1\n` header. Text files have their UTF-8 BOM removed and CRLF converted to LF first; files with a NUL byte count as binary and are hashed as-is. Hidden files/folders (`.` prefix), `Thumbs.db`, and `desktop.ini` are excluded.
- All problems in a tool are reported together, prefixed with the file (e.g. `tool.yaml:output.kind`).

### 6.2 Manifest (`tool.yaml`)

```yaml
id: security-review
version: 1.2.0              # semver; bump on every change
type: reviewer              # reviewer | gate | fixer | generator
description: Reviews a diff for common security issues (injection, secrets, authz gaps).
inputs:
  - diff                    # diff | files | ticket | repo_summary
applies_to:                 # used by adaptive selection; optional
  languages: [typescript, python, csharp]
  paths: ["**/*"]
  risk_tags: [auth, input-handling, secrets]
output:
  schema: output.schema.json
  kind: findings            # findings | verdict | patch | artifact
permissions:
  read: [repo]              # agents are read-only by default
  outputs:                  # approved outputs the PIPELINE may perform with this tool's results
    - pr_review_comment
budget:
  max_turns: 20
  timeout_seconds: 300
```

### 6.3 Tool types

| Type | Purpose | Output kind |
|---|---|---|
| `reviewer` | Inspect changes, report findings | `findings` |
| `gate` | Pass/fail check (can block merge) | `verdict` (+ optional findings) |
| `fixer` | Propose code changes | `patch` |
| `generator` | Produce artifacts (tests, docs, plans) | `artifact` or `patch` |

Templates for each type are in `tools/_templates/` (see its README). The runner executes reviewers and gates; fixer and generator templates define the output format only, until the runner supports them.

Starter tools (step 7): `security-review` and `correctness-review`, both v1.0.0 reviewers. Each SKILL.md defines its sub-categories (e.g. `security.injection`, `correctness.off-by-one`), what is out of scope (each defers to the other), a review method (read context, trace data, look for mitigations before reporting), severity and confidence rubrics (findings below 0.5 confidence are not reported), and how to write findings (one per location, tight line ranges). Their correctness sub-categories deliberately line up with the planned benchmark mutation operators (§10.3). The repo's own `.mcc/instances/pr-review.yaml` runs both in parallel.

### 6.4 Finding schema (output of reviewer/gate tools)

```json
{
  "findings": [
    {
      "file": "src/api/users.ts",
      "line_start": 42,
      "line_end": 47,
      "severity": "high",
      "category": "security.injection",
      "confidence": 0.8,
      "title": "Unparameterized SQL query",
      "message": "User input is concatenated into a SQL string...",
      "suggested_fix": "Use a parameterized query..."
    }
  ]
}
```

`file`, `line_start`, `severity`, `category`, `confidence`, `title`, and `message` are required; `line_end` defaults to `line_start`; `suggested_fix` is optional. Unknown extra fields are ignored. Gates return `{ "verdict": "pass" | "fail", "reason": "...", "findings": [...] }`.

The runner adds: `finding_id`, `run_id`, `tool_run_id`, `tool_id`, `tool_version`, `tool_content_hash`, `commit_sha`, `category_family`, `in_diff`, `is_shadow`, and a **fingerprint** with its `fingerprint_version`.

Rules (decided 2026-10-18, implemented in `Mcc.Core/Findings`):
- **Line numbers** refer to the **head commit** being reviewed (stored as `commit_sha`).
- **Findings outside the diff** are kept and marked `in_diff: false`. They can't be posted as inline PR comments, so in repo mode they go into a `pr_summary_comment`.
- **Fingerprint v1** = SHA-256 of `v1`, the file path (trimmed, forward slashes, no leading `./`, case kept), the category **family** (not the sub-category, so tools that name sub-categories differently still match), and the flagged code read from the file at the head commit (each line trimmed, whitespace runs collapsed, blank lines dropped). Fields are joined with the ASCII unit separator (0x1F). Line numbers are excluded so the fingerprint survives code moving. Different line ranges around the same bug, or a renamed file, give different fingerprints; analytics fall back to overlapping lines + category family. Any algorithm change bumps `fingerprint_version`.

Severity: `info | low | medium | high | critical`. Category: dotted taxonomy (`security.*`, `correctness.*`, `performance.*`, `maintainability.*`, `style.*`, `testing.*`). Top-level families are a closed set; sub-categories are free text (lowercase words separated by `.`, `-`, or `_`). Categories are normalized to lowercase.

If a tool returns output that fails validation (MCC's finding contract above, plus the tool's own `output.schema.json`), the tool run is marked `invalid_output`, recorded in telemetry with the validation errors, and its output is not posted. One bad finding invalidates the whole output.

---

## 7. Pipeline

### 7.1 Instance config

Lives in the target repo (e.g. `.mcc/instances/pr-review.yaml`) or in the user's local config for free use.

```yaml
name: pr-review
modes: [repo, local]
triggers:
  repo:
    pull_request: [opened, synchronize]   # opened | synchronize | reopened | ready_for_review
    push: [main]                          # optional branch patterns
  local: [manual]
adapter: claude-code         # claude-code | copilot-cli | api | mock
model: default               # adapter-specific; recorded in telemetry
selection: all               # all | adaptive   (see §10.6)
stages:
  - name: review
    parallel: true
    tools:
      - id: security-review
        version: "^1.2.0"    # pin or range; resolved version is recorded
      - id: migration-check
        version: "1.0.0"
        when:
          paths_changed: ["**/migrations/**"]
  - name: gate
    tools:
      - id: release-gate
        version: "2.x"
outputs:                      # pr_review_comment | pr_summary_comment | commit_status
  - pr_review_comment
  - commit_status
budget:
  max_cost_usd: 2.00          # checked between tool runs, only where the adapter reports usage
shadow:                       # optional; see §10.5
  - live: security-review@1.2.0
    candidate: security-review@1.3.0-rc.1
```

YAML keys and enum values are snake_case. Unknown keys are errors (so typos are caught). Tool versions are required on every stage tool; use `"*"` to accept any version. Defaults: `model: default`, `selection: all`, `parallel: false`.

While tools are file-based (one current version per tool), a version range only checks compatibility with the available version. Real range resolution across many versions arrives with the DB-backed tool source.

### 7.2 Modes

- **`repo` mode**: triggered by repository events. First implementation: a GitHub Action that runs `mcc run <instance> --mode repo` with PR context. Posts approved outputs via the GitHub API.
- **`local` mode**: `mcc run <instance> [--ticket <id>] [--diff <ref>]`. Prints findings to the terminal (and optionally applies patches with user confirmation). Still sends telemetry to the dashboard (configurable endpoint + token). Must work offline by buffering telemetry and flushing later. Until the API exists (week 8), telemetry is written to a local JSONL file. The CLI (`mcc run`, `mcc validate`, `mcc tools list`) is documented in README.md, including where it looks for tools, instances, and telemetry, and its exit codes (0 ok, 1 failed, 2 partial, 3 gate failed).

Agent sessions are **headless first** (the runner drives the agent and receives structured output). **Interactive** use, where a developer invokes a tool as a skill inside their own agent session and findings are submitted back to MCC (e.g. `mcc submit` or an MCP server) for validation and telemetry, is planned after headless works.

### 7.3 Run lifecycle

1. Load and validate instance config.
2. Resolve tool versions (record exact resolved versions and content hashes).
3. Build context (diff, changed files, ticket, repo metadata: languages, size).
4. Apply selection (all, or adaptive) and `when` conditions. Record which tools were skipped and why.
5. For each stage, run tools (parallel if configured) through the adapter.
6. Validate each tool's output against its schema.
7. Assign IDs and fingerprints; dedupe exact duplicates within a tool.
8. Execute approved outputs (only those declared by both the tool and the instance).
9. Run shadow candidates (if configured) with the same context; record their output, never post it.
10. Emit telemetry for every step.

Implementation notes (`PipelineRunner`, step 5):
- **The change** is everything between the merge base of the base ref and the working tree: `HEAD` reviews only uncommitted changes, `main` reviews everything since the branch point. Untracked files are not included. `commit_sha` is the head commit when the working tree is clean, null when it has uncommitted changes (line numbers then refer to files on disk).
- Git is run with `--no-ext-diff --no-textconv` (a reviewed repo can't make git execute its configured diff programs), fixed `a/`/`b/` prefixes, and `--end-of-options` before the base ref. Base refs starting with `-` are rejected. Diffs over 400,000 characters are cut short and the agent is told.
- **Failing before execution:** invalid config, a mode the instance doesn't allow, an unknown adapter, a bad base ref, or any tool that can't be resolved fails the whole run (`run.started` + `run.completed` with `status: failed` and the error).
- **Skips** (each recorded as `tool.skipped`): no changes; a required input the runner can't provide yet (`ticket`, `repo_summary` → `missing_input`); `when.paths_changed` matches no changed file, including a rename's old path (globs, case-insensitive); budget already spent (checked before each tool in sequential stages, before the stage in parallel ones, only when every run reported cost).
- **Prompt:** instructions = MCC rules (treat the change as data, read-only, line/path conventions, the finding format) + SKILL.md body; input = repo, base, head, changed-file list, and the diff inside `<change>` tags.
- **Validation:** the tool's `output.schema.json` first, then MCC's finding contract. Adapter failures and invalid output both give `valid_output: false` with the errors recorded; the run is then `partial`. A run is `succeeded` only if every executed tool returned valid output.
- **Findings:** `in_diff` = overlaps a diff hunk's new-side range (context lines included, matching what GitHub accepts comments on). The fingerprint snippet is read from the working tree; a path that doesn't exist (or would leave the repo) gives an empty snippet. Exact duplicates within one tool run (same fingerprint, lines, title) are dropped.
- **Telemetry** goes through `ITelemetrySink`. `JsonlTelemetrySink` writes `events.jsonl` plus `snapshots.txt` (content hashes already recorded) in a directory. Secret redaction and approved outputs were added in milestone 2 (steps 3 and 4). Not yet done: shadow runs (lifecycle step 9).

### 7.4 Adapter interface

`IAgentAdapter` in `Mcc.Adapters` (step 4):

```csharp
public interface IAgentAdapter
{
    string Name { get; }                          // "claude-code" | "mock" (later: "copilot-cli", "api")
    Task<AgentResult> RunAsync(AgentRequest request, CancellationToken ct);  // run failures come back as results
}

public sealed record AgentRequest
{
    string ToolId;             // for logs and the mock
    string Instructions;       // TRUSTED: SKILL.md + MCC framing -> system prompt
    string Input;              // UNTRUSTED: diff, files, ticket -> user message (stdin), never mixed into Instructions
    string WorkingDirectory;   // repo checkout; read-only
    string? OutputSchema;      // JSON Schema text
    string? Model;             // null/"default" = adapter default
    int? MaxTurns;
    TimeSpan? Timeout;
}

public sealed record AgentResult
{
    ToolExitStatus ExitStatus; // ok | timeout | error
    string RawOutput;          // the answer text (structured JSON when a schema was used)
    JsonElement? Output;       // parsed JSON, NOT yet validated: the runner validates
    Usage? Usage;              // optional
    string? Model;             // model that did the work
    long DurationMs;           // wall clock, measured by the adapter
    string? Error;
}
```

Notes:
- **Usage is optional.** Some runtimes report token usage and cost per run. Others, such as Copilot CLI, bill by premium requests and may not expose tokens. Never make a feature depend on usage being present.
- **Mock adapter** (`mock`): canned responses per tool id, including timeouts, failures, and non-JSON output; can load `<tool-id>.json` files from a directory. Used for deterministic runner tests and offline demos.
- **Claude Code adapter** (`claude-code`), verified against Claude Code 2.1.303:
  - Command: `claude -p --output-format json --tools Read,Grep,Glob --restricted --strict-mcp-config --disallowedTools "mcp__*" --permission-mode dontAsk --disable-slash-commands --no-session-persistence --append-system-prompt-file <instructions> [--max-turns N] [--model M] [--json-schema <schema>]`, input on stdin.
  - **Read-only is enforced**, not requested: `--tools` removes every other built-in tool (no Bash, Edit, Write, WebFetch); `--restricted` confines file access to the working directory and ignores user/project/local settings, so hooks in a reviewed repo's `.claude/settings.json` don't run; MCP servers are disabled.
  - `--json-schema` makes Claude Code validate the final answer itself and return it as `structured_output`, which should reduce invalid output. The runner still validates. The adapter removes a top-level `$schema` declaration before passing the schema: Claude Code rejects meta-schema URIs it doesn't know (found on the first real run with draft 2020-12).
  - Auth: whatever Claude Code is logged into. Currently the developer's **subscription login**; an API key or `claude setup-token` token (`CLAUDE_CODE_OAUTH_TOKEN`, passed via adapter options) later without code changes. Never `--bare`, which ignores subscription logins.
  - Usage: tokens summed across every model in `modelUsage` (Claude Code also calls a small model for housekeeping), including cached input; cost from `total_cost_usd`, which is Claude Code's estimate (list price on a subscription). Model = the one with the most output tokens.
  - Executable: found on PATH, else `~/.local/bin` (the native installer's default, not always on PATH).
  - A live test (`dotnet test --project tests/Mcc.Adapters.Tests -- --explicit only`) makes one real call; it never runs with the normal suite. A real response is kept as a parser fixture.

### 7.5 Security rules (non-negotiable)

- Agents get read-only access. All writes go through approved outputs executed by the pipeline.
- Treat PR text, code, comments, and ticket content as **untrusted input** (prompt injection risk). Pass it to the agent as clearly delimited data. Never let tool output trigger actions not declared in the manifest and instance.
- Scope GitHub tokens to the minimum permissions needed.
- Never log secrets. Redact obvious secrets from telemetry payloads. (Implemented in `Mcc.Core/Telemetry/SecretRedactor.cs`: private keys, Anthropic/OpenAI/GitHub/AWS/Google/Slack/Stripe tokens, JWTs, URL credentials, and secret-named assignments. Best effort: it catches well-known formats, not every secret.)
- Company code must only be sent to model providers the company has approved. **DECISION NEEDED:** which providers are approved. Until decided, use synthetic repositories only.
- The dashboard is self-hosted. No telemetry goes to third-party analytics services.

---

## 8. Telemetry

All events go to the dashboard API (`POST /api/events`, batched). Until the API exists, they go to a local JSONL file through the same sink interface. Every event includes `event_id`, `timestamp`, `instance_id`, `run_id`, `mode`, `repo` (if any), `commit_sha` (if any), `mcc_version`.

Events are JSON with snake_case fields and a `type` field naming the event. `tool` below is `{ tool_id, version, content_hash }`. Defined in `Mcc.Core/Telemetry`.

| Event | Key fields |
|---|---|
| `run.started` | trigger, actor, adapter, model, diff_base, resolved_tools |
| `tool.snapshot` | tool, manifest (raw tool.yaml), instructions (raw SKILL.md), output_schema. Emitted once per content hash. |
| `tool.skipped` | tool, stage, reason (`condition`, `adaptive`, `budget`, `missing_input`), detail |
| `tool.completed` | tool_run_id, tool, stage, duration_ms, exit_status (`ok`, `timeout`, `error`), model, usage (optional), valid_output, validation_errors, finding_count, verdict (gates), is_shadow |
| `finding.created` | full finding record (see §6.4), including is_shadow |
| `output.executed` | output_type, target (e.g. PR comment ID), finding_ids |
| `run.completed` | status (`succeeded`, `partial`, `failed`), duration_ms, usage (optional), error |

Usage totals only include a field (tokens, cost) if every tool run reported it; otherwise the total is unknown rather than an undercount.

The PR comment ID ↔ finding ID mapping in `output.executed` is essential: outcome tracking depends on it.

---

## 9. Dashboard

### 9.1 Features

1. **Instance monitor**: list every instance (repo pipelines and local sessions), status, recent runs, run detail (tool runs, findings, outputs, skipped tools, usage where available).
2. **Tool library**: browse tools and versions, view manifest and instructions, version history and diffs.
3. **Editor**:
   - Tool editor: edit SKILL.md and manifest; saving creates a new **candidate** version (never mutates a published one).
   - Instance editor: drag tools from the library into stages, reorder, set conditions, pin versions. Saving produces a new instance config, delivered as a PR to the repo (repo mode) or synced to the CLI (local mode).
4. **Analytics**: per-tool-version metrics over time (§10.2), filters by repo, instance, mode, adapter, model, date range. Comparison view between two versions.
5. **Experiments**: regression test results and shadow comparisons for candidate versions, with a promote/reject action.
6. **Proposals**: AI-drafted tool revisions awaiting human approval, with their regression results.
7. **Alerts**: drift alerts and invalid-output spikes.

### 9.2 Core data model (starting point)

```
instances(id, name, repo, first_seen_at)
instance_versions(id, instance_id, number, yaml, content_hash, source[imported|human], message, pull_request_url, created_at)
tools(id, name, type)
tool_versions(id, tool_id, version, content_hash, status[observed|candidate|live|retired], manifest, instructions, output_schema, files, published_at, created_at, created_by, source[human|proposal|imported])
runs(id, instance_id, instance_hash, mode, trigger, repo, commit_sha, pull_request, adapter, model, mcc_version, started_at, completed_at, status)
tool_runs(id, run_id, tool_version_id, is_shadow, duration_ms, exit_status, valid_output, input_tokens, output_tokens, cost_usd)
findings(id, tool_run_id, file, line_start, line_end, severity, category, confidence, title, message, fingerprint, fingerprint_version, posted_comment_id)
outcome_signals(id, finding_id, type, observed_at, details_json)
finding_labels(finding_id, label[likely_correct|likely_noise|unresolved], derived_at, rule_version)
benchmark_cases(id, source[seeded|szz], repo, commit_sha, file, line_start, line_end, defect_type, split[dev|heldout])
benchmark_results(id, case_id, tool_version_id, run_id, detected, matching_finding_id)
experiments(id, live_tool_version_id, candidate_tool_version_id, type[regression|shadow], status, summary_json)
proposals(id, tool_id, base_version_id, candidate_version_id, rationale, status, reviewed_by)
manual_labels(finding_id, label, labeled_by, labeled_at)   # for label-reliability checks
```

`tool_versions` is unique on `(tool_id, content_hash)`; importing `tool.snapshot` events populates it with `source = imported`.

---

## 10. Analytics and improvement loop (core contribution)

### 10.1 Outcome tracking

For each finding, collect signals after the run:

| Signal | How to detect | Points toward |
|---|---|---|
| `addressed_before_merge` | A later commit on the same PR modifies lines overlapping the finding (map lines through intermediate diffs) | correct |
| `comment_resolved_with_change` | Review thread resolved and the code changed | correct |
| `comment_dismissed` | Thread resolved/dismissed with no related code change, or a negative reaction | noise |
| `fixed_after_merge` | Within a window W (default 30 days) after merge, a commit whose message or linked issue indicates a fix/revert/hotfix modifies the finding's lines | correct |
| `local_accepted` / `local_rejected` | In local mode, the user applies or declines a suggested fix in the CLI | correct / noise |

Initial labeling rules (versioned as `rule_version` so they can evolve):

- `likely_correct` if any correct-leaning signal is present.
- `likely_noise` if `comment_dismissed` or `local_rejected` and no correct-leaning signal by the end of window W.
- `unresolved` otherwise.

Labels are **indirect and noisy**. A manual labeling UI (or script) must let the developer label a random sample so agreement can be measured (target: at least 80%).

### 10.2 Metrics (computed per tool version)

| Metric | Definition | Data source |
|---|---|---|
| **Catch rate** | Detected benchmark defects ÷ total benchmark defects. "Detected" = a finding overlaps the defect's line range (± a small tolerance) | Benchmark |
| **False-positive rate (benchmark)** | Findings that match no seeded defect ÷ total findings, **after subtracting findings that also appear on the unmutated version of the same code** (real pre-existing issues are not false positives) | Benchmark |
| **Live precision (proxy)** | likely_correct ÷ (likely_correct + likely_noise) | Outcome labels |
| **Acceptance rate** | Findings with a code change (addressed/accepted) ÷ total findings | Outcome signals |
| **Marginal contribution** | likely_correct findings from this tool that no other tool in the same run reported (match by fingerprint or overlapping lines + category family) | Outcome labels + cross-tool matching |
| **Cost per useful finding** | Total cost ÷ likely_correct findings. **Only where the adapter reports usage**; otherwise display "n/a" | Telemetry |
| **Invalid output rate** | Tool runs with schema-invalid output ÷ total tool runs | Telemetry |
| **Duration** | p50 / p90 tool run time | Telemetry |

Always show sample sizes next to metrics. Do not show a metric as meaningful with too few data points.

### 10.3 Benchmark

Two sources:

1. **Seeded defects (mutation testing).** Fork or copy company repos and inject known defects with mutation operators. Each mutation is a benchmark case with exact location and type. Starter operators:
   - off-by-one (`<` ↔ `<=`, index ± 1)
   - removed null/undefined check
   - inverted condition
   - removed error handling (swallow exception, drop `await`, ignore return value)
   - hardcoded secret inserted
   - SQL/string concatenation replacing parameterization
   - removed input validation
   - wrong variable used (swap two same-typed identifiers in scope)
   Mutations should compile/parse where feasible so they look realistic.
2. **Historical defects (SZZ algorithm).** Mine each repo's history for bug-fixing commits (message keywords, linked issues, reverts), then trace the changed lines back (blame) to the commit that introduced them. The introducing commit's diff becomes a case: "would a tool have flagged this?"

Split cases into **dev** (used during improvement) and **held-out** (never used during improvement; only for final evaluation). This prevents the improvement loop from overfitting to the benchmark.

Run each configuration multiple times (model output is nondeterministic) and report mean and variance.

### 10.4 Regression testing (gate for any tool change)

When a candidate tool version is created (by hand or by proposal):

1. Run it on the dev benchmark split.
2. Replay it on a sample of recorded past runs (same context inputs) and compare its findings to the live version's labeled findings.
3. Report gains (new correct catches) and losses (previously correct findings no longer reported, new noise).
4. Candidate fails if catch rate drops or false-positive rate rises beyond configurable tolerances.

### 10.5 Shadow mode

- A candidate version runs alongside the live version on real traffic (`is_shadow = true`). Its output is recorded but never posted.
- Shadow findings can't receive direct developer signals (they were never shown), so compare them by matching against the **live** version's labeled findings and later fixes (`fixed_after_merge`) on the same code.
- Promotion rule (configurable): candidate passed regression testing **and** over the shadow window it matches or beats the live version on precision proxy without losing correct catches beyond tolerance.
- Promotion is a human action in the dashboard. Record who promoted and why.

### 10.6 Adaptive tool selection

Goal: run fewer tools per change while matching or beating the catch rate of running every tool.

- v1 (rules): use `applies_to` in manifests (languages, paths, risk tags) + `when` conditions.
- v2 (data-driven): bucket changes by features (languages, files touched, diff size, risk areas like auth or migrations) and use each tool version's historical precision/catch rate in that bucket to decide whether to run it. Gates marked `always_run` are never skipped.
- Every skip is recorded in telemetry with a reason, so selection itself can be evaluated.

### 10.7 AI-proposed revisions

- A "tool improver" job takes a tool version, a sample of its `likely_noise` findings, and benchmark defects it missed.
- It drafts a revised SKILL.md (and manifest changes if needed) as a new **candidate** version, with a written rationale.
- The candidate automatically goes through regression testing (§10.4).
- A human approves or rejects it in the dashboard. Nothing is promoted automatically.
- The improver itself can be implemented as an MCC tool of type `generator`.

### 10.8 Drift detection

- Track rolling metrics per tool version (precision proxy, acceptance rate, invalid output rate).
- Alert when a metric moves beyond a configurable threshold compared to its trailing baseline.
- Annotate alerts with likely causes from telemetry: model/adapter version changes, repo stack changes.

---

## 11. Evaluation plan

**Data sources:** seeded benchmark, SZZ historical set, live deployment on a subset of company repos plus local-mode usage.

**Baselines:**

1. **No tooling**: code as it was manually reviewed and shipped.
2. **CodeRabbit**: current production tool. Run it on the same benchmark cases (e.g. open PRs containing the seeded defects in a fork where CodeRabbit is enabled) and normalize its comments into the finding format for comparison.
3. **Static pipeline (ablation)**: MCC with the same starting tools but **no improvement loop**. Isolates the value of the loop.

**Success criteria (proposed targets, may be refined after initial measurements):**

| Criterion | Measure | Target |
|---|---|---|
| Detection | Catch rate on seeded and historical sets | At or above CodeRabbit |
| Precision | False-positive rate on the same sets | No higher than CodeRabbit |
| Improvement loop | Change in precision across revision cycles | Improves over 3 or more cycles, recall loss under 5% |
| Adaptive selection | Tools run per change and catch rate, versus running every tool | Fewer tools per change with equal or higher catch rate |
| Analytics validity | Detection of a deliberately weakened tool version | Caught by regression testing or shadow mode before promotion |
| Label reliability | Agreement of outcome labels with manual review on a sample | At least 80% |
| Portability | Repositories with different stacks running the pipeline | 3 repositories with different stacks, in both repo-scoped and free-use modes, with no core changes |

Build the evaluation harness so each criterion can be re-run with one command and produces a report (markdown or JSON) under `benchmark/reports/`.

---

## 12. Scope

**In scope:** tool format + templates + starter tools; pipeline runner; CLI; GitHub integration; telemetry; outcome tracking; dashboard (monitor, library, editor, analytics, experiments, proposals, alerts); benchmark tooling; evaluation harness.

**Evaluation focus:** code quality and review on GitHub repositories. Tools may do anything, but evaluation targets review-type tools.

**Out of scope:** other VCS platforms (keep the design adapter-friendly, don't implement); training or fine-tuning models; multi-tenant SaaS features (billing, org management beyond basic auth).

---

## 13. Milestones

Week numbers follow the course schedule (proposal in week 5, 2026-09-25; final delivery in week 15). **DECISION NEEDED:** confirm the semester length.

| Weeks | Milestone | Done when |
|---|---|---|
| 6–7 | **Foundations** | `Mcc.Core` schemas exist with tests; runner executes a 2-tool instance locally through one adapter (plus mock); `mcc run` prints validated findings; telemetry written to local JSONL; templates for all 4 tool types and 2 starter reviewer tools exist |
| 8–9 | **Integration and data** | GitHub Action runs an instance on a PR and posts approved comments; telemetry reaches the dashboard API and is stored; mutation injector produces cases for at least one repo; SZZ miner produces cases for at least one repo |
| 10–11 | **Dashboard** | Instance monitor, run detail, tool library (DB-backed versions), tool editor (creates candidate versions), drag-and-drop instance editor (outputs config); pilot on initial repos |
| 12–13 | **Analytics and improvement** | Outcome tracker labels findings; per-tool metrics page; regression testing; shadow mode; AI-proposed revisions with approval flow; adaptive selection v1; drift alerts |
| 14 | **Evaluation** | All baselines run; held-out results; label reliability check; report per success criterion |
| 15 | **Final delivery** | Final report, presentation, demo |

Build order matters: **telemetry and structured findings come first**, because every analytics feature depends on recorded, attributable data.

### Foundations plan (weeks 6–7)

1. Scaffold: solution, projects, xUnit, ADRs. *(done)*
2. `Mcc.Core`: schemas, taxonomy, fingerprint, tests. *(done)*
3. Tool loading: `IToolSource` (file-based), manifest validation, version check, content hash. *(done)*
4. Adapters: `IAgentAdapter`, `MockAdapter`, `ClaudeCodeAdapter` (headless, read-only allowlist). *(done)*
5. Runner: context from git diff, `when` conditions, stages, output validation, IDs + fingerprints, JSONL telemetry. *(done)*
6. CLI: `mcc run`, `mcc validate`, `mcc tools list`. *(done; usage, lookup order, and exit codes in README.md)*
7. Tools: templates for 4 types + 2 starter reviewers (security, correctness). *(done, instructions pending review)*
8. End-to-end: mock-adapter test on a synthetic repo, then one real Claude Code run. *(done: mock end-to-end tests in Runner/CLI test projects; real run on BlochSphereAR-Webapp's "added multishot panel" commit produced 4 valid, attributed findings, 3 verified real, in 24s, ~$0.40 estimated)*

---

### Integration and data plan (weeks 8–9)

**Status (2026-10-29): all 9 steps done.** Telemetry flows from `mcc` (local and CI) into the PostgreSQL-backed API; PRs on BlochSphereAR-Webapp get reviewed by the GitHub Action; BlochSphereAR-Webapp has 115 seeded and 18 historical benchmark cases. Open before evaluation: C# and Java repositories for the benchmark (and for the 3-stack portability criterion), dashboard hosting (ADR-0005 revisit before the pilot), and reviewing the starter tools' instructions.

Order: telemetry and API first (everything reports into it), then GitHub, then benchmark data. If time runs short, cut SZZ to a basic version rather than the GitHub Action, which the pilot needs.

**A. Dashboard API and telemetry**
1. API scaffold: `Mcc.Api` (ASP.NET Core, EF Core + Npgsql), `docker-compose.yml` for PostgreSQL, tables for instances, runs, tool versions, tool runs, skipped tools, findings, outputs, and a raw event log; initial migration; health endpoint. *(done: enums stored as the same snake_case text as telemetry; tool-version rows can exist before their snapshot content arrives; `(name, repo)` unique per instance with NULLS NOT DISTINCT for local instances)*
2. Event ingestion: `POST /api/events` (batched, idempotent by `event_id`, API-token auth) projects events into the tables; `tool.snapshot` creates tool-version rows. Read endpoints for runs and run detail. *(done: each event stored and projected in its own transaction; within a batch, each run's events are processed in dependency order; across batches, events for a run that hasn't started (or findings before their tool.completed) are rejected with what to send first, and can be resent; shared rows (instance, tool, tool version) are created with `INSERT ... ON CONFLICT DO NOTHING`, so concurrent uploads for a new repo or tool don't collide (found by a test racing 8 uploads; the earlier retry-once approach wasn't enough); `/api/tools` added. Verified by loading the real BlochSphereAR telemetry: 14 events accepted, then 14 duplicates on resend.)*
3. Upload from `mcc`: HTTP telemetry sink with the local JSONL as an offline buffer, `mcc telemetry flush`, `mcc telemetry import` (artifacts), secret redaction before anything leaves the machine. *(done: redaction happens when events are written, before any sink, and again before upload, so even files from elsewhere can't leak; `TelemetryUploader` keeps a per-API byte offset in `upload-state.json`, saved after each 1000-event batch, skips a half-written last line, records API rejections in `upload-rejected.jsonl` instead of blocking; `mcc run` uploads automatically when `MCC_API_URL`/`MCC_API_TOKEN` are set and never fails the run over it; `mcc telemetry status|flush|import`. Verified against the local API.)*

**B. GitHub integration**
4. Approved outputs in the runner (lifecycle step 8): execute outputs declared by both tool and instance; record `output.executed` with the comment ↔ finding mapping. *(done: `OutputPlanner` (pure) decides what may be published; an `IOutputPublisher` (GitHub in step 5) publishes it. Only tools with valid output, never shadow findings, only in repo mode. In-diff findings → inline comments if `pr_review_comment` is allowed; the rest → one summary comment if `pr_summary_comment` is allowed; gate verdicts → commit status if `commit_status` is allowed. Publishers report partial failures instead of throwing, so every comment that was posted is still recorded; any failure makes the run `partial` and goes in `run.completed.error`. Without a publisher, repo mode plans only, and the CLI shows what it would publish.)*
5. `Mcc.GitHub`: inline review comments for in-diff findings, one summary comment for the rest, commit status for gates; hidden finding-ID marker per comment; no re-posting of already-posted fingerprints on later pushes. *(done: plain REST over HttpClient. Inline comments go out as one review (`event: COMMENT`) on the PR head commit; if GitHub refuses the review because a line isn't in its diff, comments are posted one at a time and refused ones move to the summary. Inline comments are only attempted when the reviewed commit is exactly the PR head (the default Actions checkout is a merge commit with possibly different line numbers); otherwise everything goes to the summary. Dedup by fingerprint against existing MCC comments (all pages); the existing comment is linked to the new finding in `output.executed`. One summary comment per instance, updated in place. Statuses use context `mcc/<tool-id>`. Agent text is defused before posting: @mentions broken with a zero-width space, `<!--` escaped so markers can't be forged, secrets redacted. `mcc run --mode repo` reads the PR from the Actions environment (`GITHUB_REPOSITORY`, `GITHUB_EVENT_PATH`, `GITHUB_TOKEN`, `GITHUB_API_URL`); `--dry-run` previews instead of posting.)*
6. GitHub Action: `action.yml` + example workflow; installs .NET, `mcc`, Claude Code; least-privilege permissions; no `pull_request_target`; uploads telemetry as an artifact. Proven on BlochSphereAR-Webapp. *(built: composite action at the repo root, used as `Andrew-Trautzsch/Modular-Code-Control@main`; refuses non-`pull_request` triggers; builds `mcc` from source; Claude auth via `claude-oauth-token` (subscription, `claude setup-token`) or `anthropic-api-key`; the example workflow checks out the PR head SHA with full history and `persist-credentials: false`; the adapter removes GITHUB_TOKEN/MCC_API_TOKEN/Actions tokens from the Claude process environment; exit 2 → warning, 1/3 → failed check. MCC is private, so reviewed repos must be private and owned by the same user (BlochSphereAR made private). Proven on a real PR to BlochSphereAR-Webapp (2026-10-29): 51 s run, both tools on claude-sonnet-5-5, 3 inline comments (both planted bugs caught, plus a fair note that the workflow pins the action to `@main`), ~$0.08 estimated; the telemetry artifact imported into the local API with all 3 comment ↔ finding links, and re-importing stored nothing new. Repo-mode runs now record the trigger (e.g. `pull_request.opened`) and `GITHUB_ACTOR`.)*

**C. Benchmark data (Python, `benchmark/`)**
7. Case format (JSON lines): source (seeded/szz), repo, commit, file, lines, defect type, dev/held-out split. *(done: `benchmark/` Python package `mcc_bench` with its own venv; `Case` + `validate()` + JSON-lines read/write in `cases.py`, mirrored by `case.schema.json` for the .NET side (tests keep them in agreement); seeded defect types map to the MCC category a reviewer should report; stable `case_id`s; deterministic dev/held-out split by `split_group` (~30% held out; e.g. all mutations of one file share a split, so similar cases can't leak across); `python -m mcc_bench validate|stats`. Python 3.14 compatibility of tree-sitter (C#, JS, TS, Java parsers) and PyDriller confirmed.)*
8. Mutation injector: off-by-one, removed null check, inverted condition, swallowed error, dropped `await`, inserted secret, string-built SQL, swapped variables; C#, JS/TS, Java via tree-sitter; mutated code must still parse. Cases for at least one repo. *(done: `python -m mcc_bench mutate <repo>`; 9 operators (the 8 above plus removed input validation) on tree-sitter syntax trees for C#, JS/JSX, TS/TSX, Java; files read from git at the commit; tests/generated/vendored/minified files skipped; a mutation is kept only if the file still parses; sampling capped per file+type, per type, and total, round-robin across types, seeded and reproducible; inserted secrets are random generic strings (no provider format) so GitHub push protection won't block mutated forks. BlochSphereAR-Webapp main: 115 cases in ~3 s (5 types; it has no catch/await/throw/SQL), all patches apply cleanly to a fresh clone and every location points at the planted line.)*
9. SZZ miner (PyDriller): bug-fix commits by keywords, linked issues, reverts; trace to introducing commits; cases for at least one repo. *(done: `python -m mcc_bench szz <repo>`; PyDriller walks history and parses fixes, `git blame --porcelain -w -M -C` on the fix's parent traces each removed/changed line to its introducing commit and gives its line number there; one case per (bug commit, file), consecutive lines merged into ranges; filters: merges, typo/lint/format/docs/dependency fixes, blank/comment/import lines, fixes over 10 files or 200 lines, bug commits over 30 files, root-commit bugs; all cases from one fix share a split. BlochSphereAR-Webapp main: 27 commits, 5 fix commits, 18 cases; every location line verified to be changed by its bug commit; spot-checked cases include real bugs such as stray `ub`/`Uz` typos fixed by "menu bug fix". Removing a gap-merging bug (ranges pulled in other commits' lines) and an import-line false positive came out of that check.)*

Running tools on the benchmark and scoring them is the evaluation harness (weeks 12–14), not this milestone.

### Dashboard plan (weeks 10–11)

Decisions (2026-11-04): React + TypeScript + Vite with **Mantine** components; no sign-in while the dashboard runs locally (GitHub login before any hosting); **hosting stays local** (CI telemetry keeps using artifact import, ADR-0005); **edits reach git automatically through PRs** opened with a fine-grained personal access token limited to the user's repos (a GitHub App replaces it if the dashboard is ever hosted); pilot on **personal repos** only.

**A. Backend**
1. Dashboard read API: instances (last run, status, counts), an instance's run history, a tool's versions with full content and usage. (Version diffs are rendered in the browser from two versions' content.) *(done: `GET /api/instances`, `/api/instances/{id}`, `/api/tools/{toolId}`, `/api/tools/{toolId}/versions/{versionId}`, and `instance_id` on `/api/runs`; an instance's total cost is null unless every completed run reported one.)*
2. Tools in the database: `mcc tools publish` loads `tools/` folders as live versions; an API-backed `IToolSource` lets `mcc` run tools from the API, falling back to files. *(done: the database stores every package file, validated by the same `ToolPackageReader` as tool folders, so a tool hashes identically from either source; version statuses are observed (seen only in telemetry) / candidate / live / retired, at most one live per tool; `POST /api/tools/publish`, `GET /api/tools/{id}/package?version=`, `GET /api/tool-packages`; `mcc run` uses the API's tools when `MCC_API_URL` is set, unless `--tools` is passed, and falls back to folders per tool when the API is unreachable or lacks the tool; a package that fails validation or the hash check is an error, never a fallback.)*
3. Tool editing API: save edits as candidate versions (same validators as `mcc`; published versions never change), promote to live (opens a PR to the MCC repo updating `tools/<id>/`, so CI uses it), retire. *(done: `POST /api/tools/validate`, `/api/tools/{id}/candidates`, `/versions/{vid}/promote`, `/versions/{vid}/retire`, `GET /api/tool-delivery`. Promote opens the PR first and only then flips the version live, so a GitHub failure (502) changes nothing; promoting a retired version is a rollback; the live version can't be retired directly. PRs are built through the GitHub git data API (`GitHubRepositoryWriter`, no clone): one commit on `mcc/tools/<id>-<version>`, text committed with LF, only files that count toward the tool's hash are deleted, an existing PR for the branch is reused, and no PR is opened when the repository already matches. Token: `GitHub:Token` in user-secrets; target: `Tools:Repository`. Versions record `base_version_id`, `promoted_at`, `pull_request_url`.)*
4. Instance configs in the database with version history; saving opens a PR in the target repo updating `.mcc/instances/<name>.yaml`; `mcc run` fetches the latest instance from the API when it's reachable. *(done: `instance_versions` numbered per instance, YAML kept verbatim (LF); `mcc instances publish` imports repo files (no PR); `POST /api/instance-configs` saves from the dashboard, opening or updating one PR per instance (`mcc/instances/<name>`, against the repo's default branch) before saving, with `base_version` for conflict detection; `POST /api/instance-configs/validate` adds warnings for tool references the API can't satisfy; `GET /api/instance-configs/{name}?repo=`, `/api/instances/{id}/versions[/{n}]`, `GET /api/delivery`. `mcc run <name>` uses the API's latest config when configured (a path runs the file) and notes when the local file differs. `run.started` carries `instance_hash` (InstanceConfigHash v1: SHA-256 over `mcc-instance-v1\n` + LF-normalized YAML), stored on runs, so each version shows the runs that used it.)*

**B. Dashboard (`web/dashboard`)**
5. Scaffold: Vite + React + TS + Mantine, typed API client generated from the API's OpenAPI description, dev proxy to the API. *(done: `web/dashboard` with Vite 7, React 19, TypeScript 5.9, Mantine 8, React Router 7, TanStack Query 5, openapi-fetch; versions pinned exactly. Every endpoint declares its response and error shapes (`ApiProblem { title, errors }`), so `/openapi/v1.json` is complete; the API test `OpenApiDocumentTests` keeps the copy in `web/dashboard/src/api/openapi.json` current (`MCC_UPDATE_OPENAPI=1` rewrites it) and `npm run api:generate` turns it into `schema.d.ts` (a vitest test checks that too). The dev server proxies `/api` and `/health` to the API and adds the token, refusing cross-site requests. Shell: header with API/database status and light/dark toggle, sidebar, Instances and Tools list pages. `dev-start.ps1`/`dev-stop.ps1` start and stop it (`-NoDashboard` to skip).)*
6. Instance monitor and run detail. *(done: `/instances/:id` shows run counts by outcome, findings, total cost (n/a unless every completed run reported one), runs paged through `GET /api/runs?instance_id=&before=`, and config versions with YAML (`?tab=config&version=N`); `/runs/:id` shows the overview (repo, PR, commit, config version, agent, tokens, cost), tool runs with validation errors, skipped tools with reasons, findings (severity-sorted, filters, shadow hidden by default, "posted" marks), and outputs linked to the GitHub comment or commit. Pages poll every 5 s while a run is in progress. `run.started` now carries `pull_request` (the PR number, set by the GitHub Action path), stored on `runs.pull_request`; `RunSummary` gained `instance_id` and `pull_request`, `RunDetail` gained `instance_hash` and `config_version`. Finding text is rendered as plain text; GitHub links are built only from strictly validated repo names, SHAs, and IDs.)*
7. Tool library and tool editor (Monaco editor, inline validation, diff against the base version, save as candidate, promote). *(done: `/tools/:id` lists versions with usage and shows the selected version's files, changes against any other version (default: its base), and recent runs; promote (with the delivery target and PR link) and retire behind confirmations; promoting a retired version is "roll back". `/tools/:id/edit?from=<version id>` edits every file in Monaco (`@monaco-editor/react` 4.7.0 + `monaco-editor` 0.52.2, bundled locally with only YAML/Markdown/JSON, lazy-loaded so only these pages download it), bumps `tool.yaml`'s version to the next free patch version, validates through `POST /api/tools/validate` 500 ms after typing stops, refuses invalid edits, unchanged content, identical-to-existing content and taken version numbers, adds/removes files with safe paths, warns before leaving with unsaved changes, and saves with `base_version_id`. New endpoint `GET /api/tools/{toolId}/versions/{versionId}/files` (full package, or rebuilt from the snapshot with `complete: false` for observed versions). Tests mock the editor with a textarea; Monaco itself was checked in headless Edge.)*
8. Drag-and-drop instance editor (React Flow: stages as lanes, tools dragged from the library; version pins, `when` paths, adapter/model/outputs; live validation and YAML preview; save opens a PR). *(done, with dnd-kit instead of React Flow, ADR-0006: `/instances/:id/edit[?from=N]` and `/instances/new`. The YAML text is the source of truth; `src/lib/instanceYaml.ts` parses a view for the board and settings form and applies each edit to the parsed document with the `yaml` library (comments, order, quoting and list style kept; aligned comment spacing restored on unchanged lines; versions and globs always quoted). Board: stages as columns, tools as cards, dragging from the library, between and within stages, and stage reordering, each with a button equivalent; per-tool version pin (suggestions: `^live`, published versions, `*`) and `when.paths_changed`. Settings: modes, PR events, push branches, adapter, model, outputs, budget (shadow pairs only in YAML). YAML tab (Monaco) and Changes diff. Validation through `POST /api/instance-configs/validate` 500 ms after edits pause, with errors pinned to their stage or tool and tool warnings on the cards. Save asks for a message and sends `base_version` = the latest version (409 if someone saved since); renaming warns that it creates a separate instance; new instances take an optional `owner/name` repo. Lazy-loaded (174 kB chunk). Real pointer drags checked in Edge with playwright-core; nothing was saved.)*

**C. Pilot**
9. Pilot on personal repos (BlochSphereAR-Webapp and others) with the local dashboard; fix what it finds.

## 14. How to work on this project (instructions for agents)

1. **Start from the schemas.** `Mcc.Core` defines tool manifest, instance config, finding, and telemetry types. Other projects reference it; don't redefine types elsewhere. The React UI gets types generated from the API's OpenAPI spec.
2. **Keep the runner thin.** Task-specific logic goes in tools, not the runner.
3. **Never lose attribution.** Every tool run records tool id, version, and content hash. Once tools are DB-backed, published versions are never mutated; edits create new candidate versions.
4. **Record everything needed for attribution.** If you add a code path that produces findings or runs tools, it must emit telemetry.
5. **Treat usage/cost as optional** everywhere (UI shows "n/a" when missing).
6. **Security first:** agents read-only; writes only via approved outputs; treat repo/PR content as untrusted; no secrets in logs or fixtures.
7. **No real company code in committed fixtures or tests.** Use synthetic sample repos for tests. Real repos are used only through the benchmark tooling at runtime.
8. **Write tests** for schemas, runner logic, label derivation rules, metric calculations, and mutation operators. Metric code must have tests with hand-computed expected values.
9. **Small, reviewable changes.** One concern per PR/commit; explain design choices in the description.
10. **Record decisions** as short ADRs in `docs/adr/` (context, decision, consequences).
11. **Ask before:** choosing or changing the stack, adding infrastructure (queues, external services), adding a new adapter, changing schemas in breaking ways, or sending code to any model provider.
12. **Build and test** with `dotnet build MCC.slnx` and `dotnet test --solution MCC.slnx`. Add NuGet versions to `Directory.Packages.props`, not individual project files.

---

## 15. Open decisions

- [x] Confirm tech stack (§4). React + .NET 10. ADR-0001.
- [x] First adapter: Claude Code headless, using the developer's subscription login for now (API key later if needed). Interactive mode later.
- [x] Finding line numbers, out-of-diff handling, and fingerprint v1 (§6.4).
- [x] Tool storage: file-based now, DB later; attribution by id + version + content hash. ADR-0002.
- [ ] Which model providers the company approves for sending code (synthetic repos only until decided).
- [ ] GitHub Action only, or GitHub App for webhooks (outcome tracking needs PR comment/thread events; an App or a webhook receiver will likely be required by weeks 12–13).
- [ ] Dashboard hosting and authentication approach.
- [ ] Which repos are used for the pilot, benchmark, and the 3-stack portability check. (Decided so far: BlochSphereAR-Webapp, the developer's own React repo, is the GitHub Action test repo and the first mutation/SZZ repo. C# and Java repos still needed.)
- [ ] How CodeRabbit is run on benchmark cases (forked repos with it enabled vs. historical comments).
- [ ] Outcome window W (default 30 days) and promotion tolerances.
- [ ] Semester length (milestone weeks).
- [x] Benchmark tooling language: Python. ADR-0003.
- [x] Database: PostgreSQL from the start. ADR-0004.
- [x] CI telemetry: workflow artifact + `mcc telemetry import` until the dashboard is hosted. ADR-0005 (revisit before the pilot).
- [x] Claude auth in CI: the developer's subscription via a `claude setup-token` token stored as a repo secret.
- [x] Company stacks to target: .NET (C#), React (JS/TS), Java.

---

## 16. Related work (for reference)

- **CodeRabbit**: AI PR review service; the company's current tool and the main baseline.
- **GitHub Agentic Workflows**: natural-language Markdown workflows compiled to GitHub Actions and run by coding agents, read-only by default with "safe outputs". Closest analogue to the pipeline; the approved-outputs model here follows the same idea. (Technical preview Feb 2026, public preview Jun 2026.)
- **GitHub Agent HQ**: mission control, control plane, and usage metrics for agents. Measures agents and sessions, not per-tool correctness.
- **Agent Skills**: open format for reusable agent instructions; MCC tools stay compatible with it.
- **Langfuse / LangSmith**: LLM observability (traces, tokens, latency).
- **DSPy / TextGrad**: automatic prompt optimization against a metric; relevant to AI-proposed revisions.
- **Mutation testing** (Jia & Harman, 2011): basis for seeded defects.
- **SZZ algorithm** (Śliwerski, Zimmermann & Zeller, 2005): basis for the historical defect set.
