# MCC benchmark

Builds benchmark cases: known bugs at exact locations, used to measure how many bugs each tool version catches
(PROJECT_CONTEXT.md §10.3, [ADR-0003](../docs/adr/0003-python-for-benchmark-tooling.md)).

- **Seeded cases** are bugs planted on purpose by the mutation injector.
- **SZZ cases** are real bugs found in a repository's git history.
- Every case is labelled **dev** (used while improving tools) or **heldout** (only for the final evaluation).
  Cases in the same `split_group` (e.g. all mutations of one file) always share a split, so similar cases can't
  leak across.

Generated cases go in `benchmark/data/`, which git ignores: they contain code from the repositories they came from.

**Milestone 7's study** follows [ADR-0010](../docs/adr/0010-evaluation-rules.md). Its suite is defined in [`suites/bug-finding.yaml`](suites/bug-finding.yaml): the repositories (pinned), how cases are made, the groups, and the evaluation pipeline. The repositories are cloned read-only into `data/repos/`.

## Setup

```powershell
cd benchmark
python -m venv .venv
.venv\Scripts\python -m pip install -e ".[dev]"
.venv\Scripts\python -m pytest
```

## Commands

```powershell
.venv\Scripts\python -m mcc_bench validate data\cases.jsonl   # report every problem in a cases file
.venv\Scripts\python -m mcc_bench stats data\cases.jsonl      # counts by source, split, language, defect type
```

## Test suites (milestone 7)

A suite file (`suites/<name>.yaml`) says which repositories to use, pinned at a commit, and how cases are made from them. For `bug-finding`, each case is a **real commit from the repository's history with one bug planted in lines that commit changed**, so a reviewer has to find it among normal work.

```powershell
.venv\Scripts\python -m mcc_bench survey suites\bug-finding.yaml   # check the repositories: code, history, host commits, places to plant
.venv\Scripts\python -m mcc_bench build suites\bug-finding.yaml    # make the cases
```

- **Clones:** both commands clone missing repositories into `data/repos/`, read-only (`--no-clone` makes them fail instead).
- **Output:** `build` writes `data/cases/<suite>.jsonl` and `<suite>.manifest.json`. The manifest records the pinned commits, the seed, how many host commits were found and used, the cases by group and bug type, and a **content hash**. Building again from the same suite file gives the same hash, meaning the same cases.

**How `build` works** (rules in [ADR-0010](../docs/adr/0010-evaluation-rules.md)):

1. **Host commits:** non-merge commits since the suite's date, touching a few non-test source files of the repository's language, with limits on lines added and on the whole change.
2. **Planting:** in a fixed random order of host commits, it looks for places where each allowed bug type can be planted, **only in lines the commit added or changed**, keeping mutations after which the file still parses.
3. **Picking:** up to `per_host` cases per commit, each of a different type. The rarest types so far come first, and no type goes above `max_share_per_type`.
4. **Groups:** a commit's cases share a group. In a fixed hash order of commits, calibration comes first, then the final exam (held-out) up to its share, then practice (dev).
5. **Check:** every patch is checked to apply to its host commit, using a throwaway index; the clone is never changed.

