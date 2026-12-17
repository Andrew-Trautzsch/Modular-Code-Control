# ADR-0011: Guided tool improvement (milestone 7, steps 8–13)

- **Status:** Accepted (2026-12-17), before any guided session was run. The rules may be revised after the live trial (step 12) and before the study (step 13). Every revision is recorded at the end of this file with its reason. Results already collected stay as they were.
- **Builds on:** [ADR-0010](0010-evaluation-rules.md), the planted-bug study. Its results stand as the paper's first study. This ADR replaces milestone 7's old step 8.

## Context

MCC is for custom pipelines made of any kind of tool, but its improvement loop only worked for one kind. It scored tools on planted bugs, so it needed a tool that takes a code change and answers with findings. The three rounds run that way left the catch rate at 79.1%. The improver was only asked to do better at something the tool already did well, and it had nothing new to tell the tool.

The developer's idea: the person who owns a tool says what should be better. MCC writes tests from that, improves the tool against them, and shows whether it worked. The guidance is information the tool doesn't have yet, and it can be about anything.

## Decisions

### 1. A session

A session improves **one tool**, starting from its live version. The person gives:
- **What should be better** (required);
- **Guidance** (optional): rules, examples, things that must not change.

Then:
1. The test writer writes the tests.
2. The person edits or removes tests, and approves them **once**. The tests are locked from then on.
3. The current version runs on all the tests.
4. The improver rewrites the instructions from the failed practice tests, and the new version runs on the practice tests. Up to **3 attempts**, each shown the earlier ones.
5. The best attempt runs on the final-check tests.
6. The person promotes or rejects. Nothing is promoted automatically.

The improver may only change `SKILL.md`. In `tool.yaml`, only the version number changes, plus any new permissions the person allowed when approving the tests (revised, see the end).

### 2. The tests

- **What is written:** 4 goals that restate the guidance, 4 tests per goal, and 4 "keep working" tests for things the tool already does and must not lose: 20 tests.
- **A test** is a small made-up situation: a task, files, and (for tools that review changes) the files after the change, with a list of expectations. Everything a test needs is inside it. No code from a real repository is used. Its files must stay inside the test's folder, and can't be ones that configure git or Claude Code (`.git`, `.claude`, `.mcp.json`, `CLAUDE.md`), because those could change how the agent runs.
- **Two kinds of expectation:**
  - *checked by code:* the answer contains or doesn't contain a text, has at most or at least a number of words, or a file was or wasn't changed;
  - *judged:* a plain statement that the test judge passes or fails.
- **The split** is made by code when the tests are approved: for each goal, and for the "keep working" tests, half of the tests (rounded down) are drawn for the **final check** in a fixed order from the session's and the test's ids, and the rest are for **practice**. With all 20 tests that is 10 of each.
- **Enough tests:** a session needs at least 6 practice and 5 final-check tests to start.
- **Who sees what:** the person sees all the tests. The improver never sees the final-check tests or their results.

### 3. Running

- **The pipeline** is one car with one step holding only the tool, with no track. Both versions run in exactly the same setup.
- **The model** is fixed for the whole session: the tool's own, or Haiku when it names none.
- **Repeats:** 2 per test and version.
- Runs go in parallel, pause at the plan's usage thresholds, and retry Claude service errors, as in ADR-0010.
- Each run gets its own temporary folder.

### 4. Judging

- **The judge is its own tool**, `test-judge`. It sees one test, one answer, the files the run changed, and the judged expectations.
- **It isn't told** which version produced the answer, that versions are compared, what the goals are, or what the guidance was.
- **It answers pass or fail per expectation**, quoting the evidence.
- A run that failed or gave an invalid answer fails all its expectations.
- **The person can overrule a verdict** once the session is done. The original verdict is kept, and the paper reports results both with and without overruled verdicts.

### 5. Scoring

- **A test's score** for a version is the share of its expectations that passed, averaged over the repeats.
- **A version's score** is the average over the tests.
- **The comparison** is paired: the same tests for both versions, with a 95% bootstrap interval over the tests (as in ADR-0010).
- **A broken "keep working" expectation** is one that passed in both repeats before and failed in both after. It is looked for in all the "keep working" tests, practice and final check.

