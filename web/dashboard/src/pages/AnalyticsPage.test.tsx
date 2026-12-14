import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../api/client";
import { healthy } from "../test/fixtures";
import { mockApi, renderApp } from "../test/render";

const suite: Schemas["SuiteInfo"] = {
  name: "bug-finding",
  model: "claude-haiku-5-5",
  track: "mcc-default-track@1.0.0",
  cases: { calibration: 11, dev: 39, heldout: 30 },
  repeats: { calibration: 1, dev: 2, heldout: 2 },
  repositories: ["lingui/js-lingui"],
  problem: null,
};

const group = (g: string): Schemas["GroupResult"] => ({
  group: g, cases: 2, runs: 4, failed_runs: 0, clean_runs: 2, catch_rate: 0.5, false_alarms_per_case: 0.5, precision: 0.5, category_match_rate: 0.5,
  input_tokens: 1, output_tokens: 1, cost_usd: 0.02, average_seconds: 20,
});

const results: Schemas["EvaluationResult"][] = [
  { suite: "bug-finding", model: "claude-haiku-5-5", tool_id: "correctness-review", version: "1.1.0", groups: [group("dev")] },
  { suite: "bug-finding", model: "claude-haiku-5-5", tool_id: "correctness-review", version: "1.2.0", groups: [group("dev")] },
];

const score = (id: string, caught: number): Schemas["CaseScore"] => ({
  case_id: id, split: "dev", repo: "lingui/js-lingui", defect_type: "off-by-one", runs: 2, failed_runs: 0, caught_share: caught, false_alarms: 0.5,
  already_there: 0, category_matched: true, caught_findings: 1, false_alarm_findings: 1, repeats: null,
});

const estimate = (value: number, low: number, high: number): Schemas["Estimate"] => ({ value, low, high });

const report = (version: string, caught: [number, number]): Schemas["VersionReport"] => ({
  suite: "bug-finding", model: "claude-haiku-5-5", tool_id: "correctness-review", version, content_hash: "h", ignored_runs: 0, group: "dev",
  cases: 2, runs: 4, failed_runs: 0, clean_runs: 2,
  catch_rate: estimate(0.5, 0.25, 0.75), false_alarms_per_case: estimate(0.5, 0.1, 0.9), precision: estimate(0.5, 0.3, 0.7), category_match_rate: estimate(1, 1, 1),
  failed_run_rate: 0, input_tokens: 1, output_tokens: 1, cost_usd: 0.02, cost_per_case: 0.01, cost_per_bug_caught: 0.01, average_seconds: 20,
  repeat_variation: { cases: 2, agreement: 0.5, catch_rate_difference: estimate(-0.5, -1, 0), false_alarms_difference: estimate(0, 0, 0) },
  by_repository: [{ key: "lingui/js-lingui", cases: 2, catch_rate: 0.5, false_alarms_per_case: 0.5 }],
  by_defect_type: [{ key: "off-by-one", cases: 2, catch_rate: 0.5, false_alarms_per_case: 0.5 }],
  case_scores: [score("seeded-aaa", caught[0]), score("seeded-bbb", caught[1])],
});

const finding = (title: string, line: number): Schemas["RecordedFinding"] => ({
  id: title, file: "src/a.ts", line_start: line, line_end: line, severity: "high", category: "correctness.off-by-one", confidence: 0.9, title, message: "m",
});

const detail: Schemas["CaseDetail"] = {
  case: {
    case_id: "seeded-aaa", repo: "lingui/js-lingui", language: "typescript", defect_type: "off-by-one", base_commit: "b", host_commit: "0123456789abcdef",
    host_date: "2025-11-11", locations: [{ file: "src/a.ts", line_start: 20, line_end: 20 }], split_group: "g", split: "dev",
    expected_category: "correctness.off-by-one", patch: "--- a/src/a.ts\n+++ b/src/a.ts\n", description: "Changed '<' to '<='",
  },
  tool_id: "correctness-review", version: "1.1.0",
  runs: [
    {
      repeat: 1, run_id: "01a28000-0000-7000-8000-000000000009", variant: "bugged", exit_status: "ok", valid_output: true, errors: [], caught: true, failed: false,
      duration_ms: 1000, cost_usd: 0.01, clean_findings: [],
      findings: [{ finding: finding("Loop runs one past the end", 20), judgment: "caught" }, { finding: finding("Unrelated worry", 90), judgment: "false_alarm" }],
    },
  ],
  clean_runs: [],
};

