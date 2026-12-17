# Guide for agents working on MCC

Start here if you are an AI coding agent (Claude Code loads this through `CLAUDE.md`; Cursor and others read it directly). It covers how to work with the developer, the machine, everyday commands, and traps already hit. Last updated 2026-12-17.

## Read first

1. **This file.**
2. **[PROJECT_CONTEXT.md](PROJECT_CONTEXT.md), the whole file.** It is the source of truth for the idea (§1), the design (§§2–12), and the plan (§13: each milestone's steps with what was done). §13 ends with **"Current state and next steps"**: a map of what's built and what isn't, the state of the repositories, the next steps, and draft plans for the milestones not started yet. §14 has the coding rules, §15 the open decisions.
3. **[docs/PLAN.md](docs/PLAN.md)**: the forward plan. It has the developer's direction (untyped tools, pipelines as trains of cars, writing without permanent actions, a model per tool, tracks: universal tools for a pipeline or a car) and milestones 4–8 with each step's status. **Milestone 5, pipelines v2, was built one step at a time from [docs/adr/0008-pipelines-v2.md](docs/adr/0008-pipelines-v2.md) (accepted). Milestone 5 is done. Milestone 6, automatic runs, follows [docs/adr/0009-watches.md](docs/adr/0009-watches.md): the dashboard watches repositories' pull requests (MCC stays private). Milestone 6 is done (tried live on BlochSphereAR). Milestone 7 (evaluation) follows [docs/adr/0010-evaluation-rules.md](docs/adr/0010-evaluation-rules.md); steps 1–5 are done (rules, cases, scorer, test batch, reports and Analytics; the rules were revised once after the test batch: Haiku, 80 cases), step 6 is done (the starting version and the baseline are scored); step 7's improver, gate, and Experiments page are built, and its 3 rounds have run (none passed the gate, all rejected). From step 8, milestone 7 is guided tool improvement, which works for any tool and follows [docs/adr/0011-guided-improvement.md](docs/adr/0011-guided-improvement.md); steps 8 (the rules and the agents), 9 (the test engine), 10 (sessions in the API), and 11 (the dashboard) are done, step 12's judge check is done (study log, entry 8); step 13's runs are all done (study log, entries 9 to 12) and the developer's 20 marks are in (entry 13: 17 of 20 agree with the judge); `plan` 1.1.0, `meeting-summary` 1.3.0, and `correctness-review` 1.8.0 were promoted on 2026-12-17 (pull requests 2, 3, and 4), and the `plan` session of entry 12 was rejected; only the report is left (wait until he asks) (`correctness-review` 1.9.0 is the weakened version: never promote it; entry 9's sessions were closed only to make room, and `plan` 1.1.0 has since been promoted). Don't change either ADR's rules without recording a revision in it.**
4. **[README.md](README.md)**: how to build, run, and use everything (CLI, dev environment, dashboard and its Settings page, API, GitHub Action).
5. **[docs/adr/](docs/adr/)**: recorded decisions (stack, tool storage, Python benchmark, PostgreSQL, CI telemetry via artifacts, the pipeline editor board, accounts in the dashboard, the pipelines v2 design, watches, the evaluation's rules, and guided improvement).

## Working with the developer

The developer is Andrew Trautzsch (GitHub `Andrew-Trautzsch`, git user `Bluehippo321`). MCC is his capstone project. He doesn't want deadline or schedule commentary in the docs; describe what's done and what's left.

- **How work is organized.** Plan a milestone as numbered steps and get approval. Then implement **one step at a time** when he says "go ahead with N". After each step: run the tests, update the docs (the step's note in PROJECT_CONTEXT §13, README if anything user-facing changed, an ADR for decisions), and report in plain language what was built, how to try it, and what's next.
- **Never commit, push, or open or merge PRs unless he asks for it in that message.** Approving a plan is not permission to commit. Leave changes in the working tree and say what changed.
- **Ask before outward actions.** That includes pushing branches, opening real PRs, and pressing Promote or Save in the dashboard: both open real PRs on GitHub.
- **Use his names.** He says *pipeline*, *car*, *step* (a position in a car: one tool or several at once), and *track*. The database, API, and files still say *instance*; one tool's agent in a run is a *tool run* (table in PROJECT_CONTEXT §2).
- **Explain plainly.** He asked for plain-language explanations and isn't deep in JavaScript tooling. Say what something does and why before how.
- **Ask before** changing the stack, adding infrastructure, adding an adapter, changing schemas in breaking ways, or sending code to a model provider (PROJECT_CONTEXT §14.11).
- **Secrets.** Never print, log, or paste them, and never ask him to paste one into chat.
  - GitHub: the developer signs in on the dashboard's Settings page. The token is stored encrypted in the database (`app_settings`), and the API never returns it.
  - The older fine-grained token in .NET user-secrets (`GitHub:Token`, project `src/Mcc.Api`) is the fallback. Don't run `dotnet user-secrets list` unfiltered; it prints values.
  - Claude for the app: the token pasted on the Settings page, stored encrypted the same way. Claude for the developer's own `mcc` runs: his Claude Code login. Claude for CI: the BlochSphereAR repository secret `CLAUDE_CODE_OAUTH_TOKEN`.
  - The local API token `mcc-dev-token` isn't secret; it's only valid on this machine.
- **No company code** in committed fixtures or tests. Use synthetic code only (PROJECT_CONTEXT §14.7).

## The machine (as of 2026-11-30)

- Windows 11. Shells: **Windows PowerShell 5.1** (primary) and Git Bash.
- .NET SDK 10.0.401 (`global.json` pins 10.0.100 with `latestFeature`).
- **Docker Desktop**: needed for the dev database and for the API tests (Testcontainers).
- Node 22.23 via fnm; npm. Python 3.14 through the `py` launcher (`py -3`; `python` on PATH is only the Microsoft Store stub, as of 2026-12-13); the benchmark has its own venv in `benchmark/.venv` (see `benchmark/README.md`).
- Claude Code 2.1.303, logged in with the developer's subscription, which the `claude-code` adapter uses.
- `mcc` is installed as a global .NET tool from this repo. Reinstall it after CLI changes:
  ```powershell
  dotnet pack src/Mcc.Cli -o artifacts
  dotnet tool uninstall --global Mcc.Cli
  dotnet tool install --global Mcc.Cli --add-source ./artifacts
  ```
- **`gh` (GitHub CLI) is not installed.** Open PRs on github.com. Both repositories are private, so GitHub's API can't be read without a token.
- Repositories:
  - MCC: `C:\Users\traut\repos\MCC\Modular Code Control` (`Andrew-Trautzsch/Modular-Code-Control`).
  - The pilot and test repository: `C:\Users\traut\repos\BlochSphereAR-Webapp` (`Andrew-Trautzsch/BlochSphereAR-Webapp`, React/JS, private).

## Everyday commands

From the MCC repository root:

| What | Command |
|---|---|
| Build and test .NET | `dotnet build MCC.slnx` · `dotnet test --solution MCC.slnx` |
| Dashboard tests and build | `cd web/dashboard` then `npm test` · `npm run build` |
| Start / stop the dev environment | `.\dev-start.ps1` · `.\dev-stop.ps1` |
| Free pipeline run (canned answers) | make any uncommitted change, then `mcc run demo-mock` |
| Two-step pipeline (haiku, about a cent) | `mcc run hello-opposite` (no change needed) |
| A run's file changes | `mcc diff <run>` · `mcc undo <run>` · `mcc apply <run>` (in the repository the run worked on) |
| Real review (uses the Claude plan) | in a repo with `.mcc/instances/pr-review.yaml`: `mcc run pr-review` |
| Telemetry | `mcc telemetry status` · `flush` · `import <zip>` |
| Evaluation reports (runs nothing) | `mcc eval report` · `mcc eval compare <tool>@<A> <tool>@<B> [--group heldout]` |
| Publish to the dashboard | `mcc tools publish` (MCC repo) · `mcc instances publish` (any repo with `.mcc/instances`) |

`.\dev-start.ps1` starts PostgreSQL in Docker, the API on http://localhost:5191, and the dashboard on http://localhost:5173.
- It sets `MCC_API_URL` and `MCC_API_TOKEN` **only in the window it ran in**, so run `mcc` there.
- Run it as `.\dev-start.ps1`, not `powershell -File`.
- The servers run detached and survive closing the window; `.\dev-stop.ps1` stops them from any window.

**After changing the API's request or response shapes:**
```powershell
$env:MCC_UPDATE_OPENAPI = "1"; dotnet test --project tests/Mcc.Api.Tests; Remove-Item Env:MCC_UPDATE_OPENAPI
cd web/dashboard; npm run api:generate; npm run build
```

**After changing the data model:** `dotnet ef migrations add <Name> --project src/Mcc.Api --output-dir Data/Migrations`. Migrations apply automatically when the API starts.

## Where things live

| Thing | Location |
|---|---|
| Dev database | PostgreSQL in Docker (data in a Docker volume; `.\dev-stop.ps1 -DeleteData` wipes it) |
| API settings | `src/Mcc.Api/appsettings.Development.json` (connection string, dev token, `Tools:Repository` for tool PRs) |
| Dashboard settings and secrets | The `app_settings` table: the Claude account, the GitHub sign-in, the OAuth app's client ID. Secrets are encrypted with Data Protection keys kept in `%LOCALAPPDATA%\MCC\keys` (DPAPI); tests use a temporary key folder |
| Claude Code configuration for the app's account | `%LOCALAPPDATA%\MCC\claude-app-account` (kept separate so the machine's own login is never used) |
| Older GitHub token (fallback) | .NET user-secrets of `src/Mcc.Api` (`GitHub:Token`) |
| Local telemetry buffer | `~/.mcc/telemetry/` (`events.jsonl`, upload progress in `upload-state.json`) |
| Dev logs and process IDs | `.dev/` |
| API description and generated TS types | `web/dashboard/src/api/openapi.json`, `schema.d.ts` (generated; don't edit by hand) |
| The GitHub Action | `action.yml` at the repo root; reviewed repos use `Andrew-Trautzsch/Modular-Code-Control@main` |

## Traps already hit

- **API tests need Docker Desktop running.** If `docker info` fails, start Docker Desktop and wait for the engine.
- **Runs missing from the dashboard.** `mcc` uploads only when `MCC_API_URL`/`MCC_API_TOKEN` are set in the current window. The run is still saved locally; `mcc telemetry flush` uploads it.
- **CI runs don't reach the dashboard by themselves** (ADR-0005). Download the run's `mcc-telemetry-*` artifact from GitHub and `mcc telemetry import` it.
- **The Action runs MCC's `main`.** Changes affect PR reviews only once they're on `main`.
- **Line endings.**
  - The repo stores LF, but this machine checks out CRLF (`core.autocrlf=true`, `* text=auto`).
  - C# raw-string fixtures inherit the file's line endings, so a test that depends on them must normalize first (`.ReplaceLineEndings("\n")`). That was the cause of the one test failure found on 2026-11-30.
  - When rewriting files with scripts, keep each file's existing line endings.
- **Escaping through shells.** Writing code that contains `\n` through heredocs or inline Python has turned escapes into real line breaks inside strings several times. Prefer an editor tool, or a script file run with `py -3 -I`, and check the result.
- **Windows PowerShell 5.1.**
  - Keep `.ps1` files ASCII-only.
  - Don't pipe a long-running native command into `Select-Object -First N`: it kills the process early. That's how run `01a1a96d…` got stuck as "running".
  - Native commands writing to stderr become errors under `$ErrorActionPreference = 'Stop'`; the dev scripts wrap them in `Invoke-Native`.
- **Git Bash** rewrites `branch:path` arguments. Use `MSYS_NO_PATHCONV=1 git show origin/main:path`.
- **Tests can't run Monaco or drag-and-drop** (jsdom). `src/test/setup.ts` replaces `src/editor` with a textarea. Real-browser checks were done with `playwright-core` driving the installed Edge from a scratch folder, not a project dependency.
- **Dashboard actions with real effects.** Promote (tools) and Save (instance configs) open real PRs on GitHub before changing the database. If GitHub refuses, nothing changes. **Run…** on a pipeline spends the Settings page Claude account's usage (and clones private repositories with the GitHub sign-in); ask before using it on Claude pipelines.
- **Experiments spend the Claude plan and can promote.** Starting a round (Experiments page, `POST /api/experiments`) runs the improver on Sonnet and the candidate on the practice cases; ask first. Promote makes the candidate live and opens a PR when delivery is set up: the developer's decision, never automatic.
- **Guided improvement sessions spend the Claude plan and can promote.** Starting one (Improve… on a tool's page, `POST /api/improvements`) runs the test writer; approving its tests starts up to 120 tool runs and as many verdicts; scoring another version adds 40. Ask first. Approving the tests, allowing new permissions, correcting verdicts, and Promote are the developer's to do. Tests use scripted agents (`Evaluations:Adapter`, `Improvements:Writer`/`Improver`/`Judge`).
- **Record every study batch** (evaluation, round, decision) in [benchmark/reports/bug-finding/STUDY-LOG.md](benchmark/reports/bug-finding/STUDY-LOG.md) with its numbers, usage, and what it showed, and rebuild the reports (`mcc eval report`, `mcc eval compare`). The paper is written from it.
- **Evaluations spend the Claude plan.** Starting one (Evaluations page, `POST /api/evaluations`) runs many reviews with the Settings page's account. Ask first, and keep its pause thresholds. Tests use a scripted adapter (`Evaluations:Adapter`).
- **Watches run on their own** while the dev API runs: every event they trigger on starts a run with the Settings page's Claude account, and a watch with posting on comments on real pull requests as the developer. Ask before creating one on a real repository, and delete test watches afterwards. Tests turn the timer off (`Watches:Poll=false`) and never post (`IRunPublishers` is replaced).

## Finishing a piece of work

1. `dotnet build MCC.slnx` and `dotnet test --solution MCC.slnx`; in `web/dashboard`, `npm test` and `npm run build`.
2. If the API changed shape, refresh the OpenAPI copy and the generated types (above).
3. Update PROJECT_CONTEXT §13 (the step's note and "Current state and next steps"), README for user-facing changes, and add an ADR for decisions.
4. Report in plain language. Don't commit unless asked.
