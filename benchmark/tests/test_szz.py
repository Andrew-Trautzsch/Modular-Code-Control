import subprocess
from pathlib import Path

import pytest

from mcc_bench.cases import read_cases, validate
from mcc_bench.cli import main
from mcc_bench.szz import SzzOptions, _ranges, is_fix_message, mine_repository


class History:
    """Builds a throwaway repository one commit at a time."""

    def __init__(self, root: Path):
        self.root = root
        root.mkdir(parents=True)
        self.git("init", "-q", "-b", "main")
        for key, value in (("user.email", "t@example.com"), ("user.name", "t"), ("commit.gpgsign", "false"), ("core.autocrlf", "false")):
            self.git("config", key, value)

    def git(self, *args: str) -> str:
        return subprocess.run(["git", "-C", str(self.root), *args], capture_output=True, text=True, check=True).stdout

    def commit(self, message: str, files: dict[str, str]) -> str:
        for path, content in files.items():
            target = self.root / path
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(content, encoding="utf-8", newline="\n")
        self.git("add", "-A")
        self.git("commit", "-q", "-m", message)
        return self.git("rev-parse", "HEAD").strip()


GOOD = """import { log } from './log';

export function total(items) {
  let sum = 0;
  for (let i = 0; i < items.length; i++) {
    sum += items[i];
  }
  return sum;
}
"""

BUGGY = GOOD.replace("i < items.length", "i <= items.length")


@pytest.fixture
def history(tmp_path) -> History:
    return History(tmp_path / "repo")


def test_a_fixed_bug_becomes_a_case_pointing_at_the_commit_that_introduced_it(history):
    history.commit("initial", {"README.md": "# demo\n"})
    clean = history.commit("add total", {"src/total.js": GOOD})
    bug = history.commit("refactor loop", {"src/total.js": BUGGY})
    history.commit("unrelated work", {"src/other.js": "export const x = 1;\n"})
    fix = history.commit("fix off-by-one in total", {"src/total.js": GOOD})

    cases, stats = mine_repository(history.root, repo_name="demo")

    assert stats["fix commits"] == 1
    case = cases[0]
    assert len(cases) == 1 and validate(case) == []
    assert (case.bug_commit, case.base_commit, case.fix_commit) == (bug, clean, fix)
    assert [(loc.file, loc.line_start, loc.line_end) for loc in case.locations] == [("src/total.js", 5, 5)]
    assert case.language == "javascript"
    assert "fix off-by-one in total" in case.description


@pytest.mark.parametrize(("message", "is_fix"), [
    ("Fix crash when list is empty", True),
    ("fixed math logic", True),
    ("Bugfix: wrong total", True),
    ("hotfix for login", True),
    ('Revert "add caching"', True),
    ("Handle empty input (closes #42)", True),
    ("Add new dashboard", False),
    ("Fix typo in README", False),
    ("fix lint errors", False),
    ("Bump lodash from 4.17.20 to 4.17.21", False),
    ("fix formatting", False),
    ("prefix routes with /api", False),
    ("", False),
])
def test_fix_messages(message, is_fix):
    assert is_fix_message(message) is is_fix


def test_fixes_that_only_add_lines_produce_no_case(history):
    history.commit("add total", {"src/total.js": GOOD})
    history.commit("fix missing export", {"src/total.js": GOOD + "export const VERSION = 1;\n"})

    cases, stats = mine_repository(history.root, repo_name="demo")

    assert cases == []
    assert stats["fixes skipped (only added lines or comments)"] == 1


def test_import_and_comment_changes_in_a_fix_are_not_blamed(history):
    history.commit("initial", {"README.md": "# demo\n"})
    history.commit("add total", {"src/total.js": GOOD})
    changed = GOOD.replace("import { log } from './log';", "import { log, warn } from './log';").replace("let sum = 0;", "let sum = 0; // running total")
    history.commit("fix logging", {"src/total.js": changed.replace("// running total", "")})

    cases, _ = mine_repository(history.root, repo_name="demo")

    # Only the `let sum` line counts; the import line is skipped.
    assert [[(loc.line_start, loc.line_end) for loc in c.locations] for c in cases] == [[(4, 4)]]


