import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../api/client";
import { healthy, instanceId, runDetail, runId, runSummary } from "../test/fixtures";
import { mockApi, renderApp } from "../test/render";

function renderRun(detail = runDetail) {
  mockApi({ "/health": healthy, [`/api/runs/${runId}`]: detail });
  return renderApp(`/runs/${runId}`);
}

describe("run detail", () => {
  test("shows what the run reviewed, linked to GitHub and its config version", async () => {
    renderRun();

    expect(await screen.findByRole("heading", { name: "Run 01a1a98d" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /PR #12/ })).toHaveAttribute("href", "https://github.com/acme/widgets/pull/12");
    expect(screen.getByRole("link", { name: "abc1234" })).toHaveAttribute(
      "href",
      "https://github.com/acme/widgets/commit/abc1234def5678",
    );
    expect(screen.getByRole("link", { name: "v3" })).toHaveAttribute("href", `/instances/${instanceId}?tab=config&version=3`);
    expect(screen.getByText("120k in / 2.9k out")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "pr-review" })).toHaveAttribute("href", `/instances/${instanceId}`);
  });

  test("shows each tool run as a card in its car, with invalid output explained and skipped tools in place", async () => {
    renderRun();

    const card = within(await screen.findByTestId("tool-run-correctness-review"));
    expect(card.getByText("invalid")).toBeInTheDocument();
    expect(card.getByText("findings[0].severity: is required")).toBeInTheDocument();
    expect(card.getByText(/^model n\/a · .+ · n\/a$/)).toBeInTheDocument(); // no model, no cost reported

    // A run from before pipelines v2: one step per car, holding its tools and the skipped one.
    const step = within(screen.getByRole("group", { name: "review step 1" }));
    expect(step.getByText("3 tools at once", { exact: false })).toBeInTheDocument();
    expect(step.getByText("Its `when` condition didn't match")).toBeInTheDocument();
    expect(step.getByText("no migrations changed")).toBeInTheDocument();
  });

  test("lists findings most severe first, hides shadow findings, and marks posted ones", async () => {
    renderRun();

    await screen.findByText("SQL injection");
    const titles = screen.getAllByText(/SQL injection|Unused import|Shadow-only finding/).map((e) => e.textContent);
    expect(titles).toEqual(["SQL injection", "Unused import"]);

    const critical = screen.getByText("SQL injection").closest("button")!;
    expect(within(critical).getByText("posted")).toBeInTheDocument();
    expect(within(critical).getByText("src/db.ts:40-42")).toBeInTheDocument();

    await userEvent.click(critical);
    expect(await screen.findByText("Use a parameterized query.")).toBeInTheDocument();

    await userEvent.click(screen.getByLabelText("Show 1 shadow finding"));
    expect(screen.getByText("Shadow-only finding")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("checkbox", { name: /low/ }));
    expect(screen.queryByText("Unused import")).not.toBeInTheDocument();
  });

  test("links posted outputs to the comment and the commit", async () => {
    renderRun();

    const comment = (await screen.findByText("Inline PR comment")).closest("tr")!;
    expect(within(comment).getByRole("link")).toHaveAttribute("href", "https://github.com/acme/widgets/pull/12#discussion_r987");
    const status = screen.getByText("Commit status").closest("tr")!;
    expect(within(status).getByRole("link")).toHaveAttribute("href", "https://github.com/acme/widgets/commit/abc1234def5678");
  });

  test("a failed local run shows its error and says nothing was posted", async () => {
    renderRun({
      ...runDetail,
      run: runSummary({ status: "failed", mode: "local", repo: null, pull_request: null, cost_usd: null }),
      error: "adapter 'claude-code' is not available",
      instance_hash: "ab".repeat(32),
      config_version: null,
      tool_runs: [],
      skipped: [],
      findings: [],
      outputs: [],
    });

    expect(await screen.findByText("The run failed")).toBeInTheDocument();
    expect(screen.getByText("adapter 'claude-code' is not available")).toBeInTheDocument();
    expect(screen.getByText("No tools ran.")).toBeInTheDocument();
    expect(screen.getByText("No findings.")).toBeInTheDocument();
    expect(screen.getByText(/local runs only preview/)).toBeInTheDocument();
    expect(screen.getByText(/unsaved/)).toBeInTheDocument();
    expect(screen.queryByText("Skipped tools")).not.toBeInTheDocument();
  });

  test("a pipelines v2 run shows its task, steps, answers, sessions, and changes", async () => {
    const tool = (id: string, overrides: Partial<Schemas["ToolRunDetail"]>): Schemas["ToolRunDetail"] => ({
      ...runDetail.tool_runs[0]!,
      id: `run-${id}`,
      tool_id: id,
      finding_count: 0,
      output_format: "text",
      abilities: ["read"],
      ...overrides,
    });
    renderRun({
      ...runDetail,
      run: runSummary({ status: "succeeded", mode: "local", trigger: "manual", pull_request: null }),
      task: "Add a dark mode toggle.",
      tool_runs: [
        tool("discover", { stage: "feature", step: 1, relation: "independent", output: "The app uses CSS variables.", session_id: "s-1" }),
        tool("build", {
          stage: "feature", step: 2, relation: "pipe", abilities: ["read", "edit"], output: "Added the toggle.",
          changed_files: [{ path: "src/theme.css", status: "modified", added: 4, removed: 1 }], changes_shared: false,
        }),
      ],
      skipped: [{ tool_id: "review", version: "1.0.0", stage: "feature", step: 3, reason: "earlier_step_failed", detail: "build failed" }],
      findings: [],
      outputs: [],
      changes: {
        workspace: "in_place",
        files: [{ path: "src/theme.css", status: "modified", added: 4, removed: 1 }],
        diff: "diff --git a/src/theme.css b/src/theme.css\n@@ -1 +1,4 @@\n-old\n+new\n",
        diff_truncated: false,
      },
    });

    expect(await screen.findByText("Add a dark mode toggle.")).toBeInTheDocument();
    const car = within(screen.getByRole("group", { name: "Car feature" }));
    expect(car.getByText("The app uses CSS variables.")).toBeInTheDocument();
    expect(within(screen.getByRole("group", { name: "feature step 2" })).getByText("piped")).toBeInTheDocument();
    expect(within(screen.getByTestId("tool-run-build")).getByText("edit")).toBeInTheDocument();
    expect(within(screen.getByTestId("tool-run-build")).getByText("Files it changed")).toBeInTheDocument();
    expect(within(screen.getByRole("group", { name: "feature step 3" })).getByText("An earlier step it depends on failed")).toBeInTheDocument();
    expect(screen.getByText("s-1")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Copy the resume command" })).toBeInTheDocument();

    // Changes: the files, the diff, and how to undo them where the run happened.
    expect(screen.getByRole("heading", { name: /Changes/ })).toBeInTheDocument();
    expect(screen.getByText(`mcc undo ${runId}`)).toBeInTheDocument();
    expect(screen.getByLabelText("The run's diff")).toHaveTextContent("+new");
  });

  test("a run just started from the dashboard shows where it is until it's recorded", async () => {
    let launches = 0;
    mockApi({
      "/health": healthy,
      [`/api/runs/${runId}`]: () => Response.json({ title: "Not found.", errors: [] }, { status: 404 }),
      [`/api/runs/${runId}/launch`]: () => {
        launches++;
        return { run_id: runId, pipeline: "pr-review", state: "preparing", target: "acme/widgets#12", error: null, queued_at: runSummary().started_at };
      },
    });
    renderApp(`/runs/${runId}`);

    expect(await screen.findByText(/pr-review on acme\/widgets#12\. Getting ready: checking out the repository\./)).toBeInTheDocument();
    expect(launches).toBeGreaterThan(0);
  });

  test("a watch's run that a newer push replaced says it never ran", async () => {
    mockApi({
      "/health": healthy,
      [`/api/runs/${runId}`]: () => Response.json({ title: "Not found.", errors: [] }, { status: 404 }),
      [`/api/runs/${runId}/launch`]: {
        run_id: runId, pipeline: "pr-review", state: "superseded", target: "acme/widgets#12", error: null, queued_at: runSummary().started_at,
      },
    });
    renderApp(`/runs/${runId}`);

    expect(await screen.findByText("This run never ran")).toBeInTheDocument();
    expect(screen.getByText(/pr-review on acme\/widgets#12\. It never ran: a newer push/)).toBeInTheDocument();
  });

  test("a dashboard run's changes are kept with the run", async () => {
    renderRun({
      ...runDetail,
      run: runSummary({ status: "succeeded", mode: "local", trigger: "dashboard" }),
      changes: { workspace: "in_place", files: [], diff: "", diff_truncated: false },
    });

    expect(await screen.findByText(/temporary checkout, which is deleted now/)).toBeInTheDocument();
    expect(screen.queryByText(/mcc undo/)).not.toBeInTheDocument();
  });
});
