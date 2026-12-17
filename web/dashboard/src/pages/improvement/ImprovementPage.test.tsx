import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../../api/client";
import { delivery, healthy, toolId, toolRoutes } from "../../test/fixtures";
import { answers, improved, ready, sessionId, tests, waiting } from "../../test/improvement";
import { mockApi, renderApp } from "../../test/render";

const url = `/api/improvements/${sessionId}`;

describe("guided improvement", () => {
  test("starts from a tool's page with what should be better", async () => {
    let body: unknown;
    mockApi({
      ...toolRoutes(),
      "/health": healthy,
      "/api/improvements": async (request: Request) => {
        if (request.method === "GET") {
          return [];
        }
        body = await request.json();
        return Response.json(waiting().session, { status: 202 });
      },
      [url]: waiting({ tests: null }, { state: "writing_tests" }),
    });
    const { router } = renderApp(`/tools/${toolId}`);

    await userEvent.click(await screen.findByRole("button", { name: "Improve…" }));
    const dialog = within(await screen.findByRole("dialog", { name: `Improve ${toolId} 1.0.0` }));
    expect(dialog.getByRole("button", { name: "Write the tests" })).toBeDisabled();
    await userEvent.type(dialog.getByRole("textbox", { name: /What should be better/ }), "Say how to undo it.");
    await userEvent.click(dialog.getByRole("button", { name: "Write the tests" }));

    expect(await screen.findByText(/turning your request into goals and tests/)).toBeInTheDocument();
    expect(router.state.location.pathname).toBe(`/improvements/${sessionId}`);
    expect(body).toMatchObject({ tool_id: toolId, request: "Say how to undo it.", guidance: null });
  });

  test("a tool with an open session links to it instead", async () => {
    mockApi({ ...toolRoutes(), "/health": healthy, "/api/improvements": [{ ...waiting().session, tool_id: toolId }] });
    renderApp(`/tools/${toolId}`);

    expect(await screen.findByRole("link", { name: "Open its improvement session" })).toHaveAttribute("href", `/improvements/${sessionId}`);
    expect(screen.queryByRole("button", { name: "Improve…" })).not.toBeInTheDocument();
  });

  test("tests are read, edited, removed and approved once", async () => {
    let current: Schemas["ImprovementDetail"] = waiting();
    let approved: unknown;
    mockApi({
      "/health": healthy,
      [url]: () => current,
      [`${url}/tests`]: async (request: Request) => {
        const saved = (await request.json()) as Schemas["GuidedTestSet"];
        const problems = saved.tests.some((t) => t.task === "") ? ["test t1: plan needs a task, and this test has none"] : [];
        current = waiting({ tests: saved, test_problems: problems });
        return current;
      },
      [`${url}/approve`]: async (request: Request) => {
        approved = await request.json();
        current = waiting({ tests: current.tests, groups: {} }, { state: "queued", approved_at: "2026-12-17T03:12:00Z" });
        return current.session;
      },
    });
    renderApp(`/improvements/${sessionId}`);

    // Grouped by goal, with what a good answer does.
    const goal = within(await screen.findByRole("region", { name: "Every risky step says how to undo it." }));
    expect(goal.getByText("Add a status column to the orders table.")).toBeInTheDocument();
    expect(goal.getAllByText("Says how to undo the change.")).toHaveLength(2);
    expect(goal.getAllByText(/checked by code: at most 300 words/)).toHaveLength(2);

    // Removing can be undone.
    await userEvent.click(screen.getByRole("button", { name: "Remove Moving files" }));
    expect(await screen.findByText("Removed “Moving files”.")).toBeInTheDocument();
    expect(current.tests!.tests).toHaveLength(5);
    await userEvent.click(screen.getByRole("button", { name: "Undo" }));
    expect(await screen.findByRole("button", { name: "Remove Moving files" })).toBeInTheDocument();
    expect(current.tests).toEqual(tests);

    // A test that can't run blocks the approval until it's fixed.
    const edit = async (task: string) => {
      await userEvent.click(screen.getByRole("button", { name: "Edit Adding a database column" }));
      const dialog = within(await screen.findByRole("dialog", { name: "Edit test t1" }));
      await userEvent.clear(dialog.getByRole("textbox", { name: "What the tool is asked" }));
      if (task) {
        await userEvent.type(dialog.getByRole("textbox", { name: "What the tool is asked" }), task);
      }
      await userEvent.click(dialog.getByRole("button", { name: "Save test" }));
      await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument());
    };
    await edit("");
    expect(await screen.findByText("test t1: plan needs a task, and this test has none")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Approve and start…" })).toBeDisabled();
    await edit("Add a column.");
    await waitFor(() => expect(screen.getByRole("button", { name: "Approve and start…" })).toBeEnabled());

    // What approving costs is said before it happens: 2 × (6 + 3 × 3 + 3) runs.
    await userEvent.click(screen.getByRole("button", { name: "Approve and start…" }));
    const dialog = within(await screen.findByRole("dialog", { name: "Approve the tests and start?" }));
    expect(dialog.getByText("3 final-check tests")).toBeInTheDocument();
    expect(dialog.getByText("36 runs of the tool")).toBeInTheDocument();
    expect(dialog.queryByText("This tool can run commands")).not.toBeInTheDocument();
    await userEvent.click(dialog.getByRole("button", { name: "Approve and start" }));

    expect(await screen.findByRole("button", { name: "Stop" })).toBeInTheDocument();
    expect(approved).toEqual({ permissions: [] });
    expect(screen.queryByRole("button", { name: /^Edit/ })).not.toBeInTheDocument();
  });

  test("warns before testing a tool that can run commands", async () => {
    mockApi({ "/health": healthy, [url]: waiting({}, { runs_commands: true }) });
    renderApp(`/improvements/${sessionId}`);

    await userEvent.click(await screen.findByRole("button", { name: "Approve and start…" }));
    expect(await screen.findByText("This tool can run commands")).toBeInTheDocument();
  });

  test("new permissions are off until ticked, and what was allowed is shown again before promoting", async () => {
    const asking: Schemas["GuidedTestSet"] = {
      ...tests,
      rule_changes: [{ current: "Plan in prose.", becomes: "Steps with sub-steps." }],
      permissions: [
        { id: "p1", ability: "run", why: "To find when it started.", commands: ["git log", "git blame"] },
        { id: "p2", ability: "edit", why: "To write the plan to a file.", commands: null },
      ],
      tests: tests.tests.map((t) =>
        t.id === "t1" ? { ...t, needs: ["p1"], history: [{ message: "Add totals", date: "2025-03-14", files: [{ path: "db/totals.sql", content: "select 1;", deleted: false }] }] }
          : t.id === "t3" ? { ...t, needs: ["p2"] } : t,
      ),
    };
    let body: unknown;
    let current = waiting({ tests: asking });
    mockApi({
      "/health": healthy,
      "/api/delivery": delivery,
      "/api/tools/plan/pipelines": [{ instance_id: "01a29000-0000-7000-8000-0000000000d1", name: "feature", repo: "octo/app" }],
      [url]: () => current,
      [`${url}/approve`]: async (request: Request) => {
        body = await request.json();
        current = ready({ permissions: [asking.permissions![0]!] });
        return current.session;
      },
    });
    renderApp(`/improvements/${sessionId}`);

    // The rules are information; the past commit can be read.
    expect(within(await screen.findByRole("list", { name: "Rules your request changes" })).getByText("Now: “Plan in prose.”")).toBeInTheDocument();
    expect(screen.getByText(/Commit on 2025-03-14, “Add totals”: db\/totals.sql/)).toBeInTheDocument();

    const git = screen.getByRole("checkbox", { name: /^Run git log/ });
    const edits = screen.getByRole("checkbox", { name: /Change files/ });
    expect(git).not.toBeChecked();
    expect(edits).not.toBeChecked();
    expect(screen.getAllByText(/^left out: needs a permission/)).toHaveLength(2);

    // Looking at history is explained; changing files is a warning that names the pipelines that get it too.
    await userEvent.click(git);
    expect(screen.getByText("What this allows")).toBeInTheDocument();
    expect(await screen.findByText("feature (octo/app)")).toBeInTheDocument();
    await userEvent.click(edits);
    expect(screen.getByText("This lets the tool do more on your computer")).toBeInTheDocument();
    expect(screen.queryByText(/can run code from the project/)).not.toBeInTheDocument(); // not true of git log
    await userEvent.click(edits);
    expect(screen.getAllByText(/^left out: needs a permission/)).toHaveLength(1);

    // 5 tests stay: t2's goal g1 has 2, g2 has 1, keep has 2, so 3 practice and 2 final check: 2 × (5 + 3 × 3 + 2) runs.
    await userEvent.click(screen.getByRole("button", { name: "Approve and start…" }));
    const approve = within(await screen.findByRole("dialog", { name: "Approve the tests and start?" }));
    expect(approve.getByText("32 runs of the tool")).toBeInTheDocument();
    expect(approve.getByText("1 test left out")).toBeInTheDocument();
    expect(approve.getByText("This tool can run commands")).toBeInTheDocument();
    await userEvent.click(approve.getByRole("button", { name: "Approve and start" }));

    const allowed = within(await screen.findByRole("list", { name: "New permissions" }));
    expect(body).toEqual({ permissions: ["p1"] });
    expect(allowed.getByText("git blame")).toBeInTheDocument();
    expect(screen.queryByText(/Nothing else in the tool changes/)).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Promote 1.1.0" }));
    expect(within(await screen.findByRole("dialog", { name: "Promote plan 1.1.0?" })).getByText(/“git log”, “git blame” with any options/)).toBeInTheDocument();
  });

  test("shows what changed, every test before and after, and promotes", async () => {
    let promoted = false;
    mockApi({
      "/health": healthy,
      "/api/delivery": delivery,
      [url]: () => (promoted ? ready({ state: "promoted", pull_request_url: "https://github.test/pull/9" }) : ready()),
      [`${url}/tests/t1/answers`]: answers,
      [`${url}/promote`]: () => {
        promoted = true;
        return ready({ state: "promoted" }).session;
      },
    });
    renderApp(`/improvements/${sessionId}`);

    expect(await screen.findByText("Improved")).toBeInTheDocument();
    expect(screen.getByText(/small sample/)).toBeInTheDocument();

    // The best attempt's SKILL.md next to the current one, with its reasons; a refused attempt is there too.
    expect(screen.getByText("Asked for an undo line after risky steps.")).toBeInTheDocument();
    expect(screen.getByText("For: Every risky step says how to undo it.")).toBeInTheDocument();
    expect(screen.getByLabelText("SKILL.md in 1.0.0")).toHaveTextContent("Write a plan.");
    expect(screen.getByLabelText("SKILL.md in attempt 2")).toHaveTextContent("say how to undo it");
    await userEvent.click(screen.getByRole("tab", { name: "Attempt 1 (refused)" }));
    expect(screen.getByText(/names 'orders.sql' from a test/)).toBeInTheDocument();

    // Both answers to a test, side by side.
    const finalCheck = within(screen.getByRole("table", { name: "Final check" }));
    expect(finalCheck.getAllByText("100% ▲")).toHaveLength(2);
    await userEvent.click(finalCheck.getByRole("button", { name: "Adding a database column" }));
    const before = within(await screen.findByRole("group", { name: "Before (1.0.0)" }));
    const after = within(screen.getByRole("group", { name: "After (1.1.0)" }));
    expect(before.getByLabelText("not met")).toBeInTheDocument();
    expect(after.getAllByLabelText("met")).toHaveLength(2);
    expect(after.getByText("1. Add the column. Undo: drop the column.")).toBeInTheDocument();
    await userEvent.keyboard("{Escape}");

    await userEvent.click(screen.getByRole("button", { name: "Promote 1.1.0" }));
    const dialog = within(await screen.findByRole("dialog", { name: "Promote plan 1.1.0?" }));
    await userEvent.click(dialog.getByRole("button", { name: "Promote" }));
    expect(await screen.findByText("1.1.0 is live")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /pull request/ })).toHaveAttribute("href", "https://github.test/pull/9");
  });

  test("a verdict can be corrected, and both results are shown", async () => {
    let body: unknown;
    const corrected = ready({ result: { ...improved, kind: "looks_better" } }, { corrections: 1 });
    mockApi({
      "/health": healthy,
      [url]: ready(),
      [`${url}/tests/t1/answers`]: answers,
      [`${url}/overrule`]: async (request: Request) => {
        body = await request.json();
        return corrected;
      },
    });
    renderApp(`/improvements/${sessionId}`);

    await userEvent.click(await screen.findByRole("button", { name: "Adding a database column" }));
    const before = within(await screen.findByRole("group", { name: "Before (1.0.0)" }));
    await userEvent.click(before.getByRole("button", { name: "Mark as met" }));

    expect(await screen.findByText(/You corrected 1 verdict/)).toHaveTextContent(/Without your corrections the result is Improved/);
    expect(body).toEqual({ answer_key: "1.0.0:h:t1:1", expectation_id: "e1", passed: true });
  });

  test("one that did no better can only be rejected", async () => {
    mockApi({
      "/health": healthy,
      [url]: ready({ best_attempt: null, result: { kind: "not_better", reason: "No attempt did better than the current version on the practice tests.", final_check: null, broken: [] } }),
    });
    renderApp(`/improvements/${sessionId}`);

    expect(await screen.findByText("Not better")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Reject" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Promote/ })).not.toBeInTheDocument();
  });

  test("tests the pasted guidance for comparison after saying what it uses", async () => {
    let body: unknown;
    mockApi({
      "/health": healthy,
      [url]: ready(),
      [`${url}/versions`]: async (request: Request) => {
        body = await request.json();
        return ready().session;
      },
    });
    renderApp(`/improvements/${sessionId}`);

    await userEvent.click(await screen.findByRole("button", { name: "Test my guidance pasted in" }));
    const dialog = within(await screen.findByRole("dialog"));
    expect(dialog.getByText(/12 runs on haiku/)).toBeInTheDocument();
    await userEvent.click(dialog.getByRole("button", { name: "Start" }));
    await waitFor(() => expect(body).toEqual({ paste_guidance: true }));
  });

  test("says when it's paused, and a stopped session can be resumed", async () => {
    let current = ready({
      state: "improving", best_attempt: null, result: null, judge_result: null, attempts: [], progress: { total: 40, done: 10, current: null },
      paused_until: "2026-12-17T08:00:00Z", reason: "the plan's 5-hour window is 91% used (pausing at 90%)",
    });
    mockApi({
      "/health": healthy,
      [url]: () => current,
      [`${url}/stop`]: () => {
        current = ready({ state: "stopped", reason: "stopped", best_attempt: null, result: null, judge_result: null, attempts: [] });
        return current.session;
      },
    });
    renderApp(`/improvements/${sessionId}`);

    expect(await screen.findByText("Writing attempt 1: new instructions from the tests that failed.")).toBeInTheDocument();
    expect(screen.getByText(/91% used.*continues by itself/)).toBeInTheDocument();
    expect(screen.getByText(/10 of 40/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Stop" }));
    expect(await screen.findByRole("button", { name: "Resume" })).toBeInTheDocument();
  });

  test("the experiments page lists sessions with their results", async () => {
    mockApi({ "/health": healthy, "/api/improvements": [ready().session], "/api/experiments": [], "/api/evaluations/suites": [], "/api/tools": [] });
    renderApp("/experiments");

    const table = within(await screen.findByRole("table", { name: "Guided improvement" }));
    expect(table.getByRole("link", { name: "plan" })).toHaveAttribute("href", `/improvements/${sessionId}`);
    expect(table.getByText("60% → 100%")).toBeInTheDocument();
    expect(table.getByText("Improved")).toBeInTheDocument();
  });
});
