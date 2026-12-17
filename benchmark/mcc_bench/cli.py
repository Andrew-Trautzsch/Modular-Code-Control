"""Command line: ``python -m mcc_bench <command>``."""

from __future__ import annotations

import argparse
import sys
from collections import Counter

from pathlib import Path

from .cases import read_cases, write_cases

_DATA = Path(__file__).resolve().parent.parent / "data"


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(prog="mcc_bench", description="MCC benchmark case tools.")
    commands = parser.add_subparsers(dest="command", required=True)

    validate = commands.add_parser("validate", help="Check a cases file and report every problem.")
    validate.add_argument("file", help="A .jsonl file of cases.")

    stats = commands.add_parser("stats", help="Count cases by source, defect type, language, and split.")
    stats.add_argument("file", help="A .jsonl file of cases.")

    mutate = commands.add_parser("mutate", help="Plant bugs in a repository and write them as seeded cases.")
    mutate.add_argument("repo", help="Path to a git repository.")
    mutate.add_argument("--commit", default="HEAD", help="Commit to mutate (default HEAD). Uncommitted changes are ignored.")
    mutate.add_argument("--out", help="Output .jsonl (default data/<repo>-seeded.jsonl).")
    mutate.add_argument("--repo-name", help="Name recorded in cases (default: from the origin remote, else the folder).")
    mutate.add_argument("--seed", type=int, default=1, help="Random seed; the same seed gives the same cases.")
    mutate.add_argument("--per-file", type=int, default=2, help="Max cases of one bug type per file (default 2).")
    mutate.add_argument("--per-operator", type=int, default=40, help="Max cases per bug type (default 40).")
    mutate.add_argument("--max", type=int, default=300, help="Max cases in total (default 300).")

    szz = commands.add_parser("szz", help="Find real bugs in a repository's history and write them as szz cases.")
    szz.add_argument("repo", help="Path to a git repository.")
    szz.add_argument("--commit", default="HEAD", help="Mine the history reachable from this commit (default HEAD).")
    szz.add_argument("--out", help="Output .jsonl (default data/<repo>-szz.jsonl).")
    szz.add_argument("--repo-name", help="Name recorded in cases (default: from the origin remote, else the folder).")
    szz.add_argument("--max-fix-files", type=int, default=10, help="Skip fixes touching more code files (default 10).")
    szz.add_argument("--max-fix-lines", type=int, default=200, help="Skip fixes changing more lines (default 200).")
    szz.add_argument("--max-bug-commit-files", type=int, default=30, help="Skip bug commits touching more files (default 30).")

    survey = commands.add_parser("survey", help="Check a suite's repositories: code, history, host commits, places to plant bugs.")
    survey.add_argument("suite", help="A suite file, e.g. suites/bug-finding.yaml.")
    survey.add_argument("--repos", help="Where the repositories are cloned (default benchmark/data/repos).")
    survey.add_argument("--no-clone", action="store_true", help="Fail instead of cloning a missing repository.")
    survey.add_argument("--no-sites", action="store_true", help="Skip counting places to plant bugs (faster).")

    build = commands.add_parser("build", help="Make a suite's cases: one bug planted inside a real commit per case.")
    build.add_argument("suite", help="A suite file, e.g. suites/bug-finding.yaml.")
    build.add_argument("--repos", help="Where the repositories are cloned (default benchmark/data/repos).")
    build.add_argument("--out", help="Folder for <suite>.jsonl and <suite>.manifest.json (default benchmark/data/cases).")
    build.add_argument("--no-clone", action="store_true", help="Fail instead of cloning a missing repository.")

    args = parser.parse_args(argv)
    if args.command == "survey":
        return _survey(args)
    if args.command == "build":
        return _build(args)
    if args.command == "validate":
        return _validate(args.file)
    if args.command == "stats":
        return _stats(args.file)
    if args.command == "mutate":
        return _mutate(args)
    if args.command == "szz":
        return _szz(args)
    return 2


def _szz(args) -> int:
    from .szz import SzzOptions, mine_repository  # imports PyDriller only when needed

    options = SzzOptions(max_fix_files=args.max_fix_files, max_fix_lines=args.max_fix_lines,
                         max_bug_commit_files=args.max_bug_commit_files)
    cases, stats = mine_repository(args.repo, args.commit, options, args.repo_name)
    repo = cases[0].repo if cases else (args.repo_name or Path(args.repo).resolve().name)
    out = Path(args.out) if args.out else Path("data") / f"{repo}-szz.jsonl"
    count = write_cases(out, cases)

    print(f"Wrote {count} historical-bug case(s) to {out}")
    for key, value in stats.items():
        print(f"  {key:<48} {value}")
    return 0


