import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../../api/client";
import { parsePipeline } from "../../lib/pipelineYaml";
import { delivery, healthy, instanceDetail, instanceId, instanceSummary, prReviewYaml as prReview, repo } from "../../test/fixtures";
import { mockApi, renderApp } from "../../test/render";

const wait = { timeout: 3000 };

const fakeHash = (yaml: string) => [...yaml].reduce((h, c) => (h * 31 + c.charCodeAt(0)) >>> 0, 7).toString(16).padStart(64, "0");

const published = ["security-review", "correctness-review", "careful-review"];

const version = (id: string, v: string, status: Schemas["ToolVersionStatus"], about?: Schemas["ToolAbout"]) => ({
  id: `${id}-${v}`,
  version: v,
  content_hash: "a",
  status,
  source: "human" as const,
  has_content: true,
  first_seen_at: "2026-10-29T20:00:00Z",
  about,
});

const library: Schemas["ToolSummary"][] = [
  ...published.map((id) => ({
    id,
    first_seen_at: "2026-10-29T20:00:00Z",
    versions: [version(id, "1.0.0", "live", { description: `${id} description`, model: null, abilities: ["read"], output_format: "findings" })],
  })),
  {
    id: "fix-it",
    first_seen_at: "2026-11-01T00:00:00Z",
    versions: [version("fix-it", "0.1.0", "candidate", { description: "Fixes what the review found.", model: "opus", abilities: ["read", "edit"], output_format: "text" })],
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

/** Mirrors the server's checks that matter here: every car needs a step; unpublished tools get a warning. */
function validate(yaml: string): Schemas["InstanceCheckResponse"] {
  const parsed = parsePipeline(yaml);
  if (!parsed.ok) return { valid: false, name: null, content_hash: null, errors: [{ path: "", message: parsed.error }], warnings: [] };
  const { cars } = parsed.view;
  const errors = cars.flatMap((c, i) => (c.steps.length === 0 ? [{ path: `cars[${i}].steps`, message: "must have at least one step" }] : []));
  const warnings = cars
    .flatMap((c) => c.steps.flatMap((s) => s.tools))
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
        note: body.repo ? null : "local-only pipeline: no pull request",
      };
    },
    ...extra,
  };
  mockApi(handlers as Parameters<typeof mockApi>[0]);
  return { checked, saved, last: () => checked.at(-1) ?? "" };
}

const car = (name: string) => screen.getByRole("group", { name: `Car ${name}` });
const step = (n: number, carName: string) => screen.getByRole("group", { name: `Step ${n} of ${carName}` });

async function openEditor(extra: Record<string, unknown> = {}) {
  const api = routes(extra);
  const app = renderApp(`/instances/${instanceId}/edit`);
  await screen.findByRole("heading", { name: "Edit pr-review" });
  await screen.findByText(/no changes yet/, {}, wait);
  return { ...api, ...app };
}

async function addFromLibrary(toolId: string, item: string) {
  await userEvent.click(screen.getByRole("button", { name: `Add ${toolId}` }));
  await userEvent.click(await screen.findByRole("menuitem", { name: item }));
}

