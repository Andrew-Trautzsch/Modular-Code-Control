import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import {
  configVersion,
  configVersions,
  healthy,
  instanceDetail,
  instanceId,
  instanceSummary,
  runDetail,
  runId,
  runSummary,
} from "../test/fixtures";
import { mockApi, renderApp } from "../test/render";

const routes = {
  "/health": healthy,
  "/api/instances": [instanceSummary],
  [`/api/instances/${instanceId}`]: instanceDetail,
  "/api/runs": [runSummary(), runSummary({ id: "01a1a98d-0000-7000-8000-000000000002", status: null, cost_usd: null, duration_ms: null })],
  [`/api/instances/${instanceId}/versions`]: configVersions,
  [`/api/instances/${instanceId}/versions/3`]: configVersion(3, "name: pr-review\nmodel: opus\n"),
  [`/api/instances/${instanceId}/versions/2`]: configVersion(2, "name: pr-review\nmodel: sonnet\n"),
  [`/api/runs/${runId}`]: runDetail,
};

describe("instance detail", () => {
  test("opens from the instances list and shows totals and runs", async () => {
    mockApi(routes);
    const { router } = renderApp("/instances");

    await userEvent.click(await screen.findByRole("link", { name: "pr-review" }));

    expect(router.state.location.pathname).toBe(`/instances/${instanceId}`);
    expect(await screen.findByText("2 succeeded · 1 partial · 1 failed")).toBeInTheDocument();
    expect(screen.getByText("$1.25")).toBeInTheDocument();
    expect(screen.getByText("config v3")).toBeInTheDocument();

    const rows = await screen.findAllByRole("row");
    expect(rows).toHaveLength(3); // header + two runs
    expect(within(rows[1]!).getByText("Partial")).toBeInTheDocument();
    expect(within(rows[1]!).getByRole("link", { name: /PR #12/ })).toHaveAttribute("href", "https://github.com/acme/widgets/pull/12");
    expect(within(rows[1]!).getByText("abc1234")).toBeInTheDocument();
    expect(within(rows[2]!).getByText("Running")).toBeInTheDocument();
  });

  test("clicking a run opens it", async () => {
    mockApi(routes);
    const { router } = renderApp(`/instances/${instanceId}`);

    const rows = await screen.findAllByRole("row");
    await userEvent.click(within(rows[1]!).getByText("27.0 s"));

    expect(router.state.location.pathname).toBe(`/runs/${runId}`);
    expect(await screen.findByRole("heading", { name: /^Tools/ })).toBeInTheDocument();
  });

  test("lists config versions and shows the selected version's YAML", async () => {
    mockApi(routes);
    const { router } = renderApp(`/instances/${instanceId}`);

    await userEvent.click(await screen.findByRole("tab", { name: /Config versions/ }));

    expect(await screen.findByText("Use opus for security")).toBeInTheDocument();
    expect(await screen.findByText(/model: opus/)).toBeInTheDocument();

    await userEvent.click(screen.getByText("v2"));

    expect(await screen.findByText(/model: sonnet/)).toBeInTheDocument();
    expect(router.state.location.search).toBe("?tab=config&version=2");
  });

  test("explains an instance without a saved config", async () => {
    mockApi({ ...routes, [`/api/instances/${instanceId}/versions`]: [] });
    renderApp(`/instances/${instanceId}?tab=config`);

    expect(await screen.findByText("No saved config")).toBeInTheDocument();
  });

  test("unknown instances say so", async () => {
    mockApi({ "/health": healthy });
    renderApp("/instances/00000000-0000-0000-0000-000000000000");

    expect(await screen.findByText("Couldn't load this")).toBeInTheDocument();
  });

  test("runs the pipeline on a pull request from the Run dialog, then follows the run", async () => {
    let started: Record<string, unknown> | undefined;
    mockApi({
      ...routes,
      "/api/settings/claude": { configured: true, kind: "oauth_token", hint: "sk-ant-oat…abcd", label: "work", updated_at: null },
      "/api/settings/github": {
        client_id: "c", signed_in: true, login: "dev", name: null, avatar_url: null, scopes: ["repo"], origin: "sign_in", signed_in_at: null,
      },
      "/api/github/repositories": [],
      "/api/runs": async (request: Request) => {
        if (request.method === "POST") {
          started = (await request.json()) as Record<string, unknown>;
          return Response.json({ run_id: runId }, { status: 202 });
        }
        return [runSummary()];
      },
    });
    const { router } = renderApp(`/instances/${instanceId}`);

    await userEvent.click(await screen.findByRole("button", { name: "Run…" }));
    const dialog = within(await screen.findByRole("dialog"));
    expect(dialog.getByRole("textbox", { name: /^Repository/ })).toHaveValue("acme/widgets");
    await userEvent.click(dialog.getByText("A pull request"));
    await userEvent.type(dialog.getByRole("textbox", { name: /^Pull request/ }), "12");
    await userEvent.type(dialog.getByRole("textbox", { name: /^Task/ }), "Check the new endpoint.");
    await userEvent.click(dialog.getByRole("button", { name: "Run" }));

    await screen.findByRole("heading", { name: "Run 01a1a98d" });
    expect(router.state.location.pathname).toBe(`/runs/${runId}`);
    expect(started).toEqual({ instance_id: instanceId, repo: "acme/widgets", branch: null, pull_request: 12, task: "Check the new endpoint." });
  });

  test("the Run dialog explains why a run can't start", async () => {
    mockApi({
      ...routes,
      "/api/settings/claude": { configured: false, kind: null, hint: null, label: null, updated_at: null },
      "/api/settings/github": {
        client_id: null, signed_in: false, login: null, name: null, avatar_url: null, scopes: [], origin: "none", signed_in_at: null,
      },
      "/api/runs": (request: Request) =>
        request.method === "POST"
          ? Response.json({ title: "pr-review needs a task: say what it should do", errors: [] }, { status: 400 })
          : [runSummary()],
    });
    renderApp(`/instances/${instanceId}`);

    await userEvent.click(await screen.findByRole("button", { name: "Run…" }));
    const dialog = within(await screen.findByRole("dialog"));
    expect(dialog.getByText(/you're not signed in/)).toBeInTheDocument();
    expect(dialog.getByText(/Pipelines that use Claude Code won't start until one is/)).toBeInTheDocument();
    await userEvent.click(dialog.getByRole("button", { name: "Run" }));

    expect(await dialog.findByText("pr-review needs a task: say what it should do")).toBeInTheDocument();
  });
});
