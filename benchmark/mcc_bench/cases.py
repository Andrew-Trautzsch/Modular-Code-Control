"""The benchmark case format: what a case contains, how it is validated, and how cases are read and written.

Cases are stored as JSON lines (one case per line). The same format is described by ``case.schema.json`` so
the .NET evaluation harness can read and validate it too; the two must agree (a test checks this).
"""

from __future__ import annotations

import hashlib
import json
import re
from dataclasses import asdict, dataclass, field
from datetime import datetime, timezone
from pathlib import Path
from typing import Iterable

SCHEMA_VERSION = 2
"""Version 2 added ``host_commit``/``host_date`` (bugs planted inside a real commit) and the ``calibration`` split.
Version 1 files still read."""

SCHEMA_VERSIONS = (1, 2)

SOURCES = ("seeded", "szz")
SPLITS = ("dev", "heldout", "calibration")
"""``calibration`` cases are only for trying the scorer out (milestone 7's test batch); they're never in a result."""

# Seeded defect types and the MCC category a reviewer should report for each (PROJECT_CONTEXT.md §10.3).
SEEDED_DEFECTS: dict[str, str] = {
    "off-by-one": "correctness.off-by-one",
    "removed-null-check": "correctness.null-handling",
    "inverted-condition": "correctness.logic",
    "swallowed-error": "correctness.error-handling",
    "dropped-await": "correctness.async",
    "swapped-variables": "correctness.wrong-variable",
    "inserted-secret": "security.secrets",
    "sql-concatenation": "security.injection",
    "removed-validation": "security.input-validation",
}

# Historical bugs aren't classified when mined; their category is unknown.
HISTORICAL_DEFECT = "historical-bug"

_SHA = re.compile(r"^[0-9a-f]{7,40}$")
_DATE = re.compile(r"^\d{4}-\d{2}-\d{2}$")
_SLUG = re.compile(r"^[a-z0-9][a-z0-9_.\-]*$")
_CATEGORY = re.compile(r"^(security|correctness|performance|maintainability|style|testing)(\.[a-z0-9]+([-_.][a-z0-9]+)*)?$")


@dataclass(frozen=True)
class Location:
    """Where the bug is, in the code *after* the bug was introduced. 1-based, inclusive."""

    file: str
    line_start: int
    line_end: int


@dataclass
class Case:
    """One known bug.

    For ``seeded`` cases, the buggy code is ``base_commit`` with ``patch`` applied. When ``host_commit`` is set, the
    bug is planted inside a real commit: the buggy code is ``host_commit`` with ``patch`` applied, reviewed as a change
    against ``base_commit`` (the host commit's parent), and the clean variant is ``host_commit`` itself.
    For ``szz`` cases, the buggy code is ``bug_commit`` (the commit that introduced the bug), reviewed as a change
    against ``base_commit`` (its parent); ``fix_commit`` is where the bug was later fixed.
    """

    case_id: str
    source: str
    repo: str
    language: str
    defect_type: str
    base_commit: str
    locations: list[Location]
    split_group: str
    """Cases in the same group always land in the same split (e.g. all mutations of one file), so near-identical
    cases can't end up on both sides and leak between dev and held-out."""
    split: str | None = None
    expected_category: str | None = None
    patch: str | None = None
    bug_commit: str | None = None
    fix_commit: str | None = None
    host_commit: str | None = None
    """Seeded only: the real commit the bug was planted into (``base_commit`` is then its parent)."""
    host_date: str | None = None
    """The host commit's date (YYYY-MM-DD), so results can be split by how recent the code is."""
    description: str = ""
    generator: dict[str, str] = field(default_factory=dict)
    created_at: str = field(default_factory=lambda: datetime.now(timezone.utc).isoformat(timespec="seconds"))
    schema_version: int = SCHEMA_VERSION

    def to_dict(self) -> dict:
        data = asdict(self)
        return {key: value for key, value in data.items() if value is not None}

    @staticmethod
    def from_dict(data: dict) -> "Case":
        values = dict(data)
        values["locations"] = [Location(**loc) for loc in values.get("locations", [])]
        known = Case.__dataclass_fields__.keys()
        unknown = set(values) - set(known)
        if unknown:
            raise ValueError(f"unknown fields: {', '.join(sorted(unknown))}")
        return Case(**values)


def make_case_id(source: str, *parts: object) -> str:
    """A stable ID from the case's identifying parts, so regenerating the same case gives the same ID."""
    digest = hashlib.sha256("\x1f".join(str(p) for p in parts).encode("utf-8")).hexdigest()[:16]
    return f"{source}-{digest}"


