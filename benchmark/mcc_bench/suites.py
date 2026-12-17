"""Test suite definitions (``benchmark/suites/<name>.yaml``): which repositories, how cases are made, the groups, and
the evaluation pipeline. The rules behind them are in docs/adr/0010-evaluation-rules.md.

Only what the case maker needs is read strictly here; ``judge`` and ``evaluation`` are kept as given for the scorer.
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field
from datetime import date
from pathlib import Path

import yaml

from .cases import SEEDED_DEFECTS
from .languages import LANGUAGES

_REPO = re.compile(r"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$")
_FULL_SHA = re.compile(r"^[0-9a-f]{40}$")
_NAME = re.compile(r"^[a-z0-9][a-z0-9-]*$")
_LANGUAGE_NAMES = {spec.name for spec in LANGUAGES.values()}


class SuiteError(ValueError):
    """The suite file is invalid; the message lists every problem."""


@dataclass(frozen=True)
class SuiteRepository:
    repo: str
    """``owner/name`` on GitHub."""
    language: str
    """Only files of this language are counted and planted into, e.g. ``typescript``."""
    commit: str
    """The full SHA the repository is pinned at: cases come from history reachable from it."""

    @property
    def folder_name(self) -> str:
        return self.repo.split("/", 1)[1]

    @property
    def clone_url(self) -> str:
        return f"https://github.com/{self.repo}.git"


@dataclass(frozen=True)
class HostRules:
    """Which real commits a bug may be planted into."""

    since: date
    source_files: tuple[int, int]
    """It touches between this many non-test source files of the repository's language (inclusive)."""
    added_lines: tuple[int, int]
    """It adds between this many lines to them (inclusive)."""
    max_files: int
    """It touches at most this many files in all."""
    max_changed_lines: int = 10**9
    """It adds and removes at most this many lines in all files together, so no case is an unusually large review."""


@dataclass(frozen=True)
class Extension:
    """Cases appended after the first build (ADR-0010 revisions): the first build's cases and groups stay as they are."""
    seed: int
    heldout: float
    cases: tuple[tuple[str, int], ...]  # (repo, how many to add), in order
    repositories: tuple[SuiteRepository, ...] = ()  # repositories only the extension uses


@dataclass(frozen=True)
class Suite:
    name: str
    description: str
    repositories: tuple[SuiteRepository, ...]
    hosts: HostRules
    defect_types: tuple[str, ...]
    per_host: int
    max_share_per_type: float
    per_repository: int
    """Cases per repository for the study (dev and held-out); calibration cases come on top."""
    seed: int
    calibration_per_repository: int
    heldout: float
    judge: dict = field(default_factory=dict)
    evaluation: dict = field(default_factory=dict)
    needs: dict = field(default_factory=dict)
    extension: Extension | None = None


