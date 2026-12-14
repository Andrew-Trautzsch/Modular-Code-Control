"""Host commits: real commits from a repository's history that a bug can be planted into (ADR-0010 §4).

A host is a non-merge commit, reachable from the pinned commit and made on or after ``since``, that touches a few
non-test source files of the repository's language and adds a moderate number of lines to them. Reviewed against
its parent, it looks like a normal change; the case maker hides one bug in the lines it changed.
"""

from __future__ import annotations

import re
import subprocess
from dataclasses import dataclass
from pathlib import Path

from .languages import language_for
from .suites import HostRules

_HUNK = re.compile(r"^@@ -\d+(?:,\d+)? \+(\d+)(?:,(\d+))? @@", re.MULTILINE)


@dataclass(frozen=True)
class HostCommit:
    sha: str
    parent: str
    date: str
    """YYYY-MM-DD (author date)."""
    subject: str
    source_files: tuple[str, ...]
    """The non-test source files of the repository's language it changed (still present after the commit)."""
    added_lines: int


def find_hosts(repo: Path, commit: str, language: str, rules: HostRules) -> list[HostCommit]:
    """Every host commit reachable from ``commit``, newest first."""
    log = _git(repo, "log", commit, "--no-merges", f"--since={rules.since.isoformat()}", "--format=%x1e%H %P%x1f%as%x1f%s",
               "--numstat", "--no-renames")
    hosts = []
    for record in log.split("\x1e")[1:]:
        header, _, stats = record.partition("\n")
        shas, date, subject = header.split("\x1f", 2)
        commit_sha, *parents = shas.split()
        if len(parents) != 1:
            continue  # the root commit has nothing to review against
        changed = [line.split("\t", 2) for line in stats.splitlines() if line.count("\t") >= 2]
        source = [(int(added), path) for added, _, path in changed
                  if added != "-" and (spec := language_for(path)) is not None and spec.name == language]
        added = sum(a for a, _ in source)
        files = [path for a, path in source if a > 0]
        total = sum(int(a) + int(d) for a, d, _ in changed if a != "-" and d != "-")
        if (rules.source_files[0] <= len(source) <= rules.source_files[1] and len(changed) <= rules.max_files
                and total <= rules.max_changed_lines
                and rules.added_lines[0] <= added <= rules.added_lines[1] and files):
            hosts.append(HostCommit(commit_sha, parents[0], date, subject.strip(), tuple(files), added))
    return hosts


def changed_lines(repo: Path, host: HostCommit, path: str) -> set[int]:
    """The line numbers (in the host commit's version of the file) that the host commit added or changed."""
    diff = _git(repo, "diff", "-U0", "--no-color", "--no-ext-diff", host.parent, host.sha, "--", path)
    lines: set[int] = set()
    for match in _HUNK.finditer(diff):
        start, count = int(match.group(1)), int(match.group(2) or "1")
        lines.update(range(start, start + count))
    return lines


def _git(repo: Path, *args: str) -> str:
    result = subprocess.run(["git", "-C", str(repo), "-c", "core.quotepath=off", *args], capture_output=True, check=False)
    if result.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed: {result.stderr.decode('utf-8', 'replace').strip()}")
    return result.stdout.decode("utf-8", "replace")