def test_whitespace_only_changes_are_looked_through(history):
    history.commit("initial", {"README.md": "# demo\n"})
    bug = history.commit("add total", {"src/total.js": BUGGY})
    history.commit("reindent", {"src/total.js": BUGGY.replace("  let sum", "    let sum")})
    history.commit("fix bounds", {"src/total.js": GOOD.replace("  let sum", "    let sum")})

    cases, _ = mine_repository(history.root, repo_name="demo")

    assert [c.bug_commit for c in cases] == [bug]  # not the reindent commit


def test_bugs_from_the_root_commit_or_huge_commits_are_skipped(history):
    history.commit("add total", {"src/total.js": BUGGY})  # root commit
    history.commit("fix total", {"src/total.js": GOOD})

    cases, stats = mine_repository(history.root, repo_name="demo")
    assert cases == [] and stats["skipped: bug in the root commit"] == 1

    other = History(history.root.parent / "big")
    other.commit("initial", {"README.md": "x\n"})
    other.commit("import everything", {"src/total.js": BUGGY, **{f"src/f{i}.js": f"export const v{i} = {i};\n" for i in range(40)}})
    other.commit("fix total", {"src/total.js": GOOD})

    cases, stats = mine_repository(other.root, repo_name="big", options=SzzOptions(max_bug_commit_files=30))
    assert cases == [] and stats["skipped: bug commit too large"] == 1


def test_very_large_fixes_are_treated_as_refactors(history):
    history.commit("initial", {"README.md": "x\n"})
    history.commit("add total", {"src/total.js": BUGGY})
    history.commit("fix everything", {"src/total.js": GOOD})

    cases, stats = mine_repository(history.root, repo_name="demo", options=SzzOptions(max_fix_lines=0))

    assert cases == [] and stats["fixes skipped (no code lines removed, or too large)"] == 1


def test_non_code_files_are_ignored(history):
    history.commit("initial", {"README.md": "x\n"})
    history.commit("add config", {"config.yml": "retries: 3\n"})
    history.commit("fix retries", {"config.yml": "retries: 5\n"})

    cases, _ = mine_repository(history.root, repo_name="demo")

    assert cases == []


def test_cases_from_one_fix_share_a_split(history):
    history.commit("initial", {"README.md": "x\n"})
    history.commit("add a", {"src/a.js": "export const a = 1 + 1;\n"})
    history.commit("add b", {"src/b.js": "export const b = 2 + 2;\n"})
    history.commit("fix both constants", {"src/a.js": "export const a = 1;\n", "src/b.js": "export const b = 2;\n"})

    cases, _ = mine_repository(history.root, repo_name="demo")

    assert len(cases) == 2
    assert len({c.split for c in cases}) == 1
    assert len({c.split_group for c in cases}) == 1


def test_mining_is_reproducible(history):
    history.commit("initial", {"README.md": "x\n"})
    history.commit("add total", {"src/total.js": BUGGY})
    history.commit("fix total", {"src/total.js": GOOD})

    first, _ = mine_repository(history.root, repo_name="demo")
    second, _ = mine_repository(history.root, repo_name="demo")

    assert [c.case_id for c in first] == [c.case_id for c in second]


def test_ranges_join_only_consecutive_lines():
    assert _ranges([3, 4, 5, 7, 8, 12], gap=1) == [(3, 5), (7, 8), (12, 12)]
    assert _ranges([], gap=1) == []


def test_cli_szz_writes_a_cases_file(history, tmp_path, capsys):
    history.commit("initial", {"README.md": "x\n"})
    history.commit("add total", {"src/total.js": BUGGY})
    history.commit("fix total", {"src/total.js": GOOD})
    out = tmp_path / "szz.jsonl"

    assert main(["szz", str(history.root), "--out", str(out), "--repo-name", "demo"]) == 0

    cases, problems = read_cases(out)
    assert problems == [] and len(cases) == 1
    assert "Wrote 1 historical-bug case(s)" in capsys.readouterr().out
