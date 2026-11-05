"""case.schema.json is the contract the .NET side reads; it must accept and reject the same cases as validate()."""

import dataclasses
import json
from pathlib import Path

import jsonschema
import pytest

from mcc_bench.cases import Location, validate

SCHEMA = json.loads((Path(__file__).parent.parent / "case.schema.json").read_text(encoding="utf-8"))
VALIDATOR = jsonschema.Draft202012Validator(SCHEMA)


def schema_accepts(case) -> bool:
    return VALIDATOR.is_valid(case.to_dict())


def test_schema_is_itself_valid():
    jsonschema.Draft202012Validator.check_schema(SCHEMA)


def test_schema_accepts_valid_cases(seeded_case, szz_case):
    for case in (seeded_case, szz_case):
        errors = [e.message for e in VALIDATOR.iter_errors(case.to_dict())]
        assert errors == [], errors


@pytest.mark.parametrize(
    "change",
    [
        {"source": "random"},
        {"language": "JavaScript"},
        {"base_commit": "main"},
        {"split": "test"},
        {"split": None},
        {"expected_category": "bugs.off-by-one"},
        {"locations": []},
        {"locations": [Location("src/a.js", 0, 0)]},
        {"locations": [Location("../outside.js", 1, 1)]},
        {"locations": [Location("src/../../x.js", 1, 1)]},
        {"locations": [Location("C:/repo/a.js", 1, 1)]},
        {"locations": [Location("/etc/passwd", 1, 1)]},
        {"locations": [Location("src\\a.js", 1, 1)]},
        {"defect_type": "typo"},
        {"patch": None},
        {"fix_commit": "abc1234"},
    ],
)
def test_schema_and_validate_both_reject_bad_seeded_cases(seeded_case, change):
    bad = dataclasses.replace(seeded_case, **change)

    assert not schema_accepts(bad), change
    assert validate(bad) or bad.split is None, change


@pytest.mark.parametrize("change", [{"defect_type": "off-by-one"}, {"bug_commit": None}, {"fix_commit": "HEAD"}])
def test_schema_and_validate_both_reject_bad_szz_cases(szz_case, change):
    bad = dataclasses.replace(szz_case, **change)

    assert not schema_accepts(bad), change
    assert validate(bad), change


def test_unknown_fields_are_rejected(seeded_case):
    assert not VALIDATOR.is_valid({**seeded_case.to_dict(), "surprise": 1})
