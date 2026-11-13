import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../api/client";
import { candidateId, candidateSkill, liveId, liveSkill, manifest, toolId, toolRoutes } from "../test/fixtures";
import { mockApi, renderApp } from "../test/render";

const promoted: Schemas["PromoteResponse"] = {
  version: { version_id: candidateId, tool_id: toolId, version: "1.0.1", content_hash: "x", status: "live", changed: true },
  previously_live: "1.0.0",
  pull_request: { number: 7, url: "https://github.com/acme/mcc/pull/7", reused: false },
  note: null,
};

describe("tool detail", () => {
  test("opens from the tools list on the live version, with its usage and files", async () => {
    mockApi(toolRoutes());
    const { router } = renderApp("/tools");

    await userEvent.click(await screen.findByRole("link", { name: toolId }));

    expect(router.state.location.pathname).toBe(`/tools/${toolId}`);
    const live = (await screen.findAllByText("1.0.0"))[0]!.closest("tr")!;
    expect(within(live).getByText("Live")).toBeInTheDocument();
    expect(within(live).getByText("1 (25%)")).toBeInTheDocument();
    expect(within(live).getByText("7")).toBeInTheDocument();

    // Files: tool.yaml first, read-only.
    const yaml = await screen.findByLabelText("tool.yaml (read-only)");
    expect(yaml).toHaveValue(manifest("1.0.0"));
    await userEvent.click(screen.getByRole("tab", { name: "SKILL.md" }));
    expect(await screen.findByLabelText("SKILL.md (read-only)")).toHaveValue(liveSkill);
  });

  test("shows a candidate's changes against the version it was edited from", async () => {
    mockApi(toolRoutes());
    renderApp(`/tools/${toolId}?version=${candidateId}`);

    expect((await screen.findAllByText(/edited from 1\.0\.0/)).length).toBeGreaterThan(0);
    await userEvent.click(screen.getByRole("tab", { name: "Changes" }));

    expect(await screen.findByText("2 files changed since 1.0.0.")).toBeInTheDocument();
    // Changed files first; tool.yaml (version bump) before SKILL.md.
    await userEvent.click(screen.getByRole("tab", { name: "SKILL.md (modified)" }));
    expect(screen.getByLabelText("SKILL.md in 1.0.0")).toHaveTextContent("Review the change for security problems.");
    expect(screen.getByLabelText("SKILL.md in 1.0.1").textContent).toBe(candidateSkill);
  });

  test("promotes a candidate after confirming, and links the pull request", async () => {
    const calls: string[] = [];
    mockApi({
      ...toolRoutes(),
      [`/api/tools/${toolId}/versions/${candidateId}/promote`]: (request: Request) => {
        calls.push(request.method);
        return promoted;
      },
    });
    renderApp(`/tools/${toolId}?version=${candidateId}`);

    await userEvent.click(await screen.findByRole("button", { name: "Promote" }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText("acme/mcc@main:tools/")).toBeInTheDocument();
    expect(within(dialog).getByText(/1\.0\.0 is retired/)).toBeInTheDocument();

    await userEvent.click(within(dialog).getByRole("button", { name: "Promote" }));

    expect(await within(dialog).findByText("1.0.1 is live")).toBeInTheDocument();
    expect(within(dialog).getByRole("link", { name: /#7/ })).toHaveAttribute("href", "https://github.com/acme/mcc/pull/7");
    expect(calls).toEqual(["POST"]);
  });

  test("explains a failed promotion", async () => {
    mockApi({
      ...toolRoutes(),
      [`/api/tools/${toolId}/versions/${candidateId}/promote`]: () =>
        Response.json({ title: "couldn't open the pull request, so security-review wasn't promoted: 403", errors: [] }, { status: 502 }),
    });
    renderApp(`/tools/${toolId}?version=${candidateId}`);

    await userEvent.click(await screen.findByRole("button", { name: "Promote" }));
    await userEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Promote" }));

    expect(await screen.findByText(/wasn't promoted: 403/)).toBeInTheDocument();
    expect(screen.getByText("Not promoted")).toBeInTheDocument();
  });

  test("offers editing from any version and rolling back to a retired one", async () => {
    mockApi(toolRoutes());
    renderApp(`/tools/${toolId}`);

    expect(await screen.findByRole("link", { name: "Edit" })).toHaveAttribute("href", `/tools/${toolId}/edit?from=${liveId}`);
    expect(screen.queryByRole("button", { name: "Promote" })).not.toBeInTheDocument();

    await userEvent.click(screen.getByText("0.9.0"));
    expect(await screen.findByRole("button", { name: "Roll back to this version" })).toBeInTheDocument();
  });

  test("retires a candidate", async () => {
    let retired = false;
    mockApi({
      ...toolRoutes(),
      [`/api/tools/${toolId}/versions/${candidateId}/retire`]: () => {
        retired = true;
        return { version_id: candidateId, tool_id: toolId, version: "1.0.1", content_hash: "x", status: "retired", changed: true };
      },
    });
    renderApp(`/tools/${toolId}?version=${candidateId}`);

    await userEvent.click(await screen.findByRole("button", { name: "Retire" }));
    await userEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Retire" }));

    await screen.findByRole("button", { name: "Retire" }); // dialog closed, page still there
    expect(retired).toBe(true);
  });
});
