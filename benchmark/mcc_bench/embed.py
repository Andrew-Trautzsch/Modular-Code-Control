"""The case maker for test suites: plants one bug inside a real commit per case (ADR-0010 §4–5).

For each repository in the suite:

1. Find the host commits (``hosts.py``) and go through them in a fixed random order.
2. In each, look for places where a bug type can be planted **in lines the commit added or changed**, keeping only
   mutations after which the file still parses.
3. Take up to ``per_host`` of them, of different bug types, preferring the types with the fewest cases so far, and
   never letting one type pass ``max_share_per_type`` of the repository's cases.
4. Stop at ``per_repository`` study cases plus the calibration cases.

Each case records the host commit, its parent (``base_commit``), and the patch that plants the bug on top of the
host commit. Groups: all cases of one host commit share one, so a commit's bugs can't leak between practice and the
final exam; the first groups in a fixed hash order become calibration, the rest dev or held-out.

Everything is deterministic: the same suite file and pinned commits give the same cases. The manifest records what
was used and a hash of the cases' content.
"""

from __future__ import annotations

import hashlib
import json
import os
import random
import subprocess
import tempfile
from collections import Counter, defaultdict
from dataclasses import dataclass
from datetime import datetime, timezone
from pathlib import Path

from . import __version__
from .cases import SEEDED_DEFECTS, Case, Location, make_case_id, write_cases
from .hosts import HostCommit, changed_lines, find_hosts
from .languages import error_count, language_for, parse
from .mutate import MAX_FILE_BYTES, MAX_LINE_LENGTH, Mutant, unified_patch
from .operators import ALL
from .suites import Suite, SuiteRepository

_SPLIT_SALT = "mcc-bench-suite-split-v1"


@dataclass(frozen=True)
class RepositoryResult:
    repo: str
    commit: str
    hosts_found: int
    hosts_tried: int
    cases: list[Case]
    candidates: dict[str, int]
    """Plantable places per bug type in the host commits tried."""


def plantable(repo: Path, host: HostCommit, language: str, defect_types: tuple[str, ...], rng: random.Random) -> list[Mutant]:
    """Every bug of the given types that can be planted in lines ``host`` changed, after which the file still parses."""
    found: list[Mutant] = []
    for path in host.source_files:
        spec = language_for(path)
        if spec is None or spec.name != language:
            continue
        source = _git_bytes(repo, "show", f"{host.sha}:{path}")
        if len(source) > MAX_FILE_BYTES or any(len(line) > MAX_LINE_LENGTH for line in source.splitlines()):
            continue
        try:
            source.decode("utf-8")
        except UnicodeDecodeError:
            continue
        touched = changed_lines(repo, host, path)
        if not touched:
            continue
        root = parse(spec, source).root_node
        baseline = error_count(root)
        seen: set[bytes] = set()
        for name in defect_types:
            for edit in ALL[name](spec, root, source, rng):
                first = source.count(b"\n", 0, edit.start) + 1
                last = source.count(b"\n", 0, max(edit.end - 1, edit.start)) + 1
                if not all(line in touched for line in range(first, last + 1)):
                    continue  # only plant in code this commit wrote
                mutated = source[: edit.start] + edit.replacement + source[edit.end:]
                if mutated == source or mutated in seen or error_count(parse(spec, mutated).root_node) > baseline:
                    continue
                seen.add(mutated)
                found.append(Mutant(path, spec, edit, source, mutated))
    return found


def build_repository(suite: Suite, entry: SuiteRepository, repo: Path, *, seed: int | None = None, target: int | None = None,
                     exclude: frozenset[str] = frozenset()) -> RepositoryResult:
    """The cases for one repository of the suite (groups not yet assigned). The extension passes its own seed and
    target, and the host commits the first build used, so its cases never share a commit with earlier ones."""
    seed = suite.seed if seed is None else seed
    hosts = sorted((h for h in find_hosts(repo, entry.commit, entry.language, suite.hosts) if h.sha not in exclude), key=lambda h: h.sha)
    order = random.Random(f"{seed}:{entry.repo}")
    order.shuffle(hosts)

    target = suite.per_repository + suite.calibration_per_repository if target is None else target
    cap = max(1, int(suite.max_share_per_type * target))
    counts: Counter[str] = Counter()
    candidates: Counter[str] = Counter()
    cases: list[Case] = []
    tried = 0
    for host in hosts:
        if len(cases) >= target:
            break
        tried += 1
        rng = random.Random(f"{seed}:{entry.repo}:{host.sha}")
        mutants = plantable(repo, host, entry.language, suite.defect_types, rng)
        candidates.update(m.edit.operator for m in mutants)
        by_type: dict[str, list[Mutant]] = defaultdict(list)
        for mutant in mutants:
            by_type[mutant.edit.operator].append(mutant)
        types = [t for t in suite.defect_types if by_type.get(t) and counts[t] < cap]
        rng.shuffle(types)
        types.sort(key=lambda t: counts[t])  # stable: the rarest types so far first, ties in random order
        for defect in types[: min(suite.per_host, target - len(cases))]:
            mutant = rng.choice(by_type[defect])
            cases.append(_case(suite, entry, host, mutant, seed))
            counts[defect] += 1

    return RepositoryResult(entry.repo, entry.commit, len(hosts), tried, cases, dict(candidates))


