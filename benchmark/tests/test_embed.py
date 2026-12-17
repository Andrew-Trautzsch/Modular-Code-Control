"""The suite case maker: bugs planted inside real commits (ADR-0010 §4-5), on a synthetic repository."""

import json
import subprocess
from collections import Counter
from datetime import date
from pathlib import Path

import pytest

from mcc_bench.cases import read_cases
from mcc_bench.cli import main
from mcc_bench.embed import assign_groups, build_repository, build_suite, check_applies, content_hash
from mcc_bench.hosts import changed_lines, find_hosts
from mcc_bench.suites import HostRules, SuiteError, load_suite

BASE = """export function total(items) {
  let sum = 0;
  return sum;
}
"""

# The host commit fills in the loop and adds two functions: every bug must land in these lines.
HOST = """export function total(items) {
  let sum = 0;
  for (let i = 0; i < items.length; i++) {
    if (items[i] == null) return sum;
    sum += price(items[i], rate);
  }
  return sum;
}

export async function load(store, id) {
  if (id < 0) throw new Error("bad id");
  const item = await store.get(id);
  if (!item.ready) {
    return null;
  }
  try {
    return convert(item, id);
  } catch (e) {
    log(e);
  }
}
"""

UNTOUCHED = """export function untouched(a, b) {
  if (a < b) {
    return swap(a, b);
  }
  return a;
}
"""


class Repo:
    def __init__(self, path: Path):
        self.path = path
        path.mkdir(parents=True)
        self.git("init", "-q", "-b", "main")
        for key, value in (("user.email", "t@example.com"), ("user.name", "t"), ("commit.gpgsign", "false"), ("core.autocrlf", "false")):
            self.git("config", key, value)

    def git(self, *args: str, env: dict | None = None) -> str:
        return subprocess.run(["git", "-C", str(self.path), *args], capture_output=True, text=True, check=True, env=env).stdout

    def commit(self, message: str, files: dict[str, str], when: str = "2025-03-01T12:00:00") -> str:
        for name, text in files.items():
            target = self.path / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(text, encoding="utf-8", newline="\n")
        self.git("add", "-A")
        import os
        env = {**os.environ, "GIT_AUTHOR_DATE": when, "GIT_COMMITTER_DATE": when}
        self.git("commit", "-q", "-m", message, env=env)
        return self.git("rev-parse", "HEAD").strip()


@pytest.fixture
def history(tmp_path):
    repo = Repo(tmp_path / "repos" / "widgets")
    root = repo.commit("base", {"src/cart.js": BASE, "src/other.js": UNTOUCHED}, "2024-06-01T12:00:00")
    old = repo.commit("old change", {"src/cart.js": BASE.replace("let sum = 0;", "let sum = 0; // total so far\n  sum = sum + 0;\n  sum = sum * 1;\n  sum = sum - 0;\n  sum = sum + 0;\n  sum = sum + 0;\n  sum = sum + 0;\n  sum = sum + 0;\n  sum = sum + 0;")},
                      "2022-01-01T12:00:00")  # before `since`
    host = repo.commit("fill in the cart", {"src/cart.js": HOST}, "2025-03-01T12:00:00")
    repo.commit("tests only", {"src/cart.test.js": "test('x', () => { expect(1 < 2) })\n" * 20}, "2025-03-02T12:00:00")
    huge = {f"src/gen{i}.js": f"export function g{i}(a) {{\n  if (a < {i}) {{ return a; }}\n  return {i};\n}}\n" for i in range(8)}
    repo.commit("too many files", huge, "2025-03-03T12:00:00")
    head = repo.git("rev-parse", "HEAD").strip()
    return repo, {"root": root, "old": old, "host": host, "head": head}


def write_suite(tmp_path: Path, head: str, **overrides) -> Path:
    values = {"per_repository": 4, "calibration": 0, "per_host": 2, "share": 0.5, "heldout": 0.4}
    values.update(overrides)
    text = f"""name: tiny
description: A test suite.
needs: {{ inputs: [change], output: findings }}
judge: {{ kind: planted-bug, line_tolerance: 3 }}
repositories:
  - repo: acme/widgets
    language: javascript
    commit: {head}
cases:
  hosts: {{ since: 2024-12-01, source_files: [1, 6], added_lines: [10, 150], max_files: 15 }}
  defect_types: [off-by-one, inverted-condition, removed-null-check, removed-validation, swallowed-error, dropped-await, swapped-variables]
  per_host: {values['per_host']}
  max_share_per_type: {values['share']}
  per_repository: {values['per_repository']}
  seed: 7
split:
  calibration_per_repository: {values['calibration']}
  heldout: {values['heldout']}
evaluation: {{ model: claude-sonnet-5-5 }}
"""
    path = tmp_path / "tiny.yaml"
    path.write_text(text, encoding="utf-8")
    return path


