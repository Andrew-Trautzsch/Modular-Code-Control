import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../api/client";
import { healthy } from "../test/fixtures";
import { mockApi, renderApp } from "../test/render";

const suite: Schemas["SuiteInfo"] = {
  name: "bug-finding",
  model: "claude-sonnet-5-5",
  track: "mcc-default-track@1.0.0",
  cases: { calibration: 9, dev: 70, heldout: 46 },
  repeats: { calibration: 1, dev: 2, heldout: 3 },
  repositories: ["lingui/js-lingui", "Shane32/QRCoder", "JSQLParser/JSqlParser"],
  problem: null,
};

const tools: Schemas["ToolSummary"][] = [
  {
    id: "correctness-review",
    first_seen_at: "2026-10-01T00:00:00Z",
    versions: [
      { id: "v1", version: "1.1.0", content_hash: "a", status: "live", source: "imported", has_content: true, first_seen_at: "2026-10-01T00:00:00Z", about: { description: "d", model: null, abilities: ["read"], output_format: "findings" } },
      { id: "v2", version: "1.2.0", content_hash: "b", status: "candidate", source: "human", has_content: true, first_seen_at: "2026-12-01T00:00:00Z", about: { description: "d", model: null, abilities: ["read"], output_format: "findings" } },
    ],
  },
  {
    id: "say-hello",
    first_seen_at: "2026-10-01T00:00:00Z",
    versions: [{ id: "v3", version: "1.0.0", content_hash: "c", status: "live", source: "imported", has_content: true, first_seen_at: "2026-10-01T00:00:00Z", about: { description: "d", model: null, abilities: [], output_format: "text" } }],
  },
];

function status(overrides: Partial<Schemas["EvaluationStatus"]> = {}): Schemas["EvaluationStatus"] {
  return {
    id: "01a28000-0000-7000-8000-000000000001", suite: "bug-finding", tool_id: "correctness-review", version: "1.1.0", groups: ["calibration"],
    state: "running", total: 21, done: 11, skipped: 0, failed: 1, input_tokens: 1_200_000, output_tokens: 40_000, cost_usd: 3.3,
    plan_usage: { status: "allowed", five_hour: 0.62, five_hour_resets_at: "2026-12-14T03:00:00Z", seven_day: 0.3, seven_day_resets_at: "2026-12-20T00:00:00Z" },
    plan_usage_at_start: { status: "allowed", five_hour: 0.12, seven_day: 0.26 },
    paused_until: null, reason: null, current: "seeded-abc (repeat 1)", pause_at_five_hour: 0.9, pause_at_seven_day: 0.9, concurrency: 4,
    queued_at: "2026-12-13T22:00:00Z", updated_at: new Date().toISOString(),
    ...overrides,
  };
}

const results: Schemas["EvaluationResult"][] = [
  {
    suite: "bug-finding", model: "claude-haiku-5-5", tool_id: "correctness-review", version: "1.1.0",
    groups: [{ group: "calibration", cases: 9, runs: 9, failed_runs: 1, clean_runs: 7, catch_rate: 0.667, false_alarms_per_case: 0.44, precision: 0.6, category_match_rate: 0.5, input_tokens: 1, output_tokens: 1, cost_usd: 2.5, average_seconds: 48 }],
  },
];

describe("evaluations", () => {
  test("shows the plan's usage windows and what the evaluation has used per run", async () => {
    mockApi({ "/health": healthy, "/api/evaluations/suites": [suite], "/api/evaluations": [status()], "/api/evaluations/results": results, "/api/tools": tools });
    renderApp("/evaluations");

    expect(await screen.findByRole("progressbar", { name: "5-hour window used" })).toHaveAttribute("aria-valuenow", "62");
    expect(screen.getByRole("progressbar", { name: "Weekly window used" })).toHaveAttribute("aria-valuenow", "30");
    // 50 points over 11 runs: the first run's share isn't in the difference, so 50 / 10.
    expect(screen.getByText(/≈ 5\.0% of the 5-hour window a run; 10 left ≈ 50%/)).toBeInTheDocument();
    const card = within(screen.getByRole("group", { name: "Evaluation of correctness-review 1.1.0" }));
    expect(card.getByText(/11 of 21 runs · 1 failed \(count as misses\) · now: seeded-abc/)).toBeInTheDocument();
    const table = within(screen.getByRole("table", { name: "Results" }));
    expect(table.getByText("67%")).toBeInTheDocument();
    expect(table.getByText("0.44")).toBeInTheDocument();
  });

  test("starts an evaluation of a findings tool's version on the chosen groups", async () => {
    let body: Record<string, unknown> | undefined;
    mockApi({
      "/health": healthy,
      "/api/evaluations/suites": [suite],
      "/api/evaluations/results": [],
      "/api/tools": tools,
      "/api/settings/claude": { configured: true, kind: "oauth_token", hint: "x", label: null, updated_at: null },
      "/api/evaluations": async (request: Request) => {
        if (request.method === "POST") {
          body = (await request.json()) as Record<string, unknown>;
          return Response.json(status({ state: "queued", done: 0 }), { status: 202 });
        }
        return [];
      },
    });
    renderApp("/evaluations");

    expect(await screen.findByText(/Shown after an evaluation's first run/)).toBeInTheDocument();
    await userEvent.click(await screen.findByRole("checkbox", { name: /practice \(dev\): 70 cases × 2/ }));
    await userEvent.click(screen.getByRole("textbox", { name: "Version" }));
    await userEvent.click(await screen.findByRole("option", { name: "1.2.0 (candidate)" }));
    await userEvent.click(screen.getByRole("button", { name: "Start" }));

    expect(body).toEqual({ suite: "bug-finding", tool_id: "correctness-review", version: "1.2.0", groups: ["calibration", "dev"], pause_at_five_hour: 0.9, pause_at_seven_day: 0.9, concurrency: 4 });
  });

  test("a paused evaluation says why and when it continues", async () => {
    mockApi({
      "/health": healthy,
      "/api/evaluations/suites": [suite],
      "/api/evaluations/results": [],
      "/api/tools": tools,
      "/api/evaluations": [status({ state: "paused", paused_until: new Date(Date.now() + 3_600_000).toISOString(), reason: "the plan's 5-hour window is 91% used (pausing at 90%)", current: null })],
    });
    renderApp("/evaluations");

    expect(await screen.findByText(/Paused: the plan's 5-hour window is 91% used \(pausing at 90%\)\. Continues in 1 hour/)).toBeInTheDocument();
  });
});