def assign_groups(cases: list[Case], calibration: int, heldout: float) -> None:
    """Puts one repository's cases into groups, whole host commits at a time, in a fixed hash order of the commits:
    calibration until it has ``calibration`` cases, then held-out until it has ``heldout`` of the remaining cases,
    then dev. Deterministic, and exact in its proportions (a coin flip per commit wasn't, with under 100 commits)."""
    groups: dict[str, list[Case]] = defaultdict(list)
    for case in cases:
        groups[case.split_group].append(case)
    ordered = sorted(groups, key=lambda g: hashlib.sha256(f"{_SPLIT_SALT}\x1f{g}".encode()).hexdigest())
    calibration_taken = 0
    heldout_target = round(heldout * (len(cases) - _calibration_size(groups, ordered, calibration)))
    heldout_taken = 0
    for group in ordered:
        size = len(groups[group])
        if calibration_taken < calibration:
            split, calibration_taken = "calibration", calibration_taken + size
        elif heldout_taken < heldout_target:
            split, heldout_taken = "heldout", heldout_taken + size
        else:
            split = "dev"
        for case in groups[group]:
            case.split = split


def _calibration_size(groups: dict[str, list[Case]], ordered: list[str], calibration: int) -> int:
    taken = 0
    for group in ordered:
        if taken >= calibration:
            break
        taken += len(groups[group])
    return taken


def build_suite(suite: Suite, suite_path: Path, repos_dir: Path, out_dir: Path, clone: bool = True) -> dict:
    """Builds every repository's cases, writes ``<out_dir>/<suite>.jsonl`` and its manifest, and returns the manifest."""
    results = []
    all_cases: list[Case] = []
    for entry in suite.repositories:
        repo = ensure_repository(entry, repos_dir, clone)
        result = build_repository(suite, entry, repo)
        assign_groups(result.cases, suite.calibration_per_repository, suite.heldout)
        for case in result.cases:
            check_applies(repo, case)
        results.append(result)
        all_cases.extend(result.cases)

    first_hash = content_hash(all_cases)

    # The extension: more cases appended from host commits the first build didn't use, in their own groups.
    extension_results = []
    if suite.extension is not None:
        used = frozenset(c.host_commit for c in all_cases)
        entries = {r.repo: r for r in (*suite.repositories, *suite.extension.repositories)}
        for repo_name, count in suite.extension.cases:
            entry = entries[repo_name]
            repo = ensure_repository(entry, repos_dir, clone)
            result = build_repository(suite, entry, repo, seed=suite.extension.seed, target=count, exclude=used)
            assign_groups(result.cases, 0, suite.extension.heldout)
            for case in result.cases:
                check_applies(repo, case)
            extension_results.append(result)
            all_cases.extend(result.cases)

    created = datetime.now(timezone.utc).isoformat(timespec="seconds")
    for case in all_cases:
        case.created_at = created
    out_dir.mkdir(parents=True, exist_ok=True)
    cases_path = out_dir / f"{suite.name}.jsonl"
    write_cases(cases_path, all_cases)

    manifest = {
        "suite": suite.name,
        "suite_file_sha256": hashlib.sha256(suite_path.read_bytes()).hexdigest(),
        "generator": {"name": "mcc_bench.embed", "version": __version__, "seed": suite.seed},
        "created_at": created,
        "cases_file": cases_path.name,
        "content_sha256": content_hash(all_cases),
        "first_build_content_sha256": first_hash,
        "total": len(all_cases),
        "by_split": dict(sorted(Counter(c.split for c in all_cases).items())),
        "repositories": [
            {
                "repo": r.repo,
                "commit": r.commit,
                "hosts_found": r.hosts_found,
                "hosts_tried": r.hosts_tried,
                "host_commits_used": len({c.host_commit for c in r.cases}),
                "cases": len(r.cases),
                "by_split": dict(sorted(Counter(c.split for c in r.cases).items())),
                "by_type": dict(sorted(Counter(c.defect_type for c in r.cases).items())),
                "candidates_by_type": dict(sorted(r.candidates.items())),
            }
            for r in results
        ],
        "extension": None if suite.extension is None else {
            "seed": suite.extension.seed,
            "heldout": suite.extension.heldout,
            "repositories": [
                {
                    "repo": r.repo,
                    "commit": r.commit,
                    "hosts_found": r.hosts_found,
                    "hosts_tried": r.hosts_tried,
                    "host_commits_used": len({c.host_commit for c in r.cases}),
                    "cases": len(r.cases),
                    "by_split": dict(sorted(Counter(c.split for c in r.cases).items())),
                    "by_type": dict(sorted(Counter(c.defect_type for c in r.cases).items())),
                }
                for r in extension_results
            ],
        },
    }
    (out_dir / f"{suite.name}.manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8", newline="\n")
    return manifest


