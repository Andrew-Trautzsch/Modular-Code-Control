# Modular Code Control

A modular system for running AI agent tools anywhere in the development workflow, then measuring and improving those tools over time. See [PROJECT_CONTEXT.md](PROJECT_CONTEXT.md) for the full design and the current state of the work, and [docs/adr/](docs/adr/) for recorded decisions. AI agents (and anyone picking up the work) start with [AGENTS.md](AGENTS.md).

## Requirements

- .NET 10 SDK
- Git
- Docker Desktop, for the dashboard database and its tests
- Node.js 20.19 or later (with npm), for the dashboard UI
- [Claude Code](https://code.claude.com/docs/en/setup), logged in, for instances that use the `claude-code` adapter

## Build and test

```sh
dotnet build MCC.slnx
dotnet test --solution MCC.slnx
```

The dashboard UI has its own tests and build:

```sh
cd web/dashboard
npm ci          # first time
npm test        # vitest
npm run build   # type-check and production build
```

Three tests call the real Claude Code and use your logged-in account (a few cents). They check a read-only review, continuing and forking a session, and the `edit` ability. They're skipped by default; run them explicitly with:

```sh
dotnet test --project tests/Mcc.Adapters.Tests -- --explicit only
```

## Local dev environment

```powershell
.\dev-start.ps1    # PostgreSQL (Docker), the API on http://localhost:5191, the dashboard on http://localhost:5173;
                   # sets MCC_API_URL/MCC_API_TOKEN in this session
.\dev-stop.ps1     # stops all three; the data is kept (-DeleteData removes it)
```

Run them as `.\dev-start.ps1` from the repo root, not with `powershell -File`, so the environment variables stay in your session. The API and dashboard run in the background, detached from the terminal (it stays usable, and closing it doesn't stop them); `.\dev-stop.ps1` stops them from any window. Logs go to `.dev/`. `-NoDashboard` starts only the database and the API; the first start installs the dashboard's packages.

To try `mcc` without using Claude, make any uncommitted change (e.g. add a line to this README) and run `mcc run demo-mock`. It uses the mock adapter with the canned answers in `.mcc/mock/`.

## Dashboard

Open http://localhost:5173 after `.\dev-start.ps1`. The UI lives in `web/dashboard` (Vite, React, TypeScript, [Mantine](https://mantine.dev) components, TanStack Query).

- **No token in the browser.** The dashboard calls `/api/...` on its own address; its dev server forwards those requests to the API (`MCC_API_URL`) and adds the token (`MCC_API_TOKEN`, default `mcc-dev-token`). Requests from other websites' pages are refused (403), so a page you visit can't use the dashboard to reach the API.
- **Typed API client.** `src/api/schema.d.ts` holds TypeScript types for every endpoint, generated from `src/api/openapi.json`, a copy of the API's OpenAPI description. Tests on both sides fail when they drift apart. After changing the API:

  ```powershell
  $env:MCC_UPDATE_OPENAPI = "1"; dotnet test --project tests/Mcc.Api.Tests; Remove-Item Env:MCC_UPDATE_OPENAPI   # updates openapi.json
  cd web/dashboard; npm run api:generate                                                                            # updates schema.d.ts
  ```

  Then `npm run build` shows anything in the UI that no longer fits.

What's there so far:

- **Instances**: every instance with its latest run. Open one for run totals (by outcome, findings, cost), its runs (newest first, with older pages on demand), and its saved config versions with their YAML.
- **Runs**: what the run reviewed (repository, PR, commit, config version), each tool's result (exit status, valid or invalid output and why, findings, time, tokens, cost), skipped tools and why, findings (most severe first, filterable by severity and tool; shadow findings hidden unless asked for), and what was posted, linked to the comment or commit on GitHub. Pages showing a run in progress refresh every 5 seconds.
- **Tools**: each tool's live version and pending candidates. Open one for every version with its usage (runs, invalid outputs, findings), and for the selected version: its files, its changes against any other version (by default the one it was edited from), and the runs that used it.
- **Instance editor** (Edit config on an instance, Edit from vN on any saved version, or New instance): the pipeline as a board. Stages are columns, run left to right; drag tools in from the library, between stages, and within a stage, and drag stages to reorder them. Each tool's settings set its version pin (`^1.0.0` follows the live version; an exact version pins it) and the paths that must change for it to run. Settings covers where it runs (pull requests, locally), pull request events, agent runtime and model, what it may post, and a budget. Every change edits the YAML in place, keeping comments; the YAML tab edits it directly and Changes shows the diff. The API validates the config as you go, marking problems on the stage or tool they belong to, and warns about tools it can't provide. **Save** asks what changed, then opens (or updates) a pull request in the instance's repository changing `.mcc/instances/<name>.yaml`, and adds the next config version. If someone saved in the meantime, the save is refused instead of overwriting theirs. See [ADR-0006](docs/adr/0006-instance-editor-board.md).
- **Tool editor** (Edit on any version): edits every file of the tool in a code editor ([Monaco](https://microsoft.github.io/monaco-editor/), bundled, not loaded from a CDN). The version number starts at the next free patch version, since saved versions never change. Each edit is validated by the API (the same checks as `mcc validate`) half a second after you stop typing; clicking a problem opens its file. Changes shows your edit against the starting version. **Save as candidate** stores it without affecting runs; back on the tool, **Promote** makes it live (opening the tools pull request first, when GitHub delivery is configured), **Retire** discards a candidate, and promoting a retired version rolls back to it. Leaving with unsaved changes asks first.

- **Settings**: the accounts MCC uses (see "Accounts" below).

### Accounts (Settings page)

- **Claude account.** The account runs started from the dashboard use. Paste a token from `claude setup-token` (run it while signed in to the account the app should use; uses that account's subscription) or an Anthropic API key (billed per use). It's stored encrypted and never shown again, only a hint like `sk-ant-oat…4f2a`. **Check** sends one tiny request to show whether it works. `mcc` in a terminal keeps using your Claude Code login, so the app can use a work account while you develop with a personal one. Runs started from the dashboard get the token plus a Claude Code configuration folder of their own (`%LOCALAPPDATA%\MCC\claude-app-account`), so the machine's own login is never used by mistake. Nothing in the dashboard starts runs yet; on-demand runs come next ([docs/PLAN.md](docs/PLAN.md)).
- **GitHub sign-in.** The account MCC acts as: it opens the pull requests for promoted tools and saved instance configs, and lists the repositories you can access. It uses GitHub's device sign-in: you approve a short code on github.com. Set up once:
  1. On github.com: Settings → Developer settings → OAuth Apps → **New OAuth App**. Name it (e.g. `MCC (local)`), and use `http://localhost:5173` for the homepage and callback URL (the callback isn't used).
  2. Register it, tick **Enable Device Flow**, save, and paste its **Client ID** on the Settings page. The client ID isn't a secret, and no client secret is needed.
  3. **Sign in with GitHub**, enter the code it shows at github.com/login/device, and approve. MCC asks for the `repo` scope: read your repositories and open pull requests in them. Organization repositories appear when the organization allows the OAuth app.

  Signing out deletes the token here; to end MCC's access on GitHub too, revoke the app under github.com → Settings → Applications. A token in user-secrets (`GitHub:Token`, the earlier setup) still works as a fallback when nobody is signed in.
- **Where secrets go.** In the database's `app_settings` table, encrypted with ASP.NET Core Data Protection. The encryption keys stay on this machine in `%LOCALAPPDATA%\MCC\keys` (protected with your Windows login), so a copy of the database alone can't reveal them. The API never returns a secret.

Usage and cost show "n/a" when a run didn't report them. Finding text comes from an agent reading untrusted code, so it's shown as plain text, and GitHub links are built only from values that pass strict checks.

To run the dashboard by hand: `npm run dev` in `web/dashboard` (with the API running).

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
| `GET /api/runs` | Runs, newest first. Filters: `instance`, `instance_id`, `repo`, `limit` (max 200), `before` (for paging). |
| `GET /api/runs/{id}` | One run with its tool runs, skipped tools, findings, and outputs, plus the config version it used (matched by `instance_hash`) |
| `GET /api/instances` | Every instance, most recently active first, with its run count and latest run |
| `GET /api/instances/{id}` | One instance: runs by outcome (succeeded, partial, failed, running), total findings and cost, and its 50 most recent runs |
| `GET /api/tools` | Tools and every version seen, and whether each version's content has arrived |
| `GET /api/tools/{toolId}` | One tool: every version with its full content and usage (tool runs, invalid outputs, findings, last used) |
| `GET /api/tools/{toolId}/versions/{versionId}` | One version and the runs that used it |
| `GET /api/tools/{toolId}/versions/{versionId}/files` | Every file of one version (`complete: false` when rebuilt from a run's snapshot) |
| `POST /api/tools/publish` | Stores one tool package (`{ files: [{ path, content, encoding }] }`) and makes it the tool's live version. Validated like `mcc validate`; 400 lists every problem. Publishing the same content again changes nothing; different content under an already published version is refused with 409 (bump the version). |
| `GET /api/tools/{toolId}/package?version=` | The package a run should use. An exact version returns that version even if retired; a range (default `*`) returns the live version if it satisfies the range, else 404. |
| `GET /api/tool-packages` | Every tool's live package |
| `POST /api/tools/validate?toolId=` | Validates a package without saving it: `{ valid, tool_id, version, content_hash, errors }` (always 200) |
| `POST /api/tools/{toolId}/candidates` | Saves an edit (`{ files, base_version_id }`) as a **candidate** version. Runs only use a candidate when pinned to its exact version. |
| `POST /api/tools/{toolId}/versions/{versionId}/promote` | Makes a saved version live and retires the old one; promoting a retired version rolls back. With GitHub delivery configured, first opens a PR updating the tool's folder in the tools repository; if GitHub refuses (502), nothing changes. |
| `POST /api/tools/{toolId}/versions/{versionId}/retire` | Retires a candidate. The live version can't be retired: promote another one instead. |
| `POST /api/instance-configs/validate` | Validates an instance config (`{ yaml }`): `{ valid, name, content_hash, errors, warnings }`, where warnings are tool references the API's published tools can't satisfy (always 200) |
| `POST /api/instance-configs/publish` | Imports a repository's config file (`{ repo, yaml }`) as the instance's next version, without a PR. Importing the latest content again changes nothing. |
| `POST /api/instance-configs` | Saves a config from the dashboard (`{ repo, yaml, base_version, message }`) as the instance's next version; a new name + repo creates the instance. With GitHub configured, first opens or updates a PR in the instance's repo; if GitHub refuses (502), nothing is saved. A stale `base_version` is refused (409). |
| `GET /api/instance-configs/{name}?repo=` | An instance's latest config, for `mcc run` (leave out `repo` for a local-only instance) |
| `GET /api/instances/{id}/versions` | An instance's config versions, newest first, with how many runs used each |
| `GET /api/instances/{id}/versions/{number}` | One config version with its YAML |
| `GET /api/delivery` | Whether promoting tools and saving instance configs open PRs, and where tools go (`owner/repo@branch:tools/`) |
| `GET /api/settings/claude` · `PUT` · `DELETE` | The Claude account runs started from the dashboard use: `PUT { token, label }` stores it encrypted; responses only show `{ configured, kind, hint, label }` |
| `POST /api/settings/claude/check` | Sends one tiny request with the stored account: `{ ok, model, duration_ms, cost_usd, error }` |
| `GET /api/settings/github` | The OAuth app's client ID, the signed-in account (`login`, `name`, `scopes`), and where MCC's GitHub token comes from (`origin`: `sign_in`, `configuration`, `none`) |
| `PUT /api/settings/github/client-id` | Sets the OAuth app's client ID (`{ client_id }`) |
| `POST /api/settings/github/sign-in` | Starts GitHub's device sign-in: `{ flow_id, user_code, verification_uri, expires_at, interval_seconds }` |
| `POST /api/settings/github/sign-in/{flowId}` | Asks once whether the code was approved: `{ status: pending \| signed_in \| expired \| denied \| failed, interval_seconds, login, message }` |
| `DELETE /api/settings/github/sign-in` | Signs out (deletes the stored token) |
| `GET /api/github/repositories` | Repositories the signed-in account can access, most recently updated first (up to 500) |

Everything under `/api` needs `Authorization: Bearer <token>`, where the token is one of `Api:Tokens` in configuration. Development uses `mcc-dev-token` (`appsettings.Development.json`); anywhere else, set `Api__Tokens__0`. With no tokens configured, the API refuses all `/api` requests. The OpenAPI description is at `/openapi/v1.json`.

**Pull requests for tools and instance configs.** CI runs the tools and instance configs in its repositories, not the database, so changes made through the API reach git as pull requests, made entirely through the GitHub API (no clone):

- Promoting a tool version opens a PR in the tools repository updating `tools/<id>/`, on branch `mcc/tools/<id>-<version>`.
- Saving an instance config opens a PR in the instance's repository updating `.mcc/instances/<name>.yaml`, on branch `mcc/instances/<name>` against the default branch; later saves update the same PR until it's merged.

Both act as the GitHub account signed in on the dashboard's Settings page (see "Accounts" above). Before sign-in existed, a fine-grained token in user-secrets was used; it still works as a fallback when nobody is signed in:

```powershell
dotnet user-secrets set "GitHub:Token" (Get-Clipboard) --project src/Mcc.Api   # Contents and Pull requests read & write
```

The tools repository comes from `Tools:Repository` (`appsettings.Development.json`), with `Tools:BaseBranch` and `Tools:Directory`; an instance's PR goes to its own `repo`. Without any GitHub account, promoting and saving still work locally and the response says no PR was opened.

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
| `mcc tools publish [<tool-id>...]` | Publishes tool folders to the dashboard API, making each the tool's live version (all tools unless ids are given). |
| `mcc instances publish [<name>...]` | Imports `<repo>/.mcc/instances/*.yaml` into the dashboard API as each instance's latest config version (the repository comes from the `origin` remote). |
| `mcc telemetry status` | Shows the local telemetry buffer, the API connection, and how many events are waiting to upload. |
| `mcc telemetry flush` | Uploads buffered telemetry the API doesn't have yet. |
| `mcc telemetry import <paths>` | Uploads `events.jsonl` files, folders, or downloaded CI artifacts (`.zip`). Safe to repeat. |

### Where `mcc` looks

| What | Order |
|---|---|
| Tools | `--tools <dir>` (that folder only); else, with an API configured, the API's published tools, falling back to the folders below; else `$MCC_TOOLS`, `<repo>/.mcc/tools`, `<repo>/tools` |
| Instances | a path to a `.yaml` file (that file only); or a name: with an API configured, the instance's latest saved config (by name and the `origin` repository), else `<repo>/.mcc/instances/` then `~/.mcc/instances/` |
| Telemetry | `--telemetry <dir>`, `$MCC_TELEMETRY_DIR`, `~/.mcc/telemetry` (writes `events.jsonl`) |
| Mock responses | `--mock-responses <dir>`, `$MCC_MOCK_RESPONSES`, `<repo>/.mcc/mock` (`<tool-id>.json` files, for instances with `adapter: mock`) |
| Dashboard API | `--api-url`, `$MCC_API_URL`; token from `$MCC_API_TOKEN` (or `--api-token`, which ends up in shell history) |

### Telemetry upload

`mcc` always writes telemetry to the local buffer first. With an API configured, `mcc run` then uploads what's new; if the API is unreachable, the run still succeeds and the events wait for `mcc telemetry flush`. Obvious secrets (private keys, cloud and platform tokens, `password=...` style assignments) are redacted before anything is written, and again before anything is sent. For the local API:

```powershell
$env:MCC_API_URL = "http://localhost:5191"
$env:MCC_API_TOKEN = "mcc-dev-token"
```

### Published tools

`mcc tools publish` stores the tool folders in the dashboard's database. Each published package becomes its tool's **live** version and the previous one is **retired**; a version number always means the same content, so change the version in `tool.yaml` before publishing an edit. Versions that only appeared in telemetry are **observed**.

With an API configured, `mcc run` uses the published tools: a range like `^1.0.0` gets the live version (if it fits), an exact pin gets that version even if retired. Packages are validated again on arrival and must hash to what the API stored. If the API is unreachable, or hasn't got a tool, the run uses the tool folder and says so. Pass `--tools <dir>` to run exactly the folders (for example while editing a tool).

### Instance configs in the dashboard

`mcc instances publish` imports the repository's `.mcc/instances/*.yaml` into the dashboard's database. Each instance (a name plus the repository from the `origin` remote) keeps a numbered history of its configs, stored exactly as written, comments included. The dashboard's saves (its instance editor) add versions and open pull requests (see the Dashboard API section). An instance whose config was never imported can't be edited in the dashboard until it is, so its first saved version is the repository's file.

With an API configured, `mcc run <name>` uses the instance's latest saved config, and says so (`config from API (version 3)`). If the local file differs, for example while a pull request is waiting, it says that too; pass the file's path (`mcc run .mcc/instances/pr-review.yaml`) to run the file instead. If the API is unreachable or has no saved config, the run uses the file. Every run records its config's content hash, so the dashboard can tell which config version each run used.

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
| `web/dashboard/` | The dashboard UI (React + TypeScript) |
| `AGENTS.md`, `CLAUDE.md` | Guide for AI agents picking up the work (`CLAUDE.md` just includes `AGENTS.md`) |