def validate(case: Case) -> list[str]:
    """Returns every problem with the case; empty means valid."""
    errors: list[str] = []

    def check(condition: bool, message: str) -> None:
        if not condition:
            errors.append(message)

    check(case.schema_version in SCHEMA_VERSIONS, f"schema_version must be one of {', '.join(map(str, SCHEMA_VERSIONS))}")
    check(bool(case.case_id), "case_id is required")
    check(case.source in SOURCES, f"source must be one of {', '.join(SOURCES)}")
    check(bool(case.repo.strip()), "repo is required")
    check(bool(_SLUG.match(case.language)), "language must be lowercase, e.g. javascript, csharp, java")
    check(bool(_SHA.match(case.base_commit)), "base_commit must be a commit SHA (7-40 lowercase hex)")
    check(bool(case.split_group.strip()), "split_group is required")
    check(case.split is None or case.split in SPLITS, f"split must be one of {', '.join(SPLITS)}")
    check(case.expected_category is None or bool(_CATEGORY.match(case.expected_category)),
          "expected_category must be an MCC category, e.g. correctness.off-by-one")

    check(len(case.locations) > 0, "locations must list at least one location")
    for i, loc in enumerate(case.locations):
        check(_is_safe_relative_path(loc.file), f"locations[{i}].file must be a path relative to the repo root")
        check(loc.line_start >= 1, f"locations[{i}].line_start must be 1 or greater")
        check(loc.line_end >= loc.line_start, f"locations[{i}].line_end must not be before line_start")

    if case.source == "seeded":
        check(case.defect_type in SEEDED_DEFECTS, f"defect_type must be one of {', '.join(SEEDED_DEFECTS)}")
        check(bool(case.patch), "seeded cases need the patch that introduces the bug")
        if case.patch:
            for loc in case.locations:
                check(f"+++ b/{loc.file}" in case.patch, f"the patch doesn't change {loc.file}")
        check(case.bug_commit is None and case.fix_commit is None, "seeded cases have no bug_commit or fix_commit")
        if case.host_commit is not None:
            check(bool(_SHA.match(case.host_commit)), "host_commit must be a commit SHA (7-40 lowercase hex)")
            check(case.schema_version >= 2, "host_commit needs schema_version 2")
            check(case.host_commit != case.base_commit, "base_commit must be the host commit's parent, not the host commit")
        check(case.host_date is None or bool(_DATE.match(case.host_date)), "host_date must be a date (YYYY-MM-DD)")

    if case.source == "szz":
        check(case.defect_type == HISTORICAL_DEFECT, f"szz cases use defect_type '{HISTORICAL_DEFECT}'")
        for name in ("bug_commit", "fix_commit"):
            value = getattr(case, name)
            check(value is not None and bool(_SHA.match(value)), f"szz cases need {name} (a commit SHA)")
        check(case.host_commit is None and case.host_date is None, "szz cases have no host_commit or host_date")

    return errors


def read_cases(path: str | Path) -> tuple[list[Case], list[str]]:
    """Reads a JSON-lines file. Returns the valid cases and a list of problems (with line numbers)."""
    cases: list[Case] = []
    problems: list[str] = []
    seen: set[str] = set()
    for number, line in enumerate(Path(path).read_text(encoding="utf-8").splitlines(), start=1):
        if not line.strip():
            continue
        try:
            case = Case.from_dict(json.loads(line))
        except (ValueError, TypeError) as error:
            problems.append(f"line {number}: {error}")
            continue

        errors = validate(case)
        if case.case_id in seen:
            errors.append(f"duplicate case_id {case.case_id}")
        seen.add(case.case_id)

        if errors:
            problems.extend(f"line {number} ({case.case_id}): {e}" for e in errors)
        else:
            cases.append(case)
    return cases, problems


def write_cases(path: str | Path, cases: Iterable[Case]) -> int:
    """Writes cases as JSON lines, replacing the file. Every case must be valid and have a split."""
    path = Path(path)
    path.parent.mkdir(parents=True, exist_ok=True)
    count = 0
    with path.open("w", encoding="utf-8", newline="\n") as out:
        for case in cases:
            errors = validate(case) + ([] if case.split else ["split is not assigned"])
            if errors:
                raise ValueError(f"{case.case_id}: {'; '.join(errors)}")
            out.write(json.dumps(case.to_dict(), ensure_ascii=False) + "\n")
            count += 1
    return count


def _is_safe_relative_path(path: str) -> bool:
    if not path or "\\" in path or path.startswith("/") or re.match(r"^[A-Za-z]:", path):
        return False
    return ".." not in path.split("/")