def content_hash(cases: list[Case]) -> str:
    """A hash of what the cases are, leaving out when they were made: equal hashes mean the same cases."""
    lines = sorted(json.dumps({k: v for k, v in c.to_dict().items() if k != "created_at"}, sort_keys=True, ensure_ascii=False)
                   for c in cases)
    return hashlib.sha256("\n".join(lines).encode("utf-8")).hexdigest()


def ensure_repository(entry: SuiteRepository, repos_dir: Path, clone: bool = True) -> Path:
    """The local clone of a suite repository, cloned read-only if missing; fails if the pinned commit isn't in it."""
    path = repos_dir / entry.folder_name
    if not path.exists():
        if not clone:
            raise RuntimeError(f"{entry.repo} isn't cloned at {path}")
        repos_dir.mkdir(parents=True, exist_ok=True)
        subprocess.run(["git", "clone", "--quiet", "--no-tags", entry.clone_url, str(path)], check=True)
    probe = subprocess.run(["git", "-C", str(path), "cat-file", "-e", f"{entry.commit}^{{commit}}"], capture_output=True, check=False)
    if probe.returncode != 0 and clone:
        subprocess.run(["git", "-C", str(path), "fetch", "--quiet", "--no-tags", "origin"], check=True)
        probe = subprocess.run(["git", "-C", str(path), "cat-file", "-e", f"{entry.commit}^{{commit}}"], capture_output=True, check=False)
    if probe.returncode != 0:
        raise RuntimeError(f"{entry.repo}: the pinned commit {entry.commit} isn't in {path}")
    return path


def check_applies(repo: Path, case: Case) -> None:
    """Checks the case's patch applies to its host commit, using a throwaway index (the clone is never touched)."""
    with tempfile.TemporaryDirectory() as tmp:
        env = {**os.environ, "GIT_INDEX_FILE": str(Path(tmp) / "index")}
        subprocess.run(["git", "-C", str(repo), "read-tree", case.host_commit], check=True, env=env, capture_output=True)
        result = subprocess.run(["git", "-C", str(repo), "apply", "--cached", "--check", "-"], input=case.patch.encode("utf-8"),
                                env=env, capture_output=True, check=False)
        if result.returncode != 0:
            raise RuntimeError(f"{case.case_id}: the patch doesn't apply to {case.host_commit}: "
                               f"{result.stderr.decode('utf-8', 'replace').strip()}")


def _case(suite: Suite, entry: SuiteRepository, host: HostCommit, mutant: Mutant, seed: int) -> Case:
    start, end = mutant.lines
    edit = mutant.edit
    return Case(
        case_id=make_case_id("seeded", entry.repo, host.sha, mutant.file, edit.operator, edit.start, edit.end, edit.replacement),
        source="seeded",
        repo=entry.repo,
        language=mutant.language.name,
        defect_type=edit.operator,
        base_commit=host.parent,
        host_commit=host.sha,
        host_date=host.date,
        locations=[Location(mutant.file, start, end)],
        split_group=f"{entry.repo}:{host.sha}",
        expected_category=SEEDED_DEFECTS[edit.operator],
        patch=unified_patch(mutant.file, mutant.original, mutant.mutated),
        description=edit.description,
        generator={"name": "mcc_bench.embed", "version": __version__, "seed": str(seed), "suite": suite.name},
    )


def _git_bytes(repo: Path, *args: str) -> bytes:
    result = subprocess.run(["git", "-C", str(repo), "-c", "core.quotepath=off", *args], capture_output=True, check=False)
    if result.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed: {result.stderr.decode('utf-8', 'replace').strip()}")
    return result.stdout
