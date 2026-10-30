# Modular Code Control

A modular system for running AI agent tools anywhere in the development workflow, then measuring and improving those tools over time. See [PROJECT_CONTEXT.md](PROJECT_CONTEXT.md) for the full design and [docs/adr/](docs/adr/) for recorded decisions.

## Requirements

- .NET 10 SDK
- Git
- Docker Desktop, for the dashboard database and its tests
- [Claude Code](https://code.claude.com/docs/en/setup), logged in, for instances that use the `claude-code` adapter

## Build and test

```sh
dotnet build MCC.slnx
dotnet test --solution MCC.slnx
```

One test calls the real Claude Code and uses your logged-in account. It is skipped by default; run it explicitly with:

```sh
dotnet test --project tests/Mcc.Adapters.Tests -- --explicit only
```

## Local dev environment

```powershell
.\dev-start.ps1    # PostgreSQL (Docker) + the API on http://localhost:5191; sets MCC_API_URL/MCC_API_TOKEN in this session
.\dev-stop.ps1     # stops both; the data is kept (-DeleteData removes it)
```

Run them as `.\dev-start.ps1` from the repo root, not with `powershell -File`, so the environment variables stay in your session. API logs go to `.dev/`.

To try `mcc` without using Claude, make any uncommitted change (e.g. add a line to this README) and run `mcc run demo-mock`. It uses the mock adapter with the canned answers in `.mcc/mock/`.

## Dashboard API

The API stores telemetry in PostgreSQL ([ADR-0004](docs/adr/0004-postgresql.md)). To run it by hand instead of with `dev-start.ps1`:

```sh
docker compose up -d                   # start PostgreSQL (data persists in a Docker volume)
dotnet run --project src/Mcc.Api       # http://localhost:5191, applies migrations on startup
```

| Endpoint | What it does |
|---|---|
| `GET /health` | Checks the database connection (no token needed) |
| `POST /api/events` | Stores a JSON array of telemetry events (up to 5000). Safe to resend: events already stored count as duplicates. Returns `{ accepted, duplicates, rejected: [{ index, event_id, error }] }`. |
| `GET /api/runs` | Runs, newest first. Filters: `instance`, `repo`, `limit` (max 200), `before` (for paging). |
| `GET /api/runs/{id}` | One run with its tool runs, skipped tools, findings, and outputs |
| `GET /api/tools` | Tools and every version seen, and whether each version's content has arrived |

Everything under `/api` needs `Authorization: Bearer <token>`, where the token is one of `Api:Tokens` in configuration. Development uses `mcc-dev-token` (`appsettings.Development.json`); anywhere else, set `Api__Tokens__0`. With no tokens configured, the API refuses all `/api` requests. The OpenAPI description is at `/openapi/v1.json`.

Stop the database with `docker compose down` (add `-v` to delete its data).

After changing the data model in `src/Mcc.Api/Data`, add a migration:

```sh
dotnet tool restore
dotnet ef migrations add <Name> --project src/Mcc.Api --output-dir Data/Migrations
```

The API tests start their own throwaway PostgreSQL container, so Docker must be running for `dotnet test`.

## Using `mcc`

Run it from source:

```sh
dotnet run --project src/Mcc.Cli -- <command>
```

Or install it as a command (re-run both lines after changes):

```sh
dotnet pack src/Mcc.Cli -o artifacts
dotnet tool update --global Mcc.Cli --add-source ./artifacts
```

### Commands

| Command | What it does |
|---|---|
| `mcc run <instance> [--diff <ref>]` | Runs an instance on the current change and prints findings. `--diff HEAD` (default) reviews uncommitted changes; `--diff main` reviews everything since the branch point. `--json` prints machine-readable output. With `--mode repo` inside GitHub Actions, posts the instance's approved outputs (PR comments, commit statuses) to the pull request; `--dry-run` shows what it would post instead. |
| `mcc validate` | Checks every tool, and every instance in `.mcc/instances/` (that its tools exist at the pinned versions and its adapter is available). |
| `mcc tools list` | Lists tools with version, type, and content hash. |
| `mcc telemetry status` | Shows the local telemetry buffer, the API connection, and how many events are waiting to upload. |
| `mcc telemetry flush` | Uploads buffered telemetry the API doesn't have yet. |
| `mcc telemetry import <paths>` | Uploads `events.jsonl` files, folders, or downloaded CI artifacts (`.zip`). Safe to repeat. |

### Where `mcc` looks

| What | Order |
|---|---|
| Tools | `--tools <dir>`, `$MCC_TOOLS`, `<repo>/.mcc/tools`, `<repo>/tools` |
| Instances | a path to a `.yaml` file, or a name looked up in `<repo>/.mcc/instances/` then `~/.mcc/instances/` |
| Telemetry | `--telemetry <dir>`, `$MCC_TELEMETRY_DIR`, `~/.mcc/telemetry` (writes `events.jsonl`) |
| Mock responses | `--mock-responses <dir>`, `$MCC_MOCK_RESPONSES`, `<repo>/.mcc/mock` (`<tool-id>.json` files, for instances with `adapter: mock`) |
| Dashboard API | `--api-url`, `$MCC_API_URL`; token from `$MCC_API_TOKEN` (or `--api-token`, which ends up in shell history) |

### Telemetry upload

`mcc` always writes telemetry to the local buffer first. With an API configured, `mcc run` then uploads what's new; if the API is unreachable, the run still succeeds and the events wait for `mcc telemetry flush`. Obvious secrets (private keys, cloud and platform tokens, `password=...` style assignments) are redacted before anything is written, and again before anything is sent. For the local API:

```powershell
$env:MCC_API_URL = "http://localhost:5191"
$env:MCC_API_TOKEN = "mcc-dev-token"
```

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Every tool ran and returned valid output |
| 1 | The run couldn't happen (config, tools, git), or `validate` found problems |
| 2 | The run finished but a tool errored, timed out, or returned invalid output |
| 3 | A gate tool returned `fail` |
| 130 | Cancelled with Ctrl+C |

## GitHub Action

[action.yml](action.yml) runs an MCC instance on every pull request and posts its findings: inline comments on changed lines, one summary comment for findings elsewhere, and commit statuses for gates. Telemetry is saved as a workflow artifact (`mcc-telemetry-*`); load it with `mcc telemetry import <file.zip>`.

To add it to a repository:

1. Copy [examples/github-action/mcc-review.yml](examples/github-action/mcc-review.yml) to `.github/workflows/mcc-review.yml` and [examples/github-action/pr-review.yaml](examples/github-action/pr-review.yaml) to `.mcc/instances/pr-review.yaml`.
2. Run `claude setup-token` and save the token as the repository secret `CLAUDE_CODE_OAUTH_TOKEN` (reviews then use that Claude subscription's usage). An `anthropic-api-key` input works too.
3. Because this repository is private, the reviewed repository must be private and owned by the same account, and this repository needs Settings → Actions → General → Access → "Accessible from repositories owned by the user".

The workflow checks out the PR's head commit (so comment lines match), with full history (to diff against the base branch) and without leaving a token in `.git/config` (the agent can read files). Inputs: `instance` (default `pr-review`), `tools`, `fail-on-partial`, `github-token`. The check fails when MCC can't run or a gate fails; a tool that errors only produces a warning unless `fail-on-partial: true`.

## Layout

| Path | Contents |
|---|---|
| `src/Mcc.Core` | Shared schemas and types |
| `src/Mcc.Runner` | Pipeline engine |
| `src/Mcc.Adapters` | Agent runtime adapters (Claude Code, mock) |
| `src/Mcc.Cli` | The `mcc` command-line client |
| `src/Mcc.Api` | Dashboard API and database (EF Core + PostgreSQL) |
| `src/Mcc.GitHub` | Posts approved outputs to GitHub pull requests |
| `tools/` | First-party tools and templates |
| `action.yml`, `examples/github-action/` | The GitHub Action and the files to add to a reviewed repository |
| `.mcc/instances/` | This repo's own pipeline configs |
| `tests/` | xUnit test projects |
| `docs/adr/` | Architecture decision records |
test line
