import pytest

from mcc_bench.cases import Case, Location

SEEDED_PATCH = """--- a/src/utils/math.js
+++ b/src/utils/math.js
@@ -35,5 +35,5 @@
 export function sum(items) {
   let total = 0;
-  for (let i = 0; i < items.length; i++) {
+  for (let i = 0; i <= items.length; i++) {
     total += items[i];
"""


@pytest.fixture
def seeded_case() -> Case:
    return Case(
        case_id="seeded-0123456789abcdef",
        source="seeded",
        repo="BlochSphereAR-Webapp",
        language="javascript",
        defect_type="off-by-one",
        base_commit="b5957a2",
        locations=[Location("src/utils/math.js", 37, 37)],
        split_group="BlochSphereAR-Webapp:src/utils/math.js",
        split="dev",
        expected_category="correctness.off-by-one",
        patch=SEEDED_PATCH,
        description="Changed '<' to '<=' in a loop condition",
        generator={"name": "mutate", "version": "0.1.0"},
    )


@pytest.fixture
def szz_case() -> Case:
    return Case(
        case_id="szz-fedcba9876543210",
        source="szz",
        repo="BlochSphereAR-Webapp",
        language="javascript",
        defect_type="historical-bug",
        base_commit="3f1fdc2",
        bug_commit="874647a",
        fix_commit="80e7a68",
        locations=[Location("src/utils/quantum.js", 12, 18)],
        split_group="BlochSphereAR-Webapp:80e7a68",
        split="heldout",
        description="Lines fixed by 'fixed math logic', introduced by an earlier commit",
        generator={"name": "szz", "version": "0.1.0"},
    )
