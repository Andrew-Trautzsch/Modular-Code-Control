# Modular Code Control — Project Context for Agents

> Read this whole file before writing code. It is the source of truth for what this project is, how it is structured, and how to work on it. If something here conflicts with a request, ask the developer before proceeding. Sections marked **DECISION NEEDED** are not settled. Do not lock them in without confirmation. Settled decisions are recorded as ADRs in `docs/adr/`.
>
> **Picking up the work?** Read [AGENTS.md](AGENTS.md) first (working agreements, machine, commands, known traps). Where things stand right now is at the end of §13, under **"Current state and next steps"**.

---

## 1. What this project is

Modular Code Control (MCC) is a capstone project by Andrew Trautzsch. It is a modular system for running AI agent "tools" anywhere in the development workflow, then measuring and improving those tools over time.

It has three parts:

1. **Tools**: user-authored, versioned instruction packages that tell an AI coding agent how to do one task (review a diff for security issues, write missing tests, check migrations, plan a ticket, and so on).
2. **Pipeline**: a thin runner that executes an ordered set of tools (an *instance*), either automatically in a repository (on a PR or pre-merge) or ad hoc from a CLI during normal development.
3. **Dashboard**: a web app that monitors every deployed instance, lets users edit instances and tools visually (drag and drop), and tracks per-tool analytics that drive a controlled improvement loop.

**Where it's going (decided 2026-12-06).** The developer's direction is broader than what milestones 1–3 built, which treated PR review as the whole job:
- **Tools** can be any agent task, with no fixed types.
- **A pipeline** is a train of **cars**. Each car is a task with one or more tools, connected by three relations:
  - **continue** the same agent session;
  - **pipe** chosen output to a new agent;
  - **independent**: nothing is passed on.
- **Agents may write**: in place by default, or in an isolated copy if a pipeline opts in. The default track tells agents not to take permanent actions (commits, pushes, database changes); those happen only through explicit steps.
- **Each tool can use its own model**; a tool that continues a session keeps that session's model.
- **Tracks**: a universal tool whose instructions go into every agent of a pipeline (or of one car). Every pipeline starts with a default track of safe behavior, which can be swapped or removed. Nothing is hard-enforced in code.
- **Order and parallelism** are whatever the pipeline builder arranges in the editor.
- **Runs start** on demand, on repository events, or from the CLI.

The full description, and the plan to get there (milestone 5, pipelines v2), are in [docs/PLAN.md](docs/PLAN.md). Sections 6–7 below still describe the current (v1) design.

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

### Names in the dashboard and docs versus the code

Pipelines v2 ([ADR-0008](docs/adr/0008-pipelines-v2.md)) uses the developer's words in everything he sees, and in new code (`Pipeline`, `Car`, `Step`). Database tables, API paths, and files keep the older names, to avoid renaming them:

| Shown to the developer | In code, database, API, and files |
|---|---|
| **Pipeline** | `Pipeline` in code; **instance** elsewhere: the `instances` and `instance_versions` tables, `/api/instances`, `/api/instance-configs`, `.mcc/instances/<name>.yaml`, `mcc instances publish`, `instance_id` in telemetry |
| **Car** | `Car` in code (`cars:` in YAML); still **stage** in telemetry (`stage` on `tool.completed` and `tool.skipped`) and the database (`tool_runs.stage`, `tool_skips.stage`) |
| **Step** | `Step` in v2 code (`steps:` in YAML): one position in a car, with one tool or several at once |
| **Tool run** | The `tool_runs` table, the `tool.completed` telemetry event: one tool's agent in one run |
| **Track** | A tool (`tool_versions`); a pipeline or car refers to it with `track:` |

---

## 3. Architecture overview

```
            ┌──────────────────────────────────────────────┐
            │                 Tool library                 │
            │  tools/<id>/ folders + the dashboard DB      │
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
| API | ASP.NET Core Web API + EF Core (Npgsql) | **PostgreSQL** everywhere; local dev via `docker compose up -d`; DB tests use Testcontainers. ADR-0004. |
| Dashboard UI | React + TypeScript (Vite), Mantine, TanStack Query, React Router; Monaco (code editor), dnd-kit + `yaml` (pipeline editor, ADR-0006; `yaml` also for the tool.yaml form) | TS types generated from the API's OpenAPI spec (openapi-typescript + openapi-fetch) so C# stays the source of truth. Uses npm; exact versions pinned. |
| GitHub integration | GitHub Action that installs and runs `mcc` | GitHub App / webhook receiver later for outcome tracking. |
| Benchmark tooling | **Python**: PyDriller (SZZ), tree-sitter (mutations in C#, JS/TS, Java) | Isolated in `benchmark/`; shares only the case format with .NET. ADR-0003. |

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
│   └── Mcc.Outcomes/        # (not created yet, milestone 4) outcome tracker: GitHub signals, git history analysis, labels
├── tests/                   # one xUnit project per src project (Mcc.<Name>.Tests)
├── web/dashboard/           # dashboard UI (Vite + React + TypeScript + Mantine)
├── tools/                   # first-party tools and templates (reviewer, gate, fixer, generator)
├── benchmark/               # mutation injector, SZZ miner, cases (Python); eval harness and baselines to come
├── docs/adr/                # architecture decision records
├── docs/PLAN.md             # the forward plan: the direction, and milestones 4–8
├── AGENTS.md                # start here: guide for agents (CLAUDE.md points to it)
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

**Versioning (see `docs/adr/0002-tool-storage-and-versioning.md`):** a tool folder (`tools/<id>/`) holds one version, given by the `version` field in `tool.yaml`. The dashboard database keeps every version with its full files and a status (observed / candidate / live / retired; at most one live per tool). `mcc tools publish` loads folders as live versions; dashboard edits create candidates; promoting one opens a PR updating its folder, so CI (which reads folders) gets it once merged (§13, Milestone 3 steps 2–3). Attribution never depends on where a tool came from:

- every tool run records `tool_id`, `version`, and `content_hash` (identical for the same files from a folder or the API), and
- a `tool.snapshot` telemetry event (full tool content) is emitted the first time each content hash is seen, so the DB can reconstruct every version that ever ran, including unpublished ones (status `observed`).

The runner loads tools through an `IToolSource` interface: `FileToolSource` (folders), `ApiToolSource` (the API's live or pinned versions), and `FallbackToolSource` (the API, falling back to folders per tool when it is unreachable or lacks the tool).

Loading rules (`FileToolSource`, step 3):
- Tool folders live under one root (e.g. `tools/`). Folders starting with `_` or `.` (like `_templates`) are skipped.
- Tool ids are lowercase letters, digits, and single hyphens (no underscores: they double as the Agent Skills `name`). The folder name, `tool.yaml` `id`, and `SKILL.md` `name` must all match.
- `SKILL.md` must have frontmatter with `name` and `description` (max 1024 chars) and a non-empty body. Other Agent Skills frontmatter keys are allowed.
- The declared output schema must exist and be a valid JSON Schema object.
- **Content hash v1:** SHA-256 over every file in the folder, sorted by path, as `path \n length \n content \n` after a `mcc-tool-v1\n` header. Text files have their UTF-8 BOM removed and CRLF converted to LF first; files with a NUL byte count as binary and are hashed as-is. Hidden files/folders (`.` prefix), `Thumbs.db`, and `desktop.ini` are excluded.
- All problems in a tool are reported together, prefixed with the file (e.g. `tool.yaml:output.schema`).

### 6.2 Manifest (`tool.yaml`), format v2

Tools have no type (ADR-0008, done in milestone 5 step 2): a tool says what it can do, what it gets, and what it returns.

```yaml
id: security-review
version: 1.1.0              # semver; bump on every change
description: Reviews a change for common security issues (injection, secrets, authz gaps).
model: sonnet               # optional: the model this tool prefers (a pipeline can override it)
abilities: [read]           # read | edit | run | web   (default [read]; [] for none)
                            # with run, optional: commands: [git log, npm test] (the only ones it may run)
inputs:
  - change                  # task | change | files | github:pr | github:comments | github:reviews | github:issues | github:checks
applies_to:                 # used by adaptive selection; optional
  languages: [typescript, python, csharp]
  paths: ["**/*"]
  risk_tags: [auth, input-handling, secrets]
output:
  format: findings          # text | json | findings | verdict   (default text)
  schema: output.schema.json  # required for json, findings, and verdict
budget:
  max_turns: 20
  timeout_seconds: 300
```

- **`abilities`** decide which Claude Code tools the agent gets: `read` is Read, Grep, and Glob; `edit` adds Edit and Write; `run` is Bash; `web` is WebFetch and WebSearch (§7.4). With `run`, **`commands`** can list the only commands it may run; left out, it may run any. Each is allowed with any options, so `git log` also allows `git log --output=<file>`. The instructions MCC writes tell the agent the same.
- **`inputs`** are what MCC prepares. `github:*` data is fetched by MCC and passed in; agents never hold a GitHub token.
- **`output.format`** decides what MCC can do with the result:
  - `findings` can become PR comments and is measured per tool version;
  - `verdict` can become a commit status;
  - `text` is the agent's final message; `json` must match the tool's schema. Both are recorded, printed by `mcc run`, and passed on to a tool that pipes from them.
- **What MCC may post** is the pipeline's `outputs`, filtered by the tool's format. The tool-level `permissions.outputs` of v1 is gone.
- The parser explains the old `type:` and `permissions:` keys instead of only rejecting them.

### 6.3 Starting points (formerly tool types)

`tools/_templates/` has four starting points: `reviewer` (findings), `gate` (verdict), `fixer` and `generator` (read and edit abilities, text output). See its README. They're shapes to copy, not types.

Starter tools (step 7): `security-review` and `correctness-review`, findings tools; v1.0.0, then 1.1.0 when converted to format v2 (instructions unchanged). Each SKILL.md defines its sub-categories (e.g. `security.injection`, `correctness.off-by-one`), what is out of scope (each defers to the other), a review method (read context, trace data, look for mitigations before reporting), severity and confidence rubrics (findings below 0.5 confidence are not reported), and how to write findings (one per location, tight line ranges). Their correctness sub-categories deliberately line up with the planned benchmark mutation operators (§10.3). The repo's own `.mcc/instances/pr-review.yaml` runs both in parallel.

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

### 7.1 Pipeline file (format v2)

Lives in the target repo (`.mcc/instances/<name>.yaml`) or in `~/.mcc/instances/` for free use. Format v2 replaced the v1 `stages:` format in milestone 5 step 4 (ADR-0008); the parser explains an old file instead of reading it.

```yaml
name: dev-feature
description: Discover, build two parts in parallel, review both.
modes: [local]                 # repo | local  (default [local])
triggers:                      # optional
  repo:
    pull_request: [opened, synchronize]   # opened | synchronize | reopened | ready_for_review
  local: [manual]
