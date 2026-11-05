"""The mutation injector: plants one known bug at a time into a repository and records each as a benchmark case.

For every supported file at the chosen commit, every operator proposes edits. Each edit is applied on its own and
kept only if the result still parses (so planted bugs look like code a person could write). The kept mutations are
sampled so cases spread across files and bug types, then written as ``seeded`` cases with the patch that plants
the bug and the exact lines it affects.

Files are read from git at the commit, never from the working tree, so uncommitted changes don't leak into cases.
"""

from __future__ import annotations

import difflib
import random
import subprocess
from collections import defaultdict
from dataclasses import dataclass
from pathlib import Path

from . import __version__
from .cases import SEEDED_DEFECTS, Case, Location, make_case_id
from .languages import LanguageSpec, error_count, language_for, parse
from .operators import ALL, Edit
from .splits import assign_splits

MAX_FILE_BYTES = 200_000
MAX_LINE_LENGTH = 500  # longer lines suggest minified or generated code


@dataclass(frozen=True)
class Mutant:
    file: str
    language: LanguageSpec
    edit: Edit
    original: bytes
    mutated: bytes

    @property
    def lines(self) -> tuple[int, int]:
        """The lines the bug occupies in the mutated file (1-based, inclusive)."""
        start = self.original.count(b"\n", 0, self.edit.start) + 1
        replacement = self.edit.replacement
        if not replacement:
            # A deletion: point at the line where the removed code used to be.
            total = self.mutated.count(b"\n") + (0 if self.mutated.endswith(b"\n") else 1)
            start = max(1, min(start, total))
            return start, start
        newlines = replacement.count(b"\n") - (1 if replacement.endswith(b"\n") else 0)
        return start, start + max(newlines, 0)

    def patch(self) -> str:
        return unified_patch(self.file, self.original, self.mutated)


@dataclass(frozen=True)
class MutationOptions:
    seed: int = 1
    per_file_and_operator: int = 2
    """At most this many cases of one bug type in one file, so one big file can't dominate."""
    per_operator: int = 40
    total: int = 300
    operators: tuple[str, ...] = tuple(ALL)


def mutants_for_file(path: str, source: bytes, spec: LanguageSpec, rng: random.Random, operators: tuple[str, ...]) -> list[Mutant]:
    """Every mutation of one file that still parses."""
    root = parse(spec, source).root_node
    baseline_errors = error_count(root)
    found: list[Mutant] = []
    seen: set[bytes] = set()
    for name in operators:
        for edit in ALL[name](spec, root, source, rng):
            mutated = source[: edit.start] + edit.replacement + source[edit.end:]
            if mutated == source or mutated in seen:
                continue
            if error_count(parse(spec, mutated).root_node) > baseline_errors:
                continue  # the mutation broke the syntax; a reviewer would see a compile error, not a bug
            seen.add(mutated)
            found.append(Mutant(path, spec, edit, source, mutated))
    return found


def sample(mutants: list[Mutant], options: MutationOptions) -> list[Mutant]:
    """Picks a balanced, reproducible subset: capped per file and bug type, per bug type, and in total."""
    rng = random.Random(options.seed)
    by_operator: dict[str, list[Mutant]] = defaultdict(list)
    for mutant in mutants:
        by_operator[mutant.edit.operator].append(mutant)

    chosen_by_operator: dict[str, list[Mutant]] = {}
    for operator in options.operators:
        candidates = list(by_operator.get(operator, []))
        rng.shuffle(candidates)
        per_file: dict[str, int] = defaultdict(int)
        picked = []
        for mutant in candidates:
            if per_file[mutant.file] >= options.per_file_and_operator:
                continue
            per_file[mutant.file] += 1
            picked.append(mutant)
            if len(picked) >= options.per_operator:
                break
        chosen_by_operator[operator] = picked

    # Round-robin across bug types until the total cap, so a common type can't crowd out the rare ones.
    result: list[Mutant] = []
    queues = [list(chosen_by_operator[o]) for o in options.operators if chosen_by_operator.get(o)]
    while queues and len(result) < options.total:
        for queue in list(queues):
            if len(result) >= options.total:
                break
            result.append(queue.pop(0))
            if not queue:
                queues.remove(queue)
    return result


