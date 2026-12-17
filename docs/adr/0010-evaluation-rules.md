# ADR-0010: The evaluation's rules (milestone 7)

- **Status:** Accepted (2026-12-13). These rules are fixed before any scored run. They may be revised **once**, after the test batch (step 4) and before the first study run, and every revision is recorded at the end of this file with its reason. After that, results stay as they were, even if a rule changes.
- **Followed by:** [ADR-0011](0011-guided-improvement.md), guided improvement for any tool. The rules here stay in force for the planted-bug study.
- **Builds on:** the milestone 7 plan in [docs/PLAN.md](../PLAN.md) (the questions RQ1–RQ4, the flow, and "Data we keep"), the benchmark tooling ([ADR-0003](0003-python-for-benchmark-tooling.md), `benchmark/README.md`), and the pipeline format ([ADR-0008](0008-pipelines-v2.md)).

## Context

Tools and pipelines in MCC follow loose rules on purpose: a tool can be any agent task, any model, and any output. An evaluation can't work that way. Its results have to come from fixed, written rules, decided before any results are seen, so they can't be tuned afterwards to look good. This ADR is those rules. Its subject is the question the paper answers: can MCC measure a tool version and make it better, safely?

## Decisions

### 1. What is measured

**One tool version at a time**, identified by id, version, and content hash. It always runs in the same **evaluation pipeline**:
- one car with one step, holding only the tool;
- `mcc-default-track` pinned at 1.0.0;
- the model pinned at `claude-haiku-5-5` (the full ID, not an alias, which can move to a newer model; revised after the test batch, which used `claude-sonnet-5-5`, see Revisions);
- the tool's own budget.

The model each run reports is recorded. If it ever differs from the pinned one, those runs are flagged, and versions are only compared on runs with the same model.

**The subject is `correctness-review`.**
- The improvement loop works on it, and RQ1 compares it with the baseline. Its starting version is the one live when the first study run starts: currently 1.1.0, **frozen from then on**.
- `security-review` isn't part of the study: its bug types (inserted secrets, SQL concatenation) are a separate job, and leaving it out halves the cost. It can be added later with the same suite.

**The improver may only change `SKILL.md`**, the instructions. `tool.yaml` (abilities, inputs, output format, budget, model) stays as it is, apart from the version number. So a difference between versions comes from the instructions alone.

### 2. The suite

The suite is **`bug-finding`**, defined in [`benchmark/suites/bug-finding.yaml`](../../benchmark/suites/bug-finding.yaml).
- **What it needs from a tool:** it takes the code change (`inputs: [change]`) and answers in the `findings` format. Any tool that fits can be measured on it: `correctness-review`, the baseline, the candidates the loop makes, and the weakened version.
- **Its judge** is `planted-bug`, part of MCC's code. Judges are a small fixed set of tested code; suites are files that pick a judge and its settings.

### 3. The repositories

Checked on 2026-12-13 from read-only local clones. Each is pinned at the commit below, so every case can be rebuilt.