input:
  task: required               # required | optional | none   (default optional)
  change: optional             # required | optional | none   (default optional)
adapter: claude-code           # claude-code | mock  (default claude-code)
model: sonnet                  # default model for tools that don't name one; left out, the account's default
track: mcc-default-track@^1    # the pipeline's universal tool (this is the default); `none` removes it
workspace: in-place            # in-place (default) | isolated: a temporary copy (§7.3)
cars:
  - name: feature
    steps:
      - tool: discover@^1                  # step 1: one tool
        model: haiku                       # this entry's model, over the tool's own
      - parallel:                          # step 2: two tools at once; starts when step 1 is done
          - tool: build-frontend@^1
            after: pipe                    # gets the discovery output
          - tool: build-backend@^1
            after: continue                # continues (a copy of) the discovery session
      - tool: review-changes@^1            # step 3: starts when both step-2 tools are done
        after: pipe
        when:
          paths_changed: ["src/**"]
  - name: check
    after: independent                     # how the car's first step relates to the car before (default)
    track: careful-review@^1               # this car's track, on top of the pipeline's
    steps:
      - parallel:
          - tool: security-review@^1
          - tool: correctness-review@^1
outputs: [pr_review_comment, pr_summary_comment]   # pr_review_comment | pr_summary_comment | commit_status
budget:
  max_cost_usd: 2.00           # checked before each step, only when every tool run reported cost
```

- A tool reference is `id@range`, or `id` for any version. A range resolves to the tool's **live** version: from the API, the live version must satisfy it; from folders, the folder's version must. An exact version (`1.0.1`) can pin any published version, including candidates and retired ones, but only from the API.
- **Defaults filled in by the parser:** inside a car, `after: continue`, or `pipe` after a step with several tools; a car's first step takes the car's `after` (default `independent`). The first car can't continue or pipe.
- **Rules it checks:** `continue` needs a single-tool step before it ("use pipe" otherwise) and can't set a model (it keeps the session's); `after` on a car's first-step tool belongs on the car; a `parallel:` group has at least two different tools; a step is `tool:` or `parallel:`, not both. Errors name their YAML path, e.g. `cars[0].steps[1].parallel[0].after`.
- YAML keys and enum values are snake_case; unknown keys are errors. `selection: adaptive` is accepted but behaves like `all`. `shadow:` is gone until milestone 7 designs shadow runs.
- Examples in this repository: `pr-review` (two reviewers in one parallel step, `input.change: required`), `demo-mock` (the same with the mock adapter), `hello-opposite` (two text tools, the second piped from the first; no change, no task, `track: none`), and `dev-feature` (a development pipeline: `discover` then `plan` continuing its conversation, `implement` piped the plan with edit and run abilities, and `review-changes` piped the result, returning a verdict; task required).

### 7.2 Modes

- **`repo` mode**: triggered by repository events. First implementation: a GitHub Action that runs `mcc run <pipeline> --mode repo` with PR context. Posts approved outputs via the GitHub API, and gives tools with `github:` inputs that pull request's data. Second, for repositories the private Action can't serve: **watches** in the dashboard (milestone 6, ADR-0009), which poll a repository's pull requests and run the pipeline from the API, posting only when the watch allows it.
- **`local` mode**: `mcc run <pipeline> [--task <text> | --task-file <path>] [--diff <ref>] [--pr <number>]`. Prints each tool's text answers and the findings, and lists each tool run's Claude session (`claude --resume <id>`). `--pr` fetches GitHub data for that pull request in the repository's origin, with `GITHUB_TOKEN` or `GH_TOKEN`. Telemetry is always written to a local JSONL buffer first and uploaded when `MCC_API_URL` is set (`mcc telemetry flush` uploads what was missed). The CLI (`mcc run`, `mcc validate`, `mcc tools list`) is documented in README.md, including where it looks for tools, pipelines, and telemetry, and its exit codes (0 ok, 1 failed, 2 partial, 3 gate failed).

Agent sessions are **headless first** (the runner drives the agent and receives structured output). **Interactive** use, where a developer invokes a tool as a skill inside their own agent session and findings are submitted back to MCC (e.g. `mcc submit` or an MCP server) for validation and telemetry, is planned after headless works.

### 7.3 Run lifecycle

1. Check the mode, the adapter, and the task against the pipeline's `input.task` (`required` without one, or `none` with one, fails the run).
2. Read the folder and the change, as `input.change` asks: `none` never reads one; `optional` reads one inside a git repository and runs without one anywhere else; `required` needs a repository.
3. Resolve every tool and track (record exact versions and content hashes; snapshots for new ones).
4. Run the cars in order. Inside a car, run the steps in order; a step's tools start together, and the next step starts when all of them have finished. Before each tool: skip it if the run lacks an input it declares, its `when` doesn't match, or there's nothing to continue or pipe from; fetch GitHub data it needs. Record skips and why.
5. Validate each tool's output by its format.
6. Assign IDs and fingerprints to findings; dedupe exact duplicates within a tool run.
7. Execute approved outputs (the pipeline's `outputs`, filtered by each tool's format; repo mode only).
8. Emit telemetry for every step.

Implementation notes (`PipelineRunner`; v1 in milestone 1 step 5, v2 in milestone 5 step 4):
- **The change** is everything between the merge base of the base ref and the working tree: `HEAD` means only uncommitted changes, `main` everything since the branch point. Untracked files are not included. `commit_sha` is the head commit when the working tree is clean, null when it has uncommitted changes (line numbers then refer to files on disk). A run without a change still records the repository and commit when it's in one.
- Git is run with `--no-ext-diff --no-textconv` (a reviewed repo can't make git execute its configured diff programs), fixed `a/`/`b/` prefixes, and `--end-of-options` before the base ref. Base refs starting with `-` are rejected. Diffs over 400,000 characters are cut short and the agent is told.
- **Failing before execution:** a mode the pipeline doesn't allow, an unknown adapter, a missing or unwanted task, a bad base ref, a required change outside a repository, or any tool or track that can't be resolved fails the whole run (`run.started` + `run.completed` with `status: failed` and the error). When the default track is missing, the error says to copy it from MCC's `tools/` or set `track: none`.
- **Relations:**
  - `continue` resumes the previous tool's Claude session with this tool's instructions as the next message. Every continuing tool gets a **fork** with its own session ID (its tool run's ID), so each session stays as its tool left it and can be opened on its own; ADR-0008 had forked only when several tools continued one session, and this refinement was made in step 4. A continued session keeps its model.
  - `pipe` gives a fresh agent the previous step's outputs, each in `<output tool="…" format="…">` tags marked as untrusted data.
  - `independent` passes nothing on. An independent car also starts over.
  - The step relations take from is the last one where anything ran: a step whose tools were all skipped is passed over. With nothing to take from, the tool is skipped (`no_earlier_result`).
- **Failures:** a tool that errors, times out, or returns invalid output lets the rest of its step finish, then skips the rest of its car (`earlier_step_failed`, naming the tool and step). The next car is skipped too when it continues or pipes from a car that didn't finish; an independent car still runs. The run is `partial`.
- **Skips** (each recorded as `tool.skipped` with car and step):
  - `missing_input`: the pipeline requires a change and there's none (every tool); the tool needs the task, the change or files, or GitHub data the run doesn't have; or fetching GitHub data failed.
  - `condition`: `when.paths_changed` matches no changed file, including a rename's old path (globs, case-insensitive). It only applies when there is a change.
  - `budget`: already spent, checked before each step, only when every run reported cost.
  - `earlier_step_failed` and `no_earlier_result`, above.
- **Models:** the pipeline entry's `model`, then the tool's own, then the pipeline's `model`, then the account's default. The model the adapter reports is recorded.
- **Prompt.** The instructions are, in order:
  - MCC's rules: only the instructions and the task are instructions, everything else in the message is data; what the agent's abilities let it do; and the output format (text: the final message is the output; json: match the schema; findings and verdicts: the finding format and line/path conventions);
  - then each track's SKILL.md (the pipeline's, then the car's);
  - then the tool's SKILL.md.

  The input holds, each only when the tool declares it or its relation brings it: the task in `<task>` tags; piped outputs; the change (repo, base, head, changed files, and the diff in `<change>` tags) or just the file list (`files`); and GitHub data in `<github data="…">` tags. A tool with none of these is told there's no input.
- **GitHub data** (`Mcc.GitHub/GitHubPullRequestData`), fetched once per run with MCC's token, as plain text:
  - `pr`: title, state, branches, labels, description;
  - `comments`: the conversation and inline comments with file and line;
  - `reviews`: each review's state and text;
  - `issues`: up to 10 issues the title or description mention as `#N` (not `owner/repo#N`);
  - `checks`: check runs on the head commit.

  Texts are cut at 4,000 characters each and 60,000 in all. In Actions, `issues` and `checks` need `issues: read` and `checks: read` in the workflow.