def to_case(mutant: Mutant, repo: str, base_commit: str, seed: int) -> Case:
    start, end = mutant.lines
    edit = mutant.edit
    return Case(
        case_id=make_case_id("seeded", repo, base_commit, mutant.file, edit.operator, edit.start, edit.end, edit.replacement),
        source="seeded",
        repo=repo,
        language=mutant.language.name,
        defect_type=edit.operator,
        base_commit=base_commit,
        locations=[Location(mutant.file, start, end)],
        split_group=f"{repo}:{mutant.file}",
        expected_category=SEEDED_DEFECTS[edit.operator],
        patch=mutant.patch(),
        description=edit.description,
        generator={"name": "mcc_bench.mutate", "version": __version__, "seed": str(seed)},
    )


def mutate_repository(repo_path: str | Path, commit: str = "HEAD", options: MutationOptions = MutationOptions(),
                      repo_name: str | None = None) -> tuple[list[Case], dict[str, int]]:
    """Generates seeded cases for a repository. Returns the cases and counts of candidates per bug type."""
    repo_path = Path(repo_path)
    base = _git(repo_path, "rev-parse", "--verify", f"{commit}^{{commit}}").strip()
    name = repo_name or _repo_name(repo_path)
    rng = random.Random(options.seed)

    all_mutants: list[Mutant] = []
    for path in sorted(_git(repo_path, "ls-tree", "-r", "--name-only", "-z", base).split("\0")):
        spec = language_for(path) if path else None
        if spec is None:
            continue
        source = _git_bytes(repo_path, "show", f"{base}:{path}")
        if len(source) > MAX_FILE_BYTES or any(len(line) > MAX_LINE_LENGTH for line in source.splitlines()):
            continue
        try:
            source.decode("utf-8")
        except UnicodeDecodeError:
            continue
        all_mutants.extend(mutants_for_file(path, source, spec, rng, options.operators))

    candidates: dict[str, int] = defaultdict(int)
    for mutant in all_mutants:
        candidates[mutant.edit.operator] += 1

    cases = assign_splits(to_case(m, name, base, options.seed) for m in sample(all_mutants, options))
    return cases, dict(candidates)


def unified_patch(path: str, original: bytes, mutated: bytes) -> str:
    """A unified diff with ``a/``/``b/`` prefixes that ``git apply`` accepts, including files without a final newline."""
    before = original.decode("utf-8").splitlines(keepends=True)
    after = mutated.decode("utf-8").splitlines(keepends=True)
    out = []
    for line in difflib.unified_diff(before, after, f"a/{path}", f"b/{path}", n=3):
        out.append(line if line.endswith("\n") else line + "\n\\ No newline at end of file\n")
    return "".join(out)


def _repo_name(repo_path: Path) -> str:
    url = subprocess.run(["git", "-C", str(repo_path), "config", "--get", "remote.origin.url"],
                         capture_output=True, text=True, check=False).stdout.strip()
    name = url.rstrip("/").rsplit("/", 1)[-1].rsplit(":", 1)[-1] if url else repo_path.resolve().name
    return name.removesuffix(".git")


def _git(repo: Path, *args: str) -> str:
    return _git_bytes(repo, *args).decode("utf-8")


def _git_bytes(repo: Path, *args: str) -> bytes:
    result = subprocess.run(["git", "-C", str(repo), "-c", "core.quotepath=off", *args], capture_output=True, check=False)
    if result.returncode != 0:
        raise RuntimeError(f"git {' '.join(args)} failed: {result.stderr.decode('utf-8', 'replace').strip()}")
    return result.stdout
