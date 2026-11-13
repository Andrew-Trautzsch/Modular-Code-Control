import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../../api/client";
import { parseInstance } from "../../lib/instanceYaml";
import { delivery, healthy, instanceDetail, instanceId, instanceSummary, prReviewYaml as prReview, repo } from "../../test/fixtures";
import { mockApi, renderApp } from "../../test/render";

const wait = { timeout: 3000 };

const fakeHash = (yaml: string) => [...yaml].reduce((h, c) => (h * 31 + c.charCodeAt(0)) >>> 0, 7).toString(16).padStart(64, "0");

const published = ["security-review", "correctness-review"];

const library: Schemas["ToolSummary"][] = [
  ...published.map((id) => ({
    id,
    first_seen_at: "2026-10-29T20:00:00Z",
    versions: [{ id: `${id}-1`, version: "1.0.0", content_hash: "a", status: "live" as const, source: "human" as const, has_content: true, first_seen_at: "2026-10-29T20:00:00Z" }],
  })),
  {
    id: "sql-review",
    first_seen_at: "2026-11-01T00:00:00Z",
    versions: [{ id: "sql-1", version: "0.1.0", content_hash: "b", status: "observed", source: "imported", has_content: true, first_seen_at: "2026-11-01T00:00:00Z" }],
  },
];

const v3: Schemas["InstanceVersionDetail"] = {
  instance_id: instanceId,
  name: "pr-review",
  repo,
  number: 3,
  content_hash: fakeHash(prReview),
  source: "imported",
  message: null,
  pull_request_url: null,
  created_at: "2026-11-05T00:00:00Z",
  runs: 2,
  yaml: prReview,
};

/** Mirrors the server's checks that matter here: every stage needs a tool; unpublished tools get a warning. */
function validate(yaml: string): Schemas["InstanceCheckResponse"] {
  const parsed = parseInstance(yaml);
  if (!parsed.ok) return { valid: false, name: null, content_hash: null, errors: [{ path: "", message: parsed.error }], warnings: [] };
  const errors = parsed.view.stages.flatMap((s, i) => (s.tools.length === 0 ? [{ path: `stages[${i}].tools`, message: "must list at least one tool" }] : []));
  const warnings = parsed.view.stages
    .flatMap((s) => s.tools)
    .filter((t) => !published.includes(t.id))
    .map((t) => `${t.id} isn't published to the API; runs will use its tools folder`);
  return { valid: errors.length === 0, name: parsed.view.name, content_hash: errors.length ? null : fakeHash(yaml), errors, warnings };
}

function routes(extra: Record<string, unknown> = {}) {
  const checked: string[] = [];
  const saved: Schemas["SaveInstanceRequest"][] = [];
  const handlers = {
    "/health": healthy,
    "/api/instances": [instanceSummary],
    [`/api/instances/${instanceId}`]: instanceDetail,
    [`/api/instances/${instanceId}/versions`]: [],
    [`/api/instances/${instanceId}/versions/3`]: v3,
    "/api/tools": library,
    "/api/delivery": delivery,
    "/api/instance-configs/validate": async (request: Request) => {
      const { yaml } = (await request.json()) as { yaml: string };
      checked.push(yaml);
      return validate(yaml);
    },
    "/api/instance-configs": async (request: Request) => {
      const body = (await request.json()) as Schemas["SaveInstanceRequest"];
      saved.push(body);
      return {
        version: { instance_id: instanceId, name: "pr-review", repo: body.repo, version: 4, content_hash: fakeHash(body.yaml), created: true },
        pull_request: body.repo ? { number: 9, url: `https://github.com/${body.repo}/pull/9`, reused: false } : null,
        note: body.repo ? null : "local-only instance: no pull request",
      };
    },
    ...extra,
  };
  mockApi(handlers as Parameters<typeof mockApi>[0]);
  return { checked, saved, last: () => checked.at(-1) ?? "" };
}

const stage = (name: string) => screen.getByRole("group", { name: `Stage ${name}` });

async function openEditor() {
  const api = routes();
  const app = renderApp(`/instances/${instanceId}/edit`);
  await screen.findByRole("heading", { name: "Edit pr-review" });
  await screen.findByText(/no changes yet/, {}, wait);
  return { ...api, ...app };
}

