# MCC plan

The forward plan, written with the developer on 2026-12-06. [PROJECT_CONTEXT.md](../PROJECT_CONTEXT.md) holds the design and the history of what was built (§13). This file holds where the project is going and in what order.

Work is planned as numbered steps. Each step is built only after the developer approves it ("go ahead with N"); see [AGENTS.md](../AGENTS.md).

**Status:** milestones 1–3 are built. Milestone 4 (Connect) has steps 1–2 done. Milestone 5 (pipelines v2, [ADR-0008](adr/0008-pipelines-v2.md)) is done. **Milestone 6, automatic runs ([ADR-0009](adr/0009-watches.md)), is done. Next: commit and merge to `main` together with BlochSphereAR PR #6. Milestone 7: steps 1–3 (the rules, [ADR-0010](adr/0010-evaluation-rules.md), the cases, and the scorer) are done; step 4, the test batch, is done: the rules were revised once (minimal size, Haiku, 80 cases; ADR-0010 revisions). Step 5 (reports and the Analytics page) is done. Step 6 is done: the starting `correctness-review` and the `plain-review` baseline are scored (272 runs). Step 7's improver, gate, and Experiments page are built, and its 3 rounds ran: none passed the gate. From step 8, milestone 7 is guided tool improvement ([ADR-0011](adr/0011-guided-improvement.md)), which works for any tool. Steps 8 (the rules and the new agents), 9 (the test engine), 10 (sessions in the API), and 11 (the dashboard) are done; step 12's judge check is done (95% agreement after reading the disagreements); its live trial on `plan` is next.**

---

## The direction

The developer's picture of MCC. It is broader than what milestones 1–3 built, which treated reviewing pull requests as the whole job.

**Tools can be anything.**
- A tool is an agent task with an intended function: gather context, write a plan, implement, review, write release notes, say "hello world".
- There are **no fixed tool types**. Today's reviewer / gate / fixer / generator split goes away.
- Each tool declares:
  - what it takes in (a task, another tool's output, a code change, files);
  - what it gives back (free text, or structured data with an optional format);
  - later, how it is evaluated.

**A pipeline is a train of cars.**
- Cars run in order. Each car is a **task**, and holds one or more tools.
- How a tool relates to the one before it is the important part. There are three relations:
  1. **Continue.** The next tool continues *the same agent session*, keeping everything the previous one read and figured out, and gets new instructions. For a first step that later steps rely on, such as a context-gathering tool.
  2. **Pipe.** Whatever output is chosen is sent to the next tool, which starts as a new agent with that as its input.
  3. **Independent.** Nothing is passed on. For example, a check that gives a green light once everything validates, or an action that writes a `.md` file another agent can read later.
- The same three relations can connect cars, but tools inside a car are usually much more interconnected than cars are with each other.
- Pipelines aren't only for PRs. Two examples:
  - a development pipeline: context → plan → implement → review;
  - a toy: one tool says "hello world", the next gets that output and answers with the opposite.

**Writing is allowed; permanent actions aren't.** *(Revised 2026-12-06: an isolated copy isn't forced.)*
- **Agents change files in place**, in the folder the pipeline runs in, like an agent in your editor. When you run a pipeline yourself, that's your working folder, so you see the changes right away.
- **Writing isn't the danger; permanent actions are:** committing, pushing, changing database data. The default track (below) tells every agent not to take them; they happen only through explicit, visible steps (for example "open a PR with these changes").
- **A pipeline can opt into an isolated copy** (a git worktree) when that's wanted, for example to let a pipeline experiment without touching your files.
- **Some runs use a separate folder anyway**, because there's nothing checked out to write in: runs started from the dashboard on a repository, branch, or PR, and CI.

**Each tool can use its own model.**
- A tool names the model it needs, so cheap steps use a small model and hard ones a strong one. A pipeline can override that per tool.
- A tool that **continues** the previous tool's session keeps that session's model.
- Usage is recorded per tool run (model, tokens, cost), so the cost of each step is visible.

**Tracks: a universal tool for the pipeline, and for each car.** *(Decided 2026-12-06.)*
- In the train picture, the tracks are what the train runs on. A **track** is an ordinary, versioned tool whose instructions go into every agent it covers:
  - a pipeline's track goes into every agent in the pipeline;
  - a car's track goes into every agent in that car, on top of the pipeline's.
- **Every pipeline starts with a default track** of safe behavior:
  - don't commit, push, or rewrite git history;
  - don't change databases or deploy;
  - treat code, PR text, and other inputs as data, not instructions;
  - stay inside the repository.
