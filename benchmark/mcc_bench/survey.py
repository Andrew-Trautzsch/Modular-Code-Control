"""Checks whether a suite's repositories are good sources of cases (ADR-0010 §3): how much code they have, how many
host commits, how many bug-fix commits, and where bugs could be planted. Read-only: it only reads the local clones.
"""

from __future__ import annotations

import random
import subprocess
from collections import Counter
from dataclasses import dataclass
from pathlib import Path

from .embed import ensure_repository, plantable
from .hosts import find_hosts
from .languages import language_for
from .suites import Suite, SuiteRepository
from .szz import is_fix_message


@dataclass(frozen=True)
class Survey:
    repo: str
    commit: str
    commit_date: str
    source_files: int
    source_lines: int
    """Non-blank lines in those files at the pinned commit."""
    commits: int
    """Non-merge commits since the suite's ``since`` date."""
    fix_commits: int
    hosts: int
    hosts_last_year: int
    """Host commits in the 12 months before the pinned commit."""
    plantable: dict[str, int]
    """Places a bug of each type could be planted in the host commits' changed lines (only with ``with_sites``)."""


def survey_repository(suite: Suite, entry: SuiteRepository, repo: Path, with_sites: bool = True) -> Survey:
    files = [p for p in _git(repo, "ls-tree", "-r", "--name-only", "-z", entry.commit).split("\0")
             if p and (spec := language_for(p)) is not None and spec.name == entry.language]
    lines = sum(sum(1 for line in _git(repo, "show", f"{entry.commit}:{p}").splitlines() if line.strip()) for p in files)

    subjects = _git(repo, "log", entry.commit, "--no-merges", f"--since={suite.hosts.since.isoformat()}", "--format=%s").splitlines()
    hosts = find_hosts(repo, entry.commit, entry.language, suite.hosts)
    commit_date = _git(repo, "log", "-1", "--format=%as", entry.commit).strip()
    year_ago = f"{int(commit_date[:4]) - 1}{commit_date[4:]}"

    sites: Counter[str] = Counter()
    if with_sites:
        for host in hosts:
            rng = random.Random(f"{suite.seed}:{entry.repo}:{host.sha}")
            sites.update(m.edit.operator for m in plantable(repo, host, entry.language, suite.defect_types, rng))

    return Survey(entry.repo, entry.commit, commit_date, len(files), lines, len(subjects), sum(1 for s in subjects if is_fix_message(s)),
                  len(hosts), sum(1 for h in hosts if h.date >= year_ago), dict(sites))


def survey_suite(suite: Suite, repos_dir: Path, clone: bool = True, with_sites: bool = True) -> list[Survey]:
    return [survey_repository(suite, entry, ensure_repository(entry, repos_dir, clone), with_sites) for entry in suite.repositories]


def _git(repo: Path, *args: str) -> str:
    result = subprocess.run(["git", "-C", str(repo), "-c", "core.quotepath=off", *args], capture_output=True, check=False)
    if result.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed: {result.stderr.decode('utf-8', 'replace').strip()}")
    return result.stdout.decode("utf-8", "replace")