### 6. When it stops

- **Before improving:** if the current version already scores at least 90% on the practice tests, the session stops and asks for sharper guidance. There would be too little room to show anything.
- **Attempts** stop early once one scores at least 95% on the practice tests.
- **The best attempt** is the one with the highest practice score, the earliest on a tie. If none beats the current version on the practice tests, the result is "not better" and the final check isn't run.

### 7. The result

From the final-check tests:

| Result | When |
|---|---|
| **Improved** | The score is higher, the interval is entirely above 0, and no "keep working" expectation broke |
| **Looks better** | The score is higher and nothing broke, but the interval includes 0 |
| **Not better** | Anything else |

"Not better" can't be promoted from the session. The page always shows how many tests went up, down, and stayed the same next to the result, and says that the sample is small.

### 8. The agents

All three run on `claude-sonnet-5-5`, with no file access, and answer in JSON checked against a schema:

| Tool | Is given | Answers |
|---|---|---|
| `test-writer` | The person's request and guidance, the tool's `tool.yaml`, `SKILL.md`, and output schema | Goals and tests |
| `guided-improver` | The request and guidance, the goals, the current `SKILL.md`, the failed practice tests with the answers and why they failed, earlier attempts with their practice results | The new `SKILL.md`, each change with its reason and goal, a summary |
| `test-judge` | One test, one answer, the changed files, the judged expectations | Pass or fail with evidence |

- **The improver's rules are checked before a proposal is saved:** at most twice the current length or 6,000 characters, whichever is larger; the frontmatter's name unchanged; no file names from the tests newly in the text, except ones the owner's guidance names and names that every project uses (`README.md`, `package.json`, and the like).
- **`tool-improver` isn't changed**, so the first study can be repeated.

### 9. What can be improved this way

Any tool that takes a task, a code change, files, or nothing, with any output format. In this version:
- tools that need GitHub data (`github:` inputs) are refused, because a test can't supply it yet;
- tracks aren't improved: they are instructions for other tools, with no answer of their own;
- tools that can run commands are allowed, with a warning when the tests are approved. Their commands run on this computer, as in any run.

### 10. Checking the judge (step 12, before the study)

- The judge scores 40 saved reviews from the planted-bug study: 20 that the line rule scored as caught and 20 as missed. The question is whether the answer reports the planted bug.
- Every disagreement is read by hand, since the line rule is known to be wrong sometimes (a bug described correctly at the wrong line).
- **Target: 85% agreement** after that reading. Below it, the judge's instructions are fixed and it is checked on 40 different reviews.
- In the trial session, the developer marks 20 expectations before seeing the judge's verdicts. That agreement is reported too, because being right about bug reviews doesn't prove the judge is right about other work.

### 11. The study (step 13)

- **Three sessions:** `plan`, `correctness-review` (from 1.1.0), and `meeting-summary` (a small tool that has nothing to do with code). The developer writes each one's guidance beforehand.
- **The guidance simply pasted** onto the end of the old `SKILL.md` is scored on the same tests, for all three. It shows whether the improver adds anything over copying and pasting.
- **A deliberately weakened `correctness-review`** is scored on its session's tests. It shows whether the tests notice a worse tool.
- **The improved `correctness-review`** also runs on the planted-bug practice cases, to see whether following the guidance made it worse at finding bugs.
- **Every session is reported**, including any that doesn't improve. A session is only repeated when something other than the tool went wrong, and the log says so.

### 12. What is kept

Each session is kept in `benchmark/data/improvements/<tool>/<id>/`: the guidance, the tests as written and as approved, every prompt, every run and verdict, and every attempt's `SKILL.md` with its reasons. Nothing goes into the database except the saved candidate versions and the runs' telemetry. Reports go to `benchmark/reports/guided/`, and every session is logged in the [study log](../../benchmark/reports/bug-finding/STUDY-LOG.md).

## Limits, to be stated in the paper