function api() {
  return mockApi({
    "/health": healthy,
    "/api/evaluations/suites": [suite],
    "/api/evaluations/results": results,
    "/api/evaluations/reports/bug-finding/correctness-review/1.1.0": [report("1.1.0", [1, 0])],
    "/api/evaluations/reports/bug-finding/correctness-review/1.2.0": [report("1.2.0", [1, 1])],
    "/api/evaluations/cases/bug-finding/seeded-aaa": detail,
    "/api/evaluations/compare": {
      suite: "bug-finding", model: "claude-haiku-5-5", group: "dev", a: "correctness-review@1.1.0", b: "correctness-review@1.2.0", paired_cases: 2,
      metrics: [
        { metric: "catch_rate", higher_is_better: true, a: 0.5, b: 1, difference: estimate(0.5, 0.1, 0.9), verdict: "better" },
        { metric: "false_alarms_per_case", higher_is_better: false, a: 0.5, b: 0.5, difference: estimate(0, -0.2, 0.2), verdict: "no_clear_difference" },
      ],
      gains: [{ case_id: "seeded-bbb", repo: "lingui/js-lingui", defect_type: "off-by-one", caught_a: 0, caught_b: 1, false_alarms_a: 0.5, false_alarms_b: 0.5 }],
      losses: [], fewer_false_alarms: [], more_false_alarms: [],
    } satisfies Schemas["VersionComparison"],
  });
}

describe("analytics", () => {
  test("shows a version's report card with intervals, the swing between repeats, and its cases", async () => {
    api();
    renderApp("/analytics");

    expect(await screen.findByText("False alarms per case")).toBeInTheDocument();
    expect(screen.getAllByText("(25%–75%)").length).toBeGreaterThan(0);
    expect(screen.getByText(/agreed on catching the bug 50% of the time/)).toBeInTheDocument();
    expect(screen.getByText("claude-haiku-5-5")).toBeInTheDocument();
    const cases = within(screen.getByRole("table", { name: "Cases" }));
    expect(cases.getByRole("button", { name: "seeded-aaa" })).toBeInTheDocument();
    expect(within(screen.getByRole("table", { name: "By bug type" })).getByText("off-by-one")).toBeInTheDocument();
  });

  test("compares two versions on the same cases with a verdict per number", async () => {
    api();
    renderApp("/analytics?suite=bug-finding&version=correctness-review%401.2.0&compare=correctness-review%401.1.0");

    const table = within(await screen.findByRole("table", { name: "Comparison" }));
    expect(table.getByText("better")).toBeInTheDocument();
    expect(table.getByText("no clear difference")).toBeInTheDocument();
    expect(table.getByText("50.0 pts (10.0 pts to 90.0 pts)")).toBeInTheDocument();
    expect(screen.getByText(/seeded-bbb/, { selector: "code" })).toBeInTheDocument();
    expect(within(screen.getByRole("table", { name: "Cases" })).getByRole("columnheader", { name: "Caught (A)" })).toBeInTheDocument();
  });

  test("opens a case with the planted bug and every finding judged", async () => {
    api();
    renderApp("/analytics");

    await userEvent.click(await screen.findByRole("button", { name: "seeded-aaa" }));

    expect(await screen.findByText("Changed '<' to '<='")).toBeInTheDocument();
    expect(screen.getByText("caught the bug")).toBeInTheDocument();
    expect(screen.getByText("false alarm")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "lingui/js-lingui@0123456789" })).toHaveAttribute("href", "https://github.com/lingui/js-lingui/commit/0123456789abcdef");
    expect(screen.getByRole("link", { name: "open run" })).toHaveAttribute("href", "/runs/01a28000-0000-7000-8000-000000000009");
  });
});
