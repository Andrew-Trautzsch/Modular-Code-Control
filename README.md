# Modular Code Control

A modular system for running AI agent tools anywhere in the development workflow, then measuring and improving those tools over time. See [PROJECT_CONTEXT.md](PROJECT_CONTEXT.md) for the full design and the current state of the work, and [docs/adr/](docs/adr/) for recorded decisions. AI agents (and anyone picking up the work) start with [AGENTS.md](AGENTS.md).

## Requirements

- .NET 10 SDK
- Git
- Docker Desktop, for the dashboard database and its tests
- Node.js 20.19 or later (with npm), for the dashboard UI
- [Claude Code](https://code.claude.com/docs/en/setup), logged in, for pipelines that use the `claude-code` adapter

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

To try `mcc` without using Claude, make any uncommitted change (e.g. add a line to this README) and run `mcc run demo-mock`. It uses the mock adapter with the canned answers in `.mcc/mock/`. For a whole development flow, run `mcc run dev-feature --task "..."` in a repository: it explores the code, plans, makes the change (in your folder, never committed; `mcc undo <run>` puts it back), and reviews it. For a real two-step pipeline that needs no code change, run `mcc run hello-opposite`: one agent says hello, the next gets that answer and says the opposite (Claude Code with haiku, about a cent).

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

- **Pipelines** (called instances in the API): every pipeline with its latest run. Open one for run totals (by outcome, findings, cost), its runs (newest first, with older pages on demand), and its saved versions with their YAML.
- **Run…** (on a pipeline's page): runs the pipeline's latest saved version now, on this machine, in a temporary folder that's deleted afterwards:
  - **an empty folder,** for pipelines that need no code;
  - **a branch** of a repository, compared with its default branch;
  - **a pull request,** compared with its base branch; tools that ask get its GitHub data.

  Details:
  - The task box is for pipelines that take one. Runs go one at a time and never post to GitHub.
  - They use the Claude account on the Settings page, and check repositories out with your GitHub sign-in. The token never ends up in the checkout.
  - Problems are shown in the dialog before anything starts.
- **Runs**: what the run worked on (task, repository, PR, commit, pipeline version), then the run as its train: each car and step in order, each tool run with its result (exit status, valid or invalid output and why), relation (independent, piped, continued), model, time, tokens, cost, abilities, Claude session id, its answer, and the files it changed; skipped tools sit in their step with the reason. **Changes** lists the files the run changed with a colored diff, and for runs made with `mcc` the `mcc undo` (or `mcc apply`) command. Then findings (most severe first, filterable; shadow findings hidden unless asked for) and what was posted, linked to GitHub. A run just started from the dashboard shows where it is (queued, checking out, running) until its first results arrive; pages showing a run in progress refresh every few seconds.
- **Tools**: each tool's live version and pending candidates. **New tool** starts one from a blank tool or from a copy of any saved version (also **Copy as new tool** on a version's page); it's then edited like any tool and saved as a candidate. Open one for every version with its usage (runs, invalid outputs, findings), and for the selected version: its files, its changes against any other version (by default the one it was edited from), and the runs that used it.
- **Pipeline editor** (Edit config on a pipeline, Edit from vN on any saved version, or New pipeline): the pipeline as a train. Cars are columns, run left to right, with the relation to the car before between them. Each car is a stack of steps, run top to bottom; a step with several tools shows them side by side and runs them at once. Drag tools in from the library: onto a step to run alongside it, or between steps (or at a car's end) for a new step. Drag cars by their handle; move steps with their arrows. Every drag has a button too: the library's +, a card's Move to. Each card shows the tool's version, how it gets work from the step before (continue, pipe, or independent), its model, and what it can do beyond reading (edit, run, web). Its settings set those, and the paths that must change for it to run. A car's settings set its relation and its track; the pipeline's track shows above the cars. The Settings tab covers the description, where it runs, whether it needs a task and a code change, the runtime, the default model, the track, the workspace, what it may post, and a budget. Every change edits the YAML in place, keeping comments; the YAML tab edits it directly and Changes shows the diff. The API validates as you go, marking problems on the car, step, or tool they belong to. **Save** asks what changed, then opens (or updates) a pull request in the pipeline's repository changing `.mcc/instances/<name>.yaml`, and adds the next version. If someone saved in the meantime, the save is refused instead of overwriting theirs. See [ADR-0006](docs/adr/0006-instance-editor-board.md).
- **Tool editor** (Edit on any version): edits every file of the tool in a code editor, with a form above `tool.yaml` for its description, model, abilities, inputs, and output format (picking a structured format offers to create the schema file) ([Monaco](https://microsoft.github.io/monaco-editor/), bundled, not loaded from a CDN). The version number starts at the next free patch version, since saved versions never change. Each edit is validated by the API (the same checks as `mcc validate`) half a second after you stop typing; clicking a problem opens its file. Changes shows your edit against the starting version. **Save as candidate** stores it without affecting runs; back on the tool, **Promote** makes it live (opening the tools pull request first, when GitHub delivery is configured), **Retire** discards a candidate, and promoting a retired version rolls back to it. Leaving with unsaved changes asks first.

- **Settings**: the accounts MCC uses (see "Accounts" below).
- **Watches** (in the sidebar, and a Watches tab on each pipeline): a pipeline watching a repository's pull requests. While the API runs, it checks the repository every minute with your GitHub sign-in. A new pull request (`opened`), a new push (`synchronize`), `reopened`, or a draft marked ready (`ready_for_review`) runs the pipeline on that pull request, as its triggers say, in the same queue as Run….
  - Pull requests already open when a watch starts (or resumes) are only noted, and drafts wait until they're marked ready.
  - Posting results on the pull request is off by default, so results only show in the dashboard. Turned on, the pipeline's approved outputs are posted with your GitHub account, as the Action posts them.
  - Every run uses the Settings page's Claude account. A newer push replaces a run that hasn't started yet, and a watch starts at most 20 runs a day (`Watches:DailyRunLimit`).
  - **Watch a repository** asks for the pipeline and the repository; posting starts off.
  - A watch's page shows:
    - its state and the events it runs on;
    - the posting switch, which asks before turning on;
    - **Check now**, **Pause**/**Resume**, and **Stop watching**;
    - every event: what happened to which pull request, what the watch did and why, and the run it started with its result;
    - the pull requests it has seen.
  - A run started by a watch links back to it. See [ADR-0009](docs/adr/0009-watches.md).
- **Evaluations** (milestone 7, [ADR-0010](docs/adr/0010-evaluation-rules.md)): run a tool version on a test suite's cases (`benchmark/`) and score it.
  - **Starting one:** pick the suite, the tool and an exact version (candidates too), the groups (calibration, practice, final exam), when to pause, and how many runs go at once (4 by default; the total usage is the same, it just finishes sooner).
  - **How it runs:** with the Settings page's Claude account, one at a time.
  - **Usage:** the page shows how full the Claude plan's 5-hour and weekly windows are after every run, what the evaluation has used (tokens, cost at API prices, share of the window per run, a projection for the rest), and its progress.
  - **Pausing:** it pauses at your thresholds or when the plan refuses a run, and continues when the window resets. Starting it again skips what's done. Runs that fail because Claude's service is overloaded or rate limited are tried again and never counted against the tool.
  - **Where runs go:** every run is also an ordinary run in the dashboard (trigger `evaluation`), and its raw record goes to `benchmark/data/results/<suite>/<model>/`. Results so far are summed up at the bottom; each links to Analytics.
- **Analytics** (milestone 7): how a tool version did on a suite, computed from the results files (nothing runs).
  - **Report card:** catch rate, false alarms per case, precision, and right category, each with a 95% interval; cost per case and per bug caught, time, failed runs; how much results swing between repeats; breakdowns by repository and bug type.
  - **Compare with** another version: the same cases, B minus A with intervals and a verdict per number (better, worse, no clear difference), and the cases caught more or less often.
  - **Cases:** click one to see the planted bug and its diff, every finding with how it was judged (caught, already there, false alarm), the run without the bug, and links to the runs.
  - **Report files** for the paper: `mcc eval report` rebuilds `benchmark/reports/<suite>/<model>/` (Markdown and JSON, numbers and case IDs only); `mcc eval compare <tool>@<A> <tool>@<B> [--group heldout]` writes a comparison.
- **Guided improvement** (milestone 7, for any tool that doesn't need GitHub data): press **Improve…** on a tool's page and say what it should do better.
  - **Check the tests.** MCC turns your words into goals and 20 small tests. Edit or remove any that miss the point, then approve them. This is the only time it stops to ask.
  - **Rules and permissions.** The same page lists the tool's current rules that your request replaces, and anything new the tool would need: changing files, or running named commands such as `git log`. Nothing new is allowed until you tick it. Tests that need something you don't allow are left out. What you allowed is shown again before Promote.
  - **It then runs by itself:** it tests the current version, rewrites the instructions up to 3 times (an attempt that copies from the tests is refused), and checks the best attempt on tests the improver never saw. **Stop** and **Resume** any time; it pauses by itself when the Claude plan is nearly used up.
  - **See the result:** *improved*, *looks better* (could be chance), or *not better*; every attempt's `SKILL.md` side by side with the reasons for each change; and each test's answers before and after. Correct a check you disagree with, and the result is worked out again.
  - **Promote** (opens a PR first when delivery is set up) or **Reject**. The live tool doesn't change until you promote.
- **Experiments** (milestone 7): the guided sessions, and the planted-bug improvement loop for tools that find bugs, one round at a time.
  - **Start a round** for a tool: the improver (`tools/tool-improver`, on Sonnet) is shown up to 10 bugs the live version missed and 10 false alarms it raised on the practice cases (never the final exam), and proposes new instructions with a reason for each change. Or pick **a candidate you made** to put through the gate instead. It asks first, since it spends the Claude plan: one improver run, then the candidate on the practice cases.
  - **The proposal** is saved as a candidate version (the next minor version), scored on the practice cases, and compared with the live version by **the gate**: nothing clearly worse, and at least 5 points more caught or 0.10 fewer false alarms per case.
  - **A round's page** shows what the improver changed and why, what it was shown, the instructions side by side, and the gate's comparison. A round that stopped after its candidate was saved can be **resumed** (with the Settings page's current Claude account). **Promote** (only after the gate passed; opens a PR when GitHub delivery is set up) or **Reject** (retires the candidate). Every round is kept in `benchmark/data/experiments/`.

### Accounts (Settings page)

- **Claude account.** The account runs started from the dashboard use. Paste a token from `claude setup-token` (run it while signed in to the account the app should use; uses that account's subscription) or an Anthropic API key (billed per use). It's stored encrypted and never shown again, only a hint like `sk-ant-oat…4f2a`. **Check** sends one tiny request to show whether it works. `mcc` in a terminal keeps using your Claude Code login, so the app can use a work account while you develop with a personal one. Runs started from the dashboard (Run…, and watches) get the token plus a Claude Code configuration folder of their own (`%LOCALAPPDATA%\MCC\claude-app-account`), so the machine's own login is never used by mistake.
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
| `POST /api/runs` | Runs a saved pipeline now (`{ instance_id, repo?, branch?, pull_request?, task? }`): queued, one at a time, in local mode, with the Settings page's Claude account, in an empty temporary folder or a temporary checkout. 202 with `{ run_id }`; problems that can be seen up front are refused (400). |
| `GET /api/runs/{id}/launch` | Where a run started from the dashboard or a watch is: `queued`, `preparing`, `running`, `finished`, `failed` (with the error), or `superseded` (a newer push replaced it before it started). 404 for other runs. |
| `GET /api/watches` | The repositories pipelines watch (filter: `instance_id`), each with its triggers, last check, last error, open pull requests, and latest event. |
| `POST /api/watches` | Watch a repository with a pipeline (`{ instance_id, repo, post_results? }`). Checks it right away, noting the pull requests already open (they don't run). 400 when the pipeline can't run from a watch (it needs a task, or its `modes` don't allow the posting choice) or GitHub can't see the repository; 409 if that pipeline already watches it. |
| `GET /api/watches/{id}` | One watch, the pull requests it has seen, and its latest 50 events with what it did about each (`started` with its `run_id` and `run_status`, `not_triggered`, `draft`, `superseded`, `limit_reached`, `not_started`). |
| `PATCH /api/watches/{id}` | `{ enabled?, post_results? }`: pause or resume (resuming starts over from what's open), or turn posting on or off. |
| `POST /api/watches/{id}/check` | Check now instead of waiting for the next check (every `Watches:IntervalSeconds`, 60 by default). |
| `DELETE /api/watches/{id}` | Stop watching. |
| `GET /api/evaluations/suites` | The test suites in `benchmark/suites`, with their cases per group (and why a suite can't run yet, if so). |
| `POST /api/evaluations` | Evaluate a tool version on a suite (`{ suite, tool_id, version, groups, pause_at_five_hour?, pause_at_seven_day? }`), with the Settings page's Claude account. 202 with its status; 400 if it can't run, 409 if that version is already being evaluated there. |
| `GET /api/evaluations`, `GET /api/evaluations/{id}` | Evaluations since the API started: state, progress, tokens, cost, and the Claude plan's usage (now and at the start). |
| `POST /api/evaluations/{id}/stop` | Stop after the run in progress; results so far are kept. |
| `GET /api/evaluations/results` | Every evaluated tool version's results so far, per suite and group, from the results files of each suite's pinned model. |
| `GET /api/evaluations/reports/{suite}/{tool}/{version}` | A tool version's report cards, one per group, with 95% intervals, breakdowns, the swing between repeats, and every case's score. |
| `GET /api/evaluations/compare?suite=&a=&b=&group=` | Two versions (`tool@version`) on the same cases: B minus A with intervals, a verdict per number, and the cases gained and lost. |
| `GET /api/evaluations/cases/{suite}/{case}?tool=&version=` | One case: the planted bug and its patch, each run with every finding judged, and the clean runs. |
| `GET /api/experiments`, `GET /api/experiments/{id}` | The improvement loop's rounds: what the improver proposed, the candidate, the gate's result and comparison, and the decision. |
| `GET /api/experiments/{id}/prompt` | What the improver was shown. |
| `POST /api/experiments` | Start a round (`{ suite, tool_id, candidate_version? }`): the improver proposes a candidate, or the given candidate is gated. Spends the Settings page's Claude plan. 202; 400 if it can't run (e.g. the live version has no dev results); 409 if a round for that tool is going. |
| `POST /api/experiments/{id}/resume` | Continue a failed round whose candidate was saved (e.g. after the API stopped, or to switch Claude accounts): score it with the current account, skipping runs already done, and gate it. |
| `POST /api/experiments/{id}/promote`, `/reject` | Make a candidate that passed the gate live (a PR first when delivery is set up; 409 otherwise), or retire it. |
| `GET /api/improvements`, `GET /api/improvements/{id}` | Guided improvement sessions (ADR-0011): the tests and what's wrong with them, every attempt's `SKILL.md` with its reasons, each version's scores, the result, and the usage. |
| `POST /api/improvements` | Start improving any tool that doesn't need GitHub data (`{ tool_id, request, guidance? }`): the test writer writes 20 tests, which wait for approval. Spends the Settings page's Claude plan. One open session per tool. |
| `PUT /api/improvements/{id}/tests`, `POST …/approve` | Edit or remove tests, then lock them and start (`{ permissions?: [ids] }`, the new permissions you allow; none by default): at most 120 tool runs and as many verdicts. |
| `POST /api/improvements/{id}/stop`, `/resume` | Stop, and continue later (also after the API stopped) without repeating what's done. |
| `GET /api/improvements/{id}/tests/{testId}/answers`, `GET …/prompts/{name}` | Every version's answers to a test with the verdicts; what the test writer (`writer`) or the improver (`attempt-1`…) was told. |
| `POST /api/improvements/{id}/overrule` | Correct a verdict; the result is given with and without corrections. |
| `POST /api/improvements/{id}/versions` | Score another version on the same tests (`{ version }`, or `{ paste_guidance: true }` for the old instructions with the guidance pasted on). |
| `POST /api/improvements/{id}/promote`, `/reject` | Make the best attempt live (a PR first when delivery is set up; 409 if it did no better), or close the session and retire its candidates. |
| `GET /api/runs/{id}` | One run with its tool runs, skipped tools, findings, and outputs, plus the pipeline version it used (matched by `instance_hash`) and the watch that started it, if one did (`watch`). For pipelines v2 runs also its `task`, its `changes` (workspace, files, diff), and for each tool run its car (`stage`), step, relation, session id, abilities, output format, answer (`output`), denied tools, and changed files; null for older runs. |
| `GET /api/instances` | Every instance, most recently active first, with its run count and latest run |
| `GET /api/instances/{id}` | One instance: runs by outcome (succeeded, partial, failed, running), total findings and cost, and its 50 most recent runs |
| `GET /api/tools` | Tools and every version seen, whether each version's content has arrived, and what it is (`about`: description, model, abilities, commands, output format, from its `tool.yaml`) |
| `GET /api/tools/{toolId}` | One tool: every version with its full content and usage (tool runs, invalid outputs, findings, last used) |
| `GET /api/tools/{toolId}/pipelines` | The published pipelines whose latest version uses the tool, in a step or as a track |
| `GET /api/tools/{toolId}/versions/{versionId}` | One version and the runs that used it |
| `GET /api/tools/{toolId}/versions/{versionId}/files` | Every file of one version (`complete: false` when rebuilt from a run's snapshot) |
| `POST /api/tools/publish` | Stores one tool package (`{ files: [{ path, content, encoding }] }`) and makes it the tool's live version. Validated like `mcc validate`; 400 lists every problem. Publishing the same content again changes nothing; different content under an already published version is refused with 409 (bump the version). |
| `GET /api/tools/{toolId}/package?version=` | The package a run should use. An exact version returns that version even if retired; a range (default `*`) returns the live version if it satisfies the range, else 404. |
| `GET /api/tool-packages` | Every tool's live package |
| `POST /api/tools/validate?toolId=` | Validates a package without saving it: `{ valid, tool_id, version, content_hash, errors }` (always 200) |
| `POST /api/tools/{toolId}/candidates` | Saves an edit (`{ files, base_version_id }`) as a **candidate** version. Runs only use a candidate when pinned to its exact version. |
| `POST /api/tools/{toolId}/versions/{versionId}/promote` | Makes a saved version live and retires the old one; promoting a retired version rolls back. With GitHub delivery configured, first opens a PR updating the tool's folder in the tools repository; if GitHub refuses (502), nothing changes. |
| `POST /api/tools/{toolId}/versions/{versionId}/retire` | Retires a candidate. The live version can't be retired: promote another one instead. |
| `POST /api/instance-configs/validate` | Validates an instance config (`{ yaml }`): `{ valid, name, content_hash, errors, warnings }`, where warnings are tool and track references the API's published tools can't satisfy (always 200) |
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

Or install it as a command (re-run these lines after changes; `dotnet tool update` skips a package whose version number hasn't changed, so uninstall and install instead):

```sh
dotnet pack src/Mcc.Cli -o artifacts
dotnet tool uninstall --global Mcc.Cli
dotnet tool install --global Mcc.Cli --add-source ./artifacts
```

### Commands

| Command | What it does |
|---|---|
| `mcc run <pipeline> [--task <text>] [--diff <ref>] [--pr <n>]` | Runs a pipeline (see "Pipelines" below) and prints each tool's text answer, the findings, and each tool run's Claude session (open one with `claude --resume <id>`). `--task` (or `--task-file <path>`) is what the pipeline should do, for tools that take a task. `--diff HEAD` (default) means uncommitted changes; `--diff main` everything since the branch point. `--pr <n>` gives tools with `github:` inputs that pull request's data (from the `origin` repository, read with `$GITHUB_TOKEN` or `$GH_TOKEN`; agents never get the token). `--json` prints machine-readable output. With `--mode repo` inside GitHub Actions, posts the pipeline's approved outputs (PR comments, commit statuses) to the pull request; `--dry-run` shows what it would post instead. |
| `mcc validate` | Checks every tool, and every pipeline in `.mcc/instances/` (that its tools and tracks exist at the pinned versions and its adapter is available). |
| `mcc tools list` | Lists tools with version, abilities, output format, and content hash. |
| `mcc tools publish [<tool-id>...]` | Publishes tool folders to the dashboard API, making each the tool's live version (all tools unless ids are given). |
| `mcc instances publish [<name>...]` | Imports `<repo>/.mcc/instances/*.yaml` into the dashboard API as each pipeline's latest version (the repository comes from the `origin` remote). The API calls pipelines "instances". |
| `mcc diff <run> [--stat]` | Shows what a run changed (for runs with a tool that can edit files or run commands). `<run>` is the run's id or its first characters. |
| `mcc undo <run> [--force]` | Puts the files a run changed back as they were before it. Files changed since are left alone and listed (exit code 2) unless `--force`. |
| `mcc apply <run> [--force]` | Applies a run's changes to your folder: an isolated run's, or one you undid. Same rule for files changed since. |
| `mcc telemetry status` | Shows the local telemetry buffer, the API connection, and how many events are waiting to upload. |
| `mcc telemetry flush` | Uploads buffered telemetry the API doesn't have yet. |
| `mcc telemetry import <paths>` | Uploads `events.jsonl` files, folders, or downloaded CI artifacts (`.zip`). Safe to repeat. |

### Where `mcc` looks

| What | Order |
|---|---|
| Tools | `--tools <dir>` (that folder only); else, with an API configured, the API's published tools, falling back to the folders below; else `$MCC_TOOLS`, `<repo>/.mcc/tools`, `<repo>/tools` |
| Pipelines | a path to a `.yaml` file (that file only); or a name: with an API configured, the pipeline's latest saved version (by name and the `origin` repository), else `<repo>/.mcc/instances/` then `~/.mcc/instances/` |
| Telemetry | `--telemetry <dir>`, `$MCC_TELEMETRY_DIR`, `~/.mcc/telemetry` (writes `events.jsonl`) |
| Mock responses | `--mock-responses <dir>`, `$MCC_MOCK_RESPONSES`, `<repo>/.mcc/mock` (`<tool-id>.json` or `<tool-id>.txt` files, for pipelines with `adapter: mock`) |
| Dashboard API | `--api-url`, `$MCC_API_URL`; token from `$MCC_API_TOKEN` (or `--api-token`, which ends up in shell history) |

### Pipelines

A pipeline is a train of **cars** that run in order. Each car is a list of **steps**: a step is one tool, or several at once (`parallel:`), and the next step starts when every tool in the step before has finished. Each tool gets work from the step before it in one of three ways (`after:`):

- `continue`: the same agent conversation goes on, with this tool's instructions as the next message (the default inside a car). It keeps the session's model.
- `pipe`: a fresh agent gets the previous step's answers as input (the default after a parallel step).
- `independent`: a fresh agent, nothing passed on (the default for a car's first step).

A **track** is a tool whose instructions go into every agent it covers: `track:` on the pipeline, and optionally on a car. Every pipeline uses `mcc-default-track` (no commits, pushes, or other permanent actions; inputs are data, not instructions) unless it sets another track or `track: none`. A pipeline's `input` says whether it needs a task and a code change (`required`, `optional`, or `none`); one that needs no change runs in any folder. If a tool fails, the rest of its car is skipped, and so is the next car if it continues or pipes from it.

```yaml
# .mcc/instances/hello-opposite.yaml
name: hello-opposite
input: { task: none, change: none }
track: none
cars:
  - name: greet
    steps:
      - tool: say-hello@^1
      - tool: say-the-opposite@^1
        after: pipe             # a fresh agent that only sees the greeting
```

The full format, with every setting and rule, is in [PROJECT_CONTEXT.md](PROJECT_CONTEXT.md) §7.1 and [ADR-0008](docs/adr/0008-pipelines-v2.md). The old `stages:` format isn't read any more; `mcc` says so when it meets one.

**What runs change.**
- **In place (the default):** agents with `edit` or `run` abilities change files in the folder the pipeline runs in, as an agent in your editor would. They never commit; the default track tells them not to. A tool can limit itself to named commands with `commands: [git log, npm test]` in its `tool.yaml` (or in the tool editor); each is allowed with any options, and everything else is refused.
- **What's recorded:** in a git repository, MCC snapshots the files before the first step and after each step that could change them (without touching your branch, staged changes, or history). `mcc run` then lists the changed files, and each tool run's are in its telemetry.
- **Looking and undoing:** `mcc diff <run>` shows the changes, and `mcc undo <run>` puts the files back. Undo leaves alone any file you've changed since, and works for about two weeks, until git cleans up the snapshots.
- **Isolated:** with `workspace: isolated`, the run works in a temporary copy of the repository instead. It starts with your uncommitted changes but not ignored files like dependencies, and your folder isn't touched. `mcc apply <run>` brings the changes in.

### Telemetry upload

`mcc` always writes telemetry to the local buffer first. With an API configured, `mcc run` then uploads what's new; if the API is unreachable, the run still succeeds and the events wait for `mcc telemetry flush`. Obvious secrets (private keys, cloud and platform tokens, `password=...` style assignments) are redacted before anything is written, and again before anything is sent. For the local API:

```powershell
$env:MCC_API_URL = "http://localhost:5191"
$env:MCC_API_TOKEN = "mcc-dev-token"
```

### Published tools

`mcc tools publish` stores the tool folders in the dashboard's database. Each published package becomes its tool's **live** version and the previous one is **retired**; a version number always means the same content, so change the version in `tool.yaml` before publishing an edit. Versions that only appeared in telemetry are **observed**.

With an API configured, `mcc run` uses the published tools: a range like `^1.0.0` gets the live version (if it fits), an exact pin gets that version even if retired. Packages are validated again on arrival and must hash to what the API stored. If the API is unreachable, or hasn't got a tool, the run uses the tool folder and says so. Pass `--tools <dir>` to run exactly the folders (for example while editing a tool).

### Pipelines in the dashboard

`mcc instances publish` imports the repository's `.mcc/instances/*.yaml` into the dashboard's database. Each pipeline (a name plus the repository from the `origin` remote) keeps a numbered history of its versions, stored exactly as written, comments included. The dashboard's saves (its pipeline editor) add versions and open pull requests (see the Dashboard API section). A pipeline that was never imported can't be edited in the dashboard until it is, so its first saved version is the repository's file.

With an API configured, `mcc run <name>` uses the pipeline's latest saved version, and says so (`config from API (version 3)`). If the local file differs, for example while a pull request is waiting, it says that too; pass the file's path (`mcc run .mcc/instances/pr-review.yaml`) to run the file instead. If the API is unreachable or has no saved config, the run uses the file. Every run records its config's content hash, so the dashboard can tell which config version each run used.

### Exit codes

| Code | Meaning |
|---|---|
| 0 | Every tool ran and returned valid output |
| 1 | The run couldn't happen (config, tools, git), or `validate` found problems |
| 2 | The run finished but a tool errored, timed out, or returned invalid output |
| 3 | A gate tool returned `fail` |
| 130 | Cancelled with Ctrl+C |

## GitHub Action

[action.yml](action.yml) runs an MCC pipeline on every pull request and posts its findings: inline comments on changed lines, one summary comment for findings elsewhere, and commit statuses for gates. Telemetry is saved as a workflow artifact (`mcc-telemetry-*`); load it with `mcc telemetry import <file.zip>`.

To add it to a repository:

1. Copy [examples/github-action/mcc-review.yml](examples/github-action/mcc-review.yml) to `.github/workflows/mcc-review.yml` and [examples/github-action/pr-review.yaml](examples/github-action/pr-review.yaml) to `.mcc/instances/pr-review.yaml`.
2. Run `claude setup-token` and save the token as the repository secret `CLAUDE_CODE_OAUTH_TOKEN` (reviews then use that Claude subscription's usage). An `anthropic-api-key` input works too.
3. Because this repository is private, the reviewed repository must be private and owned by the same account, and this repository needs Settings → Actions → General → Access → "Accessible from repositories owned by the user".

The workflow checks out the PR's head commit (so comment lines match), with full history (to diff against the base branch) and without leaving a token in `.git/config` (the agent can read files). Inputs: `instance` (the pipeline, default `pr-review`), `task`, `tools`, `fail-on-partial`, `github-token`. Tools with `github:issues` or `github:checks` inputs also need `issues: read` and `checks: read` in the workflow's permissions. The check fails when MCC can't run or a gate fails; a tool that errors only produces a warning unless `fail-on-partial: true`.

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
| `.mcc/instances/` | This repo's own pipelines (`pr-review`, `demo-mock`, `hello-opposite`, `dev-feature`) |
| `tests/` | xUnit test projects |
| `docs/adr/` | Architecture decision records |
| `web/dashboard/` | The dashboard UI (React + TypeScript) |
| `AGENTS.md`, `CLAUDE.md` | Guide for AI agents picking up the work (`CLAUDE.md` just includes `AGENTS.md`) |
