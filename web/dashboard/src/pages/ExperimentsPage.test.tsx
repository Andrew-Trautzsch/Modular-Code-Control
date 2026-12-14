import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../api/client";
import { healthy } from "../test/fixtures";
import { mockApi, renderApp } from "../test/render";

const suite: Schemas["SuiteInfo"] = {
  name: "bug-finding", model: "claude-haiku-5-5", track: "mcc-default-track@1.0.0", cases: { calibration: 11, dev: 39, heldout: 30 },
  repeats: { calibration: 1, dev: 2, heldout: 2 }, repositories: ["lingui/js-lingui"], problem: null,
};

const about = (format: "findings" | "json"): NonNullable<Schemas["ToolSummary"]["versions"][number]["about"]> => ({ description: "d", model: null, abilities: ["read"], output_format: format });

const tools: Schemas["ToolSummary"][] = [
  {
    id: "correctness-review", first_seen_at: "2026-10-01T00:00:00Z",
    versions: [
      { id: "v1", version: "1.1.0", content_hash: "a", status: "live", source: "imported", has_content: true, first_seen_at: "2026-10-01T00:00:00Z", about: about("findings") },
      { id: "v2", version: "1.3.0", content_hash: "b", status: "candidate", source: "human", has_content: true, first_seen_at: "2026-12-01T00:00:00Z", about: about("findings") },
    ],
  },
  {
    id: "tool-improver", first_seen_at: "2026-10-01T00:00:00Z",
    versions: [{ id: "v3", version: "1.0.0", content_hash: "c", status: "live", source: "imported", has_content: true, first_seen_at: "2026-10-01T00:00:00Z", about: about("json") }],
  },
];

const estimate = (value: number, low: number, high: number): Schemas["Estimate"] => ({ value, low, high });

function experiment(overrides: Partial<Schemas["Experiment"]> = {}): Schemas["Experiment"] {
  return {
    id: "01a28000-0000-7000-8000-0000000000e1", suite: "bug-finding", model: "claude-haiku-5-5", tool_id: "correctness-review", base_version: "1.1.0",
    kind: "improver", round: 1, state: "gated", candidate_version: "1.2.0", candidate_version_id: "01a28000-0000-7000-8000-0000000000f1",
    old_skill: "---\nname: correctness-review\n---\nFind bugs.\n", new_skill: "---\nname: correctness-review\n---\nFind bugs. Check loop bounds.\n",
    improver: {
      tool_id: "tool-improver", version: "1.0.0", run_id: "01a28000-0000-7000-8000-0000000000a1", misses_shown: 10, misses_available: 14,
      false_alarms_shown: 6, false_alarms_available: 6, case_ids: ["seeded-a"], summary: "Checks loop bounds first.",
      changes: [{ what: "Added a loop-bound step.", why: "Off-by-one bugs in loops were missed." }], rule_problems: [], cost_usd: 0.05,
    },
    evaluation_id: null,
    gate: { passed: true, reasons: ["nothing clearly worse, and catch rate +7.7 points, false alarms per case -0.05"], catch_rate_change: 0.077, false_alarms_change: -0.05 },
    comparison: {
      suite: "bug-finding", model: "claude-haiku-5-5", group: "dev", a: "correctness-review@1.1.0", b: "correctness-review@1.2.0", paired_cases: 39,
      metrics: [
        { metric: "catch_rate", higher_is_better: true, a: 0.756, b: 0.833, difference: estimate(0.077, -0.01, 0.15), verdict: "no_clear_difference" },
        { metric: "false_alarms_per_case", higher_is_better: false, a: 0.15, b: 0.1, difference: estimate(-0.05, -0.12, 0.02), verdict: "no_clear_difference" },
      ],
      gains: [], losses: [], fewer_false_alarms: [], more_false_alarms: [],
    },
    pull_request_url: null, error: null, created_at: "2026-12-14T03:00:00Z", updated_at: "2026-12-14T03:20:00Z",
    ...overrides,
  };
}

describe("experiments", () => {
  test("starts a round after saying what it will spend", async () => {
    let body: Record<string, unknown> | undefined;
    mockApi({
      "/health": healthy,
      "/api/evaluations/suites": [suite],
      "/api/tools": tools,
      "/api/experiments": async (request: Request) => {
        if (request.method === "POST") {
          body = (await request.json()) as Record<string, unknown>;
          return Response.json(experiment({ state: "queued", candidate_version: null }), { status: 202 });
        }
        return [];
      },
      "/api/experiments/01a28000-0000-7000-8000-0000000000e1": experiment({ state: "queued", candidate_version: null, gate: null, comparison: null, improver: null }),
    });
    renderApp("/experiments");

    expect(await screen.findByText("No rounds yet.")).toBeInTheDocument();
    await userEvent.click(await screen.findByRole("button", { name: "Start round" }));
    const dialog = within(await screen.findByRole("dialog", { name: "Start a round?" }));
    expect(dialog.getByText(/one improver run on Sonnet, then the candidate on the practice cases \(78 runs/)).toBeInTheDocument();
    await userEvent.click(dialog.getByRole("button", { name: "Start" }));

    expect(await screen.findByText("Round 1: correctness-review 1.1.0 → …")).toBeInTheDocument();
    expect(body).toEqual({ suite: "bug-finding", tool_id: "correctness-review", candidate_version: null });
  });

  test("shows a round's proposal and gate, and promotes a candidate that passed", async () => {
    let promoted = false;
    mockApi({
      "/health": healthy,
      "/api/experiments/01a28000-0000-7000-8000-0000000000e1": experiment(),
      "/api/experiments/01a28000-0000-7000-8000-0000000000e1/promote": () => {
        promoted = true;
        return experiment({ state: "promoted", pull_request_url: "https://github.test/pull/7" });
      },
    });
    renderApp("/experiments/01a28000-0000-7000-8000-0000000000e1");

    expect(await screen.findByText("Round 1: correctness-review 1.1.0 → 1.2.0")).toBeInTheDocument();
    expect(screen.getByText("passed")).toBeInTheDocument();
    expect(screen.getByText("Added a loop-bound step.")).toBeInTheDocument();
    expect(screen.getByText(/Shown 10 of 14 misses and 6 of 6 false alarms/)).toBeInTheDocument();
    expect(within(screen.getByRole("table", { name: "Comparison" })).getAllByText("no clear difference")).toHaveLength(2);

    await userEvent.click(screen.getByRole("button", { name: "Promote 1.2.0" }));
    const dialog = within(await screen.findByRole("dialog"));
    expect(dialog.getByText(/opens a pull request on GitHub/)).toBeInTheDocument();
    await userEvent.click(dialog.getByRole("button", { name: "Promote" }));
    await screen.findByRole("button", { name: "Promote 1.2.0" });
    expect(promoted).toBe(true);
  });

  test("a candidate that failed the gate can only be rejected", async () => {
    mockApi({
      "/health": healthy,
      "/api/experiments/01a28000-0000-7000-8000-0000000000e1": experiment({
        gate: { passed: false, reasons: ["not enough improvement"], catch_rate_change: 0.01, false_alarms_change: 0 },
      }),
    });
    renderApp("/experiments/01a28000-0000-7000-8000-0000000000e1");

    expect(await screen.findByText("not enough improvement")).toBeInTheDocument();
    expect(screen.getByText(/can't be promoted: it failed the gate/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Promote/ })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Reject" })).toBeInTheDocument();
  });
});
