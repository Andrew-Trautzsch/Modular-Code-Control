import json
import random
import subprocess
from pathlib import Path

import pytest

from mcc_bench.cases import read_cases, validate
from mcc_bench.cli import main
from mcc_bench.languages import LANGUAGES
from mcc_bench.mutate import MutationOptions, Mutant, mutants_for_file, mutate_repository, sample, unified_patch
from mcc_bench.operators import Edit

JS = LANGUAGES[".js"]

APP = """export function total(items) {
  let sum = 0;
  for (let i = 0; i < items.length; i++) {
    sum += items[i].price;
  }
  return sum;
}

export function find(user) {
  if (user == null) return null;
  return lookup(user.id, user.name);
}
"""

SERVICE = """public class Service {
    public int Count(int[] values) {
        if (values == null) throw new System.ArgumentNullException();
        var n = 0;
        for (var i = 0; i < values.Length; i++) { n++; }
        return n;
    }
}
"""


def git(repo: Path, *args: str) -> str:
    return subprocess.run(["git", "-C", str(repo), *args], capture_output=True, text=True, check=True).stdout


@pytest.fixture
def repo(tmp_path) -> Path:
    path = tmp_path / "sample-repo"
    (path / "src").mkdir(parents=True)
    (path / "src" / "app.js").write_text(APP, encoding="utf-8", newline="\n")
    (path / "src" / "Service.cs").write_text(SERVICE, encoding="utf-8", newline="\n")
    (path / "src" / "app.test.js").write_text("test('x', () => { expect(1 < 2) });\n", encoding="utf-8", newline="\n")
    git(path.parent, "init", "-q", "-b", "main", str(path))
    git(path, "config", "user.email", "t@example.com")
    git(path, "config", "user.name", "t")
    git(path, "config", "commit.gpgsign", "false")
    git(path, "config", "core.autocrlf", "false")
    git(path, "add", "-A")
    git(path, "commit", "-q", "-m", "base")
    return path


def test_cases_are_valid_and_reproducible(repo):
    first, candidates = mutate_repository(repo, repo_name="sample")
    second, _ = mutate_repository(repo, repo_name="sample")

    assert first
    assert all(validate(c) == [] for c in first)
    assert [c.case_id for c in first] == [c.case_id for c in second]
    assert sum(candidates.values()) >= len(first)
    assert {c.language for c in first} == {"javascript", "csharp"}


def test_test_files_are_not_mutated(repo):
    cases, _ = mutate_repository(repo, repo_name="sample")

    assert all(not c.locations[0].file.endswith(".test.js") for c in cases)


def test_every_patch_applies_and_points_at_the_bug(repo):
    cases, _ = mutate_repository(repo, repo_name="sample")
    base = git(repo, "rev-parse", "HEAD").strip()

    for case in cases:
        assert case.base_commit == base
        patch_file = repo.parent / "case.patch"
        patch_file.write_text(case.patch, encoding="utf-8", newline="")
        git(repo, "apply", "--check", str(patch_file))

        # The recorded line holds the planted change (or, for deletions, sits where the code was).
        git(repo, "apply", str(patch_file))
        mutated = (repo / case.locations[0].file).read_text(encoding="utf-8").splitlines()
        assert 1 <= case.locations[0].line_start <= len(mutated)
        git(repo, "checkout", "--", ".")


def test_uncommitted_changes_are_ignored(repo):
    before, _ = mutate_repository(repo, repo_name="sample")
    (repo / "src" / "app.js").write_text("// totally different\n", encoding="utf-8")

    after, _ = mutate_repository(repo, repo_name="sample")

    assert [c.case_id for c in before] == [c.case_id for c in after]


def test_cases_from_one_file_share_a_split(repo):
    cases, _ = mutate_repository(repo, repo_name="sample")

    by_file = {}
    for case in cases:
        by_file.setdefault(case.locations[0].file, set()).add(case.split)
    assert all(len(splits) == 1 for splits in by_file.values())


def test_off_by_one_case_is_described_and_located(repo):
    cases, _ = mutate_repository(repo, repo_name="sample", options=MutationOptions(operators=("off-by-one",)))

    loop = next(c for c in cases if c.locations[0].file == "src/app.js")
    assert loop.locations[0].line_start == 3
    assert loop.expected_category == "correctness.off-by-one"
    assert "'<' to '<='" in loop.description


def _mutant(file: str, operator: str, n: int) -> Mutant:
    return Mutant(file, JS, Edit(operator, n, n, b"x", "d"), b"a", b"b")


def test_sampling_caps_per_file_per_operator_and_total():
    mutants = [_mutant(f"f{f}.js", op, n) for f in range(10) for op in ("off-by-one", "inverted-condition") for n in range(5)]

    picked = sample(mutants, MutationOptions(per_file_and_operator=2, per_operator=8, total=12))

    assert len(picked) == 12
    per_key = {}
    for m in picked:
        per_key[(m.file, m.edit.operator)] = per_key.get((m.file, m.edit.operator), 0) + 1
    assert max(per_key.values()) <= 2
    ops = [m.edit.operator for m in picked]
    assert ops.count("off-by-one") == ops.count("inverted-condition")  # round-robin keeps types balanced


def test_sampling_is_reproducible_by_seed():
    mutants = [_mutant(f"f{f}.js", "off-by-one", n) for f in range(20) for n in range(3)]

    a = sample(mutants, MutationOptions(seed=7, per_operator=10))
    b = sample(mutants, MutationOptions(seed=7, per_operator=10))
    c = sample(mutants, MutationOptions(seed=8, per_operator=10))

    assert a == b
    assert a != c


def test_patch_handles_files_without_a_final_newline(tmp_path):
    patch = unified_patch("a.js", b"let x = 1 < 2;", b"let x = 1 <= 2;")

    assert "\\ No newline at end of file" in patch


def test_location_of_a_deletion_is_where_the_code_was():
    source = b"function f(a) {\n  if (a == null) return;\n  use(a);\n}\n"
    [mutant] = mutants_for_file("f.js", source, JS, random.Random(1), ("removed-null-check",))

    assert mutant.lines == (2, 2)  # line 2 is now `use(a);`, right where the check used to be


def test_cli_mutate_writes_a_cases_file(repo, tmp_path, capsys):
    out = tmp_path / "out" / "cases.jsonl"

    assert main(["mutate", str(repo), "--out", str(out), "--repo-name", "sample", "--max", "5"]) == 0

    cases, problems = read_cases(out)
    assert problems == [] and len(cases) == 5
    assert "Wrote 5 seeded case(s)" in capsys.readouterr().out
    assert all(json.loads(line)["split"] in ("dev", "heldout") for line in out.read_text(encoding="utf-8").splitlines())
