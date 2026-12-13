# MCC plan

The forward plan, written with the developer on 2026-12-06. [PROJECT_CONTEXT.md](../PROJECT_CONTEXT.md) holds the design and the history of what was built (§13). This file holds where the project is going and in what order.

Work is planned as numbered steps. Each step is built only after the developer approves it ("go ahead with N"); see [AGENTS.md](../AGENTS.md).

**Status:** milestones 1–3 are built. Milestone 4 (Connect) has steps 1–2 done. Milestone 5 (pipelines v2, [ADR-0008](adr/0008-pipelines-v2.md)) is done. **Milestone 6, automatic runs ([ADR-0009](adr/0009-watches.md)), is done. Next: commit and merge to `main` together with BlochSphereAR PR #6. Milestone 7 is planned (below); its budget is settled after a test batch.**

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

The project's "+1": every tool is versioned and measured, so a change to a tool can be tested before it goes live, and tools get measurably better. Milestone 7 produces the evidence for the paper, the presentation, and the demo. Planned with the developer on 2026-12-13.

**What the paper shows** (the evaluation questions):

| # | Question | How |
|---|---|---|
| RQ1 | How good are the starting tools? | Bugs caught and false alarms on benchmark cases, against a plain "review this diff" baseline on the same model |
| RQ2 | **Does the improvement loop work?** (the core) | 3 rounds: an improver drafts a revised tool from its misses and false alarms on the dev cases; a regression test accepts or rejects it; a person approves. Then the starting and final versions are compared on held-out cases |
| RQ3 | Does the safety gate catch bad changes? | A deliberately weakened version is given to the gate, which must reject it |
| RQ4 | Does it work across stacks, and what does it cost? | The same pipeline on JS/TS, C#, and Java repositories; cost and time per bug caught; spread across repeat runs |

**Decisions (2026-12-13).**
- **Scope:** live outcome tracking, shadow mode, adaptive selection, and drift alerts become future work in the paper. Just enough to show the loop working.
- **Baseline:** a plain-prompt reviewer on the same model. No CodeRabbit for now.
- **Public repositories, used read-only.**
  - They're cloned locally and cases are built in local folders, with no forks, pushes, PRs, or issues anywhere.
  - Generated cases stay in `benchmark/data/` (git-ignored); the paper cites the repositories and commits.
- **Cases hide each bug inside a real commit.**
  - A real change from the repository's history gets a planted bug in lines it touches, so a reviewer has to find it among normal work.
  - False alarms are measured against the same commit without the bug.
  - History-mined bugs are a second set; the model may have seen popular repositories' history, so they're reported separately as a threat to validity.
- **Runs use the Claude subscription.** The budget is to be decided: a small test batch first measures how much of the plan one case uses, then the number of cases and repeats is set. The runner must pause when the plan's limit is reached and resume later.

**Steps.**
1. **Design:** an ADR with the questions, the repositories, how a case is built, how a finding counts as a match (file and lines ± a tolerance), splits, repeats, and the test-batch plan.
2. **Cases:** clone the repositories and generate cases, adding a mode to the existing tools (`benchmark/`) that plants a bug inside a real commit.
3. **Evaluation runner:** runs a tool version on a set of cases N times; resumable, skipping results it already has; scores each run; stores results.
4. **Test batch:** a handful of cases on one repository, to measure usage per case and check the scoring by hand. Then the budget is set.
5. **Metrics and reports:** per-version catch rate, false alarms, cost, and time, with spread across repeats, in `benchmark/reports/`; an Analytics page comparing two versions.
6. **Baseline:** the plain-prompt reviewer, run on the same cases.
7. **Improvement loop:** the improver (itself an MCC tool), the regression gate, an Experiments page (candidate against live, gains and losses, Promote), then 3 rounds.
8. **Final evaluation:** the weakened-version test and the held-out comparison, producing the paper's tables.

---

## Milestone 8: Final evaluation and delivery

- The evaluation in PROJECT_CONTEXT §11:
  - baselines, and results on the held-out cases;
  - the label-reliability check;
  - C# and Java repositories for the 3-stack portability check;
  - one report per success criterion in `benchmark/reports/`.
- The final report, presentation, and demo.

---

## Loose ends

- The first CI review since runs started recording PR numbers is still untested. The next PR into BlochSphereAR's `main` covers it: import its telemetry artifact, then check the PR links on the run page.
- BlochSphereAR's `main` still has `src/utils/mccDemo.js`, deliberately buggy demo code from October. The branch `test/MCC` is merged and can be deleted.
- A run whose process was killed shows as "running" forever (run `01a1a96d…`, 2026-11-05). Proposed: show it as incomplete after about 2 hours.
- Run pages don't show what was reviewed. Proposed: record the changed files (paths and line counts, no code).
- The starter tools' instructions (`security-review`, `correctness-review` 1.0.0) are still placeholders. Review them before the benchmark measures them.
