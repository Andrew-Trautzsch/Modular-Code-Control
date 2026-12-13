import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import { healthy, instanceDetail, instanceId, instanceSummary, repo, runDetail, runId, watchDetail, watchId, watchSummary } from "../test/fixtures";
import { mockApi, renderApp } from "../test/render";

const signedIn = {
  "/api/settings/github": { client_id: "c", signed_in: true, login: "dev", name: null, avatar_url: null, scopes: ["repo"], origin: "sign_in", signed_in_at: null },
  "/api/settings/claude": { configured: true, kind: "oauth_token", hint: "sk-ant-oat…abcd", label: "work", updated_at: null },
  "/api/github/repositories": [],
};

describe("watches", () => {
  test("lists each watch with its state, where results go, and what it did last", async () => {
    mockApi({
      "/health": healthy,
      "/api/watches": [watchSummary(), watchSummary({ id: "w2", repo: "acme/gadgets", enabled: false, post_results: true, last_event: null })],
    });
    renderApp("/watches");

    const table = within(await screen.findByRole("table"));
    const first = table.getByRole("link", { name: repo }).closest("tr")!;
    expect(within(first).getByText("Watching")).toBeInTheDocument();
    expect(within(first).getByText("Dashboard only")).toBeInTheDocument();
    expect(within(first).getByText(/#12 new push · run started/)).toBeInTheDocument();
    expect(table.getByRole("link", { name: repo })).toHaveAttribute("href", `/watches/${watchId}`);
    const second = table.getByRole("link", { name: "acme/gadgets" }).closest("tr")!;
    expect(within(second).getByText("Paused")).toBeInTheDocument();
    expect(within(second).getByText("Posts on PRs")).toBeInTheDocument();
  });

  test("adds a watch with posting off unless it's turned on, then opens it", async () => {
    let created: Record<string, unknown> | undefined;
    mockApi({
      "/health": healthy,
      ...signedIn,
      "/api/watches": (request: Request) => {
        if (request.method === "POST") {
          return request.json().then((body: Record<string, unknown>) => {
            created = body;
            return Response.json(watchDetail(), { status: 201 });
          });
        }
        return [];
      },
      "/api/instances": [instanceSummary],
      [`/api/watches/${watchId}`]: watchDetail(),
    });
    const { router } = renderApp("/watches");

    expect(await screen.findByText("No watches yet")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Watch a repository" }));
    const dialog = within(await screen.findByRole("dialog"));
    await userEvent.click(dialog.getByRole("textbox", { name: "Pipeline" }));
    await userEvent.click(await screen.findByRole("option", { name: `pr-review (${repo})` }));
    expect(dialog.getByRole("textbox", { name: /^Repository/ })).toHaveValue(repo); // the pipeline's repository
    expect(dialog.getByRole("switch", { name: /^Post results on pull requests/ })).not.toBeChecked();
    await userEvent.click(dialog.getByRole("button", { name: "Watch" }));

    expect(await screen.findByRole("heading", { name: repo })).toBeInTheDocument();
    expect(created).toEqual({ instance_id: instanceId, repo, post_results: false });
    expect(router.state.location.pathname).toBe(`/watches/${watchId}`);
  });

  test("a watch's page shows what happened to each pull request and the runs it started", async () => {
    mockApi({ "/health": healthy, [`/api/watches/${watchId}`]: watchDetail({ last_error: "GitHub answered 401 (check the token)" }) });
    renderApp(`/watches/${watchId}`);

    expect(await screen.findByText("The last check didn't work")).toBeInTheDocument();
    expect(screen.getByText(/Runs on: Opened, New push, Reopened, Marked ready for review/)).toBeInTheDocument();
    const events = within(screen.getByRole("table", { name: "Events" }));
    const rows = events.getAllByRole("row").slice(1);
    expect(within(rows[0]!).getByText("New push")).toBeInTheDocument();
    expect(within(rows[0]!).getByText("Run started")).toBeInTheDocument();
    expect(within(rows[0]!).getByRole("link", { name: "Run 01a1a98d" })).toHaveAttribute("href", `/runs/${runId}`);
    expect(within(rows[0]!).getByText("Succeeded")).toBeInTheDocument();
    expect(within(rows[1]!).getByText("Draft")).toBeInTheDocument();
    expect(within(rows[2]!).getByText("Couldn't start")).toBeInTheDocument();
    expect(within(rows[2]!).getByText(/none is set/)).toBeInTheDocument();
    const prs = within(screen.getByRole("table", { name: "Pull requests" }));
    expect(prs.getByRole("link", { name: "#13" })).toHaveAttribute("href", `https://github.com/${repo}/pull/13`);
  });

  test("turning posting on asks first; pausing and stopping change the watch", async () => {
    const requests: { method: string; body: unknown }[] = [];
    mockApi({
      "/health": healthy,
      "/api/watches": [],
      [`/api/watches/${watchId}`]: async (request: Request) => {
        if (request.method === "DELETE") {
          requests.push({ method: "DELETE", body: null });
          return new Response(null, { status: 204 });
        }
        if (request.method === "PATCH") {
          const body = (await request.json()) as Record<string, unknown>;
          requests.push({ method: "PATCH", body });
          return watchDetail(body.post_results ? { post_results: true } : { enabled: false });
        }
        return watchDetail();
      },
    });
    const { router } = renderApp(`/watches/${watchId}`);

    await userEvent.click(await screen.findByRole("switch", { name: /^Post results on pull requests/ }));
    const confirm = within(await screen.findByRole("dialog", { name: "Post results on pull requests?" }));
    expect(confirm.getByText(/from your GitHub account/)).toBeInTheDocument();
    expect(requests).toEqual([]); // nothing changes until it's confirmed
    await userEvent.click(confirm.getByRole("button", { name: "Turn on posting" }));
    expect(requests).toEqual([{ method: "PATCH", body: { post_results: true } }]);

    await userEvent.click(screen.getByRole("button", { name: "Pause" }));
    expect(requests[1]).toEqual({ method: "PATCH", body: { enabled: false } });

    await userEvent.click(screen.getByRole("button", { name: "Stop watching" }));
    await userEvent.click(within(await screen.findByRole("dialog", { name: "Stop watching?" })).getByRole("button", { name: "Stop watching" }));
    expect(await screen.findByRole("heading", { name: "Watches" })).toBeInTheDocument();
    expect(requests[2]).toEqual({ method: "DELETE", body: null });
    expect(router.state.location.pathname).toBe("/watches");
  });

  test("a pipeline's page lists its watches and adds one for that pipeline", async () => {
    mockApi({
      "/health": healthy,
      ...signedIn,
      [`/api/instances/${instanceId}`]: instanceDetail,
      "/api/watches": [watchSummary()],
    });
    renderApp(`/instances/${instanceId}?tab=watches`);

    const table = within(await screen.findByRole("table"));
    expect(table.getByRole("link", { name: repo })).toHaveAttribute("href", `/watches/${watchId}`);
    expect(table.queryByRole("columnheader", { name: "Pipeline" })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Watch a repository" }));
    const dialog = within(await screen.findByRole("dialog", { name: "Watch a repository with pr-review" }));
    expect(dialog.queryByRole("textbox", { name: "Pipeline" })).not.toBeInTheDocument();
    expect(dialog.getByRole("textbox", { name: /^Repository/ })).toHaveValue(repo);
  });

  test("a run started by a watch says so, linking to the watch", async () => {
    mockApi({
      "/health": healthy,
      [`/api/runs/${runId}`]: { ...runDetail, watch: { watch_id: watchId, repo, pull_request: 12, event: "synchronize", post_results: false } },
    });
    renderApp(`/runs/${runId}`);

    expect(await screen.findByRole("link", { name: "a watch" })).toHaveAttribute("href", `/watches/${watchId}`);
    expect(screen.getByText(/\(dashboard only\)/)).toBeInTheDocument();
  });
});
