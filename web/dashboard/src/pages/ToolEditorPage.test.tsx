import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, test } from "vitest";
import type { Schemas } from "../api/client";
import { readManifestVersion } from "../lib/toolFiles";
import { liveId, liveSkill, toolId, toolRoutes } from "../test/fixtures";
import { mockApi, renderApp } from "../test/render";

const wait = { timeout: 3000 };
const newId = "22222222-0000-7000-8000-0000000000ff";

type Files = Schemas["ToolFileDto"][];

/** A validate endpoint that accepts anything with a version, hashing the files so different content gets a different hash. */
function validator(problems: (files: Files) => Schemas["ValidationError"][] = () => []) {
  const seen: Files[] = [];
  const handler = async (request: Request) => {
    const { files } = (await request.json()) as { files: Files };
    seen.push(files);
    const errors = problems(files);
    const yaml = files.find((f) => f.path === "tool.yaml")?.content ?? "";
    return {
      valid: errors.length === 0,
      tool_id: errors.length ? null : (/^id: (\S+)/m.exec(yaml)?.[1] ?? toolId),
      version: errors.length ? null : readManifestVersion(yaml),
      content_hash: errors.length ? null : `h${JSON.stringify(files).length}`.padEnd(64, "0"),
      errors,
    };
  };
  return { seen, handler };
}

function skillEditor() {
  return screen.findByLabelText("SKILL.md");
}

