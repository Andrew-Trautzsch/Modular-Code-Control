import dataclasses

from mcc_bench.cases import write_cases
from mcc_bench.cli import main


def test_validate_passes_a_good_file(tmp_path, capsys, seeded_case, szz_case):
    path = tmp_path / "cases.jsonl"
    write_cases(path, [seeded_case, szz_case])

    assert main(["validate", str(path)]) == 0
    assert "2 valid case(s), 0 problem(s)" in capsys.readouterr().out


def test_validate_fails_and_explains(tmp_path, capsys, seeded_case):
    path = tmp_path / "cases.jsonl"
    path.write_text('{"case_id": "x"}\n', encoding="utf-8")

    assert main(["validate", str(path)]) == 1
    assert "problem(s)" in capsys.readouterr().out


def test_stats_counts_by_source_and_split(tmp_path, capsys, seeded_case, szz_case):
    path = tmp_path / "cases.jsonl"
    write_cases(path, [seeded_case, dataclasses.replace(seeded_case, case_id="seeded-2"), szz_case])

    assert main(["stats", str(path)]) == 0
    out = capsys.readouterr().out
    assert "3 valid case(s)" in out
    assert "seeded" in out and "szz" in out
    assert "off-by-one" in out