| Stack | Repository | License | Pinned at | Source (non-test) | Host commits in 3 years |
|---|---|---|---|---|---|
| TypeScript | [lingui/js-lingui](https://github.com/lingui/js-lingui) | MIT | `868f3a7cf029853a1201b3d2377e39b71faacf69` | 225 files, 18k lines | 86 |
| C# | [Shane32/QRCoder](https://github.com/Shane32/QRCoder) | MIT | `042cb457e3c5fc372bc1893bfcec3b9ba81b970f` | 87 files, 12k lines | 95 |
| Java | [JSQLParser/JSqlParser](https://github.com/JSQLParser/JSqlParser) | Apache-2.0 / LGPL-2.1 | `e1c39d1dc50eb26a2ee3b3fc9096d1ca4609620d` | 806 files, 97k lines | 355 |

**Considered and not picked:**
- dagrejs/dagre: rewritten in TypeScript recently, with only 8 suitable commits in 3 years.
- alibaba/jetcache: 16 suitable commits.
- MapsterMapper/Mapster: fewer recent commits than QRCoder.

**Used read-only.**
- The repositories are only cloned. Cases are built in local folders, and nothing is pushed or posted anywhere.
- Clones, cases, and raw results stay in `benchmark/data/` (git-ignored, since they contain these projects' code).
- The paper cites the repositories and commits.

**BlochSphereAR isn't in the study.** It stays a sandbox for developing the case maker and scorer.

### 4. How a case is built

A case is a **real commit with one planted bug** in lines that commit changed.

**Host commits:**
- non-merge commits from the pinned history, from 2023-12-13 on;
- each touches 1–6 non-test source files of the repository's language, adds 10–150 lines to them, touches at most 15 files in total, and changes (adds plus removes) at most 500 lines in all files together. Large deletions, lock files, or snapshots would otherwise make a few cases unusually big and expensive reviews.

Recent commits make it less likely the model saw the change in training. The commit date is kept, so results can also be split by date.

**The bug:**
- planted by the existing operators, but only at code the host commit added or changed;
- the file must still parse;
- the 6 correctness bug types: `off-by-one`, `inverted-condition`, `removed-null-check`, `swallowed-error`, `dropped-await`, `swapped-variables` (`removed-validation` was dropped after the test batch, see Revisions).

The security types (`inserted-secret`, `sql-concatenation`) are left out with `security-review`.

**Mix:**
- at most 2 cases per host commit, of different bug types;
- no bug type above 25% of a repository's cases.

**What the tool sees:** the host commit's parent checked out, with the host commit's changes and the bug applied as uncommitted edits. Reviewed against the parent, that looks like a normal change with one bug hidden in it.

**The clean variant** is the same without the bug: the host commit itself, compared with its parent. It's run once per host commit and tool version, and shared by that commit's cases.

**Case format:** the existing case format gains `host_commit` (in schema version 2, built in step 2). `base_commit` is the host's parent, and `patch` plants the bug on top of the host commit.

**Sizes** (set after the test batch): 25 cases per repository, plus the calibration cases. 80 in all: 11 calibration, 39 dev, 30 held-out (QRCoder ran out of places to plant at 24).

**History-mined bugs (SZZ)** are a second, optional set of at most 20 per repository, reported separately, since the model may have seen these projects' history.

### 5. Practice, final exam, and calibration

| Group | What it's for | Size |
|---|---|---|
| **calibration** | The test batch only; never in a result | 3 cases per repository, picked first |
| **dev** (practice) | The improvement loop learns from these and the gate tests on them | about 60% of the rest |
| **heldout** (final exam) | The final comparison only; never shown to the improver, never used by the gate | about 40% of the rest |

All cases from one host commit share a group, so a commit's bugs can't leak between groups. Each repository's host commits are put in a fixed hash order. Calibration takes commits from the front until it has its cases. The final exam then takes commits until it has 40% of the remaining cases, and the rest go to practice. That's deterministic and exact; a coin flip per commit wasn't exact with under 100 commits.

### 6. The judge (`planted-bug`)

For one run of a tool on one case:

| Result | Rule |
|---|---|
| **Caught** | At least one finding is in the bug's file and overlaps the bug's lines, widened by **3 lines** on each side. The category doesn't have to match; how often it does is reported separately. |
| **Already there** | A finding that doesn't match the bug, but matches one from the clean run of the same tool version: same file, lines within 3 of each other, after shifting for the lines the bug added or removed. A real problem in the original commit, not a false alarm. |
| **False alarm** | Any other finding. |
| **Failed run** | A timeout, error, or invalid output. It counts as **not caught with no false alarms**, and is also reported on its own. A failed run is never retried to get a better result. |

### 7. Repeats and numbers

- **Repeats** (set after the test batch): dev cases 2, final-exam cases 2. A host commit's clean run happens **once** (`clean_repeats: 1`); it only marks findings as "already there".
- **Per case:**
  - caught = the share of its repeats that caught the bug;
  - false alarms = the average over its repeats.
- **Per tool version:**
  - **catch rate:** the average over cases of the per-case caught share;
  - **false alarms per case**;
  - **precision:** caught findings ÷ (caught + false alarms);
  - **cost and time per case**;
  - **cost per bug caught**;
  - **failed-run rate.**
- **Uncertainty:**
  - every number gets a 95% confidence interval from a bootstrap over cases (10,000 resamples, fixed seed);
  - two versions are always compared **on the same cases** (paired), by the interval of the per-case difference;
  - if that interval includes 0, the result is reported as **no clear difference**;
  - sample sizes appear next to every number.

### 8. The gate

A candidate is compared with the live version on the **dev** cases (paired). It passes only if all three hold:
1. the catch rate didn't drop by more than **2 percentage points**;
2. false alarms per case didn't rise by more than **0.10**;
3. it is better by at least that much on one of the two: catch rate up 2 points or more, or false alarms down 0.10 or more.

Both tolerances are provisional. They are set once, here, from how much the starting version's results vary between its two repeats in its first dev evaluation, before any candidate is compared (a separate repeat batch was dropped to save usage).

The gate's comparison is shown case by case, gains and losses, on the Experiments page. **A person decides; nothing is promoted automatically.** A candidate that fails the gate can't be promoted.

### 9. The improver

The improver is an MCC tool (`tools/tool-improver`) run on its own.

**What it's given:**
- the live version's `SKILL.md`;
- up to **10 misses** and **10 false alarms**, drawn at random (fixed seed) from the live version's results on the dev cases:
  - a miss is shown as the changed file's diff and where the bug was;
  - a false alarm as the finding and the code it pointed at.

**Its rules:**
- give general guidance only: no repository names, file names, identifiers, or line numbers from the examples;
- keep `SKILL.md` within twice its original length;
- explain each change.

**What it never sees:** the held-out cases, the scoring code, or the gate's thresholds.

**What's kept:** what it was shown, its rationale, and its full answer, for every candidate, accepted or not.

**Model:** `claude-sonnet-5-5`, a stronger model than the reviewer's. It runs only once per round, so its cost is small, and "a strong model improving a cheap one's instructions" is part of what the study shows.

**Rounds:** 3. A round whose candidate fails the gate is still a round, and the next one starts from the same live version.

### 10. The baseline and the weakened version

- **Baseline:** `plain-review`, a tool with the same `tool.yaml` settings as `correctness-review` and minimal instructions: review the change for bugs and report them in the findings format. It is scored on the same cases with the same repeats.
- **Weakened version:** a copy of `correctness-review` whose instructions are cut down to only report problems the tool is certain will crash the program. It goes through the gate on the dev cases, and **RQ3 passes if the gate rejects it**.

### 11. The hand check

A person checks a random sample of the judge's decisions (fixed seed), and the paper reports the share it got right:
- 20 "caught";
- 20 "false alarm";
- 10 "already there";
- 10 misses (was the bug really not reported in other words or at another place?).

### 12. The test batch (step 4)

- **What runs:** `correctness-review` on the 9 calibration cases, 1 repeat each, plus their clean runs.
- **Usage:** Claude Code's `/usage` is read before and after, and every run's tokens, cost, and time are recorded.
- **Hand check:** every judged finding is checked by hand.
- **Then decided, and recorded here:** the case count, the repeats, the tolerances, and the budget.

### 13. What's kept, and where

Everything in docs/PLAN.md "Data we keep".

- **Source of truth:** each scored run is a JSON line in `benchmark/data/results/`, holding:
  - case, group, repeat, and whether it was the clean run;
  - tool id, version, and content hash, plus the model reported, Claude Code version, and MCC version;
  - every finding with its judgment, and the tool's whole answer;
  - tokens, cost, time, exit status, and errors;
  - the run's telemetry ID.
- **The dashboard** imports these into the database, for the Analytics and Experiments pages.
- **The reports** in `benchmark/reports/` are rebuilt from the results with one command. They contain only numbers and case IDs, not other projects' code, so they're committed.

## Consequences

- The study measures instructions (`SKILL.md`) with everything else pinned. It doesn't claim anything about other models, other tools, or whole pipelines.
- Cases come from 3 public projects, in 3 languages, with planted bugs of 6 kinds. The paper says so as a limit: planted bugs are simpler than many real ones, which is why the history-mined set is reported alongside them when there's budget.
- Fixed rules mean a disappointing result is reported as it is. That's intended.
- **Cost:** at the sizes set after the test batch (80 cases), one evaluation on the dev cases is 106 runs (39 cases twice, 28 clean commits once) and on the final-exam cases 83 (30 twice, 23 once). The study comes to about:
  - 189 starting runs for `correctness-review` (dev and final exam);
  - 83 for the baseline (final exam only);
  - 106 per improvement round, 318 for 3;
  - 83 for the final exam of the final version;
  - 106 for the weakened version (dev).

  So roughly 780 tool runs in all, on Haiku.

  The test batch measures what one run uses before any of this starts.

## Revisions

None yet: no scored run has happened.

Changed while building the case maker (step 2), before any run:
- The 500-line limit on a host commit's whole change was added. Without it, 7 of 87 host commits changed 600–3,700 lines.
- The groups are filled to exact proportions in a fixed order instead of by a coin flip per commit, which had given 54% held-out instead of 40%.
- The `inverted-condition` bug now negates the way a person would get it wrong (`!x` → `x`, `!=` → `==`, `<` → `>=`). Wrapping everything in `!(...)` gave conditions like `!(!x)` that would give the planted bug away.

Changed while building the scorer (step 3), before any run:
- **Where the scorer runs.** It runs in the dashboard's API (`Mcc.Evaluation`, started from the Evaluations page or `POST /api/evaluations`), not in a Python script calling `mcc run`. The developer chose the Settings page's Claude account, which only the API can use. The API also records every run's telemetry like any other run. The Python tooling still makes the cases.
- **Usage limits.** A run the Claude plan refuses for its usage limit reached no tool, so it isn't recorded as a failed run. The evaluation pauses and runs it again after the window resets. Everything else that goes wrong (timeouts, errors, invalid answers) is recorded and counts as a miss, as before.
- **Pausing early.** An evaluation also pauses by itself when the plan's 5-hour or weekly window passes a threshold the developer sets (90% by default), so the study leaves room for other use of the same account.
- **What each run also keeps:** the plan's usage after the run, reported by Claude Code (the adapter now reads Claude Code's streaming output, which carries it), and the Claude Code version.
- **Clean-run repeats.** A host commit's clean variant runs as many times as its most-repeated case. A commit's cases share a group, so normally that's the group's count.

Test batch (step 4), 2026-12-14: `correctness-review` 1.1.0 on the 9 calibration cases, once each, plus the 7 clean runs (16 runs, the Settings page's account). These are the measurements; the decisions they lead to are recorded below once taken.
- **Results:** caught 7 of 9, 1 false alarm, precision 0.88, right category on all 7 catches, no failed runs. Model reported: `claude-sonnet-5-5`; Claude Code 2.1.303.
- **Usage:** 3 min 48 s in all (about 14 s per run). The 5-hour window went from 28% to 32% and the weekly window from 30% to 31% (the same account was also in use for development, so these are upper bounds). That's about 0.27 points of the 5-hour window and roughly 0.07 points of the weekly window per run. API-equivalent cost $0.79, about $0.05 per run.
- **Hand check:** every judgment matched a person's reading. The 7 catches all describe the planted bug; both misses are real misses; the 2 findings judged "already there" also appear in the clean runs. The one false alarm (`String.Trim` with an empty array, in QRCoder) is a real issue that was already in the code: the clean run happened not to mention it. With one clean run per commit, false alarms are slightly overcounted.
- **Two things the batch showed about the cases:**
  - **Omissions.** 31 of the 33 `removed-null-check` and `removed-validation` cases remove a check that the host commit itself added. The reviewer's diff then shows code that never had the check, not a deletion. One of the two misses is such a case (QRCoder's `repeatPerModule < 1` validation).
  - **Code that doesn't compile.** `swapped-variables` can swap arguments of different types in typed languages, so the bugged code doesn't compile. The other miss is such a case (JSqlParser's `appendTo(b, expressionPrinter)`).
- **Size at the current rules:** an evaluation on the dev cases is 240 runs (70 cases and 50 clean commits, twice each), on the final-exam cases 240 (46 and 34, three times each). The whole study at those numbers is about 2,200 runs, which is more than a week of the plan's weekly window.

Decided after the test batch (the developer, 2026-12-14), before any study run. This is the one revision the rules allow:
- **Minimal size:** 25 cases per repository, 2 repeats on both dev and final-exam cases, clean runs once per host commit. The baseline runs on the final-exam cases only. About 780 runs in all (see Consequences).
- **The reviewer runs on `claude-haiku-5-5`.** On Sonnet the reviewer caught every sound bug (7 of 7), leaving no room to show an improvement. Haiku is the cheap model teams run on every pull request, uses far less of the plan per run, and is weaker, so better instructions have room to matter. The improver uses `claude-sonnet-5-5`.
- **`removed-validation` is dropped.** Without an input check the code usually still works for normal input, so a reviewer could reasonably not call it a bug: poor ground truth. `removed-null-check` stays (without the check, the code crashes on a value that can happen), and so does `swapped-variables` (the code is certainly wrong, even when it doesn't compile; the paper notes it).
- **No separate repeat batch.** The gate's tolerances are set from the starting version's two repeats in its first dev evaluation, before any candidate is compared.
- **Tools only.** Evaluating whole pipelines is future work: a pipeline with several tools costs several times as much per case.
- **Results are kept per model** (`benchmark/data/results/<suite>/<model>/`), so runs on different models never mix or count as done for each other. The Sonnet test batch is kept in `claude-sonnet-5-5/` with a copy of the 125 cases it used.
- **Held for after the first full evaluation:** whether the planted bugs are still too easy on Haiku, and if so, adding hand-checked real bugs from the three projects' history.
- **Cases rebuilt:** 80 cases (11 calibration, 39 dev, 30 held-out), content hash `7999413a61367d9f...`.

Haiku check, 2026-12-14: `correctness-review` 1.1.0 on `claude-haiku-5-5`, the 11 new calibration cases once each plus 7 clean runs (18 runs, no failures).
- **Judged:** caught 8 of 11, 0.45 false alarms per case, precision 0.62, right category on 7 of 11.
- **Usage:** 6 min 29 s (about 22 s per run; Haiku read more of the code than Sonnet did). The 5-hour window went from 39% to 41% (about 0.12 points per run, again an upper bound) and the weekly window stayed at 32%. API-equivalent cost $0.09, about $0.005 per run, a tenth of Sonnet's. At that rate the ~780-run study uses roughly one 5-hour window's worth in all, spread over several.
- **Hand check, where a person disagrees with the judge:**
  - **One catch the judge missed:** in QRCoder the reviewer described the planted bug exactly (`GetIconSvg`'s inverted null check) but gave lines 111–113; the bug is on line 135. Its other finding in that run was also on the wrong lines. The rule stays strict: a finding on the wrong lines doesn't count, since a review comment in the wrong place is less useful. Line accuracy is something better instructions can improve.
  - **The 5 false alarms are none of them wrong claims:** 2 are on wrong lines (above); 1 describes the planted bug's effect in another file (lingui: the swallowed error makes a caller spread `undefined`); 2 are real issues in the original commit that the single clean run didn't mention. So false alarms are overcounted; the paper reports how often, from the hand check.
  - **The 2 real misses** are the kinds already noted: a swap that doesn't compile (JSqlParser), and a null check the host commit itself added (QRCoder).
- **Room to improve on Haiku:** precision, line accuracy, and categories, more than the catch rate. Whether to add real bugs from history is still held until the first full evaluation.

Decided while building the reports and the Analytics page (step 5), before any study run:
- **No import into the database.** The dashboard's API reads the results files directly (§13 had planned an import). One source of truth, nothing to keep in sync; the API runs on the same machine as `benchmark/data/`.
- **Reports are per pinned model**, in `benchmark/reports/<suite>/<model>/`: a report card per tool version (`<tool>@<version>.md` and `.json`), an index (`README.md`), and comparisons (`compare-<A>-vs-<B>-<group>.md` and `.json`). `mcc eval report` rebuilds them from the results; `mcc eval compare <A> <B>` writes a comparison. Nothing runs.
- **Precision's interval** comes from the same bootstrap over cases, as the ratio of catching findings to catching findings plus false alarms in each resample.
- **The swing between repeats** is reported for every version with two repeats: the share of cases whose repeats agreed on catching the bug, and repeat 2 minus repeat 1 (paired, with its interval) in catch rate and false alarms. That is the number the gate's tolerances are set from.
- **A version's runs come from its most recent content.** A candidate can be saved again under the same version number; earlier runs are then left out of its reports, and the report says how many.
- **Cost per bug caught** is all runs' cost, clean runs included, divided by the runs that caught their bug.

Changed how runs are executed (step 6), before any study run. Scoring is unchanged:
- **Runs go in parallel**, 4 at once by default (1–8, set per evaluation). Each run has its own copy of the repository and its own agent, so its answer doesn't depend on the others. The total usage is the same; only the wall time drops (the 272 starting runs: about 30 minutes instead of about 2 hours). When a run reports the plan past a pause threshold, no new run starts; the runs already going finish and are kept. Per-run usage figures interleave, so the paper uses each batch's usage from before to after.
- **Claude service errors are tried again, never recorded.** A run that fails because Claude's service was overloaded (529), rate limited (429), returned a server error, timed out at the API, or lost the connection says nothing about the tool; with parallel runs such errors are more likely. It's tried again after 20 s, 60 s, and 180 s. If it still fails, it isn't recorded, and the evaluation continues those runs 10 minutes later. Like usage-limit refusals, these never count as the tool's failed runs. Every other failure (the tool's own timeout, errors, invalid answers) is recorded and counts as a miss, as before.

Set after step 6, with the developer, before any candidate was compared (step 7):
- **The gate's rule.** Step 6 measured the swing between repeats: the two runs of a case agreed on catching the bug in only 83–87% of cases, so chance alone moves a version's catch rate by several points, far more than the planned 2-point tolerance. The gate is therefore: **nothing clearly worse** (neither the catch rate nor false alarms per case has its 95% interval entirely on the wrong side of 0) **and** an improvement of at least **5 points in catch rate or 0.10 fewer false alarms per case** (point estimates), on the dev cases, paired. The paper also reports whether each improvement is clearly better by its interval. The two numbers are in the suite file (`gate:`).

Decided while building the improver and the Experiments page (step 7):
- **The improver** is `tools/tool-improver` 1.0.0 (`claude-sonnet-5-5`, no file access, JSON answer: the new `SKILL.md`, each change with its reason, a summary). It runs in an empty folder; everything it sees is in its task.
- **Its examples** come from the live version's dev runs only: misses are cases with a repeat that missed (one per case, its first missing repeat), shown as the bug file's diff against the commit's parent (cut to 200 lines), where the bug was and its type, and what the tool reported instead; false alarms are shown with the finding and the code around it. Up to 10 of each, drawn in a fixed order (seed 20261213 plus the round number).
- **Its rules are checked before a proposal is saved:** at most twice the current length, the frontmatter's name unchanged, and none of the examples' repository names, file paths, or file names newly in the text. A proposal that breaks them is kept with the round but not saved as a candidate; the round counts as failed.
- **The candidate** is the live version's files with the new `SKILL.md` and the next free minor version, saved as a candidate with source `proposal`. It's evaluated on the dev cases through the evaluation queue (same account, thresholds, and parallel runs), then the gate compares it with the live version.
- **A round can also gate an existing candidate** (e.g. one edited by hand, or the weakened version of step 8) without the improver.
- **Promote** is allowed only after the gate passed and goes through the tool editor (a pull request first when GitHub delivery is set up). **Reject** retires the candidate. Every round is kept in `benchmark/data/experiments/<suite>/<model>/`, with what the improver was shown (`<id>.prompt.md`) and its answer (`<id>.improver.json`); rounds interrupted by the API stopping are marked failed.
- **Resume.** A failed round whose candidate was already saved can be resumed: the candidate is scored again with the Settings page's current Claude account (runs already done are kept) and gated; the improver doesn't run again, so it stays the same round. Added during round 1, when the account was switched to another subscription mid-round; the account doesn't affect results (the model is pinned), only whose plan is used.

Decided after improvement round 1, with the developer, before round 2 (no final-exam result has been used to decide anything):
- **More cases.** With 39 dev cases chance moved a paired catch-rate difference by about ±6–7 points, and only about 12 dev cases had misses to learn from. The suite's new `extension` section appends cases: the first 80 cases and their groups are untouched (the first build's content hash, `7999413a61367d9f...`, is unchanged and checked on every build), and the new ones come only from host commits the first build didn't use, forming their own groups (held-out share 0.27 of the added cases). Added: 14 from js-lingui, 21 from JSqlParser, and 21 from **MapsterMapper/Mapster** (C#, pinned at `cbc1e5f04e6e003744b04f83d4705670a85e459b`; QRCoder had no commits left). Now **136 cases: 11 calibration, 79 dev, 46 held-out**, from 4 repositories (content hash `93e1a5c36c8269d2...`). Repeats stay at 2.
- **Every version already scored is brought up to the new cases** (runs already done are skipped): `correctness-review` 1.1.0 on dev and held-out, `plain-review` 1.0.0 on held-out, and round 1's candidate 1.2.0 on dev, which is then gated again on all 79 dev cases ("Re-score": a gated round can be scored again after the cases grow).
- **The improver sees its earlier attempts.** Running the same improver on nearly the same examples would mostly repeat itself (only 12 misses and 12 false alarms existed, and it's shown 10 of each). So from round 2 the improver is also shown each earlier round from the same live version that wasn't accepted: what it changed and why, how it did on the dev cases (each number before and after, and whether it moved clearly or within chance; which bug types were caught more or less often; how many cases had fewer or more false alarms), and the instructions it proposed. Not shown: the gate's thresholds, the held-out cases, or case contents beyond the examples. `tool-improver` 1.1.0 adds how to use them (build on what helped, rethink what hurt, don't resubmit).

Decided after improvement round 3, with the developer (2026-12-17):
- **The planted-bug study ends here.** All three rounds failed the gate and were rejected, so the final version is the starting one, `correctness-review` 1.1.0, whose final-exam score is already measured. No candidate is scored on the final-exam cases.
- **The weakened version and the hand check move to ADR-0011.** The weakened version is scored on the guided tests (its step 13) instead of going through this gate, and the hand check becomes the check of the test judge, which reads every disagreement with the line rule by hand (its step 12).

Changed before the guided `correctness-review` ran on these cases (2026-12-17, ADR-0011 §11):
- **The commit without the bug can no longer be found from a case's folder.** The folder's branches, tags, reflog, and staged files led to the original commit, which shows the correct code. No version scored so far could run commands, so their results stand. The guided version may run `git log`, `git blame`, and `git show`, so it could have looked the answer up. The change under review and the history before it are the same as before.