describe("tool editor", () => {
  test("starts from the live version with the next free version number", async () => {
    const check = validator();
    mockApi({ ...toolRoutes(), "/api/tools/validate": check.handler });
    renderApp(`/tools/${toolId}/edit`);

    expect(await screen.findByText("Starting from 1.0.0")).toBeInTheDocument();
    expect(screen.getByLabelText(/^Version/)).toHaveValue("1.0.2"); // 1.0.1 is taken by the candidate
    expect(await skillEditor()).toHaveValue(liveSkill);
    expect(await screen.findByText(/no changes yet/, {}, wait)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save as candidate" })).toBeDisabled();
  });

  test("validates edits and saves them as a candidate based on the starting version", async () => {
    const check = validator();
    let saved: Schemas["SaveCandidateRequest"] | undefined;
    mockApi({
      ...toolRoutes(),
      "/api/tools/validate": check.handler,
      [`/api/tools/${toolId}/candidates`]: async (request: Request) => {
        saved = (await request.json()) as Schemas["SaveCandidateRequest"];
        return { version_id: newId, tool_id: toolId, version: "1.0.2", content_hash: "n", status: "candidate", changed: true };
      },
    });
    const { router } = renderApp(`/tools/${toolId}/edit?from=${liveId}`);

    const skill = await skillEditor();
    await userEvent.type(skill, "Also check for SSRF.");
    expect(screen.getByRole("tab", { name: "SKILL.md •" })).toBeInTheDocument();

    const save = screen.getByRole("button", { name: "Save as candidate" });
    await screen.findByText(/Valid: security-review 1\.0\.2/, {}, wait);
    expect(check.seen.at(-1)!.find((f) => f.path === "SKILL.md")!.content).toBe(`${liveSkill}Also check for SSRF.`);
    expect(save).toBeEnabled();

    await userEvent.click(save);

    expect(saved!.base_version_id).toBe(liveId);
    expect(saved!.files.find((f) => f.path === "tool.yaml")!.content).toContain("version: 1.0.2   # bump on every change");
    expect(router.state.location.pathname).toBe(`/tools/${toolId}`);
    expect(router.state.location.search).toBe(`?version=${newId}`);
    expect(await screen.findByText(/Saved 1\.0\.2 as a candidate/)).toBeInTheDocument();
  });

  test("shows problems, jumps to the file, and won't save", async () => {
    const check = validator((files) =>
      files.find((f) => f.path === "SKILL.md")!.content.includes("BROKEN") ? [{ path: "SKILL.md:name", message: "must match the tool id" }] : [],
    );
    mockApi({ ...toolRoutes(), "/api/tools/validate": check.handler });
    renderApp(`/tools/${toolId}/edit`);

    await userEvent.type(await skillEditor(), "BROKEN");
    await userEvent.click(screen.getByRole("tab", { name: /^tool\.yaml/ }));

    expect(await screen.findByText("1 problem", {}, wait)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save as candidate" })).toBeDisabled();

    await userEvent.click(screen.getByRole("button", { name: "SKILL.md:name" }));
    expect(screen.getByRole("tab", { name: "SKILL.md •" })).toHaveAttribute("aria-selected", "true");
  });

  test("refuses a version number that's already saved with other content", async () => {
    mockApi({ ...toolRoutes(), "/api/tools/validate": validator().handler });
    renderApp(`/tools/${toolId}/edit`);

    await userEvent.type(await skillEditor(), "More.");
    const version = screen.getByLabelText(/^Version/);
    await userEvent.clear(version);
    await userEvent.type(version, "1.0.1");

    expect(await screen.findByText("1.0.1 is already saved with different content", {}, wait)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Save as candidate" })).toBeDisabled();
  });

  test("adds files with safe paths only", async () => {
    mockApi({ ...toolRoutes(), "/api/tools/validate": validator().handler });
    renderApp(`/tools/${toolId}/edit`);

    await userEvent.click(await screen.findByRole("button", { name: "Add file" }));
    const dialog = await screen.findByRole("dialog");
    const path = within(dialog).getByLabelText("Path in the tool's folder");
    await userEvent.type(path, "../escape.md");
    await userEvent.click(within(dialog).getByRole("button", { name: "Add" }));
    expect(within(dialog).getByText(/No empty, hidden, or \.\. path segments/)).toBeInTheDocument();

    await userEvent.clear(path);
    await userEvent.type(path, "references/checklist.md");
    await userEvent.click(within(dialog).getByRole("button", { name: "Add" }));

    expect(await screen.findByRole("tab", { name: "references/checklist.md +" })).toHaveAttribute("aria-selected", "true");
    expect(screen.getByRole("button", { name: "Delete references/checklist.md" })).toBeInTheDocument();
  });

  test("asks before leaving with unsaved changes", async () => {
    mockApi({ ...toolRoutes(), "/api/tools/validate": validator().handler });
    const { router } = renderApp(`/tools/${toolId}/edit`);

    await userEvent.type(await skillEditor(), "Draft.");
    const toolsLink = () => screen.getAllByRole("link", { name: "Tools" })[0]!; // the sidebar
    await userEvent.click(toolsLink());

    const dialog = await screen.findByRole("dialog", { name: "Discard your changes?" });
    await userEvent.click(within(dialog).getByRole("button", { name: "Keep editing" }));
    expect(router.state.location.pathname).toBe(`/tools/${toolId}/edit`);

    await userEvent.click(toolsLink());
    await userEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Discard" }));
    expect(router.state.location.pathname).toBe("/tools");
  });
});

describe("tool.yaml form", () => {
  test("lists the commands it may run only while it can run commands", async () => {
    mockApi({ ...toolRoutes(), "/api/tools/validate": validator().handler });
    renderApp(`/tools/${toolId}/edit`);

    await userEvent.click(await screen.findByRole("tab", { name: /^tool\.yaml/ }));
    const form = within(screen.getByRole("group", { name: "tool.yaml settings" }));
    const yaml = () => (screen.getByLabelText("tool.yaml") as HTMLTextAreaElement).value;
    expect(form.queryByRole("textbox", { name: /^Only these commands/ })).not.toBeInTheDocument();

    await userEvent.click(form.getByRole("checkbox", { name: /^run/ }));
    await userEvent.type(form.getByRole("textbox", { name: /^Only these commands/ }), "git log, npm test{enter}");
    expect(yaml()).toContain('commands: ["git log", "npm test"]\n');

    await userEvent.click(form.getByRole("checkbox", { name: /^run/ }));
    expect(yaml()).not.toContain("commands:");
  });

  test("edits abilities and output in tool.yaml, and creates a missing schema file", async () => {
    mockApi({ ...toolRoutes(), "/api/tools/validate": validator().handler });
    renderApp(`/tools/${toolId}/edit`);

    await userEvent.click(await screen.findByRole("tab", { name: /^tool\.yaml/ }));
    const form = screen.getByRole("group", { name: "tool.yaml settings" });
    await userEvent.click(within(form).getByRole("checkbox", { name: /^edit/ }));
    await userEvent.click(within(form).getByRole("textbox", { name: /^Output/ }));
    await userEvent.click(await screen.findByRole("option", { name: "json" }));

    const yaml = () => (screen.getByLabelText("tool.yaml") as HTMLTextAreaElement).value;
    expect(yaml()).toContain("version: 1.0.2   # bump on every change\n");
    expect(yaml()).toContain("abilities: [read, edit]\n");
    expect(yaml()).toContain("output:\n  format: json\n  schema: output.schema.json\n"); // the tool already has that file

    const schema = within(form).getByRole("textbox", { name: /^Schema file/ });
    await userEvent.clear(schema);
    await userEvent.type(schema, "plan.schema.json{enter}");
    await userEvent.click(within(form).getByRole("button", { name: "Create it" }));

    expect(await screen.findByRole("tab", { name: "plan.schema.json +" })).toHaveAttribute("aria-selected", "true");
    expect((screen.getByLabelText("plan.schema.json") as HTMLTextAreaElement).value).toContain('"type": "object"');
  });
});

describe("new tool", () => {
  test("creates a tool from a blank start", async () => {
    let saved: Schemas["SaveCandidateRequest"] | undefined;
    mockApi({
      ...toolRoutes(),
      "/api/tools/validate": validator().handler,
      "/api/tools/dependency-review/candidates": async (request: Request) => {
        saved = (await request.json()) as Schemas["SaveCandidateRequest"];
        return { version_id: newId, tool_id: "dependency-review", version: "0.1.0", content_hash: "n", status: "candidate", changed: true };
      },
    });
    const { router } = renderApp("/tools");

    await userEvent.click(await screen.findByRole("link", { name: "New tool" }));
    const id = await screen.findByRole("textbox", { name: /^Tool id/ });
    await userEvent.type(id, "security-review");
    await userEvent.click(screen.getByRole("button", { name: "Start editing" }));
    expect(screen.getByText(/security-review already exists/)).toBeInTheDocument();

    await userEvent.clear(id);
    await userEvent.type(id, "dependency-review");
    await userEvent.click(screen.getByRole("button", { name: "Start editing" }));

    expect(await screen.findByRole("heading", { name: "New tool dependency-review" })).toBeInTheDocument();
    expect(screen.getByText("Starting from a blank tool")).toBeInTheDocument();
    await screen.findByText(/Valid: dependency-review 0\.1\.0/, {}, wait);
    await userEvent.click(screen.getByRole("button", { name: "Save as candidate" }));

    await waitFor(() => expect(router.state.location.pathname).toBe("/tools/dependency-review"));
    expect(saved!.base_version_id).toBeNull();
    expect(saved!.files.find((f) => f.path === "SKILL.md")!.content).toContain("name: dependency-review\n");
    expect(saved!.files.find((f) => f.path === "tool.yaml")!.content).toContain("id: dependency-review\nversion: 0.1.0\n");
  });

  test("creates a tool from a copy of another tool's version", async () => {
    mockApi({ ...toolRoutes(), "/api/tools/validate": validator().handler });
    renderApp(`/tools/${toolId}?version=${liveId}`);

    await userEvent.click(await screen.findByRole("link", { name: "Copy as new tool" }));
    await userEvent.type(await screen.findByRole("textbox", { name: /^Tool id/ }), "secrets-review");
    const start = screen.getByRole("button", { name: "Start editing" });
    await waitFor(() => expect(start).toBeEnabled());
    await userEvent.click(start);

    expect(await screen.findByText("Starting from a copy of security-review 1.0.0")).toBeInTheDocument();
    expect(await screen.findByLabelText("SKILL.md")).toHaveValue(liveSkill.replace("name: security-review", "name: secrets-review"));
    expect(screen.getByLabelText(/^Version/)).toHaveValue("0.1.0");
    expect(screen.getByRole("tab", { name: "output.schema.json" })).toBeInTheDocument();
  });
});