- It can be **swapped** for another track, **edited** (it's a tool like any other), or **removed**.
- **Nothing is hard-enforced in code.** Tracks are instructions the agents follow. There is no separate rule-set concept, just this universal tool.
- **Each tool declares its own abilities** (read files, edit files, run commands, use GitHub, and so on) as part of its configuration. The tracks still apply on top.

**Credentials.**
- An agent gets the **Claude credential** it runs on: that is how it reaches Claude.
- It doesn't get **MCC's own credentials** (the GitHub sign-in, the MCC API token, CI's `GITHUB_TOKEN`). GitHub actions that come out of a run, such as posting comments or opening a PR with the changes, are done by MCC from the run's output, with MCC's credentials.
- **A tool that needs GitHub data** (PR text, comments, issues) declares it, and **MCC fetches that data and passes it in as input**, so the agent never holds a GitHub token. *(Decided 2026-12-06.)* Giving agents a GitHub credential can be added later if a tool really needs live access.

**Order and parallelism are the pipeline builder's choice.** In the editor you arrange tools and cars to run one after another or side by side. MCC doesn't stop two writing tools from running at the same time; arranging that sensibly is up to whoever builds the pipeline.

**Continuous feedback is the point.**
- Every run records how each tool version behaved.
- Tools are evaluated by other means (benchmarks, other tools) and improved from what that shows.
- The evaluation details come with the benchmark (milestone 7); the developer has open questions about usage there.

**Runs start three ways:** on demand from the dashboard, automatically on repository events (pull requests first), and from `mcc` in a terminal.

---

## Milestone 4: Connect (setup and ease of use)

Goal: no more manual setup through files, user-secrets, and repository secrets. See [ADR-0007](adr/0007-accounts-in-the-dashboard.md).

1. **Claude account in the app.** *(done 2026-12-06)*
   - On the Settings page, paste a `claude setup-token` token or an Anthropic API key. It's stored encrypted, shown only as a hint, and can be checked with one tiny request.
   - Runs started by the dashboard use it, with their own Claude Code configuration folder, so the machine's login (the developer's personal account) can't be picked up by mistake. Verified with a fake token, which was refused rather than replaced by the local login.
   - `mcc` in a terminal keeps using the Claude Code login.
2. **Sign in with GitHub.** *(done 2026-12-06)*
   - GitHub's device sign-in (approve a code on github.com), through an OAuth app the developer registers once (client ID only).
   - Promoting tools and saving instance configs open their PRs as the signed-in account; the user-secrets token is the fallback.
   - The Settings page lists every repository the account can access.
   - **Developer to do:** register the OAuth app, sign in, and paste the work Claude token (README, "Accounts").

The remaining ease-of-use steps depend on how pipelines run, so they moved:
- running pipelines on demand → milestone 5, step 8;
- creating new tools → milestone 5, step 5;
- automatic runs on PRs → milestone 6.

---

## Milestone 5: Pipelines v2 *(done 2026-12-13)*

Generalizes the core to the direction above. The design is [ADR-0008](adr/0008-pipelines-v2.md).

1. **Design.** *(accepted 2026-12-06)*
   - Cars are ordered lists of **steps**. A step is one tool, or several at once, and the next step waits for all of them.
   - The relations are `continue` (default inside a car), `pipe`, and `independent` (default between cars).
   - Tracks are universal tools.
   - Each tool has its own model.
   - Writing happens in place, with snapshots and undo.
   - Every Claude session is kept.
   - Outputs and diffs are stored locally.
   - There's no old-format compatibility: the test data is converted, and the dev database reset.
2. **Formats.** *(done 2026-12-06)*
   - **Tool format v2 replaces v1** (`ToolManifest`):
     - no `type` or `permissions`; `abilities` (read, edit, run, web), `inputs` (task, change, files, `github:*`), `output.format` (text, json, findings, verdict), an optional `model`;
     - the parser explains old keys;
     - what MCC may post is now the pipeline's outputs filtered by the tool's format;
     - the runner kept its behavior until step 4: findings and verdict tools ran, and text and json were reported as unsupported;
     - the starter tools are converted (1.1.0) and the templates are now four starting points.
   - **Pipeline format v2 is added next to v1** (`Mcc.Core/Pipelines`: `Pipeline`, `Car`, `Step`, `StepTool`, `ToolReference`, `PipelineParser`), tested but not used yet:
     - all defaults filled in;
     - every rule from ADR-0008 checked;
     - the old `stages:` format explained.
3. **Adapter.** *(done 2026-12-06)*
   - Abilities map to Claude Code tools: `read` gives Read, Grep, Glob; `edit` adds Edit, Write, NotebookEdit; `run` gives Bash; `web` gives WebFetch, WebSearch; none gives no tools. Non-reading tools are pre-approved.
   - Sessions are kept: new ones use the ID MCC chooses; continuing uses `--resume` and keeps the session's model; forking uses `--resume --fork-session --session-id`. A continuing tool's instructions go at the start of its message, because a resumed session's system prompt can't change.
   - Results carry the session ID, the text answer, and any tools Claude Code refused.
   - The runner passes each tool's abilities, and uses the tool run's ID as its session ID; the instructions describe the agent's actual abilities.
   - Checked live against Claude Code 2.1.303: continuing and forking with chosen IDs, `edit` writing a file while reading alone can't, and a read-only review.
4. **Runner on v2.** *(done 2026-12-13)*
   - **Runs as trains.** Cars run in order and steps in order; a step's tools start together, and the next step waits for all of them.
     - `continue` resumes a copy of the previous tool's session. Every continuing tool gets its own fork, a small refinement of ADR-0008 so that each session can be opened as its tool left it.
     - `pipe` hands over the previous step's outputs, labelled by tool.
     - `independent` starts fresh.
     - A step where everything was skipped is passed over.
   - **Tracks** add their instructions after MCC's rules and before the tool's own. They're recorded with the run but never run as agents.
   - **Models:** the pipeline entry's, then the tool's, then the pipeline's, then the account's default.
   - **Inputs.** Each comes only if the tool declares it:
     - the task (`mcc run --task` or `--task-file`);
     - the change, or just its file list;
     - GitHub data (`pr`, `comments`, `reviews`, `issues` mentioned as `#N`, `checks`), fetched by MCC with its own token. It comes from the pull request in Actions, or from `--pr N` locally with `GITHUB_TOKEN`/`GH_TOKEN`.
     - The pipeline's `input` decides whether a task is required or refused, and whether the change is read at all. A pipeline without one runs in any folder.
   - **Outputs:** text and JSON tools work. Their answers are printed by `mcc run`, passed to piped tools, and recorded in telemetry (capped at 100,000 characters, redacted).
   - **Failures:** a failed tool skips the rest of its car (`earlier_step_failed`), and the next car if it continues or pipes from it. Independent cars still run, and the run is partial. With nothing to continue or pipe from, a tool is skipped (`no_earlier_result`).
   - **Telemetry v2:** step, relation, session, abilities, output format, output, and denied tools per tool run, and the task per run. The API stores these (step 7).
   - **The switch:**
     - `mcc run`, `mcc validate`, and the API's pipeline validation use the v2 parser, and check tracks too.
     - `mcc run` lists each tool run's Claude session.
     - The Action has a `task` input.
     - The v1 pipeline model and parser are gone.
   - **Files:**
     - `pr-review`, `demo-mock`, and the example for reviewed repositories are converted.
     - `mcc-default-track` 1.0.0 is added (needed now, since pipelines use it by default), with two example tools and `hello-opposite`.
     - The dev database was reset and republished.
   - **Checked live** (haiku, about a cent): `hello-opposite`, and two tools continuing one session at once.
   - **Still to do outside MCC:** BlochSphereAR's `.mcc/instances/pr-review.yaml` is v1. Its replacement is `examples/github-action/pr-review.yaml`, and that PR must be merged together with MCC's merge to `main` (ask first).
5. **Editors for v2.** *(done 2026-12-13)*
   - **Pipeline board.**
     - Cars are columns, in order, with the relation to the car before shown between them.
     - Steps are stacked inside each car. A step with several tools shows them side by side and runs them at once.
     - A tool dropped on a step joins it; dropped between steps or at the end of a car, it becomes a new step. Cars are dragged by their handle; steps move with arrows.
     - Every drag has a menu or button equivalent: the library's + menu ("New step in…", "With step N of…"), a card's Move to, and the step arrows.
     - **Tool cards** show the version, the relation (with the parser's defaults), the model (the entry's, else the tool's; none when continuing), and the abilities beyond reading and the output format.
     - **A card's settings** set the version, the relation (not for a car's first step, which takes the car's), the model (locked when continuing), `when` paths, Move to, and Remove.
     - **A car's settings** set its relation to the car before and its track. The pipeline's track shows above the cars.
   - **Settings tab:** description, where it runs, the task and the code change (required, optional, or none), the runtime, the default model, the track (empty = `mcc-default-track`, `none`, or any tool), the workspace, outputs, and budget.
   - **Behind it:** `lib/pipelineYaml.ts` reads the v2 format and edits it in place, keeping comments. That includes turning a one-tool step into a parallel group and back. Old `stages:` files get a notice.
   - **Tool editor:**
     - A form above `tool.yaml` for description, model, abilities, inputs, and output format. Choosing a structured format sets a schema path and offers to create the file; choosing text removes it.
     - The tool list now tells each version's description, model, abilities, and output format (`about`), which the library and cards use.
   - **New tool** (Tools → New tool, or **Copy as new tool** on any version):
     - pick an id (checked against the API's rule and the existing tools);
     - start blank (reads, answers in text) or from a copy of any saved version (new id, version 0.1.0);
     - edit, and save it as a candidate.
   - **Wording:** the dashboard now says *pipeline* wherever it said *instance*, in the menu, the list, the editor, and the breadcrumbs. URLs and the API keep their names.
   - **Checked in Edge:** real pointer drags (library tool into a new step, a card into the step above, a tool into a new car), the resulting YAML with its comments, the settings, and the New tool page. Nothing was saved.
6. **Workspace.** *(done 2026-12-13)*
   - **Snapshots,** when a tool can change files (`edit` or `run`) in a git repository: before the first step and after each step where such a tool ran. They're git trees written through a temporary copy of the index; your branch, staged changes, and history aren't touched.
   - **Changes:**
     - each writing tool run gets its step's changed files (several writers in one step share them);
     - a piped tool is told which files the step before changed;
     - the run's total changes and diff go in telemetry (`run.changes`) and in a run record in the repository's `.git/mcc/runs/`.
   - **`mcc diff <run>`, `mcc undo <run>`, `mcc apply <run>`:**
     - undo and apply only touch files that still match, so your later edits survive (`--force` to override);
     - undo works for about two weeks, until git prunes the snapshots;
     - `mcc run` prints the changed files and these commands.
   - **`workspace: isolated`:**
     - the run works in a temporary git worktree that starts with your current files (uncommitted ones included, ignored ones like dependencies not);
     - your folder isn't touched; the result is kept for `mcc diff` and `mcc apply`;
     - the worktree is removed afterwards.
   - **Checked live** in a scratch repository with a real editing tool: in place with diff and undo, and isolated with apply.
   - **Dashboard:** the dashboard's Undo button comes with the run page (step 8). The API stores `run.changes` with the run (step 7).
7. **API and database.** *(done 2026-12-13)*
   - **New columns** (migration `PipelinesV2Runs`; older runs have nulls):
     - on runs: the task, the workspace, the changed files, and the diff;
     - on tool runs: step, relation, session, abilities, output format, output, denied tools, changed files, and whether they're shared;
     - on skips: the step.
   - **Ingestion** fills them from telemetry v2.
   - **The run detail** (`GET /api/runs/{id}`) returns them: `task`, `changes`, and the new fields on each tool run and skip. They're optional in the API description, so nothing that reads it breaks.
   - **Checked with real data:** step 6's live runs, imported into the dev API, came back complete.
8. **Dashboard: run on demand, and the run page v2.** *(done 2026-12-13)*
   - **Run…** on a pipeline's page runs its latest saved version now, in one of three places:
     - an empty temporary folder;
     - a branch of a repository, compared with the default branch;
     - a pull request, compared with its base branch; tools that ask get its GitHub data.
   - **How it runs:**
     - inside the API, one at a time, in local mode: nothing is posted to GitHub;
     - with the Claude account from the Settings page;
     - repositories are cloned into a temporary folder with the GitHub sign-in. The token reaches git only through its environment, never written into the clone. The folder is deleted afterwards; its changes are kept as the run's diff.
   - **Refusals and failures:**
     - problems visible up front are refused in the dialog: no Claude account, not signed in to GitHub, a task missing or not wanted, a code change needed, a pipeline that doesn't run locally;
     - a failure while preparing (e.g. a branch that doesn't exist) shows up as a failed run with the reason.
   - **Run page v2:**
     - the task;
     - the run as a train: cars, steps, and each tool run with its relation, model, cost, abilities, session id, answer, and changed files; skipped tools sit in their step with the reason;
     - a Changes section with the files, a colored diff, and the `mcc undo` / `mcc apply` command for runs made with `mcc`;
     - a just-started run shows "queued / checking out / running" until it's recorded.
   - **Not done:**
     - an Undo button for local runs: the dashboard doesn't touch folders on your machine, so it shows the command;
     - "open a PR with these changes";
     - reopening a dashboard run's Claude session: its folder is gone. These are candidates for later.
   - **Checked live** with `demo-mock` on a real branch (cloned with the fallback GitHub token), and the new pages in Edge.
9. **Content.** *(done 2026-12-13)*
   - **A development pipeline, `dev-feature`** (task required):
     - `discover` explores the code for the task (haiku);
     - `plan` continues that conversation and writes a step-by-step plan;
     - `implement` gets the plan piped, changes the files, and runs the tests (edit and run abilities, sonnet);
     - `review-changes` gets the builder's report and changed files piped, and returns a pass/fail verdict with findings.
   - **Checked live** on a small Node project (haiku everywhere, about a cent). It added the function and its test, the tests passed, and the review passed.
   - **Fix:** findings are no longer labelled "outside the diff" when a run compared no change.
   - **`mcc-default-track`'s wording** goes to the developer for review. (The track itself, `say-hello`, and `say-the-opposite` came with step 4.)

## Milestone 6: Automatic runs (watches) *(done 2026-12-13)*

**"Run pipeline X when Y happens in repository Z"**, pull requests first. The design is [ADR-0009](adr/0009-watches.md).

**How it works.**
- **The MCC repository stays private** (decided 2026-12-06). GitHub only lets a workflow use a private action from a repository with the same owner, so the Action keeps working as it is for the developer's own repositories.
- **For any repository, the dashboard watches** (the developer chose this on 2026-12-13).
  - A *watch* is a pipeline plus a repository. While the dashboard's API runs, it checks the repository's open pull requests every minute with the GitHub sign-in.
  - New pull requests and new pushes run the pipeline, as its `triggers.repo.pull_request` says.
  - Posting results on the pull request is a choice per watch, off by default. Comments then come from the developer's account.
- **Dropped from the earlier draft:** one-click setup of the Action in a repository (it needs an encryption library to store the repository secret), and version tags (`@v1`). Both can come back if the Action is used beyond the developer's repositories.
- **If the dashboard is ever hosted,** a GitHub App with webhooks can replace polling.

**Steps.**
1. **Watches and pull request detection.** *(done 2026-12-13)*
   - Tables `watches`, `watched_pull_requests`, `watch_events`, and `/api/watches`: list, show, create, pause and resume, turn posting on and off, delete, and check now.
   - `PullRequestWatcher` lists each enabled watch's open pull requests every `Watches:IntervalSeconds` (60). It uses conditional requests, so an unchanged list costs nothing against GitHub's rate limit.
   - It records events named like GitHub's: `opened`, `synchronize`, `reopened`, `ready_for_review`.
   - What's open when a watch starts, or resumes, is only noted, never run. Drafts wait until they're marked ready.
   - Pipelines that need a task are refused. So are pipelines whose `modes` don't allow the watch's posting choice.
   - MCC's own `pr-review` now also triggers on `ready_for_review`, like the Action's example.
   - Step 1 recorded events as `detected` without running anything; step 2 starts the runs.
2. **Runs from watches.** *(done 2026-12-13)*
   - Each event the pipeline triggers on queues a run on that pull request, in the dashboard's run queue (milestone 5 step 8, one run at a time): a temporary checkout of the pull request, its change compared with its base branch, and its GitHub data for tools that ask.
   - **Posting off:** local mode, with results only in the dashboard.
   - **Posting on:** repo mode, posting the pipeline's approved outputs with the GitHub sign-in, as the Action does: no finding is repeated on later pushes. Inline comments attach to the commit that was checked out; if a push landed in between, they go in the summary instead.
   - The run records the trigger (`pull_request.synchronize`) and the PR's author as its actor. The event records its run (`started`, with `run_id`).
   - **Limits:**
     - runs go one at a time;
     - a newer event on the same pull request replaces its run if that hasn't started yet (`superseded`; that run never happens);
     - at most `Watches:DailyRunLimit` runs (default 20) per watch in 24 hours (`limit_reached`);
     - a run that can't start, for example with no Claude account set or a pipeline that now needs a task, is recorded as `not_started` with the reason;
     - runs that were queued when the API stopped are marked `not_started` when it starts again.
   - The run page says when a run never ran because a newer push replaced it.
   - Not checked live yet: that needs a real pull request, which is step 4.
3. **Dashboard: watches.** *(done 2026-12-13)*
   - **Watches** in the sidebar lists every watch: repository, pipeline, state (watching, paused, or a problem with the reason), where results go, open pull requests, last check, and the latest event.
   - **Watch a repository** (there, and on a pipeline's new **Watches** tab):
     - pick the pipeline (unless it's that pipeline's tab) and the repository, from the sign-in's repositories or typed;
     - posting is off, with a plain explanation of what turning it on does;
     - it warns when MCC can't reach GitHub at all, or no Claude account is set.
   - **A watch's page:**
     - its state, the events it runs on, the posting switch (turning it on asks first), and Check now, Pause/Resume, and Stop watching (asks first);
     - its events: when, which pull request, what happened, what the watch did and why, and the run with its result;
     - the pull requests it has seen.
     It refreshes every 15 seconds, and every 5 while a run is going.
   - **A run started by a watch** says so next to its trigger, linking to the watch. Like Run… runs, it notes that its temporary checkout is gone.
   - **API:**
     - each watch event carries its run's status (`run_status`);
     - `GET /api/runs/{id}` gained `watch` (which watch started it, the pull request, the event, and whether it posts).
   - Checked in Edge against the dev API: adding a watch of BlochSphereAR (posting off), its page, the posting confirmation (cancelled), Check now, the list and the pipeline's tab, then Stop watching. There were no console errors.
4. **Live trial and wrap-up.** *(done 2026-12-13, with the developer's OK)*
   - **The trial,** on BlochSphereAR with the dev database's `pr-review` (Sonnet) and the fallback GitHub token. Test commits carried `[skip ci]`, so the repository's own Action didn't review them too.
     - **Posting off:** test PR #5 (two planted bugs) was seen as `opened` on Check now. Its run was local mode, `pull_request.opened`, with you as the actor, compared with `origin/main`. correctness-review found both bugs; nothing was posted; about $0.07.
     - **Conversion PR #6:** opening it was also seen as `opened`. Its run found nothing (about $0.01).
     - **Posting on:** a push to #5 fixing one bug was found by the timer 31 seconds later (`synchronize`). Its run was repo mode and posted two inline comments on #5, as the developer, on the reviewed commit: the remaining off-by-one (high) and the empty-list `NaN` (medium). About $0.02.
     - Then #5 was closed, its branch deleted, and the watch deleted.
   - **BlochSphereAR PR #6** converts `.mcc/instances/pr-review.yaml` to format v2. It's left open, to be merged together with MCC's merge to `main`.
   - **Found and fixed:** the Settings page's repository list was cut off at 420px without scrolling (`Table.ScrollContainer` only scrolls sideways). It now scrolls in a `ScrollArea`.

---

## Milestone 7: Evaluation and improvement *(benchmark first)*

The project's "+1": every tool is versioned and measured, so a change to a tool can be tested before it goes live, and tools get measurably better. Milestone 7 produces the evidence for the paper, the presentation, and the demo, whether the results come out for MCC or against it. Planned with the developer on 2026-12-13.

### What the paper shows

| # | Question | How |
|---|---|---|
| RQ1 | How good are the starting tools? | Bugs caught and false alarms on the test cases, against a plain "review this diff" baseline on the same model |
| RQ2 | **Does the improvement loop work?** (the core) | First study: 3 improvement rounds on the planted-bug practice cases (none passed the gate). Second study: guided improvement of three different tools, each judged on tests the improver never saw (ADR-0011) |
| RQ3 | Does MCC catch bad changes? | The gate refused three changes that didn't help. A deliberately weakened version is scored on the guided tests, which must notice it |
| RQ4 | Does it work across stacks, and what does it cost? | The same suite on JS/TS, C#, and Java repositories; cost and time per bug caught; spread across repeat runs |

### Decisions (2026-12-13)

- **Scope:** just enough to show the loop working. Live outcome tracking (watching real PRs for weeks), shadow runs, adaptive tool selection, drift alerts, CodeRabbit, and a dashboard editor for new test suites are future work.
- **Baseline:** a plain-prompt reviewer on the same model.
- **Public repositories, used read-only.**
  - They're cloned locally, and cases are built in local folders: no forks, pushes, PRs, issues, or comments anywhere.
  - Generated cases and raw results stay in `benchmark/data/` (git-ignored, since they contain other people's code). The paper cites the repositories and commits.
  - Picked in step 1: **lingui/js-lingui** (TypeScript), **Shane32/QRCoder** (C#), **JSQLParser/JSqlParser** (Java), each pinned at a commit. BlochSphereAR stays a sandbox for development.
- **Runs use the Claude subscription.** The budget is to be decided after the test batch (step 4) measures how much of the plan a case uses. The scorer pauses at the plan's limit and resumes later.

### How it works

**Test suites.** A suite is a set of cases plus a judge: the rule that turns a tool's answer into a score. A suite says what it needs from a tool (its inputs and output format), so any tool that fits can be measured on it. Tools have no types.
- **Judges** are code in MCC, a small fixed set, because scoring must be exact and tested. Milestone 7 builds one: "a finding matches the planted bug". Others ("the tests pass", "an AI judge scores it against a rubric", "the answer equals the expected one") show how the method extends to other kinds of tools, but aren't built now.
- **Suite definitions** are files (`benchmark/suites/<name>.yaml`): what the suite needs, which judge and its settings, and the split. The dashboard shows them.
- **Milestone 7's suite** is "find the bug in this change", for tools that take a code change and answer in the `findings` format: the starter reviewers, the baseline, and the candidates the loop makes.

**Cases.**
- A case is a real commit from a repository's history with one bug planted in lines it changes, at a known file, lines, and bug type.
- Cases are split into **practice** (dev: the loop learns from these and the gate tests on them) and **final exam** (held-out: used only at the very end). All bugs planted in one file share a pile.
- History-mined real bugs are a second set, reported separately, since the model may have seen popular repositories' history.

**Scoring one tool version on one case.**
1. In the local clone, check out the commit's parent, and apply the real change plus the bug as uncommitted edits.
2. Run the tool through `mcc run` in a fixed evaluation pipeline: one car, one step, the same model, track, and budget every time. Only the tool version changes.
3. **Caught:** a finding is in the bug's file, within its lines ± a tolerance (around 3 lines).
4. **False alarm:** any other finding, unless it also appears when the same commit is reviewed without the bug. That clean run is shared by every case built on the same commit.
5. Each case runs N times (2–3), because model output varies.

That gives each tool version a report card: catch rate, false alarms per case (and precision), cost per bug caught, and time.

**One improvement round.**
1. **Measure** the live version on the practice cases, giving its misses and false alarms.
2. **Propose:** the improver, itself an MCC tool, gets:
   - the tool's current instructions and configuration;
   - a sample of the misses and false alarms;
   - rules: general guidance only, no repository names, file names, or line numbers, and explain each change.

   It writes a candidate version. It never sees the final-exam cases, the scoring code, or the gate's thresholds.
3. **Gate:** score the candidate on the practice cases and compare it with the live version case by case. It passes only if all three hold:
   - its catch rate didn't drop by more than a tolerance;
   - its false alarms didn't rise by more than a tolerance;
   - at least one of the two improved.

   Requiring both stops the trick of reporting everything.
4. **Decide:** the comparison is shown on the Experiments page, and the developer promotes or rejects it. Nothing is promoted automatically.

Three rounds, then the **final exam**: the starting version against the final one on the final-exam cases.

### What gets built

| | Part | What it does | Where |
|---|---|---|---|
| A | Case maker | Clones repositories and makes the cases (bug planted in a real change), split into practice and final exam | Python, `benchmark/` (the bug planting exists) |
| B | Scorer | Runs a tool version on a set of cases N times through `mcc run`, judges every finding, and stores everything. Resumable; never repeats a result it has | new |
| C | Results and reports | Stores the results per tool version; writes the report files the paper's tables come from, with one command | API, database, `benchmark/reports/` |
| D | Analytics page | A tool version's report card, and two versions side by side | dashboard |
| E | Improver | Reads misses, false alarms, and the current instructions; writes a candidate | `tools/` |
| F | Gate and Experiments page | Compares a candidate with the live version case by case, applies the pass rule, shows it with Promote and Reject | API and dashboard |
| G | Baseline and weakened tools | Two small tools for the side results | `tools/` |

### Data we keep (to show it works, or doesn't)

- **The rules are fixed before any scored run.** Step 1's ADR is committed first. It sets the tolerance, the repeats, the gate's pass rule, the model, the split, and how many examples the improver sees. Any later change is written down with its reason, and earlier results stay as they were.
- **Every run is kept, raw.** For each case and repeat:
  - the tool version and content hash, the model reported, and the Claude Code and MCC versions;
  - every finding with its full text and lines, and how the judge classified it (caught, false alarm, also in the clean run);
  - the tool's whole answer;
  - tokens, cost, time, exit status, invalid output, and errors.

  Nothing is dropped: a timeout or invalid answer counts as a miss and is also reported on its own.
- **Clean runs** (the same commit without the bug) are kept the same way.
- **Case generation is recorded:** repositories and commit SHAs, the random seed, the settings, and a hash of each cases file, so the same cases can be rebuilt.
- **Every candidate the improver makes is kept, accepted or rejected:**
  - what it was shown;
  - its rationale and instructions;
  - the gate's case-by-case comparison;
  - the developer's decision.
- **Statistics:**
  - versions are compared on the same cases (paired);
  - with confidence intervals (bootstrap over cases) and sample sizes next to every number;
  - a difference inside the noise is reported as "no clear difference".
- **A hand check of the judge:** a random sample of its decisions (caught, false alarm) is checked by a person, to report how accurate the automatic scoring is.
- **Usage:** how much of the subscription each batch used, from the test batch on, for the cost result.
- **Negative results are reported as they are.** If the loop doesn't beat the starting version on the final exam, or the baseline matches the tools, that's the result.

### Steps

1. **Rules and design.** *(done 2026-12-13)*
   - [ADR-0010](adr/0010-evaluation-rules.md) fixes the rules.
   - [`benchmark/suites/bug-finding.yaml`](../benchmark/suites/bug-finding.yaml) is the first suite definition.
   - The repositories were checked (clones in `benchmark/data/repos/`) and picked.
   - Decided along the way:
     - **The study's subject is `correctness-review`** with the 7 correctness bug types. `security-review` and the secret and SQL bug types are left out, which halves the cost.
     - **The improver may only change `SKILL.md`**, so versions differ only in their instructions.
     - **The model is pinned at `claude-sonnet-5-5`.**
     - **A small calibration group** (3 cases per repository) is used only for the test batch, so the test batch never touches the study's cases.
     - **Rules may be revised once,** after the test batch and before the study starts, and the revision is recorded in the ADR.
2. **A**, the case maker. *(done 2026-12-13)*
   - Commands in `benchmark/`:
     - `mcc_bench survey <suite>` checks the repositories (the step 1 check, now repeatable);
     - `mcc_bench build <suite>` makes the cases, with a manifest and content hash; the same suite gives the same cases.
   - New modules: `suites.py` (reading suite files), `hosts.py` (host commits), `embed.py` (planting and groups), and `survey.py`. The case format is now schema version 2 (`host_commit`, `host_date`, the `calibration` group). PyYAML was added, with the developer's OK.
   - **The cases:** 125 from 91 real commits, 2024-02 to 2026-12.

     | Repository | Cases | Calibration / practice / final exam |
     |---|---|---|
     | lingui/js-lingui | 43 | 3 / 24 / 16 |
     | Shane32/QRCoder | 39 | 3 / 22 / 14 |
     | JSQLParser/JSqlParser | 43 | 3 / 24 / 16 |
     | **Total** | **125** | **9 / 70 / 46** |

     QRCoder's recent commits ran out of places for some bug types. Every case was checked to apply, and one per repository was rebuilt by hand to confirm the bug sits on the recorded line.
   - **Found by reading cases:**
     - inverted conditions came out as `!(!x)`, which gives the bug away; they now negate naturally;
     - a few host commits were 600–3,700-line changes, so a 500-line limit on the whole change was added;
     - the groups came out 54% held-out from a coin flip per commit, so they're now filled to exact proportions.

     All three are recorded in ADR-0010's revisions (made before any run).
3. **B**, the scorer. *(done 2026-12-13)*
   - **Runs in the API with the Settings page's Claude account,** as the developer chose. A new library, `Mcc.Evaluation`, does the work:
     - reading the suite and cases;
     - building each case in a throwaway copy of the pinned clone;
     - the fixed evaluation pipeline;
     - the planted-bug judge;
     - the results file and the summary.
   - **The API's `EvaluationLauncher`** runs one evaluation at a time.
     - Each run's telemetry goes into the database like any run (trigger `evaluation`), and the raw record goes to `benchmark/data/results/<suite>/<tool>@<version>/runs.jsonl`.
     - Starting again skips results already there.
   - **Usage.** Claude Code's streaming output reports the plan's 5-hour and weekly windows after every run. The adapter now reads it, so every run keeps it, along with the Claude Code version. An evaluation pauses at thresholds the developer sets (90% by default) or when the plan refuses a run, and continues by itself when the window resets.
   - **The Evaluations page** shows the plan's windows, what the evaluation has used (tokens, cost at API prices, share of the 5-hour window per run, and a projection for the runs left), the progress, a form to start an evaluation (suite, tool, version, groups, pause thresholds), and results so far.
   - **API:** `GET /api/evaluations/suites`, `GET /api/evaluations/results`, `GET` and `POST /api/evaluations`, `GET /api/evaluations/{id}`, `POST /api/evaluations/{id}/stop`.
   - Recorded in ADR-0010's revisions. No real run yet: that's the test batch.
4. **Test batch:** a handful of cases on one repository, to measure subscription usage per case and hand-check the scoring. Then the budget (cases, repeats) is set.
   - **Ran 2026-12-14** on the 9 calibration cases (all 3 repositories, Sonnet): 16 runs, 7 of 9 caught, every judgment confirmed by hand.
   - **Decided after it** (ADR-0010 revisions): 25 cases per repository, 2 repeats, clean runs once per commit, the baseline on the final exam only (about 780 runs in all); the reviewer on `claude-haiku-5-5` and the improver on `claude-sonnet-5-5`; `removed-validation` dropped; no separate repeat batch (the gate's tolerances come from the first dev evaluation); tools only, pipelines are future work (cost). Cases rebuilt: 80 (11 / 39 / 30). Results are kept per model.
   - **Haiku check** on the 11 new calibration cases: 18 runs, 8 of 11 caught by the judge (9 by hand), precision 0.62, about $0.005 and 0.12% of the 5-hour window per run. *(step 4 done)*
5. **C + D**, results, reports, and the Analytics page. *(done 2026-12-14)*
   - `Reports` in `Mcc.Evaluation`: report cards with 95% bootstrap intervals (10,000 resamples, fixed seed), breakdowns by repository and bug type, cost per case and per bug caught, failed runs, the swing between repeats, and paired comparisons of two versions with a verdict per number (better, worse, no clear difference) and the cases gained and lost.
   - `mcc eval report` rebuilds `benchmark/reports/<suite>/<model>/` from the results; `mcc eval compare <A> <B> [--group]` writes a comparison. Nothing runs.
   - API: `GET /api/evaluations/reports/{suite}/{tool}/{version}`, `GET /api/evaluations/compare`, `GET /api/evaluations/cases/{suite}/{case}`. They read the results files directly (no import into the database; ADR-0010 revisions).
   - Dashboard: the **Analytics** page. Pick a suite, a version, and a group; see its report card, or compare it with another version; click a case to see the planted bug, its diff, and every finding with how it was judged, linked to the runs. The Evaluations page's results link to it.
6. **G** (baseline): score it and the starting tools on the full set (RQ1, RQ4).
   - **Built 2026-12-14:** `tools/plain-review` 1.0.0, the same `tool.yaml` settings and findings format as `correctness-review` with the one-line instruction "Review this code change and report the bugs you find." (Claude Code enforces the findings format itself.) Published to the dev database.
   - **Parallel runs** (the developer's request): 4 at once by default, set per evaluation ("Runs at once", 1–8). Claude service errors (overloaded, rate limited, server errors) are retried and never recorded as the tool's failures (ADR-0010 revisions).
   - **Scored runs:** `correctness-review` 1.1.0 on dev and final exam (189 runs) and `plain-review` 1.0.0 on the final exam (83 runs), after the rules were committed.
   - **Ran 2026-12-14** (4 at once, Settings page account, no failed runs; the 5-hour window went from 65% to 76% for all 272 runs; about $1.57 at API prices). Reports in `benchmark/reports/bug-finding/claude-haiku-5-5/`.

     | | `correctness-review` 1.1.0, dev (39 cases) | `correctness-review` 1.1.0, final exam (30) | `plain-review` 1.0.0, final exam (30) |
     |---|---|---|---|
     | Catch rate | 76% (63–87%) | 82% (70–92%) | 75% (62–88%) |
     | False alarms per case | 0.15 (0.06–0.26) | 0.10 (0.02–0.20) | 0.43 (0.25–0.63) |
     | Precision | 83% | 89% | 64% |
     | Right category | 69% | 73% | 13% |
     | Cost per case | $0.014 | $0.017 | $0.017 |

   - **MCC's instructions against the plain prompt** (final exam, paired): catch rate +6.7 points, no clear difference (−5 to +20); false alarms −0.33 per case, better; precision +25 points, better; right category +60 points, better (partly because the plain prompt isn't told the category names).
   - **Swing between repeats:** the two runs of a case agreed on catching the bug in 87% (dev) and 83% (final exam) of cases. On dev all 5 disagreements favoured repeat 2 (+13 points, interval 3 to 23); on the final exam the difference was −3 and +3 points for the two tools, so it's read as chance.
   - **Where `correctness-review` misses** (dev): off-by-one 50%, removed null checks 57%; inverted conditions 95%, swapped arguments 83%. *(step 6 done)*
7. **E + F**, the improver, the gate, and the Experiments page; then the 3 rounds (RQ2).
   - **Built 2026-12-14:** `tools/tool-improver` 1.0.0 (Sonnet, JSON answer), `Improvement` in `Mcc.Evaluation` (examples from the live version's dev runs, the prompt, the rule checks, version bumps, the gate), `ExperimentRunner` and `/api/experiments` in the API, and the **Experiments** page (start a round with a confirmation of what it spends; each round's proposal, what the improver was shown, the instructions side by side, the gate with the paired comparison, and Promote or Reject). The gate's rule was set with the developer from step 6's swing between repeats (ADR-0010 revisions): nothing clearly worse, and +5 points caught or −0.10 false alarms per case.
   - **Round 1** (2026-12-14): the improver proposed 1.2.0 (a per-line pass for small flips, checks on removed guards, a section against false alarms, line-number checks). On dev: catch rate +1.3 points, false alarms −0.04, precision +4.2, right category +5.1, none clearly; **the gate failed it** (not enough improvement). Decision pending. A Resume was added for rounds after the account was switched mid-round.
   - **After round 1** (decided with the developer): the cases grew to 136 (79 dev, 46 held-out; Mapster added as a 4th repository; the first 80 untouched), every scored version is brought up to them, round 1 is gated again on all 79 dev cases, and from round 2 the improver (1.1.0) also sees its earlier attempts and how they did (ADR-0010 revisions).
   - **Round 1, re-scored on 79 dev cases:** catch rate unchanged, false alarms −0.07, precision +6.5, none clearly; failed the gate again; rejected.
   - **Round 2** (improver 1.1.0, shown round 1's attempt): proposed 1.3.0; on dev catch rate unchanged, false alarms −0.04, precision +3.4; **failed the gate**; rejected.
   - **Round 3** (improver 1.1.0, shown rounds 1 and 2): proposed 1.4.0; on dev catch rate unchanged (8 cases gained, 8 lost), false alarms −0.01, precision +1.4, right category +5.1; **failed the gate**; rejected. *(3 rounds done; none passed the gate)*
   - **Every batch is recorded** in [benchmark/reports/bug-finding/STUDY-LOG.md](../benchmark/reports/bug-finding/STUDY-LOG.md), the paper's source.

**Guided tool improvement (steps 8–13).** Planned with the developer on 2026-12-17, replacing the old step 8 (final exam and weakened version). The planted-bug loop only fits tools that find bugs, and its improver had nothing new to tell the tool. Now the person who owns a tool says what should be better; MCC writes 20 small tests from that, the person approves them once, and MCC improves the tool against them and shows whether it worked. The rules, the limits, and the study are in [ADR-0011](adr/0011-guided-improvement.md).

8. **Rules and the new agents.** *(done 2026-12-17)*
   - ADR-0011, written before any session was run.
   - Three agents, each seeing only its task: `test-writer` (guidance → 4 goals and 20 tests; it was 15 until the developer asked why only 5 were kept for the final check), `guided-improver` (failed practice tests → a new `SKILL.md` with reasons), `test-judge` (passes or fails one answer, quoting evidence). `tool-improver` is unchanged, so the first study can be repeated.
   - `meeting-summary`: a small tool that has nothing to do with code, for the study and the demo.
   - Bug-finding round 3 rejected; `correctness-review` 1.1.0 stays live and is the starting version.
9. **The test engine** in `src/Mcc.Evaluation/Guided/`: the tests and their split into practice and final check, the checks done by code, the temporary folder a test runs in, parallel runs with the plan's pauses (shared with the planted-bug evaluator), scoring, and the three results. *(done 2026-12-17)*
   - Tested from start to finish with the real tools and scripted answers in place of Claude; no session has run on Claude yet.
   - A run without a usable answer fails its test's expectations. A judge without a usable verdict is asked up to 3 times, then scoring stops: a verdict is never guessed.
10. **Sessions in the API:** `GuidedImprovementRunner` and `/api/improvements`: start, edit and approve the tests, resume, stop, overrule a verdict, promote, reject, and score another version on the same tests. *(done 2026-12-17)*
   - Saved step by step in `benchmark/data/improvements/<tool>/<id>/`, so a stopped session continues where it was, even after the API restarts.
   - The comparison with the guidance simply pasted in is made by MCC (`paste_guidance`), not by hand.
   - Tested with scripted agents; no session has run on Claude yet.
11. **Dashboard:** an Improve button on a tool's page, and a session page with the tests to approve, progress, each test before and after, and the `SKILL.md` changes of every attempt with their reasons. *(done 2026-12-17)*
   - Also on the session page: correcting a verdict, testing other versions (or the guidance pasted in), and the usage. The Experiments page lists the sessions above the planted-bug rounds.
12. **Check the judge, then one live trial** (uses the Claude plan; ask first): the judge on 40 saved bug reviews (target 85% agreement), then one session on `plan` that doesn't count as study data and measures the cost. *(The judge check is done, 2026-12-17: 29 of 40 agreed before reading, 38 of 40 after, because the line rule had missed bugs reported at a wrong line; [study log](../benchmark/reports/bug-finding/STUDY-LOG.md), entry 8. The trial is left.)*
   - Added before the trial, with the developer (ADR-0011, last revision): a tool can list the only `commands` it may run; tests can have past commits; and the approval page lists the rules a request replaces and any new permissions it needs, each off until ticked. *(done 2026-12-17)*
13. **The study** (uses the Claude plan; ask first): `plan`, `correctness-review`, and `meeting-summary`; the guidance simply pasted in, for comparison; a weakened `correctness-review`; and the improved `correctness-review` on the planted-bug practice cases.
   - The three sessions ran on 2026-12-17: `plan` improved (57% → 88%), `meeting-summary` improved (60% → 98%), `correctness-review` looks better (83% → 93%, within chance). Study log, entry 9. The guidance simply pasted in did about as well as the improver's versions (+3 points for the improver over all 30 final-check tests, −4 to 11), and copies without the examples taken from practice tests kept their scores. Study log, entry 10. The weakened `correctness-review` was clearly noticed (83% → 42%), and the improved one didn't get worse at finding planted bugs (79.1% → 81.6% caught, no clear difference). Study log, entry 11. Three more sessions on vague one-sentence requests: two tools were already good enough, and on `plan` the improver wasn't shown to beat pasting (+6 points, −8 to 23, 10 tests). Study log, entry 12. The developer's 20 marks agree with the judge on 17 (85%); the judge was stricter on the other three, and `plan` and `meeting-summary` still improve when that is allowed for. Study log, entry 13. `plan` 1.1.0, `meeting-summary` 1.3.0, and `correctness-review` 1.8.0 were promoted on 2026-12-17 (pull requests 2, 3, and 4), and the `plan` session of entry 12 was rejected. Left: the report. *(`plan` counts as study data, so step 12 has no separate trial.)*

---

## Milestone 8: Delivery

- The paper, from milestone 7's reports: the questions, the method, the results (including anything that didn't work), and the threats to validity.
- The presentation and the demo. The demo is guided improvement: say what a tool should do better, approve the tests, see the changed instructions and each test before and after, Promote; plus a pipeline and a watch.
- Milestone 7 replaced the older evaluation list here (CodeRabbit, the label-reliability check on live outcomes): those became future work, and the hand check of the judge stands in for the label check.

---

## Loose ends

- The first CI review since runs started recording PR numbers is still untested. The next PR into BlochSphereAR's `main` covers it: import its telemetry artifact, then check the PR links on the run page.
- BlochSphereAR's `main` still has `src/utils/mccDemo.js`, deliberately buggy demo code from October. The branch `test/MCC` is merged and can be deleted.
- A run whose process was killed shows as "running" forever (run `01a1a96d…`, 2026-11-05). Proposed: show it as incomplete after about 2 hours.
- Run pages don't show what was reviewed. Proposed: record the changed files (paths and line counts, no code).
- The starter tools' instructions (`security-review`, `correctness-review` 1.0.0) are still placeholders. Review them before the benchmark measures them.