def _mutate(args) -> int:
    from .mutate import MutationOptions, mutate_repository  # imports tree-sitter only when needed

    options = MutationOptions(seed=args.seed, per_file_and_operator=args.per_file, per_operator=args.per_operator, total=args.max)
    cases, candidates = mutate_repository(args.repo, args.commit, options, args.repo_name)
    repo = cases[0].repo if cases else (args.repo_name or Path(args.repo).resolve().name)
    out = Path(args.out) if args.out else Path("data") / f"{repo}-seeded.jsonl"
    count = write_cases(out, cases)

    print(f"Wrote {count} seeded case(s) to {out}")
    print("Candidates found per bug type (before sampling):")
    for operator, total in sorted(candidates.items(), key=lambda kv: -kv[1]):
        print(f"  {operator:<22} {total}")
    if not cases:
        print("No cases: no supported source files (C#, JavaScript/TypeScript, Java) or nothing to mutate.")
    return 0


def _survey(args) -> int:
    from .suites import load_suite
    from .survey import survey_suite

    suite = load_suite(args.suite)
    print(f"{'repository':<24} {'pinned':<10} {'files':>6} {'lines':>7} {'commits':>8} {'fixes':>6} {'hosts':>6} {'last year':>9}")
    for s in survey_suite(suite, Path(args.repos) if args.repos else _DATA / "repos", not args.no_clone, not args.no_sites):
        print(f"{s.repo:<24} {s.commit[:8]:<10} {s.source_files:>6} {s.source_lines:>7} {s.commits:>8} {s.fix_commits:>6} {s.hosts:>6} {s.hosts_last_year:>9}")
        if s.plantable:
            print("    places to plant: " + ", ".join(f"{k} {v}" for k, v in sorted(s.plantable.items(), key=lambda kv: -kv[1])))
    print(f"\ncommits and fixes count non-merge commits since {suite.hosts.since}; hosts are the commits a bug can be planted into.")
    return 0


def _build(args) -> int:
    from .embed import build_suite
    from .suites import load_suite

    suite = load_suite(args.suite)
    out = Path(args.out) if args.out else _DATA / "cases"
    manifest = build_suite(suite, Path(args.suite), Path(args.repos) if args.repos else _DATA / "repos", out, not args.no_clone)
    print(f"Wrote {manifest['total']} case(s) to {out / manifest['cases_file']} ({manifest['by_split']})")
    print(f"Content hash {manifest['content_sha256'][:16]}... (equal hashes mean the same cases)")
    for r in manifest["repositories"]:
        print(f"\n{r['repo']} @ {r['commit'][:8]}: {r['cases']} cases from {r['host_commits_used']} commits "
              f"({r['hosts_tried']} of {r['hosts_found']} host commits tried) {r['by_split']}")
        print("    by type: " + ", ".join(f"{k} {v}" for k, v in r["by_type"].items()))
        if r["cases"] < suite.per_repository + suite.calibration_per_repository:
            print("    fewer than asked: the host commits ran out of places to plant the bug types allowed")
    if manifest.get("extension"):
        print(f"\nFirst build's content hash {manifest['first_build_content_sha256'][:16]}... (unchanged means the earlier cases are untouched)")
        asked = dict(suite.extension.cases)
        for r in manifest["extension"]["repositories"]:
            print(f"\nAdded for {r['repo']} @ {r['commit'][:8]}: {r['cases']} cases from {r['host_commits_used']} new commits "
                  f"({r['hosts_tried']} of {r['hosts_found']} unused host commits tried) {r['by_split']}")
            print("    by type: " + ", ".join(f"{k} {v}" for k, v in r["by_type"].items()))
            if r["cases"] < asked.get(r["repo"], 0):
                print(f"    fewer than asked ({asked[r['repo']]}): the unused host commits ran out")
    return 0


def _validate(path: str) -> int:
    cases, problems = read_cases(path)
    for problem in problems:
        print(problem)
    print(f"{len(cases)} valid case(s), {len(problems)} problem(s).")
    return 0 if not problems else 1


def _stats(path: str) -> int:
    cases, problems = read_cases(path)
    print(f"{len(cases)} valid case(s)" + (f", {len(problems)} problem(s) (run validate for details)" if problems else ""))
    for title, key in (("source", "source"), ("split", "split"), ("language", "language"), ("defect type", "defect_type")):
        counts = Counter(getattr(c, key) or "(none)" for c in cases)
        print(f"\nBy {title}:")
        for value, count in counts.most_common():
            print(f"  {value:<22} {count}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
