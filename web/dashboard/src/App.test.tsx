import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "./api/client";
import { mockApi, renderApp } from "./test/render";

const healthy: Schemas["HealthStatus"] = { status: "healthy", database: "connected" };

const instance: Schemas["InstanceSummary"] = {
  id: "01a16620-7131-78be-bf42-4130617a96d9",
  name: "pr-review",
  repo: "Andrew-Trautzsch/BlochSphereAR-Webapp",
  first_seen_at: "2026-10-29T20:00:00Z",
  run_count: 4,
  config_version: 3,
  last_run: {
    id: "01a1a98d-82c3-7fb0-bd84-d0a2f341ea4d",
    started_at: new Date(Date.now() - 5 * 60_000).toISOString(),
    status: "partial",
    mode: "repo",
    trigger: "pull_request.opened",
    findings: 3,
  },
};

const tool: Schemas["ToolSummary"] = {
  id: "security-review",
  first_seen_at: "2026-10-29T20:00:00Z",
  versions: [
    { id: "a", version: "1.0.1", content_hash: "094d", status: "candidate", source: "human", has_content: true, first_seen_at: "2026-11-05T00:00:00Z" },
    { id: "b", version: "1.0.0", content_hash: "3819", status: "live", source: "human", has_content: true, first_seen_at: "2026-11-01T00:00:00Z" },
  ],
};

describe("dashboard shell", () => {
  test("opens on Instances and shows each instance's latest run", async () => {
    mockApi({ "/health": healthy, "/api/instances": [instance] });

    const { router } = renderApp("/");

    const row = (await screen.findByText("pr-review")).closest("tr")!;
    expect(router.state.location.pathname).toBe("/instances");
    expect(within(row).getByText("Andrew-Trautzsch/BlochSphereAR-Webapp")).toBeInTheDocument();
    expect(within(row).getByText("Partial")).toBeInTheDocument();
    expect(within(row).getByText("5 minutes ago")).toBeInTheDocument();
    expect(within(row).getByText("3 findings")).toBeInTheDocument();
    expect(within(row).getByText("v3")).toBeInTheDocument();
    expect(await screen.findByText("API connected")).toBeInTheDocument();
  });

  test("explains how to get data when there are no instances", async () => {
    mockApi({ "/health": healthy, "/api/instances": [] });

    renderApp("/instances");

    expect(await screen.findByText("No instances yet")).toBeInTheDocument();
    expect(screen.getByText(/mcc instances publish/)).toBeInTheDocument();
  });

  test("shows the API's explanation when a request is refused", async () => {
    mockApi({
      "/health": healthy,
      "/api/instances": () => Response.json({ title: "invalid token", errors: [] }, { status: 401 }),
    });

    renderApp("/instances");

    expect(await screen.findByText("invalid token")).toBeInTheDocument();
  });

  test("says when the API can't be reached", async () => {
    mockApi({
      "/health": () => new Response(null, { status: 502 }),
      "/api/instances": () => new Response(null, { status: 502 }),
    });

    renderApp("/instances");

    expect(await screen.findByText(/Can't reach the MCC API/)).toBeInTheDocument();
    expect(await screen.findByText("API unreachable")).toBeInTheDocument();
  });

  test("navigates to Tools, which shows live versions and pending candidates", async () => {
    mockApi({ "/health": healthy, "/api/instances": [instance], "/api/tools": [tool] });
    renderApp("/instances");

    await userEvent.click(await screen.findByRole("link", { name: "Tools" }));

    const row = (await screen.findByText("security-review")).closest("tr")!;
    expect(within(row).getByText("1.0.0")).toBeInTheDocument();
    expect(within(row).getByText("Live")).toBeInTheDocument();
    expect(within(row).getByText("Candidate")).toBeInTheDocument();
  });

  test("unknown addresses get a not-found page", async () => {
    mockApi({ "/health": healthy });

    renderApp("/no-such-page");

    expect(await screen.findByText("Page not found")).toBeInTheDocument();
  });
});
