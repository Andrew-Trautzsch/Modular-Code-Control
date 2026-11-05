import dataclasses

from mcc_bench.splits import HELDOUT_FRACTION, assign_splits, split_for


def test_split_is_deterministic():
    assert split_for("repo:src/a.js") == split_for("repo:src/a.js")


def test_roughly_the_configured_share_is_held_out():
    groups = [f"repo:src/file{i}.js" for i in range(5000)]
    heldout = sum(split_for(g) == "heldout" for g in groups) / len(groups)

    assert abs(heldout - HELDOUT_FRACTION) < 0.03


def test_cases_in_the_same_group_share_a_split(seeded_case):
    cases = [dataclasses.replace(seeded_case, case_id=f"seeded-{i}", split=None) for i in range(20)]

    assigned = assign_splits(cases)

    assert len({c.split for c in assigned}) == 1


def test_existing_splits_are_kept(seeded_case):
    fixed = dataclasses.replace(seeded_case, split="heldout")
    pending = dataclasses.replace(seeded_case, case_id="seeded-other", split=None)

    assigned = assign_splits([fixed, pending])

    assert assigned[0].split == "heldout"
    assert assigned[1].split in ("dev", "heldout")


def test_fraction_extremes():
    assert split_for("anything", heldout_fraction=0.0) == "dev"
    assert split_for("anything", heldout_fraction=1.0) == "heldout"
