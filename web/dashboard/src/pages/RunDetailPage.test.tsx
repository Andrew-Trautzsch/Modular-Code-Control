import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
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

  test("lists tool runs with invalid output explained and missing cost as n/a", async () => {
    renderRun();

    const row = (await screen.findByText("correctness-review")).closest("tr")!;
    expect(within(row).getByText("invalid")).toBeInTheDocument();
    expect(within(row).getByText("findings[0].severity: is required")).toBeInTheDocument();
    expect(within(row).getAllByText("n/a")).toHaveLength(2); // tokens and cost

    const skipped = screen.getByText("migration-check").closest("tr")!;
    expect(within(skipped).getByText("Its `when` condition didn't match")).toBeInTheDocument();
    expect(within(skipped).getByText("no migrations changed")).toBeInTheDocument();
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
});