- **What it shows:** that a tool follows its owner's guidance better, not that it's better in every way.
- **The same guidance** is behind both the tests and the improvement. The final check shows the improvement carries over to new situations of the same kind, not to goals nobody wrote down.
- **The sample is small.** With 10 final-check tests the bootstrap interval is somewhat too narrow, and "improved" can come from as few as 4 tests going up with none going down. A single session's result is a direction. The paper's claim rests on the three sessions together.
- **All the agents are models from one provider**, so they may share blind spots. The judge check and the developer's own marks are the safeguards.
- **The situations are made up** by a model and simpler than real work.

## Alternatives not chosen

- **Testing on saved real runs.** The most realistic option, but it needs a history of runs to exist, and replaying them costs more. Future work.
- **Improving a whole pipeline at once.** It would be unclear which tool caused a change. Future work.
- **The judge picking the better of two answers.** It can't say what is wrong with an answer, so the improver would have less to learn from.
- **A fixed improvement threshold, as in ADR-0010.** The three results say the same thing without an arbitrary number.

## Revisions

2026-12-17, with the developer, before any session was run:
- **20 tests instead of 15**, 10 for practice and 10 for the final check (it was 10 and 5). The final-check tests decide the result, yet they were the smallest group. They are also the cheaper ones to add: they run on 2 versions, while practice tests run on up to 4. A session now takes at most 120 tool runs instead of 100.

2026-12-17, while building the sessions (step 10), before any session was run:
- **File names are checked against the practice tests only.** Those are the only ones the improver sees, so the only ones it could copy. A refusal is shown to it, so checking the final-check tests would have told it what they contain.
- **A refused proposal uses up an attempt.** It isn't saved or run, and the next attempt is told which rules it broke. One that changes nothing is refused too.
- **The judge's prompts aren't stored.** Each is made only from a saved test and a saved answer, so it can be rebuilt. The writer's and the improver's are stored.
- **A promotion is refused if the tool's live version has changed** since the session started, because the session compared with the old one.

2026-12-17, while building the judge check (step 12), before the judge had run:
- **Which reviews the check uses.** `correctness-review` on the study's practice cases only, so the final-exam cases stay unused. The 20 misses are ones that reported something: a review with no findings can only be judged a miss, so including those would make the agreement look better than it is. Cases whose file is over 40,000 characters are left out, since a test can't have such a file either. The draw is fixed by a hash and spreads over as many cases as possible.
- **The question** is worded like a test's expectation, from the planted change itself: "The answer reports this bug in `file`, around line N: it has `…` where `…` would be right. Reporting only other problems doesn't count."

2026-12-17, with the developer, after the judge check and before any session was run. Their guidance for `correctness-review` (say in which commit a problem started) couldn't be followed by changing `SKILL.md` alone, because the tool may only read files:
- **A request can ask for new permissions.** The test writer lists what the tool isn't allowed to do yet and needs: changing files, or running exactly named commands (`git log`, never "any command"). Using the web can't be asked for, since the tests have no internet.
- **Only the person can allow them**, when approving the tests. Each one is off until ticked, with what it allows and which published pipelines use the tool. Tests that need one that wasn't allowed are left out, and so is a goal that loses all its tests. The session still needs 6 practice and 5 final-check tests.
- **What was allowed goes into every new version of the session**, attempts and pasted guidance alike, so that comparison stays fair. MCC writes it into `tool.yaml`; the improver is told about it but can't add anything. It is shown again before Promote.
- **The current version is tested without the new permissions**, since it doesn't have them. An improvement in a session with new permissions therefore comes from the instructions *and* the permission, and the paper must say so for that session.
- **The current rules a request replaces are listed** when the tests are approved, as information. Replacing a rule is what the person asked for, so it isn't a problem to solve.
- **Tests can have past commits**, with dates and messages, for tools that look at a project's history. `files` is then the first commit. Their dates are fixed, so every run sees the same history.
- **A limit:** a listed command is allowed with any options, and some options do more than look (`git log --output=<file>` writes a file). Listing commands narrows what a tool can do; it doesn't make it harmless.

2026-12-17, with the developer, before any session was run:
- **The session on `plan` counts as study data**, and all three sessions are started together. `plan` was going to be a rehearsal whose result wouldn't count, then be run again. The developer saw no reason to run it twice. If a session shows that something other than the tool is broken, section 11 still applies: it is repeated and the log says so. The rules can no longer be revised between the trial and the study.
- **The guidance** for the three tools is the developer's, worded by Claude (the development assistant) from what they asked for, and shown to them before the sessions.