def test_host_commits_are_recent_moderate_source_changes(history, tmp_path):
    repo, shas = history
    suite = load_suite(write_suite(tmp_path, shas["head"]))

    hosts = find_hosts(repo.path, shas["head"], "javascript", suite.hosts)

    # Not the root (no parent), not the old change (before `since`), not tests only, not the 8-file commit.
    assert [h.sha for h in hosts] == [shas["host"]]
    assert hosts[0].parent == shas["old"] and hosts[0].date == "2025-03-01" and hosts[0].source_files == ("src/cart.js",)


def test_host_rules_bound_files_and_added_lines(history):
    repo, shas = history
    strict = HostRules(since=date(2024, 12, 1), source_files=(1, 6), added_lines=(10, 12), max_files=15)

    assert find_hosts(repo.path, shas["head"], "javascript", strict) == []


def test_host_rules_bound_the_whole_change(history):
    repo, shas = history
    small = HostRules(since=date(2024, 12, 1), source_files=(1, 6), added_lines=(10, 150), max_files=15, max_changed_lines=10)
    enough = HostRules(since=date(2024, 12, 1), source_files=(1, 6), added_lines=(10, 150), max_files=15, max_changed_lines=40)

    assert find_hosts(repo.path, shas["head"], "javascript", small) == []
    assert [h.sha for h in find_hosts(repo.path, shas["head"], "javascript", enough)] == [shas["host"]]


def test_every_bug_is_planted_in_lines_the_host_commit_changed(history, tmp_path):
    repo, shas = history
    suite = load_suite(write_suite(tmp_path, shas["head"], per_repository=20, per_host=7, share=1.0))
    host = find_hosts(repo.path, shas["head"], "javascript", suite.hosts)[0]
    touched = changed_lines(repo.path, host, "src/cart.js")

    result = build_repository(suite, suite.repositories[0], repo.path)

    assert len(result.cases) == 7  # one of each type, all from the one host commit
    assert {c.defect_type for c in result.cases} == set(suite.defect_types)
    for case in result.cases:
        assert case.host_commit == shas["host"] and case.base_commit == shas["old"] and case.host_date == "2025-03-01"
        assert case.locations[0].file == "src/cart.js"
        assert case.patch.startswith("--- a/src/cart.js\n+++ b/src/cart.js\n")
        removed = [i for i, line in enumerate(HOST.splitlines(), 1) if f"-{line}\n" in case.patch]
        assert all(line in touched for line in removed), case.description
        check_applies(repo.path, case)


def test_the_type_cap_and_per_host_limit_hold(history, tmp_path):
    repo, shas = history
    suite = load_suite(write_suite(tmp_path, shas["head"], per_repository=10, per_host=2, share=0.1))

    result = build_repository(suite, suite.repositories[0], repo.path)

    assert len(result.cases) == 2  # one host commit, at most 2 cases from it
    assert len({c.defect_type for c in result.cases}) == 2
    assert max(Counter(c.defect_type for c in result.cases).values()) <= max(1, int(0.1 * 10))


def test_groups_keep_a_commits_cases_together_and_calibration_comes_first(history, tmp_path):
    repo, shas = history
    suite = load_suite(write_suite(tmp_path, shas["head"], per_repository=20, per_host=7, share=1.0))
    cases = build_repository(suite, suite.repositories[0], repo.path).cases

    assign_groups(cases, calibration=3, heldout=0.4)
    assert {c.split for c in cases} == {"calibration"}  # the one commit's cases all went to calibration

    assign_groups(cases, calibration=0, heldout=0.4)
    assert len({c.split for c in cases}) == 1 and cases[0].split in ("dev", "heldout")


def test_building_twice_gives_the_same_cases(history, tmp_path):
    repo, shas = history
    suite_path = write_suite(tmp_path, shas["head"], per_repository=5, per_host=5, share=1.0)
    suite = load_suite(suite_path)

    first = build_suite(suite, suite_path, repo.path.parent, tmp_path / "out1", clone=False)
    second = build_suite(suite, suite_path, repo.path.parent, tmp_path / "out2", clone=False)

    assert first["content_sha256"] == second["content_sha256"]
    assert first["total"] == 5 and first["repositories"][0]["host_commits_used"] == 1
    cases, problems = read_cases(tmp_path / "out1" / "tiny.jsonl")
    assert problems == [] and len(cases) == 5
    assert content_hash(cases) == first["content_sha256"]
    manifest = json.loads((tmp_path / "out1" / "tiny.manifest.json").read_text(encoding="utf-8"))
    assert manifest["repositories"][0]["commit"] == shas["head"] and manifest["generator"]["seed"] == 7


def test_a_pinned_commit_that_is_missing_is_an_error(history, tmp_path):
    repo, _ = history
    suite_path = write_suite(tmp_path, "deadbeef" * 5)

    with pytest.raises(RuntimeError, match="pinned commit"):
        build_suite(load_suite(suite_path), suite_path, repo.path.parent, tmp_path / "out", clone=False)


def test_the_build_and_survey_commands(history, tmp_path, capsys):
    repo, shas = history
    suite_path = write_suite(tmp_path, shas["head"], per_repository=3, per_host=3, share=1.0)

    assert main(["build", str(suite_path), "--repos", str(repo.path.parent), "--out", str(tmp_path / "out"), "--no-clone"]) == 0
    assert "Wrote 3 case(s)" in capsys.readouterr().out

    assert main(["survey", str(suite_path), "--repos", str(repo.path.parent), "--no-clone"]) == 0
    out = capsys.readouterr().out
    assert "acme/widgets" in out and "places to plant" in out


