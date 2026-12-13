# MCC plan

The forward plan, written with the developer on 2026-12-06. [PROJECT_CONTEXT.md](../PROJECT_CONTEXT.md) holds the design and the history of what was built (§13). This file holds where the project is going and in what order.

Work is planned as numbered steps. Each step is built only after the developer approves it ("go ahead with N"); see [AGENTS.md](../AGENTS.md).

**Status:** milestones 1–3 are built. Milestone 4 (Connect) has steps 1–2 done. **Now: milestone 5, pipelines v2. The design ([ADR-0008](adr/0008-pipelines-v2.md)) is accepted, and steps 2 (formats) and 3 (adapter) are done. Next is step 4, the runner switch.**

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

## Milestone 5: Pipelines v2 *(in progress)*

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
     - the runner keeps today's behavior: findings and verdict tools run, and text and json are reported as unsupported until step 4;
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
4. **Runner on v2:**
   - steps, relations, pipes, tracks, inputs (including GitHub data MCC fetches), output formats, failure handling, telemetry v2;
   - `mcc`, the API, and the Action switch, and the v1 pipeline code goes;
   - files are converted, BlochSphereAR's PR is prepared, and the dev database is reset.
5. **Editors for v2:**
   - the pipeline board (cars, steps, relations, tracks, models);
   - the tool editor for v2;
   - **New tool** (from Connect step 4).
6. **Workspace:** snapshots and diffs, undo, and the isolated worktree.
7. **API and database:** outputs, changes, and the run's input; the run detail v2.
8. **Dashboard:** run on demand with the app's Claude account (from Connect step 3), and the run page v2.
9. **Content:** `mcc-default-track`, and the example tools and pipelines.

## Milestone 6: Automatic runs (triggers)

- **"Run pipeline X when Y happens in repository Z"**, pull requests first:
  - one click opens a PR adding the workflow and the pipeline config, and stores the app's Claude token as the repository's secret;
  - the action gets version tags (`@v1`), so repositories don't follow `main`.
- **The MCC repository stays private** (decided 2026-12-06), so the action works for repositories owned by the same account.
  - Repositories owned by others (a company organization) use on-demand runs, or a private copy of the action inside that organization.
- **If the dashboard is ever hosted:** a GitHub App with webhooks runs pipelines from the server, with nothing to add to repositories.

---

## Milestone 7: Evaluation and improvement *(benchmark first)*

The core contribution: measure every tool version and improve tools safely. Order:
1. **Benchmark runner and scoring** on the existing cases: 133 for BlochSphereAR (115 planted bugs, 18 from history). How it works is described in PROJECT_CONTEXT §10.3 and in `benchmark/README.md`. Usage and cost need discussing first; the developer has questions.
2. **Per-version metrics and an Analytics page,** with sample sizes and comparison of two versions.
3. **Evaluating any tool,** not only reviewers: each tool gets its own cases and a way to judge them (an exact check, a script, or an AI judge with a rubric). The bug benchmark is the first such suite.
4. **Regression testing** of candidate versions, and an Experiments page with promote and reject.
5. **Outcome tracking** on real runs: PR comment resolution, later fixes, a thumbs up or down in the dashboard.
6. **Shadow runs,** AI-proposed revisions (approved by a person), adaptive tool selection, drift alerts.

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
