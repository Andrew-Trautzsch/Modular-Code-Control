"""The SZZ miner: finds real bugs in a repository's history and records each as a benchmark case.

Following Śliwerski, Zimmermann & Zeller (2005):

1. Find bug-fixing commits by their message ("fix", "bug", "hotfix", "Revert ...", "closes #12").
2. For each code line a fix removed or changed, ``git blame`` the fix's parent to find the commit that wrote that
   line: the commit that introduced the bug. Blame ignores whitespace and looks through moved code (``-w -M -C``).
3. Each (bug commit, file) pair becomes an ``szz`` case: review ``bug_commit`` against its parent, and see whether a
   tool flags the lines the fix later changed. Blame also gives those lines' numbers *in the bug commit*, which are
   the case's locations.

SZZ is a heuristic and noisy: not every "fix" commit fixes a bug, and blame can point at a commit that only moved
the code. The filters below remove the most common noise (merges, dependency bumps, docs/formatting fixes, very large
fixes, blank/comment/import lines in fixes, and bug commits that are whole-project imports).
"""

from __future__ import annotations

import re
import subprocess
from collections import defaultdict
from dataclasses import dataclass
from pathlib import Path

from pydriller import Repository

from . import __version__
from .cases import HISTORICAL_DEFECT, Case, Location, make_case_id
from .languages import language_for
from .splits import assign_splits

_FIX = re.compile(r"\b(fix(e[sd]|ing)?|bug(s|fix)?|hotfix|defect|fault|regression|crash(es|ed)?)\b|^revert\b|\b(close[sd]?|resolve[sd]?|fixe?[sd]?)\s+#\d+",
                  re.IGNORECASE)
_NOT_A_BUG = re.compile(r"\b(typo|lint|format(ting)?|style|whitespace|readme|docs?|documentation|comment|spelling|"
                        r"bump|dependabot|renovate|deps|dependenc(y|ies)|version|merge)\b", re.IGNORECASE)
_COMMENT_OR_BLANK = re.compile(r"^\s*(//|/\*|\*|\*/|#|$)")
# Import lines a fix touches are almost never the bug (the fix just needed something new), and blaming them points
# at whichever commit last reordered the imports. A standard SZZ refinement is to skip them.
_IMPORT = re.compile(r"^\s*(import\b|export\s+(\*|\{[^}]*\})\s+from\b|using\s+(static\s+)?[\w.]+\s*(=\s*[\w.<>]+\s*)?;|"
                     r"package\s+[\w.]+\s*;|(const|let|var)\s+[\w{}\s,]+=\s*require\()")


@dataclass(frozen=True)
class SzzOptions:
    max_fix_files: int = 10
    """Fixes touching more code files than this are probably refactors, not bug fixes."""
    max_fix_lines: int = 200
    """Likewise for fixes that remove or change more lines than this."""
    max_bug_commit_files: int = 30
    """Bug commits touching more files than this (initial imports, big merges) don't make realistic review cases."""
    merge_gap: int = 1
    """Blamed lines this close together become one location range. 1 joins only consecutive lines: a wider gap would
    pull in lines in between that a different commit wrote."""


@dataclass(frozen=True)
class BlamedLine:
    commit: str
    path: str
    """The file's path in the blamed commit (it may have been renamed since)."""
    line: int
    """The line's number in that commit's version of the file."""


def is_fix_message(message: str) -> bool:
    first_line = message.strip().splitlines()[0] if message.strip() else ""
    return bool(_FIX.search(first_line)) and not _NOT_A_BUG.search(first_line)