To run a case: check out `base_commit` (the host commit's parent), apply the host commit's changes plus `patch`, and review the result against `base_commit`. The **clean variant** is the host commit itself.

**Scoring** happens in the dashboard (Evaluations page; `src/Mcc.Evaluation` in the .NET solution). It reads the suite file and `data/cases/<suite>.jsonl`, builds each case from the clones in `data/repos/`, and writes every run to `data/results/<suite>/<model>/<tool>@<version>/runs.jsonl` (per pinned model, so runs on different models never mix).

**Growing a suite** without disturbing results: an `extension:` section in the suite file appends cases (per repository, from host commits the first build didn't use, in their own groups, with their own seed and held-out share; it can add repositories). The first build is unchanged, and `mcc_bench build` prints its content hash to show it.

**Reports** go to `reports/<suite>/<model>/` and are committed: `mcc eval report` rebuilds them from the results (report cards with 95% intervals, an index), and `mcc eval compare <tool>@<A> <tool>@<B>` adds a paired comparison. They hold only numbers and case IDs. The dashboard's Analytics page shows the same numbers.

## Planting bugs (seeded cases)

```powershell
.venv\Scripts\python -m mcc_bench mutate C:\repos\BlochSphereAR-Webapp --commit main
```

Writes `data/<repo>-seeded.jsonl` and prints how many places each bug type could be planted. Files are read from
git at the commit (uncommitted changes are ignored). The same `--seed` always gives the same cases.

| Bug type | What changes | Languages |
|---|---|---|
| `off-by-one` | `<` ↔ `<=`, `>` ↔ `>=` in a comparison | all |
| `inverted-condition` | an `if`/`while` condition becomes `!(...)` | all |
| `removed-null-check` | a guard like `if (x == null) return;` is deleted; in JS/TS also `a?.b` → `a.b` | all |
| `removed-validation` | a non-null check that throws (`if (n < 0) throw ...`) is deleted | all (not used by the `bug-finding` suite since the test batch: poor ground truth, ADR-0010) |
| `swallowed-error` | a `catch` block is emptied | all |
| `dropped-await` | `await` is removed | JS/TS, C# |
| `swapped-variables` | the first two plain-variable arguments of a call are swapped | all |
| `inserted-secret` | a hardcoded credential is added at the start of a function (random, not a real provider format, so GitHub push protection won't block a mutated copy) | all |
| `sql-concatenation` | a parameterized SQL string becomes string concatenation | all |

How it stays realistic and balanced:

- Mutations work on the syntax tree (tree-sitter), so they only touch real code, never strings or comments.
- A mutation is kept only if the file still parses.
- Tests, generated, vendored, minified, and build-output files are skipped.
- Sampling caps cases per bug type per file (`--per-file`, default 2), per bug type (`--per-operator`, 40), and in total (`--max`, 300), and takes bug types in turn so common ones can't crowd out rare ones.
- All mutations of one file share a split.

Known limits: some mutations don't change behavior in practice (e.g. `<` → `<=` where the two values can never be equal); evaluation has to tolerate a few of these. Bug types only appear where the code has the construct: a repo without `catch`, `await`, `throw`, or SQL gets no cases of those types.

## Mining real bugs (SZZ cases)

```powershell
.venv\Scripts\python -m mcc_bench szz C:\repos\BlochSphereAR-Webapp --commit main
```

Writes `data/<repo>-szz.jsonl` and prints how many commits and fixes it looked at. How it works (Śliwerski, Zimmermann & Zeller, 2005):

1. **Find bug-fixing commits** by their first line: "fix", "bug", "hotfix", "regression", "Revert ...", "closes #12". Merges are skipped, and so are fixes of typos, lint, formatting, docs, and dependency bumps.
2. **Trace each fixed line back**: for every code line the fix removed or changed, `git blame -w -M -C` on the fix's parent finds the commit that wrote it, ignoring whitespace changes and looking through code moved within or between files.
3. **One case per (bug commit, file)**: review the bug commit against its parent; the locations are the blamed lines as numbered in the bug commit (consecutive lines merged into ranges).

Filters that reduce SZZ's known noise:

| Skipped | Why |
|---|---|
| Blank, comment, and import lines in a fix | A fix that adds an import didn't fix a bug in the import line |
| Fixes touching more than 10 code files or changing more than 200 lines (`--max-fix-files`, `--max-fix-lines`) | Probably a refactor, not a bug fix |
| Bug commits touching more than 30 files (`--max-bug-commit-files`) | Initial imports and big merges aren't realistic review cases |
| Bugs from the root commit | There's no parent to review against |
| Fixes that only add lines | There's nothing to trace back |

Still a heuristic: a "fix" commit may not fix a bug, and blame can credit a commit that only touched the line. All cases from one fix share a split.

## Case format

One JSON object per line, described by [case.schema.json](case.schema.json) (the contract for the .NET side) and
`mcc_bench/cases.py` (tests keep them in agreement).

| Field | Meaning |
|---|---|
| `case_id` | Stable ID: regenerating the same case gives the same ID |
| `source` | `seeded` or `szz` |
| `repo`, `language` | Where the case comes from |
| `defect_type` | Seeded: `off-by-one`, `removed-null-check`, `inverted-condition`, `swallowed-error`, `dropped-await`, `swapped-variables`, `inserted-secret`, `sql-concatenation`, `removed-validation`. SZZ: `historical-bug` |
| `expected_category` | The MCC category a reviewer should report, e.g. `correctness.off-by-one` (seeded only) |
| `base_commit` | Seeded: the clean commit (with `host_commit`, the host's parent). SZZ: the parent of `bug_commit` |
| `host_commit`, `host_date` | Seeded, schema 2: the real commit the bug was planted into, and its date |
| `patch` | Seeded: the unified diff that plants the bug |
| `bug_commit`, `fix_commit` | SZZ: the commit that introduced the bug, and the one that fixed it |
| `locations` | `[{file, line_start, line_end}]` where the bug is, in the code after it was introduced |
| `split_group`, `split` | The split grouping, and `dev`, `heldout` (about 30% held out for `mutate`/`szz`; the suite file sets it for `build`), or `calibration` (trying the scorer out only) |