@pytest.mark.parametrize(("old", "new", "problem"), [
    ("commit: aaaa", "commit: abc1234", "full 40-character SHA"),
    ("commit: aaaa", "commit: 1234", "must be quoted"),
    ("repo: acme/widgets", "repo: widgets", "owner/name"),
    ("language: javascript", "language: cobol", "language must be one of"),
    ("defect_types: [off-by-one,", "defect_types: [typo,", "defect_types must list"),
    ("max_share_per_type: 0.5", "max_share_per_type: 2", "max_share_per_type must be a number"),
    ("since: 2024-12-01", "since: soon", "since must be a date"),
])
def test_suite_problems_are_reported(tmp_path, old, new, problem):
    text = write_suite(tmp_path, "a" * 40).read_text(encoding="utf-8").replace("a" * 40, "aaaa")
    assert old in text
    path = tmp_path / "bad.yaml"
    path.write_text(text.replace(old, new), encoding="utf-8")

    with pytest.raises(SuiteError, match=problem):
        load_suite(path)


def test_the_real_suite_file_is_valid():
    suite = load_suite(Path(__file__).parent.parent / "suites" / "bug-finding.yaml")

    assert [r.repo for r in suite.repositories] == ["lingui/js-lingui", "Shane32/QRCoder", "JSQLParser/JSqlParser"]
    assert "inserted-secret" not in suite.defect_types and "removed-validation" not in suite.defect_types
    assert suite.per_host == 2 and suite.heldout == 0.4 and suite.per_repository == 25


def test_groups_are_filled_to_exact_proportions():
    from mcc_bench.cases import Case, Location

    cases = [Case(case_id=f"seeded-{i:016x}", source="seeded", repo="acme/widgets", language="javascript", defect_type="off-by-one",
                  base_commit="a" * 40, host_commit=f"{i:040x}", locations=[Location("a.js", 1, 1)], split_group=f"acme/widgets:{i // 2}",
                  patch="--- a/a.js\n+++ b/a.js\n") for i in range(40)]  # 20 commits, 2 cases each

    assign_groups(cases, calibration=3, heldout=0.4)

    counts = Counter(c.split for c in cases)
    assert counts["calibration"] == 4  # two whole commits: 3 asked, commits aren't split
    assert counts["heldout"] == 14 and counts["dev"] == 22  # 40% of the remaining 36, rounded to whole commits
    for group in {c.split_group for c in cases}:
        assert len({c.split for c in cases if c.split_group == group}) == 1


STOCK = """export function restock(items, minimum) {
  const low = [];
  for (let i = 0; i < items.length; i++) {
    const item = items[i];
    if (item.count < minimum) {
      low.push(item);
    }
  }
  if (low.length === 0) {
    return null;
  }
  return low;
}
"""


def test_an_extension_appends_cases_from_unused_commits_without_touching_the_first_build(history, tmp_path):
    repo, shas = history
    head = repo.commit("add restocking", {"src/stock.js": STOCK}, "2025-04-01T12:00:00")
    plain_path = write_suite(tmp_path, head, per_repository=2, per_host=2, share=1.0)
    first = build_suite(load_suite(plain_path), plain_path, repo.path.parent, tmp_path / "plain", clone=False)

    extended_path = tmp_path / "extended.yaml"
    extended_path.write_text(plain_path.read_text(encoding="utf-8") +
                             "extension:\n  seed: 11\n  heldout: 0.0\n  cases:\n    acme/widgets: 2\n", encoding="utf-8")
    manifest = build_suite(load_suite(extended_path), extended_path, repo.path.parent, tmp_path / "extended", clone=False)

    assert manifest["first_build_content_sha256"] == first["content_sha256"]
    cases, problems = read_cases(tmp_path / "extended" / "tiny.jsonl")
    assert problems == [] and manifest["total"] == 4
    first_hosts = {c.host_commit for c in cases[:2]}
    added = cases[2:]
    assert {c.host_commit for c in added}.isdisjoint(first_hosts)
    assert all(c.split == "dev" and c.generator["seed"] == "11" for c in added)
    assert manifest["extension"]["repositories"][0]["cases"] == 2


@pytest.mark.parametrize(("extension", "problem"), [
    ("extension:\n  seed: 1\n  heldout: 0.3\n  cases:\n    acme/gadgets: 3\n", "isn't in repositories"),
    ("extension:\n  seed: 1\n  heldout: 0.3\n  cases:\n    acme/widgets: 0\n", "positive whole number"),
    ("extension:\n  seed: 1\n  heldout: 0.3\n", "must map repositories"),
])
def test_extension_problems_are_reported(tmp_path, extension, problem):
    path = write_suite(tmp_path, "a" * 40)
    path.write_text(path.read_text(encoding="utf-8") + extension, encoding="utf-8")

    with pytest.raises(SuiteError, match=problem):
        load_suite(path)