def mine_repository(repo_path: str | Path, commit: str = "HEAD", options: SzzOptions = SzzOptions(),
                    repo_name: str | None = None) -> tuple[list[Case], dict[str, int]]:
    """Mines historical-bug cases from the history reachable from ``commit``. Returns the cases and counts of what
    was found and filtered, for reporting."""
    repo_path = Path(repo_path)
    head = _git(repo_path, "rev-parse", "--verify", f"{commit}^{{commit}}").strip()
    name = repo_name or _repo_name(repo_path)
    stats: dict[str, int] = defaultdict(int)

    # bug commit -> path in bug commit -> {lines}, plus which fix it came from
    blamed: dict[tuple[str, str, str], set[int]] = defaultdict(set)

    for fix in Repository(str(repo_path), to_commit=head, order="reverse").traverse_commits():
        stats["commits"] += 1
        if fix.merge or not is_fix_message(fix.msg):
            continue
        stats["fix commits"] += 1
        code_files = [m for m in fix.modified_files if m.old_path and language_for(m.old_path)]
        removed = sum(len(m.diff_parsed["deleted"]) for m in code_files)
        if not code_files or len(code_files) > options.max_fix_files or removed > options.max_fix_lines:
            stats["fixes skipped (no code lines removed, or too large)"] += 1
            continue
        if not fix.parents:
            continue

        found_any = False
        for modified in code_files:
            lines = [number for number, text in modified.diff_parsed["deleted"]
                     if not _COMMENT_OR_BLANK.match(text) and not _IMPORT.match(text)]
            if not lines:
                continue
            for hit in _blame(repo_path, fix.parents[0], modified.old_path, lines):
                blamed[(hit.commit, hit.path, fix.hash)].add(hit.line)
                found_any = True
        if not found_any:
            stats["fixes skipped (only added lines or comments)"] += 1

    cases: list[Case] = []
    commit_sizes: dict[str, int] = {}
    seen: set[tuple[str, str]] = set()
    for (bug, path, fix_sha), lines in sorted(blamed.items()):
        spec = language_for(path)
        if spec is None:
            continue
        parents = _parents(repo_path, bug)
        if not parents:
            stats["skipped: bug in the root commit"] += 1
            continue
        if bug not in commit_sizes:
            commit_sizes[bug] = _files_changed(repo_path, bug)
        if commit_sizes[bug] > options.max_bug_commit_files:
            stats["skipped: bug commit too large"] += 1
            continue
        if (bug, path) in seen:
            continue  # the same bug lines found again from a later fix; keep the first (most recent) fix
        seen.add((bug, path))

        fix_title = _first_line(_git(repo_path, "log", "-1", "--format=%B", fix_sha))
        cases.append(Case(
            case_id=make_case_id("szz", name, bug, fix_sha, path),
            source="szz",
            repo=name,
            language=spec.name,
            defect_type=HISTORICAL_DEFECT,
            base_commit=parents[0],
            bug_commit=bug,
            fix_commit=fix_sha,
            locations=[Location(path, start, end) for start, end in _ranges(sorted(lines), options.merge_gap)],
            split_group=f"{name}:{fix_sha}",
            description=f"Lines changed by fix {fix_sha[:7]} (\"{fix_title}\") were introduced in {bug[:7]}",
            generator={"name": "mcc_bench.szz", "version": __version__},
        ))

    stats["cases"] = len(cases)
    return assign_splits(cases), dict(stats)


def _blame(repo: Path, commit: str, path: str, lines: list[int]) -> list[BlamedLine]:
    """Who wrote each of ``lines`` of ``path`` as of ``commit``.

    ``-w`` ignores whitespace-only changes; ``-M`` and ``-C`` look through code that was moved within the file or from
    other files in the same commit, so a commit that only reorganized files isn't blamed for bugs it merely moved.
    """
    args = ["blame", "--porcelain", "-w", "-M", "-C"]
    for line in lines:
        args += ["-L", f"{line},{line}"]
    try:
        output = _git(repo, *args, commit, "--", path)
    except RuntimeError:
        return []  # e.g. the path didn't exist in the parent (a rename git didn't follow)

    hits: list[BlamedLine] = []
    paths: dict[str, str] = {}
    current: tuple[str, int] | None = None
    for row in output.splitlines():
        header = re.match(r"^([0-9a-f]{40}) (\d+) (\d+)", row)
        if header:
            current = (header.group(1), int(header.group(2)))
            continue
        if row.startswith("filename ") and current:
            paths[current[0]] = row[len("filename "):]
        elif row.startswith("\t") and current:
            sha, original_line = current
            hits.append(BlamedLine(sha, paths.get(sha, path), original_line))
            current = None
    return hits


def _ranges(lines: list[int], gap: int) -> list[tuple[int, int]]:
    """Merges sorted line numbers into ranges, joining lines at most ``gap`` apart."""
    ranges: list[list[int]] = []
    for line in lines:
        if ranges and line - ranges[-1][1] <= gap:
            ranges[-1][1] = line
        else:
            ranges.append([line, line])
    return [(a, b) for a, b in ranges]


def _parents(repo: Path, commit: str) -> list[str]:
    return _git(repo, "rev-list", "--parents", "-n", "1", commit).split()[1:]


def _files_changed(repo: Path, commit: str) -> int:
    return len([p for p in _git(repo, "diff-tree", "--no-commit-id", "--name-only", "-r", "--root", commit).splitlines() if p])


def _first_line(message: str) -> str:
    line = message.strip().splitlines()[0] if message.strip() else ""
    return line if len(line) <= 80 else line[:79] + "…"


def _repo_name(repo_path: Path) -> str:
    from .mutate import _repo_name as name  # same rule as the mutation injector

    return name(repo_path)


def _git(repo: Path, *args: str) -> str:
    result = subprocess.run(["git", "-C", str(repo), "-c", "core.quotepath=off", *args], capture_output=True, check=False)
    if result.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed: {result.stderr.decode('utf-8', 'replace').strip()}")
    return result.stdout.decode("utf-8", "replace")