describe("pipeline editor", () => {
  test("opens from the pipeline page on the latest version, as cars of steps", async () => {
    routes();
    const { router } = renderApp(`/instances/${instanceId}`);

    await userEvent.click(await screen.findByRole("link", { name: "Edit config" }));

    expect(router.state.location.pathname).toBe(`/instances/${instanceId}/edit`);
    expect(await screen.findByText(/no changes yet/, {}, wait)).toBeInTheDocument();
    const first = step(1, "review");
    expect(within(car("review")).getByText("Step 1 · 2 tools at once")).toBeInTheDocument();
    expect(within(first).getByText("security-review")).toBeInTheDocument();
    expect(within(first).getByText("correctness-review")).toBeInTheDocument();
    expect(within(first).getAllByText("independent")).toHaveLength(2); // the first step of the first car
    expect(within(first).getAllByText("findings")).toHaveLength(2);
    expect(screen.getByText("mcc-default-track@^1 (default)")).toBeInTheDocument(); // the pipeline's track
    expect(screen.getByRole("button", { name: "Save…" })).toBeDisabled();
  });

  test("adds a tool as a new step, showing what it can do and that it isn't published", async () => {
    const api = await openEditor();

    await addFromLibrary("fix-it", "New step in review");

    const second = step(2, "review");
    expect(within(second).getByText("fix-it")).toBeInTheDocument();
    expect(within(second).getByText("pipe")).toBeInTheDocument(); // after a step with several tools
    expect(within(second).getByText("edit")).toBeInTheDocument(); // it can change files
    expect(within(second).getByText("opus")).toBeInTheDocument(); // its own model
    expect(await screen.findByText("Warnings (saving is still allowed)", {}, wait)).toBeInTheDocument();
    expect(screen.getByLabelText(/Warning: fix-it isn't published/)).toBeInTheDocument();
    expect(api.last()).toContain("          - tool: correctness-review@^1.0.0\n      - tool: fix-it@^0.1.0\n");
    expect(screen.getByRole("button", { name: "Save…" })).toBeEnabled();
  });

  test("a tool already in a step isn't added to it twice", async () => {
    await openEditor();

    await userEvent.click(screen.getByRole("button", { name: "Add security-review" }));
    expect(await screen.findByRole("menuitem", { name: "With step 1 of review" })).toHaveAttribute("data-disabled");
  });

  test("sets a tool's relation, model, paths, and version, keeping the rest of the YAML", async () => {
    const api = await openEditor();
    await addFromLibrary("fix-it", "New step in review");

    await userEvent.click(screen.getByRole("button", { name: "Edit fix-it in review step 2" }));
    await userEvent.click(await screen.findByRole("textbox", { name: "Gets work from the step before" }));
    await userEvent.click(await screen.findByRole("option", { name: /^independent/ }));
    await userEvent.type(screen.getByRole("textbox", { name: /Only when these paths change/ }), "src/**{enter}");
    const model = screen.getByRole("textbox", { name: /^Model/ });
    await userEvent.type(model, "haiku{enter}");
    const pin = screen.getByRole("textbox", { name: /^Version/ });
    await userEvent.clear(pin);
    await userEvent.type(pin, "0.1.0{enter}");

    await screen.findByText(/^Valid$/, {}, wait);
    const yaml = api.last();
    expect(yaml).toContain('      - tool: fix-it@0.1.0\n        after: independent\n        when:\n          paths_changed: ["src/**"]\n        model: haiku\n');
    expect(yaml).toContain("model: sonnet # pinned for comparable analytics");
    expect(yaml).toContain("          # the security reviewer first\n");
  });

  test("a tool continuing a conversation keeps its model", async () => {
    await openEditor();
    await addFromLibrary("fix-it", "New step in review");
    await addFromLibrary("security-review", "New step in review");

    // Step 3 follows a one-tool step, so it continues by default.
    expect(within(step(3, "review")).getByText("continue")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Edit security-review in review step 3" }));
    expect(await screen.findByRole("textbox", { name: /^Model/ })).toBeDisabled();
    expect(screen.getByText("A tool that continues a conversation keeps its model")).toBeInTheDocument();
  });

  test("an empty car is flagged and blocks saving until a tool moves into it", async () => {
    const api = await openEditor();

    await userEvent.click(screen.getByRole("button", { name: "Add car" }));

    const added = car("car");
    expect(await within(added).findByText("steps: must have at least one step", {}, wait)).toBeInTheDocument();
    expect(screen.getByText("1 problem")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save…" })).toBeDisabled();

    // Move a tool there: the review step keeps one tool, written as a one-tool step again.
    await userEvent.click(screen.getByRole("button", { name: "Edit correctness-review in review step 1" }));
    await userEvent.click(await screen.findByRole("textbox", { name: "Move to" }));
    await userEvent.click(await screen.findByRole("option", { name: "car · as a new step at the end" }));

    expect(within(car("car")).getByText("correctness-review")).toBeInTheDocument();
    expect(await screen.findByText(/^Valid$/, {}, wait)).toBeInTheDocument();
    expect(api.last()).toContain("      # the security reviewer first\n      - tool: security-review@^1.0.0\n  - name: car\n");
  });

  test("a car's settings set its relation to the car before and its track", async () => {
    const api = await openEditor();
    await userEvent.click(screen.getByRole("button", { name: "Add car" }));
    await addFromLibrary("fix-it", "New step in car");

    await userEvent.click(screen.getByRole("button", { name: "Settings of car car" }));
    await userEvent.click(await screen.findByRole("textbox", { name: "Gets work from the car before" }));
    await userEvent.click(await screen.findByRole("option", { name: /^pipe/ }));
    await userEvent.type(screen.getByRole("textbox", { name: /^Car track/ }), "careful-review@^1.0.0{enter}");

    await screen.findByText(/^Valid$/, {}, wait);
    expect(api.last()).toContain("  - name: car\n    steps:\n      - tool: fix-it@^0.1.0\n    after: pipe\n    track: careful-review@^1.0.0\n");
    expect(within(car("car")).getByText("track: careful-review@^1.0.0")).toBeInTheDocument();
    expect(within(step(1, "car")).getByText("pipe")).toBeInTheDocument(); // its first step takes the car's relation
  });

  test("settings edit the YAML in place", async () => {
    const api = await openEditor();

    await userEvent.click(screen.getByRole("tab", { name: "Settings" }));
    const model = screen.getByRole("textbox", { name: /^Default model/ });
    await userEvent.clear(model);
    await userEvent.type(model, "opus{enter}");
    await userEvent.type(screen.getByRole("textbox", { name: /^Track/ }), "none{enter}");
    await userEvent.click(within(screen.getByRole("radiogroup", { name: "Task" })).getByText("Required"));
    await userEvent.click(screen.getByRole("checkbox", { name: /Commit status/ }));

    await screen.findByText(/^Valid$/, {}, wait);
    const yaml = api.last();
    expect(yaml).toContain("model: opus # pinned for comparable analytics");
    expect(yaml).toContain("input:\n  change: required\n  task: required\n");
    expect(yaml).toContain("track: none\n");
    expect(yaml).toContain("outputs:\n  - pr_review_comment\n  - pr_summary_comment\n  - commit_status\n");
    expect(screen.getByRole("textbox", { name: /^Name/ })).toBeDisabled();
  });

  test("unreadable YAML disables the visual tabs until it's fixed", async () => {
    await openEditor();

    await userEvent.click(screen.getByRole("tab", { name: "YAML" }));
    await userEvent.type(screen.getByLabelText("Pipeline YAML"), "{[}");

    expect(await screen.findByText("The YAML can't be read")).toBeInTheDocument();
    expect(screen.getByRole("tab", { name: "Pipeline" })).toBeDisabled();
  });

  test("an old-format version is explained", async () => {
    await openEditor({
      [`/api/instances/${instanceId}/versions/3`]: { ...v3, yaml: "name: pr-review\nstages:\n  - name: review\n    tools: []\n" },
    });

    expect(screen.getByText("Old pipeline format")).toBeInTheDocument();
  });

  test("saves with a message against the latest version and opens the new version", async () => {
    const api = await openEditor();
    await addFromLibrary("fix-it", "New step in review");
    await screen.findByText("Warnings (saving is still allowed)", {}, wait);

    await userEvent.click(screen.getByRole("button", { name: "Save…" }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText(repo)).toBeInTheDocument();
    await userEvent.type(within(dialog).getByLabelText(/What changed/), "Fix what the review finds");
    await userEvent.click(within(dialog).getByRole("button", { name: "Save" }));

    expect(await within(dialog).findByText("Saved as v4")).toBeInTheDocument();
    expect(within(dialog).getByRole("link", { name: /#9/ })).toHaveAttribute("href", `https://github.com/${repo}/pull/9`);
    expect(api.saved[0]).toMatchObject({ repo, base_version: 3, message: "Fix what the review finds" });
    expect(api.saved[0]!.yaml).toContain("fix-it");

    await userEvent.click(within(dialog).getByRole("button", { name: "Done" }));
    expect(api.router.state.location.pathname).toBe(`/instances/${instanceId}`);
    expect(api.router.state.location.search).toBe("?tab=config&version=4");
  });

  test("explains a save refused because someone saved first", async () => {
    await openEditor({
      "/api/instance-configs": () =>
        Response.json({ title: "pr-review was saved as v4 since you loaded v3; reload and apply your change again", errors: [] }, { status: 409 }),
    });
    await addFromLibrary("fix-it", "New step in review");
    await screen.findByText("Warnings (saving is still allowed)", {}, wait);

    await userEvent.click(screen.getByRole("button", { name: "Save…" }));
    await userEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Save" }));

    expect(await screen.findByText(/saved as v4 since you loaded v3/)).toBeInTheDocument();
  });

  test("creates a new pipeline in a repository", async () => {
    const api = routes();
    const { router } = renderApp("/instances");

    await userEvent.click(await screen.findByRole("link", { name: "New pipeline" }));
    expect(router.state.location.pathname).toBe("/instances/new");
    await screen.findByText("1 problem", {}, wait); // the template's car has no steps yet

    const repoInput = screen.getByRole("textbox", { name: /^Repository/ });
    await userEvent.type(repoInput, "not a repo");
    expect(screen.getByText("Use owner/name, or leave empty for local only")).toBeInTheDocument();
    await userEvent.clear(repoInput);
    await userEvent.type(repoInput, "acme/new-repo");

    await addFromLibrary("security-review", "New step in review");
    await screen.findByText(/^Valid$/, {}, wait);

    await userEvent.click(screen.getByRole("button", { name: "Save…" }));
    await userEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Save" }));

    await screen.findByText("Saved as v4");
    expect(api.saved[0]).toMatchObject({ repo: "acme/new-repo", base_version: null });
    expect(api.saved[0]!.yaml).toContain("name: new-pipeline");
    expect(api.saved[0]!.yaml).toContain("    steps:\n      - tool: security-review@^1.0.0\n");
  });

  test("a pipeline without a saved version explains how to import it first", async () => {
    routes({ [`/api/instances/${instanceId}`]: { ...instanceDetail, instance: { ...instanceSummary, config_version: null } } });
    renderApp(`/instances/${instanceId}/edit`);

    expect(await screen.findByText("No saved version to edit")).toBeInTheDocument();
  });
});
