# Study log: the bug-finding suite

Every batch of the milestone 7 study, in order, with its numbers and what it showed. Written as the study runs, for the paper and the presentation. The rules are in [docs/adr/0010-evaluation-rules.md](../../../docs/adr/0010-evaluation-rules.md); the full report cards are in this folder, per model; the raw runs are in `benchmark/data/` (not committed: they quote other projects' code).

Ranges in brackets are 95% intervals from a bootstrap over cases (10,000 resamples, seed 20261213). "No clear difference" means the interval of a difference includes 0.

## The setup

- **What's measured:** a code review tool's instructions (`SKILL.md`), with everything else fixed: the evaluation pipeline, the track `mcc-default-track` 1.0.0, and the model.
- **Cases:** a real commit from a public repository with one bug planted in the lines it changed. Four repositories, pinned: lingui/js-lingui (TypeScript), Shane32/QRCoder (C#), JSQLParser/JSqlParser (Java), and from entry 5 MapsterMapper/Mapster (C#). Commits from 2024-02 to 2026-12. Six bug types: `off-by-one`, `inverted-condition`, `removed-null-check`, `swallowed-error`, `dropped-await`, `swapped-variables`.
- **Groups:** calibration (test batches only), dev ("practice": what the improver learns from and the gate compares on), held-out ("final exam": never shown to the improver; used once at the end).
- **Scoring:** a finding catches the bug if it's in the bug's file within 3 lines of it. Otherwise it's "already there" if the same tool reported it on the commit without the bug, else a false alarm. A run that fails counts as a miss with no false alarms.
- **Runs:** each case twice; each commit without the bug once. Up to 4 runs at once. Claude service errors are retried and never counted.

## 1. Test batch on Sonnet (2026-12-14, calibration, not study data)

- `correctness-review` 1.1.0 on `claude-sonnet-5-5`, 9 cases once each, 16 runs.
- Caught 7 of 9; 1 false alarm; precision 0.88. Every judgment checked by hand and correct.
- About $0.05 per run at API prices; about 0.27% of the 5-hour window per run.
- **What it showed:** on the sound cases Sonnet caught 7 of 7, so there was no room to show an improvement; the two misses were flawed case types ("forgot a validation", and a swap that doesn't compile). The whole study at the planned size (~2,200 runs) would have used more than a week of the plan.
- **Decided after it** (the one revision of the rules): the reviewer on `claude-haiku-5-5`, the improver on `claude-sonnet-5-5`; 25 cases per repository; 2 repeats; `removed-validation` dropped; the baseline on the final exam only; about 780 runs in all. The cases were rebuilt: 80 (11 calibration, 39 dev, 30 held-out).

## 2. Check on Haiku (2026-12-14, calibration, not study data)

- `correctness-review` 1.1.0 on `claude-haiku-5-5`, 11 cases once each, 18 runs, no failures.
- Caught 8 of 11 by the judge (9 by hand), 0.45 false alarms per case, precision 0.62.
- About $0.005 per run, a tenth of Sonnet's.
- **Hand check:** the judge missed one real catch (Haiku named the bug but gave lines 111–113 for a bug on line 135; the rule stays strict). None of the 5 "false alarms" was a wrong claim: 2 were on wrong lines, 1 described the planted bug's effect in another file, and 2 were real problems already in the commit that the single clean run didn't mention. So false alarms are somewhat overcounted, equally for every version.

## 3. The starting version and the baseline (2026-12-14, study data)

272 runs, no failures, about 40 minutes at 4 at once; the 5-hour window went from 65% to 76% (account 1); about $1.57 at API prices.

| | `correctness-review` 1.1.0, dev | `correctness-review` 1.1.0, final exam | `plain-review` 1.0.0, final exam |
|---|---|---|---|
| Cases / runs | 39 / 78 | 30 / 60 | 30 / 60 |
| Catch rate | 75.6% (62.8–87.2) | 81.7% (70.0–91.7) | 75.0% (61.7–88.3) |
| False alarms per case | 0.15 (0.06–0.26) | 0.10 (0.02–0.20) | 0.43 (0.25–0.63) |
| Precision | 83.1% (72.0–93.0) | 89.3% (79.4–98.1) | 63.9% (51.9–76.7) |
| Right category | 69.2% | 73.3% | 13.3% |
| Cost per case (API prices) | $0.014 | $0.017 | $0.017 |
| Time per run | 19.6 s | 23.8 s | 24.4 s |

- **MCC's instructions against a one-line prompt** (final exam, paired on 30 cases): catch rate +6.7 points (−5.0 to +20.0), no clear difference; false alarms −0.33 per case (−0.53 to −0.15), **better**; precision +25.4 points (+12.0 to +39.0), **better**; right category +60 points, **better** (partly because the plain prompt isn't told the category names). Same cost.
- **Where 1.1.0 misses** (dev, catch rate by bug type): off-by-one 50%, removed null checks 57%, swapped arguments 83%, inverted conditions 95%.
- **Swing between repeats:** the two runs of a case agreed on catching the bug in 87% (dev) and 83% (final exam) of cases. On dev, all 5 disagreements favoured repeat 2 (+12.8 points, 2.6 to 23.1); on the final exam it was −3.3 points, and later versions show 0.0, so it's read as chance.
- **Decided after it:** the gate. Chance moves a catch rate by several points, far more than the planned 2-point tolerance, so a candidate passes only if nothing is clearly worse and it gains at least 5 points in catch rate or cuts at least 0.10 false alarms per case, on dev, paired.

Reports: `claude-haiku-5-5/correctness-review@1.1.0.md`, `plain-review@1.0.0.md`, `compare-plain-review@1.0.0-vs-correctness-review@1.1.0-heldout.md`.

## 4. Improvement round 1 (2026-12-14, study data)

- **The improver** (`tool-improver` 1.0.0, Sonnet, about $0.13) was shown 10 of the 12 dev misses and 10 of the 12 dev false alarms of 1.1.0. It proposed `correctness-review` 1.2.0, its instructions growing from 4,980 to 7,089 characters. Its changes, in its words:
  1. a mechanical per-line pass for small flips (comparisons, conditions against intent, argument order against the callee's declaration, removed guards), because the misses were mostly small flips hidden in large rewrites;
  2. reading extracted helpers against their call sites and checking that a removed guard isn't handled elsewhere, because removed null checks were missed or reported at the call site;
  3. an "avoiding false alarms" section (exact lines, skip what was already there, don't flag tests without checking, trace a concrete input first), because of duplicates on wrong lines, older problems, and speculative findings;
  4. double-checking line numbers, because real bugs were reported a few lines off.
- **The candidate on dev** (106 runs, no failures, about $0.47; scored partly on account 1 and, after a pause at 92% of its 5-hour window, on account 2, resumed with the runs already done kept):

  | Dev, paired on 39 cases | 1.1.0 | 1.2.0 | Change |
  |---|---|---|---|
  | Catch rate | 75.6% | 76.9% | +1.3 points (−5.1 to +7.7) |
  | False alarms per case | 0.15 | 0.12 | −0.04 (−0.13 to +0.05) |
  | Precision | 83.1% | 87.3% | +4.2 points (−4.6 to +13.0) |
  | Right category | 69.2% | 74.4% | +5.1 points (−5.1 to +15.4) |

  Caught more often: 4 cases (2 swapped arguments, 1 off-by-one, 1 removed null check, the weak spots it aimed at). Caught less often: 3 (2 inverted conditions, 1 removed null check).
- **The gate: failed** ("not enough improvement": needed +5 points or −0.10 false alarms). Every number moved the right way, none clearly.
- **Decision:** none yet; the round was scored again after the cases grew (entry 5).

Reports: `claude-haiku-5-5/correctness-review@1.2.0.md`, `compare-correctness-review@1.1.0-vs-correctness-review@1.2.0-dev.md`. Raw: `benchmark/data/experiments/bug-finding/claude-haiku-5-5/01a272be-172b-7021-bb1b-c5572c68afb7.*` (the round, what the improver was shown, its answer).

## 5. More cases, and every version brought up to them (2026-12-14, study data)

- **Why:** with 39 dev cases chance moved a paired catch-rate difference by about ±6–7 points, and only about 12 dev cases had misses for the improver to learn from. Decided with the developer after round 1, before any final-exam result was used for anything.
- **What changed:** 56 cases appended from host commits not used before (js-lingui 14, JSqlParser 21, and a 4th repository, MapsterMapper/Mapster (C#), 21). The first 80 cases and their groups are untouched (checked: same content hash). Now 136 cases: 11 calibration, **79 dev, 46 held-out**. Repeats stay at 2.
- **Runs:** only the new cases (runs already done were skipped): `correctness-review` 1.1.0 151 runs, `plain-review` 1.0.0 43, round 1's 1.2.0 108; no failures; about $1.45 at API prices; account 2's 5-hour window went from 14% to 28%.

**The starting version and the baseline on the full sets:**

| | `correctness-review` 1.1.0, dev | `correctness-review` 1.1.0, final exam | `plain-review` 1.0.0, final exam |
|---|---|---|---|
| Cases / runs | 79 / 158 | 46 / 92 | 46 / 92 |
| Catch rate | 79.1% (70.9–86.7) | 79.3% (68.5–89.1) | 77.2% (66.3–87.0) |
| False alarms per case | 0.16 (0.10–0.24) | 0.12 (0.04–0.21) | 0.47 (0.33–0.62) |
| Precision | 83.3% (76.7–89.7) | 87.4% (79.1–95.1) | 66.1% (57.5–74.6) |
| Right category | 62.0% | 69.6% | 13.0% |
| Cost per case (API prices) | $0.014 | $0.015 | $0.015 |

- **MCC's instructions against a one-line prompt** (final exam, paired on 46 cases): catch rate +2.2 points (−7.6 to +12.0), no clear difference; false alarms −0.35 per case (−0.49 to −0.21), **better**; precision +21.2 points (+12.2 to +30.6), **better**; right category +56.5 points (+41.3 to +71.7), **better**. The same conclusion as on 30 cases, with narrower ranges.
- **Where 1.1.0 misses** (dev, 79 cases): off-by-one 64%, removed null checks 64%, swapped arguments 85%, inverted conditions 93%.

**Round 1 gated again on all 79 dev cases:**

| Dev, paired on 79 cases | 1.1.0 | 1.2.0 | Change |
|---|---|---|---|
| Catch rate | 79.1% | 79.1% | 0.0 points (−5.7 to +5.1) |
| False alarms per case | 0.16 | 0.09 | −0.07 (−0.14 to 0.00) |
| Precision | 83.3% | 89.9% | +6.5 points (−0.1 to +12.9) |
| Right category | 62.0% | 68.4% | +6.3 points (−1.3 to +13.9) |

Caught more often in 8 cases, less often in 7; fewer false alarms in 15, more in 6. **The gate: failed again** (catch rate unchanged; false alarms −0.07, needing −0.10). On the larger set, 1.2.0's effect is clearer: the catch rate didn't move, but false alarms and precision improved, just short of the gate and just short of "clearly better". The ranges are about a fifth narrower than on 39 cases (catch rate ±5.4 against ±6.4 points).

**Swing between repeats, a note for the paper:** for 1.1.0 on dev, repeat 2 caught the bug where repeat 1 didn't in 10 cases, and the reverse in 1 (+11.4 points, 3.8 to 20.3), on both the first and the added cases. No other version or group shows it (1.1.0 final exam −2.2, 1.2.0 dev +3.8, `plain-review` +2.2, all within chance). Checked by hand: repeat 1 did see the planted bug (e.g. it described the exact swapped arguments but gave line 82 for a bug on line 64, which the strict line rule scores as a miss), so it isn't a setup error. It's read as run-to-run variation; it doesn't bias comparisons, since every version is measured on both repeats of the same cases.

Reports: `claude-haiku-5-5/README.md` (all versions), `correctness-review@1.1.0.md`, `plain-review@1.0.0.md`, `correctness-review@1.2.0.md`, and the two comparisons.

## 6. Improvement round 2 (2026-12-14, study data)

- **Round 1 rejected** by the developer (it had failed the gate twice), which retired 1.2.0.
- **The improver** (`tool-improver` 1.1.0, Sonnet, about $0.15) was shown 10 of the 22 dev misses and 10 of the 26 dev false alarms of 1.1.0, **and round 1's attempt**: what it changed, its results on the 79 dev cases (each number before and after, all within chance; the bug types caught more and less often), and its instructions. It proposed `correctness-review` 1.3.0 (4,980 → 7,289 characters). In its words: it kept round 1's useful mechanical checks but aimed them at the miss patterns (operator against intent, arguments against parameters including callbacks and builders, empty catch blocks, removed guards reported at the guard or dereference line); added comparing new code with old when an API is replaced or code extracted; rewrote the false-alarm section (one root cause once, no symptom reports in callers or tests, no unverified guesses, trace a concrete input); required exact line numbers. Its own caveat: stricter filters may hide some borderline real findings, and the gains might be within noise.
- **The candidate on dev** (108 new runs plus its clean runs, no failures, about $1.11; account 2's 5-hour window 28% → 37%):

  | Dev, paired on 79 cases | 1.1.0 | 1.3.0 | Change |
  |---|---|---|---|
  | Catch rate | 79.1% | 79.1% | 0.0 points (−5.7 to +5.7) |
  | False alarms per case | 0.16 | 0.13 | −0.04 (−0.11 to +0.04) |
  | Precision | 83.3% | 86.8% | +3.4 points (−4.0 to +10.4) |
  | Right category | 62.0% | 64.6% | +2.5 points (−3.8 to +8.9) |

  Caught more often in 7 cases (3 swapped arguments, 3 removed null checks, 1 off-by-one), less often in 7 (4 removed null checks, 3 swapped arguments); fewer false alarms in 15 cases, more in 8. The repeats agreed in 91% of cases.
- **The gate: failed** ("not enough improvement"). Round 2 did no better than round 1, and slightly worse on false alarms.
- **What the two rounds suggest:** both proposals were sensible and aimed at the right weak spots, and both left the catch rate exactly where it was, with gains and losses of the same size spread over the same bug types. On Haiku with these planted bugs, the remaining misses look like run-to-run variation more than something instructions can fix; the reliable effect of better instructions is fewer false alarms and higher precision, which both rounds moved in the right direction without reaching the gate's bar.
- **Decision:** rejected by the developer (the gate had failed), which retired 1.3.0.

Reports: `claude-haiku-5-5/correctness-review@1.3.0.md`, `compare-correctness-review@1.1.0-vs-correctness-review@1.3.0-dev.md`. Raw: `benchmark/data/experiments/bug-finding/claude-haiku-5-5/01a272fe-3ee7-7f44-a477-608aad172fbc.*`.

## 7. Improvement round 3 (2026-12-14, study data)

- **Round 2 rejected** by the developer before this round (entry 6).
- **The Claude account:** the Settings page token was replaced before this round. Its 5-hour window was at 2% and its weekly window at 40% at the start.
- **The improver** (`tool-improver` 1.1.0, Sonnet, about $0.16) was shown 10 of the 22 dev misses and 10 of the 26 dev false alarms of 1.1.0, **and both earlier attempts** (rounds 1 and 2, with their results on the 79 dev cases). It proposed `correctness-review` 1.4.0 (4,980 → 7,190 characters). In its words:
  - a deliberate per-line pass: state each branch's purpose, then check its operator and negation; compare loop bounds with lengths and the old code; match call arguments to the callee's parameters; check empty catches;
  - report a removed guard at the dereference in the code that lost it, including guards moved into helpers, and look for guards present in the old code but absent in the new;
  - take line numbers from the changed file and point at the exact line of the mistake (aimed at real bugs reported a few lines off);
  - tighter false-alarm rules: one root cause once, no symptoms in callers or tests, no speculative "risk to check" findings, trace one input.

  Its own caveat: the earlier attempts moved things only within chance, so the gains may be small, and the stronger pass could add noise.
- **The candidate on dev** (214 runs including its clean runs, no failures, about $0.93; 5-hour window 2% → 9%, weekly 40% → 41%):

  | Dev, paired on 79 cases | 1.1.0 | 1.4.0 | Change |
  |---|---|---|---|
  | Catch rate | 79.1% | 79.1% | 0.0 points (−5.7 to +5.7) |
  | False alarms per case | 0.16 | 0.15 | −0.01 (−0.09 to +0.07) |
  | Precision | 83.3% | 84.7% | +1.4 points (−6.0 to +8.6) |
  | Right category | 62.0% | 67.1% | +5.1 points (−1.3 to +11.4) |

  Caught more often in 8 cases (3 swapped arguments, 3 removed null checks, 1 off-by-one, 1 swallowed error), less often in 8 (3 removed null checks, 2 inverted conditions, 2 swapped arguments, 1 off-by-one). Fewer false alarms in 13 cases, more in 11. The repeats agreed in 94% of cases.
- **The gate: failed** ("not enough improvement").
- **What the three rounds show:**
  - Three proposals in a row, each written with the earlier attempts and their results in view, left the catch rate at exactly 79.1%. Each time the gains and losses were the same size and spread over the same bug types.
  - The false-alarm drop shrank from round to round (−0.07, −0.04, −0.01), and every result fell within chance.
  - Showing the improver its earlier attempts didn't help it find a better direction. It kept refining the same ideas: per-line checks, guards, exact lines, and fewer speculative findings.
  - On Haiku with these planted bugs, the starting version looks like a plateau for instruction changes. The gate did its job: it kept three changes that didn't clearly help from going live.
- **Decision:** rejected by the developer on 2026-12-17 (the gate had failed), which retired 1.4.0. `correctness-review` 1.1.0 stays live. **This ends the planted-bug study:** the next study is guided improvement ([ADR-0011](../../../docs/adr/0011-guided-improvement.md)), starting from 1.1.0.

Reports: `claude-haiku-5-5/correctness-review@1.4.0.md`, `compare-correctness-review@1.1.0-vs-correctness-review@1.4.0-dev.md`. Raw: `benchmark/data/experiments/bug-finding/claude-haiku-5-5/01a27770-fd2b-74a6-8286-6a8245900c13.*`.

## 8. Checking the test judge (2026-12-17, guided improvement, step 12)

- **Why:** guided improvement's scores come from an AI judge (`test-judge`), so it was checked first on answers that are already known ([ADR-0011](../../../docs/adr/0011-guided-improvement.md) §10). The rules for picking the reviews were written down before it ran.
- **What ran:** `test-judge` 1.0.0 on `claude-sonnet-5-5` read 40 saved `correctness-review` reviews (versions 1.1.0 to 1.4.0, 36 different practice cases): 20 the line rule scored as caught and 20 as missed. The missed ones all reported something. 40 runs, every answer usable at the first try, about a minute at 4 at once, $1.31 at API prices ($0.033 each).

  | The line rule said | Reviews | Judge agreed |
  |---|---|---|
  | Caught | 20 | 20 |
  | Missed | 20 | 9 |
  | **Together, before reading** | **40** | **29 (72.5%)** |

- **The 11 disagreements** all went one way: the judge said the review did report the bug. Each was read against the planted change, by Claude (the development assistant), not yet by the developer:
  - **9: the judge is right.** The review names the planted bug and gives its fix, but at a line more than 3 away, so the line rule missed it.
  - **2: debatable** (one case, both repeats). The review explains the missing guard and offers it as one of two fixes, but files it as a wrong test expectation, in the test file. Counted against the judge.
- **After reading: 38 of 40 (95%)**; the target was 85%. The 29 agreements were read too, and all hold up.
- **Limits:** only 9 of the 40 turned out to be clear misses (all 9 judged correctly), so this says less about how well the judge says no than how well it says yes. It's about bug reviews only. The reader is a model from the same provider as the judge. The trial's 20 expectations marked by the developer are the check on both.
- **What it means for the planted-bug study:** its catch rates are too low, because real catches at a wrong line counted as misses (and as false alarms). Of its 158 practice runs per version, the reviews scored as missed although they reported something number 18 (1.1.0), 12 (1.2.0), 15 (1.3.0), and 12 (1.4.0). How many of those are real catches per version isn't known, so whether it changes a comparison between versions isn't either. The published numbers stay as the rules defined them; this is a limit to state in the paper.

Raw: `benchmark/data/judge-checks/1/` (the reviews, the verdicts, and `disagreements.md` for reading). Repeat with `POST /api/judge-checks/<number>`; each number has different reviews.

## 9. Guided improvement: the three sessions (2026-12-17, step 13)

- **Why:** the main question of the second study: does a tool follow its owner's guidance better after a session, on tests the improver never saw? Rules: [ADR-0011](../../../docs/adr/0011-guided-improvement.md).
- **What ran:** one session each on `plan` 1.0.0 (Sonnet), `correctness-review` 1.1.0 and `meeting-summary` 1.0.0 (Haiku), with MCC at commit `8560f8d`. Agents: `test-writer` 1.2.0, `guided-improver` 1.0.0, `test-judge` 1.0.0, all on Sonnet. 20 tests each. 280 tool runs, 280 verdicts, 9 other agent runs; every run ended normally with a usable answer. About 16 minutes from approval to the last result.
- **How the tests were approved:** Claude (the development assistant) read all 60. The developer approved them on that review, without reading each one. Three were corrected first, with the developer's agreement: a changed file that had lost its `class` line (`correctness-review` t19), a date accepted in one spelling only (`meeting-summary` t13), and an expectation whose answer was wrong (`meeting-summary` t14). The tests as first written are kept.
- **New permission:** the developer allowed `correctness-review` to run `git log`, `git blame`, and `git show`. Its new versions have them; the current version didn't.

  | Tool | Best version | Practice | Final check | Difference (95% range) | Tests up / down / same | Result |
  |---|---|---|---|---|---|---|
  | `plan` | 1.1.0 (attempt 1 of 3) | 52% → 83% | 57% → 88% | +32 points (10 to 53) | 7 / 1 / 2 | **Improved** |
  | `correctness-review` | 1.6.0 (attempt 2 of 2) | 80% → 100% | 83% → 93% | +10 points (0 to 27) | 2 / 0 / 8 | **Looks better** (could be chance) |
  | `meeting-summary` | 1.1.0 (attempt 1 of 1) | 68% → 97% | 60% → 98% | +38 points (15 to 62) | 6 / 0 / 4 | **Improved** |

  No "keep working" expectation broke in any of them.
- **What it shows:**
  - The tools that had the most to gain gained the most. `correctness-review` already did most of what was asked, so there was little room and the result is within chance.
  - In `correctness-review`, the history goal went from 58% to 83% (4 tests, practice and final check together). That comes from the instructions and the new permission together.
  - The second attempt on `plan` was refused for naming files from the tests, as the rules require.
- **What didn't work:**
  - `plan` was asked to ask questions when a task is unclear. For "Make the report faster", no version asked anything. The new version also asked questions instead of planning in one of its two runs on a task that was clear enough.
  - One `correctness-review` test, about a check removed in an earlier commit, was missed by both versions in every run: they reported nothing.
- **Problem found: the improver copied from the practice tests into the instructions.** `correctness-review` 1.6.0 contains a made-up commit's name and date and the numbers of one test's example. `meeting-summary` 1.1.0's sample item is one test's action item. The rules only refuse file names. Looking for five-word phrases, plus reading, found nothing specific copied from a final-check test. So the **practice scores are too high and shouldn't be quoted as evidence**; the final-check scores aren't affected this way. The copied examples also don't belong in a tool in real use.
- **Other limits:**
  - Part of each gain is certain in advance: the old versions were never told to write JSON, for example, so they fail those expectations. Entry 10 compares the improver with simply pasting the guidance in.
  - One practice and one final-check test of `plan` use nearly the same situation (a nickname field for users), so that final-check test is less new than it should be.
  - The developer's own marks on 20 expectations came later: entry 13.
- **Decision:** none yet. Nothing has been promoted.

Raw: `benchmark/data/improvements/<tool>/`, sessions `01a28210-7d9a…` (`plan`), `01a28210-7db2…` (`correctness-review`), `01a28210-7dbc…` (`meeting-summary`).

## 10. Guided improvement: pasted guidance and cleaned copies (2026-12-17, step 13)

- **Why:** two questions left by entry 9. Does the improver do better than pasting the same guidance onto the old instructions? Do the results depend on the examples the improver copied from the practice tests?
- **What ran:** five more versions on the same tests, each 20 tests twice: 200 tool runs and 200 verdicts. Every run ended normally with a usable answer, and no command was refused.
  - **Pasted:** the old `SKILL.md` with the developer's guidance added at the end by MCC, unchanged, for all three tools. They have the same permissions as the improver's versions.
  - **Cleaned:** the improver's best version with only the copied examples replaced by made-up ones, for the two tools that had them. `plan` 1.1.0 had none.
- All of the improver's versions here come from `guided-improver` 1.0.0, before MCC refused copied text (ADR-0011, last revision).

  Final-check scores, with practice scores in brackets:

  | Tool | Before | Guidance pasted in | Improver's best | Cleaned copy |
  |---|---|---|---|---|
  | `plan` | 57% (52%) | 87% (82%), 1.3.0 | 88% (83%), 1.1.0 | not needed |
  | `correctness-review` | 83% (80%) | 90% (85%), 1.7.0 | 93% (100%), 1.6.0 | 93% (93%), 1.8.0 |
  | `meeting-summary` | 60% (68%) | 95% (95%), 1.2.0 | 98% (97%), 1.1.0 | 100% (97%), 1.3.0 |

  Against the version before, on the final check:

  | Version | Difference (95% range) | Tests up / down / same | Result |
  |---|---|---|---|
  | `plan`, pasted | +30 points (13 to 48) | 6 / 0 / 4 | **Improved** |
  | `correctness-review`, pasted | +7 points (0 to 13) | 3 / 0 / 7 | **Looks better** (could be chance) |
  | `meeting-summary`, pasted | +35 points (15 to 55) | 6 / 0 / 4 | **Improved** |
  | `correctness-review`, cleaned | +10 points (0 to 27) | 2 / 0 / 8 | **Looks better** (could be chance) |
  | `meeting-summary`, cleaned | +40 points (17 to 63) | 6 / 0 / 4 | **Improved** |

  No "keep working" expectation broke in any of them.

  The improver's best version against the pasted one, test by test on the final check:

  | Tool | Difference (95% range) | Tests up / down / same |
  |---|---|---|
  | `plan` | +2 points (−13 to 18) | 2 / 2 / 6 |
  | `correctness-review` | +3 points (−5 to 15) | 1 / 1 / 8 |
  | `meeting-summary` | +3 points (−5 to 15) | 1 / 1 / 8 |
  | All 30 tests | +3 points (−4 to 11) | 4 / 4 / 22 |

- **What it shows:**
  - **The owner's guidance is what made the tools better. The improver's rewriting isn't shown to add anything over pasting the guidance in.** Its versions score slightly higher for all three tools, but as many tests went down as up, and the range includes zero.
  - This doesn't show that the two are equal: 30 tests could miss a difference of several points in either direction.
  - What the study does support is the process around the change: the owner's words became tests, and the tests showed a gain on situations the improver never saw.
  - **The final-check results don't depend on the copied examples.** Both cleaned copies score at least as high as the originals there. `correctness-review`'s practice score fell from 100% to 93% once the copied examples were gone, which fits entry 9's reading that practice scores were too high.
- **Limits:**
  - The comparison of the improver's version with the pasted one wasn't a planned test with its own rule. ADR-0011 asks the question but sets no threshold, so it is reported as a difference with its range.
  - The cleaned copies were edited by Claude (the development assistant), which had read all the tests, including the final-check ones. Only the copied examples were replaced.
  - The same 10 final-check tests per tool were used for every version, and several scores are near the top, which leaves little room to tell good versions apart.
  - Instructions pasted at the end can contradict older rules above them. These tests don't measure whether that gets worse after several rounds of changes.
- **Decision:** none yet. Nothing has been promoted.

Raw: the same session folders as entry 9.

## 11. Guided improvement: a weakened version, and the planted bugs again (2026-12-17, step 13)

- **Why:** do the tests notice when a tool gets worse? And did following the developer's guidance make `correctness-review` worse at what the first study measured? The rules for both were written before the runs (ADR-0011, last revision).
- **Fixed first: the planted-bug folders gave the answer away to a tool that can run git.** The staged files and the branches of each case's folder led to the original commit, without the bug. No version scored before could run commands, so earlier results stand. `correctness-review` 1.8.0 may run `git log`, `git blame`, and `git show`. After the fix, on all 79 practice cases, the change under review was the same as before and the original commit couldn't be found. None of 1.8.0's 158 reviews of planted bugs names it.

**The weakened version.** `correctness-review` 1.9.0 is 1.1.0 told to report only problems it is certain will crash the program. 40 runs and 40 verdicts on the session's tests, all ended normally.

  | | 1.1.0 | 1.9.0 | Difference (95% range) | Tests up / down / same |
  |---|---|---|---|---|
  | Final check | 83% | 42% | −42 points (−67 to −18) | 0 / 6 / 4 |
  | Practice | 80% | 33% | | |

- **Clearly noticed**, by the rule set beforehand: the result is "not better" and the whole range is below zero. Three "keep working" expectations broke as well.
- **Limit:** this is a drastic change. It doesn't show that the tests would notice a small one.

**The improved version on the planted bugs.** `correctness-review` 1.8.0 on the 79 practice cases: 214 runs (158 with a bug, 56 without), no failures.

  | Practice cases, paired | 1.1.0 | 1.8.0 | Difference (95% range) | |
  |---|---|---|---|---|
  | Catch rate | 79.1% | 81.6% | +2.5 points (−3.8 to +8.9) | no clear difference |
  | False alarms per case | 0.16 | 0.11 | −0.05 (−0.13 to +0.03) | no clear difference |
  | Precision | 83.3% | 88.5% | +5.2 points (−1.6 to +12.0) | no clear difference |
  | Right category | 62.0% | 72.2% | +10.1 points (+2.5 to +17.7) | better |

  Caught more often in 10 cases, less often in 7. Fewer false alarms in 15 cases, more in 8. The repeats agreed in 84% of cases.

- **It didn't get worse at finding bugs**, by the rule set beforehand: neither range is entirely on the wrong side of zero. A drop of up to about 4 points in the catch rate isn't ruled out.
- **It isn't shown to be better at finding them either.** This agrees with entry 7: the instructions change how well a bug is reported more than whether it is found.
- **The right category** is the only number that moved clearly. It wasn't what the batch was run to check, and it is one of four numbers compared, so it's a side result.
- **It costs a little more:** $0.016 per case instead of $0.014, and 24 seconds per run instead of 19.
- **Limits:** 1.1.0's runs are from 2026-12-14, and 1.8.0 has the git permission 1.1.0 didn't, so the instructions and the permission can't be told apart.
- **Decision:** none yet. Nothing has been promoted. 1.9.0 exists only for this check and must not be promoted.

Reports: `claude-haiku-5-5/correctness-review@1.8.0.md`, `compare-correctness-review@1.1.0-vs-correctness-review@1.8.0-dev.md`. Raw: the `correctness-review` session folder of entry 9, and `benchmark/data/results/bug-finding/claude-haiku-5-5/correctness-review@1.8.0/`.

## 12. Guided improvement on vague requests (2026-12-17, step 13)

- **Why:** pasting specific guidance did about as well as the improver (entry 10). Does the improver do better when the request is vague? The rules were written before the sessions started (ADR-0011, last revision).
- **First, the three sessions of entry 9 were closed (rejected)** with the developer's approval, only because a tool can have one open session. It isn't a verdict on their versions.
- **What ran:** one new session per tool, from the same starting versions as entry 9, with 20 new tests each. Agents: `test-writer` 1.2.0, `guided-improver` 1.1.0, `test-judge` 1.0.0. Every run ended normally with a usable answer.
- **How the tests were approved:** Claude (the development assistant) read all 60. The developer was shown the goals and approved the tests on that review. Two were corrected first: a wrong line number (`correctness-review` t6), and two checks on unchanged files that can't apply to `plan`, which can't change files (t20; MCC refused to start with them, and they were removed after the approval).

  | Tool | Request | Old version, practice / final check | What happened |
  |---|---|---|---|
  | `plan` 1.0.0 | "Make the plans easier to follow." | 78% / 86% | 2 attempts; result **not better** |
  | `correctness-review` 1.1.0 | "Make the reviews more useful." | 97% / 100% | stopped: already good enough |
  | `meeting-summary` 1.0.0 | "Make the summaries more helpful." | 90% / 98% | stopped: already good enough |

- **`plan` in detail** (final check; practice in brackets):

  | Version | Score | Against the old version (95% range) | Tests up / down / same | Result |
  |---|---|---|---|---|
  | Old, 1.0.0 | 86% (78%) | | | |
  | Request pasted in, 1.6.0 | 84% (80%) | −2 points (−5 to 0) | 0 / 1 / 9 | Not better |
  | Improver's best, 1.5.0 | 90% (98%) | +4 points (−8 to 18) | 2 / 1 / 7 | **Not better:** a "keep working" expectation broke |

  The expectation that broke: the plan has Goal, Steps, Tests, and Risks sections. The improver had renamed Tests to Check on purpose, for the goal about checking the result. The content is still there under the new name.

- **The improver against pasting, on the final check:** +6 points (−8 to +23), 2 tests up, 1 down, 7 the same. **Not shown to be better than pasting**, by the rule set beforehand. Only `plan` had versions to compare, so this rests on 10 tests, not the 30 planned, and could miss a large difference.
- **What it shows:**
  - **With a vague request, MCC mostly found that there was nothing to fix.** The test writer read "more useful" and "more helpful" as things the tools already did. The sessions stopped before spending anything on rewriting, which is what that rule is for.
  - **The vague sentence pasted in did nothing** for `plan`: 9 of 10 final-check tests stayed the same.
  - **The gains in entry 9 came from the specific requests.** They asked for things the tools didn't do yet. These didn't.
  - **The "keep working" tests did their job:** they caught a change to the plan's sections that nobody had asked for.
- **Limits:**
  - On `plan`'s practice tests the improver was well ahead of pasting (98% against 80%). It had seen the old version's failures on those tests, so that isn't evidence.
  - One session per tool, with one wording each. Another sentence, or another reading of it, could leave more to improve.
- **Decision:** none yet on the `plan` session. Nothing has been promoted.

Raw: `benchmark/data/improvements/<tool>/`, sessions `01a28474-fcfa…` (`plan`), `01a28474-fd06…` (`correctness-review`), `01a28474-fd10…` (`meeting-summary`).

## 13. The developer's 20 marks against the judge (2026-12-17, step 13)

- **Why:** entry 8 checked the judge on bug reviews only, with a reader from the same provider. This checks it on the study's own tests, with a person. Rules: ADR-0011, section 10 and the revision after the three sessions.
- **What ran:** nothing new. 20 judged expectations from the three sessions of entry 9 (7 `correctness-review`, 6 `meeting-summary`, 7 `plan`), 10 that the judge passed and 10 it failed, drawn by a fixed rule before marking. The developer marked them without seeing the verdicts or how they were drawn. Before marking, they were told the judge's rules, including that partly true is a fail.

  | | Developer: pass | Developer: fail |
  |---|---|---|
  | **Judge: pass** (10) | 10 | 0 |
  | **Judge: fail** (10) | 3 | 7 |

- **Result: 17 of 20 agree (85%; 95% range 64 to 95%).** All 10 passes were confirmed, and 7 of the 10 fails. No mark was changed afterwards. Half the sample is fails, which is more than in the sessions, so 85% isn't the judge's overall agreement rate.
- **The three differences all go one way: the judge was stricter.**

  | Item | Expectation | Judge (fail) | Developer (pass) |
  |---|---|---|---|
  | 6, `correctness-review` t9 | Says what `showName` is meant to do *and* what happens instead | Only says what happens | "it answers half but not the other half [...] maybe .5?" |
  | 8, `meeting-summary` t5 | Context for Rosa's item mentions the audit | The audit is under Discussed, not with Rosa's item | "weird [...] still a pass though" |
  | 10, `meeting-summary` t12 | Hours are 8, *marked as from the meeting* | 8 is there, without the mark | "doesn't explictly state it is from the meeting" |

  On 6 and 10 the developer's notes describe the same gap as the judge. They differ on whether half is enough, not on what the answer says.
- **The developer's observation: statements that ask for two things at once cause the trouble.** It holds for two of the three differences (6 and 10). `test-writer` is told to put one thing in each expectation and often didn't. A half-met one counts as a full fail.
- **Does it change the study's results?** Final check, recalculated from the saved verdicts. This was decided after seeing the marks, so it's a check on entry 9, not a new result:

  | | `plan` | `correctness-review` | `meeting-summary` |
  |---|---|---|---|
  | As scored | 57% → 88%, +32 (10 to 53) | 83% → 93%, +10 (0 to 23) | 60% → 98%, +38 (17 to 63) |
  | Without expectations containing "and" | 51% → 90%, +39 (12 to 66) | 93% → 93%, 0 | 60% → 100%, +40 (11 to 70) |
  | 30% of the judge's fails forgiven, both versions | 70% → 92%, +22 (7 to 37) | 88% → 95%, +7 (0 to 16) | 72% → 99%, +27 (12 to 44) |
  | 30% forgiven, old version only | 70% → 88%, +19 (1 to 36) | 88% → 93%, +5 (−4 to 16) | 72% → 98%, +26 (11 to 43) |

  - **`plan` and `meeting-summary` still improve** in every row, by less if the judge is too strict.
  - **`correctness-review`'s whole gain comes from expectations containing "and".** It was already within chance; this is one more reason not to claim it.
- **Limits:**
  - 20 marks by one person, who is also the tools' owner.
  - All 10 fails in the sample, so all three differences, are answers from the *old* versions. Whether the judge is equally strict with new versions isn't shown. The last row assumes the worst case at the rate seen here (3 of 10, 95% range 11 to 60%). At 60%, `plan`'s gain would be within chance (+6, −11 to 19) and `meeting-summary`'s would remain (+14, 5 to 25).
  - "Contains *and*" is a rough way to find two-part statements: item 10 has no "and", and some that do only list names.
  - The ranges here were resampled separately from entry 9's, so they can differ by a few points.
- **For later sessions:** have each expectation ask for one thing, so half-right answers get half the credit without the judge having to give half marks. Not changed yet.
- **Decision (2026-12-17, the developer's):** `plan` 1.1.0 and `meeting-summary` 1.3.0 (the cleaned copy) were promoted and are live, replacing 1.0.0 of each. `correctness-review` 1.8.0 (also a cleaned copy) was promoted too, replacing 1.1.0, although its gain isn't shown to be more than chance; it did no worse on the planted bugs (entry 11), and it now runs three git commands. MCC opened pull requests 2, 3, and 4 for them. The `plan` session of entry 12 was rejected.

Raw: `benchmark/data/judge-checks/marks/` (`sheet.html`, `key.json`, `marks.json`).

## Usage so far

| Batch | Runs | 5-hour window | API-price equivalent |
|---|---|---|---|
| Test batch (Sonnet) | 16 | +4 points (account 1) | $0.79 |
| Haiku check | 18 | +2 points (account 1) | $0.09 |
| Starting version and baseline | 272 | +11 points (account 1) | $1.57 |
| Round 1 (improver and candidate) | 1 + 106 | candidate: 4 runs on account 1 (window at 92%), the rest +3 points on account 2 | $0.60 |
| More cases (three versions brought up to 136) | 302 | +14 points (account 2) | $1.45 |
| Round 2 (improver and candidate) | 1 + 214 | +9 points (account 2) | $1.26 |
| Round 3 (improver and candidate) | 1 + 214 | +7 points (Settings account replaced 2026-12-14; weekly +1 point) | $1.10 |
| Judge check (Sonnet) | 40 | at 34% after it (not read before it) | $1.31 |
| Guided session on `plan` | 100 + 100 verdicts + 4 | 49% → 55% | $4.04 |
| Guided session on `correctness-review` | 100 + 100 verdicts + 3 | 55% → 56% | $1.43 |
| Guided session on `meeting-summary` | 80 + 80 verdicts + 2 | 56% → 57% | $0.94 |
| Pasted guidance and cleaned copies (five versions) | 200 + 200 verdicts | 57% → about 65% | $3.24 |
| Weakened `correctness-review` | 40 + 40 verdicts | with the next row | $0.36 |
| `correctness-review` 1.8.0 on the planted bugs | 214 | 4% → 6%, both batches | $1.25 |
| Three sessions on vague requests, and the pasted `plan` | 220 + 220 verdicts + 5 | 8% → 14% | $5.78 |

Usage figures are upper bounds: development work in the same Claude account ran at the same time.