describe("instance editor", () => {
  test("opens from the instance page on the latest config, as a board of stages and tools", async () => {
    routes();
    const { router } = renderApp(`/instances/${instanceId}`);

    await userEvent.click(await screen.findByRole("link", { name: "Edit config" }));

    expect(router.state.location.pathname).toBe(`/instances/${instanceId}/edit`);
    expect(await screen.findByText(/no changes yet/, {}, wait)).toBeInTheDocument();
    const review = stage("review");
    expect(within(review).getByText("security-review")).toBeInTheDocument();
    expect(within(review).getByText("correctness-review")).toBeInTheDocument();
    expect(within(review).getByRole("switch", { name: "Run its tools in parallel" })).toBeChecked();
    expect(screen.getByRole("button", { name: "Save…" })).toBeDisabled();
  });

  test("adds a tool from the library, warning that it isn't published", async () => {
    const api = await openEditor();

    await userEvent.click(screen.getByRole("button", { name: "Add sql-review to a stage" }));
    await userEvent.click(await screen.findByRole("menuitem", { name: "review" }));

    expect(within(stage("review")).getByText("sql-review")).toBeInTheDocument();
    expect(await screen.findByText("Warnings (saving is still allowed)", {}, wait)).toBeInTheDocument();
    expect(screen.getByLabelText(/Warning: sql-review isn't published/)).toBeInTheDocument();
    expect(api.last()).toContain('      - id: sql-review\n        version: "^0.1.0"\n');
    expect(screen.getByRole("button", { name: "Save…" })).toBeEnabled();
  });

  test("a tool already in the stage isn't added twice", async () => {
    await openEditor();

    await userEvent.click(screen.getByRole("button", { name: "Add security-review to a stage" }));
    expect(await screen.findByRole("menuitem", { name: "review" })).toBeDisabled();
  });

  test("sets a tool's paths and version, keeping the rest of the YAML", async () => {
    const api = await openEditor();

    await userEvent.click(screen.getByRole("button", { name: "Edit correctness-review in review" }));
    await userEvent.type(await screen.findByRole("textbox", { name: /Only when these paths change/ }), "src/**{enter}");
    const version = screen.getByRole("textbox", { name: /^Version/ });
    await userEvent.clear(version);
    await userEvent.type(version, "1.0.0{enter}");

    await screen.findByText("when src/**");
    await screen.findByText(/^Valid$/, {}, wait);
    const yaml = api.last();
    expect(yaml).toContain('      - id: correctness-review\n        version: "1.0.0"\n        when:\n          paths_changed: ["src/**"]\n');
    expect(yaml).toContain("model: sonnet # pinned for comparable analytics");
    expect(yaml).toContain("      # the security reviewer first\n");
  });

  test("a stage without tools is flagged on the board and blocks saving", async () => {
    await openEditor();

    await userEvent.click(screen.getByRole("button", { name: "Add stage" }));

    const added = stage("stage");
    expect(await within(added).findByText("tools: must list at least one tool", {}, wait)).toBeInTheDocument();
    expect(screen.getByText("1 problem")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save…" })).toBeDisabled();

    // Moving a tool into it fixes it.
    await userEvent.click(screen.getByRole("button", { name: "Edit correctness-review in review" }));
    await userEvent.click(await screen.findByRole("textbox", { name: "Move to stage" }));
    await userEvent.click(await screen.findByRole("option", { name: "stage" }));

    expect(within(stage("stage")).getByText("correctness-review")).toBeInTheDocument();
    expect(await screen.findByText(/^Valid$/, {}, wait)).toBeInTheDocument();
  });

  test("settings edit the YAML in place", async () => {
    const api = await openEditor();

    await userEvent.click(screen.getByRole("tab", { name: "Settings" }));
    const model = screen.getByRole("textbox", { name: /^Model/ });
    await userEvent.clear(model);
    await userEvent.type(model, "opus{enter}");
    await userEvent.click(screen.getByRole("checkbox", { name: /Commit status/ }));

    await screen.findByText(/^Valid$/, {}, wait);
    expect(api.last()).toContain("model: opus # pinned for comparable analytics");
    expect(api.last()).toContain("outputs:\n  - pr_review_comment\n  - pr_summary_comment\n  - commit_status\n");
    expect(screen.getByRole("textbox", { name: /^Name/ })).toBeDisabled();
  });

  test("unreadable YAML disables the visual tabs until it's fixed", async () => {
    await openEditor();

    await userEvent.click(screen.getByRole("tab", { name: "YAML" }));
    const editor = screen.getByLabelText("Instance config YAML");
    await userEvent.type(editor, "{[}");

    expect(await screen.findByText("The YAML can't be read")).toBeInTheDocument();
    expect(screen.getByRole("tab", { name: "Pipeline" })).toBeDisabled();
  });

  test("saves with a message against the latest version and opens the new version", async () => {
    const api = await openEditor();
    await userEvent.click(screen.getByRole("button", { name: "Add sql-review to a stage" }));
    await userEvent.click(await screen.findByRole("menuitem", { name: "review" }));
    await screen.findByText("Warnings (saving is still allowed)", {}, wait);

    await userEvent.click(screen.getByRole("button", { name: "Save…" }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText(repo)).toBeInTheDocument();
    await userEvent.type(within(dialog).getByLabelText(/What changed/), "Add the SQL reviewer");
    await userEvent.click(within(dialog).getByRole("button", { name: "Save" }));

    expect(await within(dialog).findByText("Saved as v4")).toBeInTheDocument();
    expect(within(dialog).getByRole("link", { name: /#9/ })).toHaveAttribute("href", `https://github.com/${repo}/pull/9`);
    expect(api.saved[0]).toMatchObject({ repo, base_version: 3, message: "Add the SQL reviewer" });
    expect(api.saved[0]!.yaml).toContain("sql-review");

    await userEvent.click(within(dialog).getByRole("button", { name: "Done" }));
    expect(api.router.state.location.pathname).toBe(`/instances/${instanceId}`);
    expect(api.router.state.location.search).toBe("?tab=config&version=4");
  });

  test("explains a save refused because someone saved first", async () => {
    routes({
      "/api/instance-configs": () =>
        Response.json({ title: "pr-review was saved as v4 since you loaded v3; reload and apply your change again", errors: [] }, { status: 409 }),
    });
    renderApp(`/instances/${instanceId}/edit`);
    await screen.findByText(/no changes yet/, {}, wait);
    await userEvent.click(screen.getByRole("button", { name: "Add sql-review to a stage" }));
    await userEvent.click(await screen.findByRole("menuitem", { name: "review" }));
    await screen.findByText("Warnings (saving is still allowed)", {}, wait);

    await userEvent.click(screen.getByRole("button", { name: "Save…" }));
    await userEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Save" }));

    expect(await screen.findByText(/saved as v4 since you loaded v3/)).toBeInTheDocument();
  });

  test("creates a new instance in a repository", async () => {
    const api = routes();
    const { router } = renderApp("/instances");

    await userEvent.click(await screen.findByRole("link", { name: "New instance" }));
    expect(router.state.location.pathname).toBe("/instances/new");
    await screen.findByText("1 problem", {}, wait); // the template's stage has no tools yet

    const repoInput = screen.getByRole("textbox", { name: /^Repository/ });
    await userEvent.type(repoInput, "not a repo");
    expect(screen.getByText("Use owner/name, or leave empty for local only")).toBeInTheDocument();
    await userEvent.clear(repoInput);
    await userEvent.type(repoInput, "acme/new-repo");

    await userEvent.click(screen.getByRole("button", { name: "Add security-review to a stage" }));
    await userEvent.click(await screen.findByRole("menuitem", { name: "review" }));
    await screen.findByText(/^Valid$/, {}, wait);

    await userEvent.click(screen.getByRole("button", { name: "Save…" }));
    await userEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Save" }));

    await screen.findByText("Saved as v4");
    expect(api.saved[0]).toMatchObject({ repo: "acme/new-repo", base_version: null });
    expect(api.saved[0]!.yaml).toContain("name: new-pipeline");
  });

  test("an instance without a saved config explains how to import it first", async () => {
    routes({ [`/api/instances/${instanceId}`]: { ...instanceDetail, instance: { ...instanceSummary, config_version: null } } });
    renderApp(`/instances/${instanceId}/edit`);

    expect(await screen.findByText("No saved config to edit")).toBeInTheDocument();
  });
});