def load_suite(path: str | Path) -> Suite:
    """Reads and checks a suite file. Raises :class:`SuiteError` listing every problem."""
    data = yaml.safe_load(Path(path).read_text(encoding="utf-8")) or {}
    problems: list[str] = []

    def need(container: dict, key: str, where: str):
        if not isinstance(container, dict) or key not in container:
            problems.append(f"{where}{key} is required")
            return None
        return container[key]

    name = need(data, "name", "")
    if name is not None and not (isinstance(name, str) and _NAME.match(name)):
        problems.append("name must be lowercase letters, digits, and dashes")

    repositories = []
    for i, entry in enumerate(need(data, "repositories", "") or []):
        where = f"repositories[{i}]."
        before = len(problems)
        repo, language, commit = (need(entry, k, where) for k in ("repo", "language", "commit"))
        if repo is not None and not _REPO.match(str(repo)):
            problems.append(f"{where}repo must be owner/name")
        if language is not None and language not in _LANGUAGE_NAMES:
            problems.append(f"{where}language must be one of {', '.join(sorted(_LANGUAGE_NAMES))}")
        if commit is not None and not isinstance(commit, str):
            problems.append(f"{where}commit must be quoted (YAML read it as a number)")
        elif commit is not None and not _FULL_SHA.match(commit):
            problems.append(f"{where}commit must be a full 40-character SHA (pinned)")
        if len(problems) == before:
            repositories.append(SuiteRepository(str(repo), str(language), str(commit)))
    if not repositories and not any(p.startswith("repositories") for p in problems):
        problems.append("repositories must list at least one repository")
    if len({r.folder_name.lower() for r in repositories}) != len(repositories):
        problems.append("repositories must have different names")

    cases = need(data, "cases", "") or {}
    hosts = need(cases, "hosts", "cases.") or {}
    split = need(data, "split", "") or {}

    def pair(value, where: str) -> tuple[int, int]:
        if isinstance(value, list) and len(value) == 2 and all(isinstance(v, int) for v in value) and 0 <= value[0] <= value[1]:
            return value[0], value[1]
        problems.append(f"{where} must be [min, max]")
        return 0, 0

    def number(container: dict, key: str, where: str, kind=int, low=0.0, high=float("inf")):
        value = need(container, key, where)
        if value is None:
            return kind(0)
        if not isinstance(value, (int, float)) or isinstance(value, bool) or (kind is int and not isinstance(value, int)) or not low <= value <= high:
            problems.append(f"{where}{key} must be a number from {low:g} to {high:g}")
            return kind(0)
        return kind(value)

    since = need(hosts, "since", "cases.hosts.")
    if since is not None and not isinstance(since, date):
        problems.append("cases.hosts.since must be a date (YYYY-MM-DD)")
        since = None
    host_rules = HostRules(
        since=since or date.min,
        source_files=pair(hosts.get("source_files"), "cases.hosts.source_files"),
        added_lines=pair(hosts.get("added_lines"), "cases.hosts.added_lines"),
        max_files=number(hosts, "max_files", "cases.hosts.", low=1),
        max_changed_lines=number(hosts, "max_changed_lines", "cases.hosts.", low=1) if "max_changed_lines" in hosts else 10**9,
    )

    defect_types = need(cases, "defect_types", "cases.") or []
    unknown = [d for d in defect_types if d not in SEEDED_DEFECTS]
    if unknown or not defect_types:
        problems.append(f"cases.defect_types must list bug types from: {', '.join(SEEDED_DEFECTS)}")

    extension = None
    raw_extension = data.get("extension")
    if raw_extension is not None:
        ext_repos = []
        for i, entry in enumerate(raw_extension.get("repositories") or []):
            where = f"extension.repositories[{i}]."
            repo, language, commit = (need(entry, k, where) for k in ("repo", "language", "commit"))
            if repo is None or not _REPO.match(str(repo)) or language not in _LANGUAGE_NAMES or not isinstance(commit, str) or not _FULL_SHA.match(commit):
                problems.append(f"{where} needs repo (owner/name), a known language, and a quoted 40-character commit")
            else:
                ext_repos.append(SuiteRepository(str(repo), str(language), str(commit)))
        known = {r.repo for r in repositories} | {r.repo for r in ext_repos}
        added = raw_extension.get("cases") or {}
        if not isinstance(added, dict) or not added:
            problems.append("extension.cases must map repositories to how many cases to add")
            added = {}
        for repo, count in added.items():
            if repo not in known:
                problems.append(f"extension.cases: {repo} isn't in repositories or extension.repositories")
            if not isinstance(count, int) or isinstance(count, bool) or count < 1:
                problems.append(f"extension.cases.{repo} must be a positive whole number")
        extension = Extension(
            seed=number(raw_extension, "seed", "extension."),
            heldout=number(raw_extension, "heldout", "extension.", kind=float, low=0, high=1),
            cases=tuple((str(k), int(v)) for k, v in added.items() if isinstance(v, int)),
            repositories=tuple(ext_repos),
        )

    suite = Suite(
        name=str(name or ""),
        description=str(data.get("description") or "").strip(),
        repositories=tuple(repositories),
        hosts=host_rules,
        defect_types=tuple(defect_types),
        per_host=number(cases, "per_host", "cases.", low=1),
        max_share_per_type=number(cases, "max_share_per_type", "cases.", kind=float, low=0.01, high=1),
        per_repository=number(cases, "per_repository", "cases.", low=1),
        seed=number(cases, "seed", "cases."),
        calibration_per_repository=number(split, "calibration_per_repository", "split."),
        heldout=number(split, "heldout", "split.", kind=float, low=0, high=1),
        judge=data.get("judge") or {},
        evaluation=data.get("evaluation") or {},
        needs=data.get("needs") or {},
        extension=extension,
    )
    if split.get("group_by", "host_commit") != "host_commit":
        problems.append("split.group_by must be host_commit")
    if problems:
        raise SuiteError(f"{path}: " + "; ".join(problems))
    return suite
