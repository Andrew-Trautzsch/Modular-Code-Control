import dataclasses
import json

import pytest

from mcc_bench.cases import SEEDED_DEFECTS, Case, Location, make_case_id, read_cases, validate, write_cases


def test_valid_cases_have_no_errors(seeded_case, szz_case):
    assert validate(seeded_case) == []
    assert validate(szz_case) == []


def test_round_trip_through_json(tmp_path, seeded_case, szz_case):
    path = tmp_path / "cases.jsonl"
    assert write_cases(path, [seeded_case, szz_case]) == 2

    cases, problems = read_cases(path)

    assert problems == []
    assert cases == [seeded_case, szz_case]


def test_optional_empty_fields_are_left_out_of_the_json(tmp_path, seeded_case):
    path = tmp_path / "cases.jsonl"
    write_cases(path, [seeded_case])

    data = json.loads(path.read_text(encoding="utf-8"))

    assert "bug_commit" not in data and "fix_commit" not in data


def test_case_ids_are_stable_and_distinct():
    assert make_case_id("seeded", "repo", "abc1234", "a.js", 3) == make_case_id("seeded", "repo", "abc1234", "a.js", 3)
    assert make_case_id("seeded", "repo", "abc1234", "a.js", 3) != make_case_id("seeded", "repo", "abc1234", "a.js", 4)
    assert make_case_id("szz", "x").startswith("szz-")


@pytest.mark.parametrize(
    ("change", "expected"),
    [
        ({"source": "random"}, "source must be one of"),
        ({"language": "JavaScript"}, "language must be lowercase"),
        ({"base_commit": "main"}, "base_commit must be a commit SHA"),
        ({"split": "test"}, "split must be one of"),
        ({"split_group": " "}, "split_group is required"),
        ({"expected_category": "bugs.off-by-one"}, "expected_category must be an MCC category"),
        ({"locations": []}, "at least one location"),
        ({"locations": [Location("src/a.js", 0, 0)]}, "line_start must be 1 or greater"),
        ({"locations": [Location("src/utils/math.js", 9, 8)]}, "line_end must not be before line_start"),
        ({"locations": [Location("../outside.js", 1, 1)]}, "relative to the repo root"),
        ({"locations": [Location("C:/repo/a.js", 1, 1)]}, "relative to the repo root"),
        ({"locations": [Location("src\\utils\\math.js", 1, 1)]}, "relative to the repo root"),
        ({"defect_type": "typo"}, "defect_type must be one of"),
        ({"patch": None}, "need the patch"),
        ({"locations": [Location("src/other.js", 1, 1)]}, "the patch doesn't change src/other.js"),
        ({"fix_commit": "abc1234"}, "no bug_commit or fix_commit"),
    ],
)
def test_seeded_case_problems_are_reported(seeded_case, change, expected):
    errors = validate(dataclasses.replace(seeded_case, **change))

    assert any(expected in e for e in errors), errors


@pytest.mark.parametrize(
    ("change", "expected"),
    [
        ({"defect_type": "off-by-one"}, "use defect_type 'historical-bug'"),
        ({"bug_commit": None}, "need bug_commit"),
        ({"fix_commit": "HEAD"}, "need fix_commit"),
    ],
)
def test_szz_case_problems_are_reported(szz_case, change, expected):
    errors = validate(dataclasses.replace(szz_case, **change))

    assert any(expected in e for e in errors), errors


def test_every_seeded_defect_maps_to_an_mcc_category(seeded_case):
    for defect, category in SEEDED_DEFECTS.items():
        case = dataclasses.replace(seeded_case, defect_type=defect, expected_category=category)
        assert validate(case) == [], defect


def test_reading_reports_bad_lines_and_keeps_good_ones(tmp_path, seeded_case, szz_case):
    path = tmp_path / "cases.jsonl"
    bad = dataclasses.replace(szz_case, case_id="szz-bad", bug_commit=None)
    lines = [
        json.dumps(seeded_case.to_dict()),
        "not json",
        json.dumps({**seeded_case.to_dict(), "surprise": 1}),
        json.dumps(bad.to_dict()),
        json.dumps(seeded_case.to_dict()),  # duplicate id
        "",
    ]
    path.write_text("\n".join(lines), encoding="utf-8")

    cases, problems = read_cases(path)

    assert [c.case_id for c in cases] == [seeded_case.case_id]
    assert any(p.startswith("line 2:") for p in problems)
    assert any("unknown fields: surprise" in p for p in problems)
    assert any("line 4 (szz-bad)" in p for p in problems)
    assert any("duplicate case_id" in p for p in problems)


def test_writing_refuses_invalid_or_unsplit_cases(tmp_path, seeded_case):
    with pytest.raises(ValueError, match="split is not assigned"):
        write_cases(tmp_path / "x.jsonl", [dataclasses.replace(seeded_case, split=None)])
    with pytest.raises(ValueError, match="source must be one of"):
        write_cases(tmp_path / "x.jsonl", [dataclasses.replace(seeded_case, source="other")])


def test_case_round_trips_through_from_dict(seeded_case):
    assert Case.from_dict(seeded_case.to_dict()) == seeded_case