- **Validation:** text must not be empty; json must parse and match the tool's schema; findings and verdicts must match the tool's schema, then MCC's finding contract. Adapter failures and invalid output both give `valid_output: false` with the errors recorded. A run is `succeeded` only if every executed tool returned valid output and every approved output was published.
- **Findings:** `in_diff` = overlaps a diff hunk's new-side range (context lines included, matching what GitHub accepts comments on). The fingerprint snippet is read from the working tree, fresh for each step since earlier steps may have changed files; a path that doesn't exist (or would leave the repo) gives an empty snippet. Exact duplicates within one tool run (same fingerprint, lines, title) are dropped.
- **Telemetry** goes through `ITelemetrySink`. `JsonlTelemetrySink` writes `events.jsonl` plus `snapshots.txt` (content hashes already recorded) in a directory. Outputs, the task, and the run's diff are capped at 100,000 characters and redacted. The API stores all of it (milestone 5 step 7, §8).
- **Workspace** (`Mcc.Runner/Workspace`, milestone 5 step 6).
  - **Snapshots** are taken only when a tool can change files (abilities `edit` or `run`) and the folder is in a git repository: before the first step, and after each step where such a tool ran.
    - A snapshot is every file that isn't ignored, tracked or not, written as a git tree through a temporary copy of the index. The branch, the real index (staged changes), and the history are never touched.
    - The trees live in the repository's object store until git prunes unreferenced objects (by default after two weeks), so that's how long undo works.
  - **Changes:**
    - each writing tool run gets its step's changed files (`changed_files`, with lines added and removed). Several writing tools in one step share the step's changes (`changes_shared`), since one snapshot can't tell them apart;
    - a writing tool's `tool.completed` is sent once its step's snapshot is taken;
    - a piped tool is told which files the step before changed;
    - the run's total changes go in `run.changes` (with the diff) and in a run record, `.git/mcc/runs/<run id>.json` in the repository's shared git folder (before and after trees, files).
  - **Undo and apply:**
    - `mcc undo <run>` sets the run's files back to the first snapshot; `mcc apply <run>` sets them to the last.
    - A file is only touched if it still matches the starting side, so later edits survive; `--force` overrides. Exit code 2 when files were left alone.
    - Files are written the way git checks them out (`git restore --worktree`), e.g. with CRLF on Windows.
    - `mcc diff <run> [--stat]` shows a run's changes.
  - **Isolated** (`workspace: isolated`):
    - a temporary worktree under the temp folder, detached at HEAD, whose files are set to a snapshot of the repository as it is (uncommitted and untracked files included, ignored files such as dependencies not copied). It needs a repository with at least one commit;
    - the change under review is still read from the repository itself;
    - the result is kept as a diff and a run record, and the worktree is removed when the run ends.
  - If git fails partway through, the run goes on without recording, and says why.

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
  - Command: `claude -p --output-format json --tools <from abilities> [--allowedTools <the non-reading ones>] --restricted --strict-mcp-config --disallowedTools "mcp__*" --permission-mode dontAsk --disable-slash-commands [--session-id <id>] [--resume <id> [--fork-session]] [--append-system-prompt-file <instructions>] [--max-turns N] [--model M] [--json-schema <schema>]`, input on stdin. (Milestone 5 step 3, ADR-0008.)
  - **The tool's abilities decide the agent's tools:**
    - `read` gives Read, Grep, Glob (the default);
    - `edit` gives those plus Edit, Write, NotebookEdit;
    - `run` gives Bash; with a `commands` list, one `--allowedTools` rule per command (`Bash(git log:*)`), and Claude Code refuses the others;
    - `web` gives WebFetch and WebSearch;
    - no abilities gives `--tools ""`, no tools at all.

    `--tools` removes every other built-in tool, and non-reading tools are pre-approved with `--allowedTools` (dontAsk refuses anything else). `--restricted` confines file access to the working directory and ignores user/project/local settings, so hooks in a reviewed repo's `.claude/settings.json` don't run. MCP servers are disabled.
  - **Sessions are kept:**
    - each tool run gets the session ID MCC chooses (`--session-id`; the runner uses the tool run's ID);
    - continuing a session uses `--resume`, which keeps the session's ID and model (`--model` is left out);
    - forking uses `--resume --fork-session --session-id <new>`.

    A resumed session's system prompt can't change (checked live: an appended one is ignored), so a continuing tool's instructions go at the start of its message, under "Next task (from MCC)".
  - The result carries the session ID and the tools Claude Code refused (`permission_denials`), and the text answer for tools without a schema.
  - `--json-schema` makes Claude Code validate the final answer itself and return it as `structured_output`, which should reduce invalid output. The runner still validates. The adapter removes a top-level `$schema` declaration before passing the schema: Claude Code rejects meta-schema URIs it doesn't know (found on the first real run with draft 2020-12).
  - Auth: whatever Claude Code is logged into. Currently the developer's **subscription login**; an API key or `claude setup-token` token (`CLAUDE_CODE_OAUTH_TOKEN`, passed via adapter options) later without code changes. Never `--bare`, which ignores subscription logins.
  - Usage: tokens summed across every model in `modelUsage` (Claude Code also calls a small model for housekeeping), including cached input; cost from `total_cost_usd`, which is Claude Code's estimate (list price on a subscription). Model = the one with the most output tokens.
  - Executable: found on PATH, else `~/.local/bin` (the native installer's default, not always on PATH).
  - Three live tests (`dotnet test --project tests/Mcc.Adapters.Tests -- --explicit only`) make real calls; they never run with the normal suite. They cover a read-only review, continuing and forking a session with chosen IDs, and the `edit` ability writing a file while reading alone can't. The new ones use `haiku`, and the run costs a few cents. A real response is kept as a parser fixture.

### 7.5 Security rules (non-negotiable)

- Agents get read-only access. All writes go through approved outputs executed by the pipeline. *(Changing in pipelines v2, decided 2026-12-06: agents may write files, in place by default or in an isolated copy if the pipeline opts in. A default "track" (a universal tool) tells every agent not to take permanent actions (commits, pushes, database changes). These are instructions, not code enforcement, and a pipeline can swap or remove the track. See docs/PLAN.md.)*
- Treat PR text, code, comments, and ticket content as **untrusted input** (prompt injection risk). Pass it to the agent as clearly delimited data. Never let tool output trigger actions not declared in the manifest and instance.
- Scope GitHub tokens to the minimum permissions needed.
- Never log secrets. Redact obvious secrets from telemetry payloads. (Implemented in `Mcc.Core/Telemetry/SecretRedactor.cs`: private keys, Anthropic/OpenAI/GitHub/AWS/Google/Slack/Stripe tokens, JWTs, URL credentials, and secret-named assignments. Best effort: it catches well-known formats, not every secret.)
- Company code must only be sent to model providers the company has approved. Decided 2026-12-06: the developer's company Claude account is approved for company repositories. Committed test fixtures stay synthetic.
- The dashboard is self-hosted. No telemetry goes to third-party analytics services.

---

## 8. Telemetry

Events are written to a local JSONL buffer and uploaded to the dashboard API (`POST /api/events`, batched, idempotent by `event_id`). CI runs save theirs as a workflow artifact, imported with `mcc telemetry import` (ADR-0005). Every event includes `event_id`, `timestamp`, `instance_id`, `run_id`, `mode`, `repo` (if any), `commit_sha` (if any), `mcc_version`.

Events are JSON with snake_case fields and a `type` field naming the event. `tool` below is `{ tool_id, version, content_hash }`. Defined in `Mcc.Core/Telemetry`.

| Event | Key fields |
|---|---|
| `run.started` | trigger, actor, adapter, model, diff_base (absent without a change), resolved_tools (tracks included), instance_hash (the pipeline file's content hash, when known), pull_request (the PR number, in repo mode or with `--pr`), task (capped, redacted) |
| `tool.snapshot` | tool, manifest (raw tool.yaml), instructions (raw SKILL.md), output_schema. Emitted once per content hash. |
| `tool.skipped` | tool, stage (the car), step, reason (`condition`, `adaptive`, `budget`, `missing_input`, `earlier_step_failed`, `no_earlier_result`), detail |
| `tool.completed` | tool_run_id, tool, stage (the car), step, relation, session_id, abilities, output_format, output (capped at 100,000 characters, redacted), denied_tools, changed_files (path, status, added, removed) and changes_shared (for tools that can change files), duration_ms, exit_status (`ok`, `timeout`, `error`), model, usage (optional), valid_output, validation_errors, finding_count, verdict, is_shadow |
| `finding.created` | full finding record (see §6.4), including is_shadow |
| `output.executed` | output_type, target (e.g. PR comment ID), finding_ids |
| `run.changes` | workspace (`in_place`, `isolated`), files (path, status, added, removed), diff (unified, 3 lines of context, capped at 100,000 characters, redacted), diff_truncated. Only for runs with a tool that can change files, in git |
| `run.completed` | status (`succeeded`, `partial`, `failed`), duration_ms, usage (optional), error |

Fields added by pipelines v2 (step, relation, session_id, abilities, output_format, output, denied_tools, changed_files, changes_shared, task) are optional, so format v1 events still read. The API stores them (milestone 5 step 7): new nullable columns on `runs` (task, workspace, changed_files_json, diff, diff_truncated), `tool_runs` (step, relation, session_id, abilities, output_format, output, denied_tools, changed_files_json, changes_shared), and `tool_skips` (step); `GET /api/runs/{id}` returns them, with nulls for older runs.

Usage totals only include a field (tokens, cost) if every tool run reported it; otherwise the total is unknown rather than an undercount.

The PR comment ID ↔ finding ID mapping in `output.executed` is essential: outcome tracking depends on it.

---

## 9. Dashboard

### 9.1 Features

1. **Instance monitor**: list every instance (repo pipelines and local sessions), status, recent runs, run detail (tool runs, findings, outputs, skipped tools, usage where available).
2. **Tool library**: browse tools and versions, view manifest and instructions, version history and diffs.
3. **Editor**:
   - Tool editor: edit SKILL.md and the manifest (with a form for its v2 fields); saving creates a new **candidate** version (never mutates a published one). New tools start blank or from a copy of any version.
   - Pipeline editor: cars as columns, steps stacked inside them; drag tools from the library into a step or a new step; set each tool's relation, model, version, and conditions, each car's relation and track, and the pipeline's settings. Saving produces a new pipeline version, delivered as a PR to the repo (repo mode) or synced to the CLI (local mode).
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
watches(id, instance_id, repo, enabled, post_results, created_at, checked_at, e_tag, last_error)                  # milestone 6
watched_pull_requests(watch_id, number, head_sha, draft, open, title, author, first_seen_at, last_seen_at)
watch_events(id, watch_id, number, event, head_sha, detected_at, outcome[started|not_triggered|draft|superseded|limit_reached|not_started|detected], detail, run_id)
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

> **Superseded for the capstone (2026-12-13):** the evaluation actually carried out is milestone 7 in [docs/PLAN.md](docs/PLAN.md). It covers the starting tools against a plain-prompt baseline, the improvement loop judged on held-out cases, the gate rejecting a weakened version, and three stacks. Public repositories are used read-only. CodeRabbit, live deployment, adaptive selection, and the label-reliability check became future work. The original plan below is kept for reference.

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

**Evaluation focus:** code quality and review on GitHub repositories first; the bug benchmark measures review-style tools. Tools may do anything, and each tool is meant to get its own evaluation in time (docs/PLAN.md, milestone 7).

**Out of scope:** other VCS platforms (keep the design adapter-friendly, don't implement); training or fine-tuning models; multi-tenant SaaS features (billing, org management beyond basic auth).

---

## 13. Milestones

| # | Milestone | Status | Done when |
|---|---|---|---|
| 1 | **Foundations** | Done | `Mcc.Core` schemas exist with tests; runner executes a 2-tool instance locally through one adapter (plus mock); `mcc run` prints validated findings; telemetry written to local JSONL; templates for all 4 tool types and 2 starter reviewer tools exist |
| 2 | **Integration and data** | Done | GitHub Action runs an instance on a PR and posts approved comments; telemetry reaches the dashboard API and is stored; mutation injector produces cases for at least one repo; SZZ miner produces cases for at least one repo |
| 3 | **Dashboard** | Built; pilot in progress | Instance monitor, run detail, tool library (DB-backed versions), tool editor (creates candidate versions), drag-and-drop instance editor (outputs config); pilot on initial repos |
| 4 | **Connect** (setup and ease of use) | In progress: steps 1–2 done | The Claude account and GitHub sign-in set up in the dashboard, with no user-secrets or hand-copied tokens. On-demand runs, new tools, and automatic triggers moved to milestones 5–6 |
| 5 | **Pipelines v2** | Done (the default track's wording awaits the developer's review) | Untyped tools; pipelines as trains of cars with continue / pipe / independent relations; writing (in place, or an optional isolated copy) without permanent actions; a model per tool; tracks (universal tools per pipeline and per car); runs on demand from the dashboard; new tools from the dashboard |
| 6 | **Automatic runs** | Done | "Run pipeline X when Y happens in repository Z", pull requests first: the dashboard watches repositories (ADR-0009) |
| 7 | **Evaluation and improvement** | In progress (step 11 of 13) | The bug-finding suite on 3 public repositories; `correctness-review` against a plain-prompt baseline; 3 improvement rounds behind a regression gate; then guided improvement of any tool from its owner's guidance (docs/PLAN.md, ADR-0010, ADR-0011) |
| 8 | **Delivery** | Not started | The paper from milestone 7's reports; the presentation and demo |

The plan for milestones 4–8 is in [docs/PLAN.md](docs/PLAN.md). The sections below record each milestone's steps and what was done.

Build order matters: **telemetry and structured findings come first**, because every analytics feature depends on recorded, attributable data.

### Milestone 1: Foundations plan

1. Scaffold: solution, projects, xUnit, ADRs. *(done)*
2. `Mcc.Core`: schemas, taxonomy, fingerprint, tests. *(done)*
3. Tool loading: `IToolSource` (file-based), manifest validation, version check, content hash. *(done)*
4. Adapters: `IAgentAdapter`, `MockAdapter`, `ClaudeCodeAdapter` (headless, read-only allowlist). *(done)*
5. Runner: context from git diff, `when` conditions, stages, output validation, IDs + fingerprints, JSONL telemetry. *(done)*
6. CLI: `mcc run`, `mcc validate`, `mcc tools list`. *(done; usage, lookup order, and exit codes in README.md)*
7. Tools: templates for 4 types + 2 starter reviewers (security, correctness). *(done, instructions pending review)*
8. End-to-end: mock-adapter test on a synthetic repo, then one real Claude Code run. *(done: mock end-to-end tests in Runner/CLI test projects; real run on BlochSphereAR-Webapp's "added multishot panel" commit produced 4 valid, attributed findings, 3 verified real, in 24s, ~$0.40 estimated)*

---

### Milestone 2: Integration and data plan

**Status (2026-10-29): all 9 steps done.** Telemetry flows from `mcc` (local and CI) into the PostgreSQL-backed API; PRs on BlochSphereAR-Webapp get reviewed by the GitHub Action; BlochSphereAR-Webapp has 115 seeded and 18 historical benchmark cases. Open before evaluation: C# and Java repositories for the benchmark (and for the 3-stack portability criterion), dashboard hosting (since decided: stays local, 2026-11-04), and reviewing the starter tools' instructions.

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

Running tools on the benchmark and scoring them is the evaluation harness (milestones 4–5), not this milestone.

### Milestone 3: Dashboard plan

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
9. Pilot on personal repos (BlochSphereAR-Webapp and others) with the local dashboard; fix what it finds. *(in progress; see "Current state and next steps" below. Found and fixed so far: `dev-start.ps1` ran the dashboard's dev server attached to the terminal, where Vite read keystrokes and made the window unusable (servers now start detached, each in its own hidden console, with input from NUL); a line-ending-dependent API test fixture; `dev-stop.ps1` stopping with an error, before stopping PostgreSQL, when the API process was still exiting (2026-12-13). Found, not fixed yet: backlog items 1 and 2 below.)*

### Milestone 4: Connect plan

Goal: no manual setup through files, user-secrets, or repository secrets. Decisions in [ADR-0007](docs/adr/0007-accounts-in-the-dashboard.md); the remaining steps are in docs/PLAN.md.

1. Claude account in the app. *(done 2026-12-06)*
   - A Settings page (`/settings`) stores a `claude setup-token` token or an Anthropic API key, encrypted in the new `app_settings` table (ASP.NET Core Data Protection, keys in `%LOCALAPPDATA%\MCC\keys`, DPAPI on Windows). The API returns only a hint and a label.
   - `POST /api/settings/claude/check` sends one tiny request with it.
   - `ClaudeCredential.ToOptions` gives Claude Code the credential, removes the other credential variable, and sets `CLAUDE_CONFIG_DIR` to MCC's own folder (`%LOCALAPPDATA%\MCC\claude-app-account`), so the machine's own login can't be used instead. Verified live: a fake token is refused (401), not replaced.
   - Runs started from the dashboard will use it (milestone 5, step 8). `mcc` keeps the Claude Code login.
2. Sign in with GitHub. *(done 2026-12-06)*
   - The OAuth device flow (`GitHubAccountApi` in `Mcc.GitHub`), with the client ID of an OAuth app the developer registers once, set on the Settings page. The `repo` scope. The device code stays on the server, and polling never goes faster than GitHub allows.
   - The token is stored encrypted and kept in memory by `GitHubAccount` (`IGitHubTokenSource`).
   - Tool and instance-config PRs now use it, with `GitHub:Token` from user-secrets as the fallback; delivery status updates without a restart.
   - `GET /api/github/repositories` lists every repository the account can access (up to 500); the Settings page shows it.
   - Tests use scripted fakes of GitHub's endpoints.

Moved to later milestones because they depend on how pipelines run: running pipelines on demand (milestone 5, step 8), new tools from the dashboard (milestone 5, step 5), automatic runs (milestone 6).

### Milestone 5: Pipelines v2

The forward plan for this milestone, with each step's details, is in [docs/PLAN.md](docs/PLAN.md); the design is [ADR-0008](docs/adr/0008-pipelines-v2.md).

1. Design. *(accepted 2026-12-06)*
2. Formats: tool format v2 replaces v1; pipeline format v2 added and tested. *(done 2026-12-06)*
3. Adapter: abilities, sessions (new, continued, forked), a model per tool run. *(done 2026-12-06; §7.4)*
4. Runner on v2. *(done 2026-12-13)*
   - `PipelineRunner` runs cars, steps, and parallel tools with continue / pipe / independent, tracks, a model per tool, the task, the change, the file list, and GitHub data (`GitHubPullRequestData`, fetched by MCC); every output format; failure handling; telemetry v2 (§7.3, §8).
   - `mcc run` takes `--task`, `--task-file`, and `--pr`, prints text answers, and lists sessions; `mcc validate` and the API's pipeline validation use the v2 parser and check tracks too; the Action has a `task` input.
   - The v1 pipeline model and parser are gone (`InstanceConfig`, `InstanceConfigParser`; the shared triggers, conditions, and budget types are in `Mcc.Core/Instances/PipelineSettings.cs`).
   - New in `tools/`: `mcc-default-track` 1.0.0 (needed now, since every pipeline uses it unless it says otherwise) and two example text tools, `say-hello` and `say-the-opposite`, with the `hello-opposite` pipeline. `pr-review`, `demo-mock`, and `examples/github-action/pr-review.yaml` are converted.
   - Checked live (haiku, about a cent): `hello-opposite` (pipe), and a scratch pipeline where two tools continued one session at once (each fork remembered the greeting, with its own session ID). `demo-mock` ran against the API. The dev database was reset and republished.
5. Editors for v2 and New tool. *(done 2026-12-13; details in docs/PLAN.md)*
   - The pipeline editor shows cars as columns and steps stacked inside them, with tool cards showing relation, model, abilities, and output format. Car settings set the relation and track; the Settings tab gained description, input, track, and workspace. `lib/pipelineYaml.ts` replaced `lib/instanceYaml.ts`; shared helpers are in `lib/yamlEdit.ts`.
   - The tool editor has a form for `tool.yaml`'s v2 fields; **New tool** starts blank or from a copy (`/tools/new`, and **Copy as new tool** on a version). Saving a new tool uses the existing candidates endpoint, which creates the tool.
   - `GET /api/tools` gained each version's `about` (description, model, abilities, output format).
   - The dashboard says *pipeline* where it said *instance* (URLs and the API unchanged).
   - Found and fixed: keeping aligned comment spacing also restored the old indentation of whole-line comments that an edit had moved; it now applies only to comments after content.
   - Checked in Edge with real pointer drags; nothing was saved.
6. Workspace: snapshots and diffs, undo, isolated worktree. *(done 2026-12-13; §7.3, details in docs/PLAN.md)*
   - `Snapshots`, `RunWorkspace`, and `RunRecords` in `Mcc.Runner/Workspace`; `changed_files` on `tool.completed` and the new `run.changes` event (stored and returned by the API from step 7); `mcc diff`, `mcc undo`, `mcc apply`.
   - Checked live (haiku, a few cents) in a scratch repository: an editing tool changed two files, `mcc diff` and `mcc undo` worked and left `git status` as it was; an isolated run left the folder alone, removed its worktree, and `mcc apply` brought the change in.
7. API and database: outputs, changes, the run's input; run detail v2. *(done 2026-12-13)*
   - Migration `PipelinesV2Runs`: nullable columns for everything telemetry v2 reports (§8). Ingestion fills them; `run.changes` sets the run's workspace, files, and diff.
   - `GET /api/runs/{id}`: `task`, `changes` (workspace, files, diff, diff_truncated), each tool run's step, relation, session_id, abilities, output_format, output, denied_tools, changed_files, changes_shared, and each skip's step. All new fields are optional in the API description, so older runs and clients are unaffected.
   - Checked with real data: step 6's live runs imported into the dev API (`mcc telemetry import`) came back with their task, isolated changes and diff, and the tool's car, step, session, abilities, model, and answer.
8. Dashboard: run on demand, run page v2. *(done 2026-12-13; details in docs/PLAN.md)*
   - `POST /api/runs` queues a run of a pipeline's latest saved version; `RunLauncher` (a hosted service in the API) runs them one at a time in local mode (nothing posted), with the Settings page's Claude account, in an empty temporary folder or a temporary checkout of a branch or pull request (`GitHubCheckout`, token passed to git only through its environment). Tools come from the database (`DatabaseToolSource`), telemetry goes straight into it (`DatabaseTelemetrySink`), and the folder is deleted afterwards. Problems visible up front are refused with a 400; a failure while preparing (e.g. the clone) is recorded as a failed run. `GET /api/runs/{id}/launch` says where a run is meanwhile.
   - Dashboard: **Run…** on a pipeline's page; the run page shows the task, the train (cars, steps, each tool run with relation, model, cost, abilities, session id, answer, and changed files; skipped tools in place), and Changes (files, colored diff, and the `mcc undo` / `mcc apply` command for runs made with `mcc`). A just-started run shows where it is until it's recorded.
   - Checked live: a dashboard run of `demo-mock` on MCC's `feature/pipeline-write` branch cloned with the fallback GitHub token, ran, and recorded its skips (that branch on GitHub equals `main`, so there was no change); `hello-opposite` was refused because no Claude account is set; the new run page shown in Edge.
9. Content: example tools and pipelines. *(done 2026-12-13)*
   - Tools `discover`, `plan`, `implement`, `review-changes` (verdict, the gate template's schema) and the `dev-feature` pipeline. Checked live on a scratch Node project with haiku everywhere (about a cent): discover → plan (continued) → implement (added `subtract` with a test, ran `npm test`, 2 passing) → review (pass, one info finding).
   - `mcc run` and the run page no longer label findings "outside the diff" for runs that compared no change.
   - `mcc-default-track`'s wording is shown to the developer for review.

### Milestone 6: Automatic runs (watches)

The plan, with each step's details, is in [docs/PLAN.md](docs/PLAN.md); the design is [ADR-0009](docs/adr/0009-watches.md). The MCC repository stays private, so the Action keeps serving the developer's own repositories, and the dashboard watches any repository the GitHub sign-in can read (the developer chose this on 2026-12-13).

1. Watches and pull request detection. *(done 2026-12-13)*
   - Migration `Watches`: tables `watches`, `watched_pull_requests`, `watch_events` (§9.2).
   - `Mcc.Api/Watches`:
     - `PullRequestWatcher`, a hosted service, checks enabled watches every `Watches:IntervalSeconds` (60; `Watches:Poll=false` turns the timer off, as the tests do).
     - `PullRequestEvents` works out `opened` / `synchronize` / `reopened` / `ready_for_review` from two lists of open pull requests.
     - `WatchService` covers create, update, and delete.
   - `GitHubOpenPullRequests` (in `Mcc.GitHub`) lists open pull requests with `If-None-Match`, so an unchanged list is a free 304.
   - Endpoints: `/api/watches` (list, show, create, `PATCH`, delete, `POST …/check`).
   - **Rules:**
     - what's open at a watch's first check, or after resuming, is only noted;
     - drafts are recorded as `draft` and run when marked ready;
     - events outside the pipeline's triggers are `not_triggered` (no triggers: all four events);
     - pipelines needing a task are refused, as are `modes` that don't fit the posting choice;
     - a repository GitHub can't see is refused, and nothing is kept.
   - MCC's `pr-review` gained `ready_for_review` in its triggers, like the Action's example.
   - **Found and fixed (step 8):** a dashboard run counted as finished just before its temporary folder was deleted, which made one test flaky. It's now finished only after cleanup.
   - **Checked live, read-only:** a watch of BlochSphereAR by the dev database's `pr-review` reached GitHub with the fallback token and found no open pull requests. A second check worked too; the watch was then deleted.
2. Runs from watches. *(done 2026-12-13; decisions in ADR-0009)*
   - `RunLauncher.QueueForWatchAsync`: a watch's runs share the Run button's queue (one at a time, temporary checkout of the pull request, compared with its base branch).
     - Posting off runs in local mode. Posting on runs in repo mode, with a `GitHubPublisher` (behind `IRunPublishers`, so tests never post) on the commit actually checked out.
     - Trigger `pull_request.<event>`, actor = the pull request's author.
   - `PullRequestWatcher` queues a run for each event the pipeline triggers on, recording `started` with its `run_id`. It enforces `Watches:DailyRunLimit` (20 per watch per 24 hours; `limit_reached`) and records `not_started` with the reason when a run can't start.
   - A newer event on the same pull request replaces a queued run that hasn't started (`superseded`; launch state `superseded`, and the run page says it never ran). At startup, runs queued before the API stopped are marked `not_started`.
   - Tests use a local repository for checkouts, canned agents, and a recording publisher. They cover runs with posting off and on, superseding, the daily limit, and a pipeline that changed so it can't run. Not checked live: that needs a real pull request (step 4).
3. Dashboard: watches. *(done 2026-12-13; details in docs/PLAN.md)*
   - Pages `/watches` (every watch) and `/watches/:id`: state, triggers, a posting switch that asks before turning on, Check now, Pause/Resume, Stop watching, events with their runs, and pull requests.
   - **Watch a repository** dialog (`AddWatchModal`), on the Watches page and a pipeline's new Watches tab. A run started by a watch links to it from its trigger.
   - API: `run_status` on watch events, and `watch` on `GET /api/runs/{id}`. `unwrapEmpty` in the dashboard's client handles 204 answers.
   - Checked in Edge against the dev API with a read-only watch of BlochSphereAR, deleted afterwards.
4. **Live trial and wrap-up.** *(done 2026-12-13, with the developer's OK)*
   - **The trial,** on BlochSphereAR with the dev database's `pr-review` (Sonnet) and the fallback GitHub token. Test commits carried `[skip ci]`, so the repository's own Action didn't review them too.
     - **Posting off:** test PR #5 (two planted bugs) was seen as `opened` on Check now. Its run was local mode, `pull_request.opened`, with you as the actor, compared with `origin/main`. correctness-review found both bugs; nothing was posted; about $0.07.
     - **Conversion PR #6:** opening it was also seen as `opened`. Its run found nothing (about $0.01).
     - **Posting on:** a push to #5 fixing one bug was found by the timer 31 seconds later (`synchronize`). Its run was repo mode and posted two inline comments on #5, as the developer, on the reviewed commit: the remaining off-by-one (high) and the empty-list `NaN` (medium). About $0.02.
     - Then #5 was closed, its branch deleted, and the watch deleted.
   - **BlochSphereAR PR #6** converts `.mcc/instances/pr-review.yaml` to format v2. It's left open, to be merged together with MCC's merge to `main`.
   - **Found and fixed:** the Settings page's repository list was cut off at 420px without scrolling (`Table.ScrollContainer` only scrolls sideways). It now scrolls in a `ScrollArea`.

### Milestone 7: Evaluation and improvement

The plan, with the questions, the flow, what's built, and the data kept, is in [docs/PLAN.md](docs/PLAN.md). The rules are [ADR-0010](docs/adr/0010-evaluation-rules.md).

1. Rules and design. *(done 2026-12-13)*
   - ADR-0010 sets: the subject (`correctness-review`, instructions only), the pinned model and track, how cases are built (a bug planted in a real recent commit), the groups (calibration / dev / held-out), the judge, repeats, statistics, the gate's pass rule, the improver's inputs and limits, the baseline and the weakened version, the hand check, the test batch, and what's kept.
   - Suite definition `benchmark/suites/bug-finding.yaml`.
   - Repositories, from read-only clones in `benchmark/data/repos/`: lingui/js-lingui (TypeScript), Shane32/QRCoder (C#), JSQLParser/JSqlParser (Java), each pinned. dagre, jetcache, and Mapster were checked and not picked.
2. Case maker. *(done 2026-12-13; details in docs/PLAN.md and benchmark/README.md)*
   - `mcc_bench survey` and `mcc_bench build` work from the suite file. Bugs are planted only in lines a real host commit changed; every patch is checked to apply; the manifest has a content hash, and the same suite gives the same cases.
   - Case format schema version 2: `host_commit`, `host_date`, and the `calibration` group.
   - 125 cases (9 calibration, 70 practice, 46 final exam) from 91 commits, in `benchmark/data/cases/` (git-ignored).
   - Changes made before any run, recorded in ADR-0010: natural negations for inverted conditions, a 500-line limit on a host commit's whole change, and groups filled to exact proportions.
   - 172 benchmark tests pass (`pytest` in `benchmark/`).
3. Scorer. *(done 2026-12-13; details in docs/PLAN.md)*
   - New project `Mcc.Evaluation`:
     - `Suite` and `EvaluationCase` read the suite and cases;
     - `CaseWorkspace` builds a case: a shared local clone, the host commit, the bug, and a soft reset to the parent;
     - `EvaluationPipeline` is the fixed pipeline;
     - `PlantedBugJudge` decides caught, already there, or false alarm, with line shifts;
     - `Evaluator` orders clean then bugged runs per host commit, is resumable, and pauses on usage;
     - `ResultStore` (JSONL) and `Scoring` keep and sum up the results.
   - API: `EvaluationLauncher` (a hosted service, one at a time, using the Settings page's Claude account, `DatabaseToolSource`, and `DatabaseTelemetrySink`), `BenchmarkLocation` (`Benchmark:Directory`), and `/api/evaluations` endpoints. Dashboard: the Evaluations page.
   - Adapter: Claude Code now runs with `--output-format stream-json --verbose`. `PlanUsage` (5-hour and weekly windows) and the runtime version flow through `AgentResult` and `ToolRunResult`.
   - Tests: 17 in `Mcc.Evaluation.Tests`, 2 API, 4 adapter, 3 dashboard. The dev environment was briefly stopped and restarted to build, with the developer's OK.
4. Test batch. *(done 2026-12-14; details in ADR-0010's revisions)*
   - Sonnet on the 9 calibration cases: 7 of 9 caught, every judgment confirmed by hand, about 0.27% of the 5-hour window per run.
   - The rules were then revised once: 25 cases per repository (80 in all: 11 / 39 / 30), 2 repeats, clean runs once per commit (`clean_repeats`), the reviewer on `claude-haiku-5-5` and the improver on `claude-sonnet-5-5`, `removed-validation` dropped, the baseline on the final exam only, tools only. About 780 runs in all.
   - Results are kept per model (`benchmark/data/results/<suite>/<model>/`); the Sonnet batch is kept with the cases it used.
   - Haiku check on the new calibration cases: 8 of 11 caught (9 by hand: one finding named the bug on the wrong lines), precision 0.62, about $0.005 and 0.12% of the 5-hour window per run.
5. Reports and the Analytics page. *(done 2026-12-14; details in docs/PLAN.md)*
   - `Reports` (intervals, breakdowns, the swing between repeats, paired comparisons) and `CaseDetails` in `Mcc.Evaluation`; `mcc eval report` and `mcc eval compare` write `benchmark/reports/<suite>/<model>/`.
   - API: reports, compare, and case endpoints, reading the results files directly. Dashboard: the Analytics page with a case drawer.
   - Tests: 6 more in `Mcc.Evaluation.Tests`, the API evaluation test extended, 3 dashboard. Checked in Edge against the Haiku check's results.
6. Baseline. *(done 2026-12-14; results in docs/PLAN.md)*
   - `tools/plain-review` 1.0.0: `correctness-review`'s settings and findings format with a one-line instruction. Published to the dev database.
   - Evaluations run in parallel (4 at once by default, 1–8); Claude service errors are retried and never recorded as failures (ADR-0010 revisions). 3 new evaluator tests.
   - Scored (the study's first real data, 272 runs, no failures): `correctness-review` 1.1.0 caught 76% on dev and 82% on the final exam with 0.15 and 0.10 false alarms per case; `plain-review` caught 75% on the final exam with 0.43 false alarms. Against the plain prompt, MCC's instructions show no clear difference in catch rate but clearly fewer false alarms, higher precision, and right categories.
7. Improver, gate, and Experiments page. *(built 2026-12-14; 3 rounds run, none passed the gate)*
   - `tools/tool-improver` 1.0.0; `Improvement` (examples, prompt, rule checks, gate) in `Mcc.Evaluation`; `ExperimentRunner` and `/api/experiments`; the Experiments page. Rounds are kept in `benchmark/data/experiments/`.
   - The gate (set with the developer after step 6): nothing clearly worse, and +5 points caught or −0.10 false alarms per case on the dev cases.
   - Tests: 9 more in `Mcc.Evaluation.Tests`, 2 API (a full round with a scripted improver and reviewer; a candidate that fails the gate), 3 dashboard. Checked in Edge.
   - Round 1 (improver 1.0.0 → candidate 1.2.0) failed the gate on 39 dev cases (+1.3 points caught, within chance). Then, with the developer: the cases grew to 136 (79 dev, 46 held-out, Mapster added; `extension` in the suite file, the first 80 untouched), Resume / Re-score for rounds, and the improver (1.1.0) sees its earlier attempts. Every batch is in `benchmark/reports/bug-finding/STUDY-LOG.md`.
   - Round 1 re-scored on 79 dev cases, round 2 (1.3.0) and round 3 (1.4.0): each left the catch rate exactly at 79.1% with gains and losses of the same size, and moved false alarms down by 0.07, 0.04 and 0.01 (all within chance). All three failed the gate and were rejected; `correctness-review` 1.1.0 stays live.
8. Guided improvement: the rules and the new agents. *(done 2026-12-17)*
   - Why: the planted-bug loop only fits tools that find bugs, and asked them to do better without telling them anything new. Planned with the developer as steps 8–13 (docs/PLAN.md): the owner of any tool says what should be better, MCC writes tests from that, improves the tool, and shows each test before and after.
   - [ADR-0011](docs/adr/0011-guided-improvement.md): sessions, the tests and their split (10 for practice, 10 for a final check the improver never sees), the judge, scoring, the three results (improved, looks better, not better), the judge check, the study, and its limits.
   - Tools: `test-writer`, `guided-improver`, `test-judge` (Sonnet, no file access, JSON), and `meeting-summary` (Haiku, nothing to do with code). Published to the local dashboard, with `plan`, which the trial needs.
   - Tests: 5 more in `Mcc.Runner.Tests` (the agents see only their task; their answer formats).
9. Guided improvement: the test engine. *(done 2026-12-17)*
   - `src/Mcc.Evaluation/Guided/`: `GuidedTests` (the tests, what they may contain, the split, the checks done by code), `TestFolder` (the temporary git repository a test runs in), `GuidedEngine` (runs a version on the tests and judges each answer), `GuidedResults` (`answers.jsonl` and `verdicts.jsonl`), `GuidedScoring` (scores, the paired comparison, the three results), `GuidedPrompts` (what the three agents are told, and the rules a proposal must follow).
   - `PlanRuns`: the parallel runs, retries, and usage pauses, taken out of `Evaluator` so both kinds of evaluation share them.
   - Everything is saved as it finishes, so scoring continues where it stopped. A run without a usable answer fails its test's expectations; a judge without a usable verdict is asked up to 3 times, then scoring stops instead of guessing.
   - A test's change is staged in its folder, because the runner leaves untracked files out of a change.
   - Not run on Claude yet (step 12).
   - Tests: 53 more in `Mcc.Evaluation.Tests`, including whole scoring runs with the real tools and scripted answers, and one that checks the final-check tests never reach the improver.
10. Guided improvement: sessions in the API. *(done 2026-12-17)*
   - `GuidedImprovementRunner` (`src/Mcc.Api/Evaluations/`), one session at a time with the Settings page's Claude account: writing tests → waiting for approval → scoring the current version → improving → final check → ready → promoted or rejected. It also ends early as "already good", and can be stopped, resumed, and paused by the plan's usage.
   - `/api/improvements`: start, list, detail (tests, problems, scores, usage), edit the tests, approve, stop, resume, overrule a verdict, score another version (an existing one, or `paste_guidance`), promote, reject, each test's answers, and what the writer and the improver were told.
   - One open session per tool. Attempts are saved as candidate versions; the ones not promoted are retired when the session closes. No database change: sessions are files in `benchmark/data/improvements/`.
   - Rules settled while building (ADR-0011 revisions): file names are checked against the practice tests only, a refused proposal uses up an attempt, and a promotion is refused if the live version has changed since.
   - Tests: 6 in `Mcc.Api.Tests` with scripted agents (improved and promoted, no better, already good, corrections and comparisons, stop and restart, refusals) and 2 in `Mcc.Evaluation.Tests`.
11. Guided improvement: the dashboard. *(done 2026-12-17)*
   - **Improve…** on a tool's page (`ImproveModal`), or a link to the tool's open session.
   - The session page, `/improvements/:id` (`src/pages/improvement/`): `TestReview` (the tests by goal; edit, remove, undo, approve after seeing what it will use), progress with Stop and Resume, and `Results` (the result with how many tests went up, down, or stayed; every attempt's `SKILL.md` side by side with its reasons; each test's answers before and after, where a check can be corrected; other versions on the same tests), then Promote or Reject.
   - The Experiments page lists guided sessions first, then the planted-bug rounds.
   - Tests: 10 in `ImprovementPage.test.tsx`. Every screen was checked in Edge with made-up sessions.
12. The judge check and the live trial. *(the judge check is done 2026-12-17; the trial is left)*
   - `JudgeCheck` (`Mcc.Evaluation/Guided`) picks 40 saved bug reviews with a known answer and compares the judge's verdicts with them; `GuidedEngine.JudgeAsync` judges answers that already exist. `POST /api/judge-checks/<number>` runs it with the Settings page's account (40 Sonnet runs). It's for the study only, so it isn't in the dashboard or the API description.
   - Result: 29 of 40 agreed at first, 38 of 40 (95%, target 85%) after reading the 11 disagreements. In 9 of them the review described the bug at a line the line rule didn't accept, so the planted-bug study's catch rates are somewhat too low. Study log, entry 8.

   - Built before the trial, because the developer's guidance for `correctness-review` needs it (ADR-0011, last revision):
     - **`commands` in `tool.yaml`**: the only commands a tool may run. Checked live on Haiku: `git log` ran; another command, a second command joined with `&&`, and writing output to a file were refused.
     - **Tests with past commits**, so a tool can look at a project's history (`PastCommit`, `TestFolder`).
     - **Rule changes and new permissions** (`ToolPermissions`): `test-writer` 1.2.0 lists them, the approval page shows them (`Permissions.tsx`), and only ticked permissions go into the session's new versions. `GET /api/tools/{id}/pipelines` says which pipelines would get them.

13. The study. *(all its runs and the developer's marks are done, 2026-12-17; the decisions and the report are left)*
   - `plan` improved (57% → 88% on the final check), `meeting-summary` improved (60% → 98%), `correctness-review` looks better (83% → 93%, within chance). Study log, entry 9.
   - The developer's 20 marks agree with the judge on 17 (85%); the judge was stricter on the other three, and `plan` and `meeting-summary` still improve when that is allowed for. Study log, entry 13. Expectations that ask for two things at once are the weak spot: `correctness-review`'s whole gain comes from them.
   - `plan` 1.1.0, `meeting-summary` 1.3.0, and `correctness-review` 1.8.0 were promoted on 2026-12-17 (pull requests 2, 3, and 4), and the `plan` session of entry 12 was rejected; `tools/` has the same files. Don't merge those pull requests before `feature/pipeline-write`: `main` still has the old runner, which can't read `correctness-review` 1.8.0's format, so CI reviews would break. After that merge they have nothing left to change and can be closed.
   - Left: the report in `benchmark/reports/guided/` (wait for the developer to ask for it).
   - The improver copied examples from the practice tests into `SKILL.md`, though it was told not to. Fixed for later sessions: `CopiedText` refuses proposals that repeat a practice test's phrases, code, dates, or names, and `guided-improver` 1.1.0 says so (ADR-0011, last revision). The three sessions keep their results.
   - Comparisons on the same tests (study log, entry 10): the guidance simply pasted in did about as well as the improver's versions (+3 points for the improver over all 30 final-check tests, −4 to 11: no measurable difference). Cleaned copies, without the copied examples (`correctness-review` 1.8.0, `meeting-summary` 1.3.0), kept their final-check scores, so the results don't depend on the copying.
   - Last two batches (study log, entry 11): a weakened `correctness-review` (1.9.0, never to be promoted) was clearly noticed, 83% → 42% on the final check. The improved 1.8.0 didn't get worse on the 79 planted-bug practice cases (79.1% → 81.6% caught, no clear difference).
   - Three more sessions on vague one-sentence requests (study log, entry 12): `correctness-review` and `meeting-summary` were already good enough, so MCC stopped. On `plan`, the improver's version wasn't shown to beat pasting (+6 points, −8 to 23, 10 tests), and it broke a "keep working" expectation. The first three sessions were closed to make room; their versions can still be promoted from the tools' pages.
   - `CaseWorkspace` now hides the commit without the bug from tools that can run git (ADR-0010, last revision).

### Current state and next steps (as of 2026-12-17)

**Where things stand.**
- Milestones 1–3 are built: Foundations, Integration and data, and the dashboard (Milestone 3 steps 1–8). The pilot (step 9) has started.
- Milestone 4 (Connect) has its first two steps done: the Claude account and GitHub sign-in, on the Settings page.
- **Milestone 5, pipelines v2, is done** (all 9 steps; ADR-0008). Pipelines run as trains of cars everywhere (`mcc`, the API's validation, the Action, and the dashboard's Run button); the dashboard edits them, creates tools, and shows each run car by car with its answers and changes; `dev-feature` shows a whole development flow. Open: the developer's review of `mcc-default-track`'s wording.
- **Milestone 6, automatic runs, is done** (ADR-0009): the dashboard watches repositories' pull requests and runs pipelines on them, posting only when the watch allows it, so MCC stays private. Tried live on BlochSphereAR (PR #5, closed): posting off, then on, with comments posted as the developer.
- **Not merged yet:** `feature/pipeline-write` goes to MCC's `main` together with BlochSphereAR PR #6 (the pipeline conversion), when the developer asks.
- **Milestone 7, evaluation and improvement** (the project's core contribution) has started: steps 1–3 are done (the rules, ADR-0010, 125 cases, and the scorer with live usage on the Evaluations page). Step 4, the test batch, is done: after a Sonnet batch (7 of 9 caught) the rules were revised once to a minimal study on `claude-haiku-5-5` (80 cases, 2 repeats, about 780 runs; ADR-0010 revisions), and a Haiku check caught 8 of 11 (9 by hand) at about a tenth of the cost. Step 5 is done: reports (`mcc eval report`, `mcc eval compare`) and the Analytics page. Step 6 is done: the starting version and the `plain-review` baseline are scored (272 runs). Step 7's improver, gate, and Experiments page are built, and its 3 improvement rounds have run: none passed the gate (the catch rate stayed at 79.1% each time). From step 8 it is **guided tool improvement** (ADR-0011), which works for any tool: the owner says what should be better, and MCC writes tests, improves the tool, and shows the result. Steps 8 (the rules and the agents), 9 (the test engine), 10 (sessions in the API), and 11 (the dashboard) are done, and so is step 12's judge check. Step 13, the study, is under way: all its runs are done.

**What's built, and what isn't yet**, measured against the design in §§6–11:

| Area | Built | Not built yet |
|---|---|---|
| Tools (§6) | The package format and its validation; content hash v1; tool format v2 (no types; abilities, inputs, output format, preferred model) with four starting points; the starter reviewers `security-review` 1.1.0 and `correctness-review` 1.8.0 (their instructions are still placeholders); `mcc-default-track`; the examples `say-hello` and `say-the-opposite`; the development tools `discover`, `plan`, `implement`, `review-changes`; `meeting-summary`; versions in the database (observed / candidate / live / retired); creating a tool in the dashboard; publishing, and promoting through a PR | `applies_to` is read but not used |
| Pipeline and CLI (§7) | Pipelines v2: cars, steps, parallel tools, continue / pipe / independent, tracks, a model per tool, the task, the change and file list, GitHub data fetched by MCC, every output format, failure handling; `when.paths_changed`; budget skips; findings with IDs and fingerprints; approved outputs in repo mode; telemetry v2; `mcc run` (with `--task` and `--pr`), `validate`, `tools`, `instances`, `telemetry`; pipelines and tools from the API, falling back to files | A dashboard button for undo (the run page shows the `mcc undo` command) and "open a PR with these changes" (later); posting from Run… (watches can post); shadow runs (future work); adaptive selection (`selection: adaptive` behaves like `all`); interactive mode (`mcc submit` or an MCP server) |
| Adapters (§7.4) | `claude-code` (headless; tools from the abilities; sessions kept, continued, and forked) and `mock` | `copilot-cli` and a direct `api` adapter |
| GitHub (§7.2) | Sign-in from the dashboard (device flow) and the list of the account's repositories; the GitHub Action (repo mode); inline and summary comments, without repeating a finding on later pushes; commit statuses for gates; PRs opened by the dashboard for promoted tools and saved instance configs; watches that detect pull request activity by polling and run pipelines on it, posting when allowed, managed from the dashboard and tried live (milestone 6) | A GitHub App or webhook receiver (only if the dashboard is hosted); reading review threads, reactions, and later commits, which outcome tracking needs |
| Telemetry and data (§8, §9.2) | Every §8 event; secret redaction; local buffer, upload, and CI artifact import; PostgreSQL tables for instances, instance versions, tools, tool versions, runs, tool runs, skipped tools, findings, outputs, watches, settings, and raw events. Evaluation results and experiments are kept as files in `benchmark/data/` (by decision, ADR-0010) | Tables for outcome signals, finding labels, and manual labels |
| Dashboard (§9.1) | 1 Pipeline monitor, run on demand (Run…), watches (milestone 6), and the run page v2 (the train, answers, sessions, changes); 2 Tool library with version diffs; 3 Tool editor (with the tool.yaml form and New tool) and the pipeline editor (cars and steps); the Settings page (Claude account, GitHub sign-in); Evaluations; 4 Analytics (report cards and comparisons); 5 Experiments (guided improvement sessions for any tool; planted-bug rounds with the gate; Promote) | 6 Proposals; 7 Alerts. Hosting and sign-in are deferred by decision (it runs locally) |
| Analytics and improvement (§10) | The attribution data every metric depends on: tool version and content hash on every tool run and finding, and the links between PR comments and findings; metrics on planted bugs (§10.2); regression testing with a gate (§10.4); AI-proposed revisions (§10.7) for tools that find bugs | The same for any tool (guided improvement: built, and the study's runs are done; its report is left); outcome tracking and labels (§10.1), shadow comparison (§10.5), adaptive selection (§10.6), drift detection (§10.8): future work |
| Benchmark and evaluation (§10.3, §11) | The case format; the mutation injector (9 operators for C#, JS/TS, and Java); the SZZ miner; 133 cases for BlochSphereAR (115 seeded, 18 historical); the study's 136 cases from 4 public repositories (TypeScript, C#, Java); the evaluation harness, reports, and the plain-prompt baseline; the check of the test judge | The CodeRabbit comparison and labels from live outcomes: future work |

**Code**
- MCC: `main` doesn't have milestones 4–7 yet. Branch `feature/pipeline-write` = `8560f8d`: everything through the permissions built before the study. Uncommitted in the working tree: the check for copied text, `guided-improver` 1.1.0, the planted-bug folders without the original commit, the new reports, and these docs.
- **Merging to `main` changes CI:** the Action runs `main`, and BlochSphereAR's `.mcc/instances/pr-review.yaml` on its `main` is still format v1. **BlochSphereAR PR #6** (branch `mcc/pipeline-v2`, open) converts it; merge it together with MCC's merge to `main`.
- Tests on 2026-12-17, after the planted-bug folders were changed: `dotnet test --solution MCC.slnx` ran 829 tests, 825 passing and 4 skipped by design (the live Claude calls, which also pass when run explicitly). In `web/dashboard`, 157 vitest tests pass. In `benchmark/`, 172 pytest tests pass. The warning about the ~3.3 MB Monaco chunk is expected; that chunk is lazy-loaded.

**Pilot repository (BlochSphereAR-Webapp, private).**
- `main` = `b251d6c` has `.github/workflows/mcc-review.yml` and `.mcc/instances/pr-review.yaml` (`model: default`, format v1), so every PR into `main` is reviewed by the Action, which runs MCC's `main` (also v1 until the merge above). `CLAUDE_CODE_OAUTH_TOKEN` was set as a repository secret in October; re-check it if a run fails to authenticate.
- Also on `main`: `src/utils/mccDemo.js`, deliberately buggy demo code from October (an off-by-one in `lastItems`, SQL injection in `findUser`). The app doesn't use it; remove it when convenient.
- Cleaned up on 2026-12-06: the local demo branch with planted bugs was discarded, and test PR #4 was closed (its branch `mcc/instances/pr-review` deleted). On 2026-12-13, watch-trial PR #5 was closed with its two MCC comments, and its branch deleted. PR #6 (the pipeline conversion) is open. Branches `Andrew` and `tmp` are the developer's own; `test/MCC` is merged and can go.

**Local dev database** (reset on 2026-12-13 for format v2)
- Pipelines: `demo-mock`, `hello-opposite`, and `pr-review` for the MCC repo, version 1 each.
- Tools, all live: `security-review` 1.1.0, `correctness-review` 1.8.0, `plan` 1.1.0, `meeting-summary` 1.3.0, `mcc-default-track`, `say-hello`, `say-the-opposite`, and `plain-review` (the evaluation baseline) 1.0.0.
- Runs:
  - one `demo-mock` and one `hello-opposite` run from the step 4 checks;
  - the three `edit` / `edit-isolated` runs from step 6's live check (imported in step 7; local-only pipelines from a scratch repository);
  - one dashboard run of `demo-mock` from step 8;
  - the three `pr-review` runs from milestone 6's trial (BlochSphereAR #5 twice, #6 once).
- Watches: none (the checks and the trial deleted theirs). Migration `Watches` is applied.
- Settings: the developer's Claude account (a subscription token, set 2026-12-13). No GitHub sign-in, so GitHub uses the user-secrets token. (The old stuck run is gone with the reset; backlog 1 still applies to any killed run.)

**Next steps**
1. **Developer, optional:** sign in to GitHub on the Settings page (README, "Accounts") to act as yourself instead of the user-secrets token. For company repositories, the organization must approve the OAuth app (github.com → Settings → Applications → the app → Organization access → Request).
2. **Commit, then merge to `main`:** merge `feature/pipeline-write` into MCC's `main` and BlochSphereAR PR #6 together. Ask the developer before pushing or merging anything.
3. **Feedback the developer deferred until milestones 5–6 were done** (raised after step 5):
   - the version badges and bumping on the pipeline board feel odd;
   - a car's first-step tools can't each set their relation;
   - it's unclear what pipe and continue take from;
   - track tools can be dropped into steps.
4. **Milestone 7 step 13**, the rest of the study (above): the report, when the developer asks for it. The marks and the decisions are in (study log, entry 13).

Pilot leftovers (step 9):
1. **A real PR review since PR numbers were added** is still untested: the next PR into BlochSphereAR's `main` is reviewed by the Action; import its `mcc-telemetry-*` artifact (`mcc telemetry import <zip>`) and check that the run page shows the PR link and links from Posted to each comment. (The prepared demo PR was dropped on 2026-12-06.)
2. **Review the starter tools' instructions with the developer.** `tools/*/SKILL.md` v1.0.0 were accepted as placeholders on 2026-10-18. The static-pipeline ablation and the CodeRabbit comparison use the *starting* versions, so settle them before any benchmark run. Open choices: the lane split between the two reviewers, the 0.5 confidence floor, change-focused scope, no `info` findings, the model, and the 30-turn / 15-minute budget.
3. The developer clicks through the dashboard (it was checked by the agent in headless Edge, not yet by a person) and reports what's off.

**Backlog found during the pilot** (offered to the developer, not approved or started)
1. **Incomplete runs.** A run whose `run.completed` never arrives counts as running forever. The instance page then says "1 run in progress" and refreshes every 5 s. Proposed fix: after a cutoff longer than any run can take (about 2 h; the starter tools time out at 15 min each), count it as **incomplete** in the API's run counts and the UI, and stop polling.
2. **Show what a run reviewed.** Runs don't record the change itself, by design: no code is stored. A local run with uncommitted changes shows Commit "n/a vs HEAD" and nothing about which files changed. Proposed fix: add the changed files (paths with added and removed line counts, no content) to `run.started`, and list them on the run page.

**Plans for milestones 5–8** are in [docs/PLAN.md](docs/PLAN.md). The earlier analytics draft is there as milestone 7, now with the benchmark first.

**Demo (what exists to show).** A walkthrough was prepared with the developer:
1. `mcc run demo-mock`: the plumbing, with canned answers. `mcc run hello-opposite`: a two-step pipeline where the second agent gets the first one's answer (real Claude, haiku, about a cent).
2. A real review: either `mcc run pr-review` locally on planted bugs, or the demo PR plus its imported run.
3. The tool library and editor: a version diff, editing `SKILL.md` with live validation, save as candidate, and the Promote dialog.
4. The pipeline editor: open `pr-review`, drag `say-hello` from the library into a new step, then onto the reviewers' step to run alongside them; add a car, set its relation to pipe in its settings, and look at the YAML tab and Changes (comments kept). Save would open a real PR, so don't press it in a demo unless that's wanted.
5. New tool: Tools → New tool, start from a copy of `security-review`, change its abilities in the tool.yaml form, and save it as a candidate (local database only; Promote is what opens a PR).

Promote and Save open real PRs; close them afterwards.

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
- [x] Model provider for company code: the developer's company Claude account is approved for company repositories (2026-12-06). Test fixtures stay synthetic (§14.7).
- [x] GitHub Action only, or GitHub App for webhooks: the Action for the developer's own repositories, and the dashboard polling GitHub for everything else (watches, ADR-0009, 2026-12-13). A GitHub App only if the dashboard is ever hosted. Outcome tracking (milestone 7) can poll the same way.
- [x] Dashboard hosting: local for now, with no sign-in; GitHub login before any hosting (2026-11-04). Edits reach git through PRs opened with a fine-grained token.
- [ ] Which repos are used for the pilot, benchmark, and the 3-stack portability check. (Decided so far: BlochSphereAR-Webapp, the developer's own React repo, is the GitHub Action test repo and the first mutation/SZZ repo. C# and Java repos still needed.)
- [x] How CodeRabbit is run on benchmark cases: not for now (2026-12-13). The baseline is a plain-prompt reviewer on the same model; CodeRabbit is future work.
- [ ] Outcome window W (default 30 days) and promotion tolerances.
- [x] Benchmark tooling language: Python. ADR-0003.
- [x] Database: PostgreSQL from the start. ADR-0004.
- [x] CI telemetry: workflow artifact + `mcc telemetry import` until the dashboard is hosted. ADR-0005 (revisit before the pilot).
- [x] Claude auth in CI: the developer's subscription via a `claude setup-token` token stored as a repo secret.
- [x] Company stacks to target: .NET (C#), React (JS/TS), Java.
- [x] Tools have no fixed types; pipelines are trains of cars, with continue / pipe / independent relations between tools (2026-12-06; designed in milestone 5, docs/PLAN.md).
- [x] Agents may write files: in place by default, with an isolated copy as an option per pipeline (not forced). Permanent actions (commits, pushes, database changes) are covered by the default track's instructions and by explicit steps (2026-12-06).
- [x] No rule engine. A pipeline, and each car, can have a **track**: a universal tool whose instructions go into every agent it covers. Pipelines start with a default safe track that can be swapped or removed; nothing is hard-enforced in code. Order and parallelism, including two writing tools at once, are the pipeline builder's choice (2026-12-06).
- [x] Each tool declares its own abilities (read, edit, run commands, GitHub, …) as part of its configuration; tracks still apply on top (2026-12-06).
- [x] Agents never get MCC's own credentials. GitHub data a tool needs is fetched by MCC and passed in as input; giving agents a GitHub credential can be added later if needed (2026-12-06).
- [x] Each tool can specify its model, and a pipeline can override it; a continued session keeps its model (2026-12-06).
- [x] The MCC repository stays private (2026-12-06). The GitHub Action works for repositories owned by the same account; others use on-demand runs, or a private copy of the action in their organization.
- [x] Accounts are set up in the dashboard: GitHub device sign-in, and a separate Claude account for runs the app starts. ADR-0007.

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