2026-12-17, after the three sessions and before the developer marked anything:
- **The developer's 20 marks are spread over all three sessions**, not only `plan`, since all three count now. They are drawn by a fixed rule, saved with the answer key before marking (`benchmark/data/judge-checks/marks/key.json`). Tests whose verdicts the developer had already been told about are left out.

2026-12-17, with the developer, after the three sessions (study log, entry 9). **The three sessions keep their results and were not run again under this rule:**
- **A proposal that copies from the practice tests is refused**, not only one that names their files. In the first sessions the improver was told not to copy and did so anyway: two of the three best versions had examples taken from practice tests. Code (`CopiedText`) now looks for five words in a row from a test's situation, or from an expectation when there is a number in them; quoted code; dates; and people's names. What is already in the current instructions or the owner's words is allowed. `guided-improver` 1.1.0 is told about the check.
- **Tried on the six real proposals**, it refuses the three that had copied examples, for exactly those examples. Of the other three, `plan`'s attempts 1 and 3 pass, and attempt 2 is refused only for file names, as before. It was written with these six in view, so how often it refuses wrongly on new ones isn't known.
- **It finds exact copies only.** A reworded example still gets through, so the final check stays the evidence, and practice scores aren't quoted as results.
- **Cleaned copies are compared in the study:** `correctness-review` 1.8.0 and `meeting-summary` 1.3.0 are the best versions with only the copied examples replaced by made-up ones, scored on the same tests.

2026-12-17, before the last two batches of section 11 were run:
- **The weakened version** is the one ADR-0010 §10 describes: `correctness-review` 1.1.0 with its instructions cut down to only report problems it is certain will crash the program. Everything else is as in 1.1.0.
- **What counts as noticing it:** the result against 1.1.0 is "not better", and the final-check score is lower. It is *clearly* noticed if the 95% range of the difference is entirely below zero. The practice score is reported too.
- **The planted-bug cases are run with `correctness-review` 1.8.0**, the cleaned copy, not 1.6.0: it is the one that would be promoted, because its examples aren't copied from tests. It is compared with 1.1.0 on the 79 practice cases, with ADR-0010's numbers. "Worse at finding bugs" means a 95% range entirely on the wrong side of zero, for the catch rate or for false alarms per case.
- **1.8.0 has a permission 1.1.0 didn't** (three git commands), so a difference comes from the instructions and the permission together. The case folders were changed first so git can't show the commit without the bug (ADR-0010, last revision).

2026-12-17, with the developer, after entry 11 of the study log and before any of these sessions was started. **Three more sessions, on vague requests:**
- **Why:** pasting the guidance did about as well as the improver (entry 10). That guidance was specific, so pasting it was already a good instruction. A vague request leaves more to work out.
- **The requests**, one sentence each, worded by Claude (the development assistant) and approved by the developer: `plan`, "Make the plans easier to follow."; `correctness-review`, "Make the reviews more useful."; `meeting-summary`, "Make the summaries more helpful."
- **Same start as the first sessions:** `plan` 1.0.0, `correctness-review` 1.1.0, `meeting-summary` 1.0.0, with new tests. The improver's method is unchanged; it is now `guided-improver` 1.1.0, with the check for copied text.
- **The first three sessions are closed (rejected) to make room**, since a tool can have one open session. That isn't a verdict on their versions, which can still be promoted.
- **The question:** does the improver's best version beat the request simply pasted in? Both are scored on the final-check tests, paired. **"Better than pasting" means the 95% range of the difference over all 30 final-check tests is entirely above zero.** Each tool's own difference is reported too, but doesn't decide it.
- **If a session has no best version to compare** (the current version is already good enough, or no attempt could be scored), that is reported, and the comparison uses the tools that have one.
- **What a win would mean:** the improver is also given the goals the test writer worked out from the request, and the tests come from those same goals. The pasted version gets only the sentence. So this compares MCC's whole process with pasting, not the rewriting alone.
- All three sessions are reported, whatever they show.
