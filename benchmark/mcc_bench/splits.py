"""Assigning cases to the dev and held-out splits.

Held-out cases are never used while improving tools, only for the final evaluation, so the improvement loop can't
overfit to them. The assignment is deterministic: it depends only on the case's ``split_group``, so regenerating
cases (or adding new ones) never moves an existing case to the other side.
"""

from __future__ import annotations

import hashlib
from typing import Iterable

from .cases import Case

HELDOUT_FRACTION = 0.3
"""Roughly this share of groups is held out. Changing it reshuffles cases between splits, so treat it as fixed."""

_SALT = "mcc-bench-split-v1"


def split_for(group: str, heldout_fraction: float = HELDOUT_FRACTION) -> str:
    """``dev`` or ``heldout`` for a split group, the same every time."""
    digest = hashlib.sha256(f"{_SALT}\x1f{group}".encode("utf-8")).digest()
    position = int.from_bytes(digest[:8], "big") / 2**64
    return "heldout" if position < heldout_fraction else "dev"


def assign_splits(cases: Iterable[Case], heldout_fraction: float = HELDOUT_FRACTION) -> list[Case]:
    """Sets ``split`` on every case that doesn't have one yet. Cases already assigned keep their split."""
    result = []
    for case in cases:
        if case.split is None:
            case.split = split_for(case.split_group, heldout_fraction)
        result.append(case)
    return result
