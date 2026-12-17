import { manifestPath, setManifestVersion, skillPath, type ToolFile } from "./toolFiles";
import { isMap, isScalar } from "yaml";
import { type Edit, readYaml, record, setList, setValue, text, texts } from "./yamlEdit";

/*
 * The tool editor's view of a tool.yaml (format v2, ADR-0008): what a tool can do, what MCC hands it, and what it
 * returns. Edited through the same in-place YAML edits as pipelines, so comments survive.
 */

export const abilities = ["read", "edit", "run", "web"] as const;

export const abilityHelp: Record<(typeof abilities)[number], string> = {
  read: "Read, search, and list files",
  edit: "Change files (includes reading)",
  run: "Run shell commands",
  web: "Fetch web pages and search the web",
};

export const outputFormats = ["text", "json", "findings", "verdict"] as const;

export const formatHelp: Record<(typeof outputFormats)[number], string> = {
  text: "Its final message. Printed, and passed to a tool that pipes from it.",
  json: "JSON matching the tool's schema.",
  findings: "MCC's findings: can become PR comments, and are measured per version.",
  verdict: "Pass or fail with a reason (and findings): can become a commit status.",
};

export const toolInputs: { value: string; label: string }[] = [
  { value: "task", label: "task: the run's task description" },
  { value: "change", label: "change: the diff" },
  { value: "files", label: "files: the changed files' list" },
  { value: "github:pr", label: "github:pr: the pull request" },
  { value: "github:comments", label: "github:comments: its comments" },
  { value: "github:reviews", label: "github:reviews: its reviews" },
  { value: "github:issues", label: "github:issues: issues it mentions" },
  { value: "github:checks", label: "github:checks: its checks" },
];

export interface ManifestView {
  id: string;
  description: string;
  model: string | null;
  /** Absent in the file means read only. */
  abilities: string[];
  /** The only shell commands it may run; null means any. */
  commands: string[] | null;
  inputs: string[];
  format: string;
  schema: string | null;
}

export function parseManifest(yaml: string): { ok: true; view: ManifestView } | { ok: false; error: string } {
  const read = readYaml(yaml, "tool.yaml");
  if (!read.ok) return read;

  const root = read.root;
  const output = record(root.output);
  return {
    ok: true,
    view: {
      id: text(root.id),
      description: text(root.description),
      model: text(root.model) || null,
      abilities: Array.isArray(root.abilities) ? texts(root.abilities) : ["read"],
      commands: Array.isArray(root.commands) ? texts(root.commands) : null,
      inputs: texts(root.inputs),
      format: text(output.format) || "text",
      schema: text(output.schema) || null,
    },
  };
}

/** Abilities are always written, even when empty: leaving them out means read only. */
export const setAbilities = (values: string[]): Edit => setList(["abilities"], values, { flow: true, keepEmpty: true });

/** The commands it may run, right below its abilities. None: the list is left out, so it may run any command. */
export const setCommands = (values: string[]): Edit => (doc) => {
  const isNew = !doc.has("commands");
  setList(["commands"], values, { flow: true, quote: true })(doc);
  if (isNew && values.length > 0 && isMap(doc.contents)) {
    const items = doc.contents.items;
    const abilities = items.findIndex((i) => isScalar(i.key) && i.key.value === "abilities");
    if (abilities >= 0) {
      items.splice(abilities + 1, 0, items.pop()!);
    }
  }
};

export const setInputs = (values: string[]): Edit => setList(["inputs"], values);

export const setFormat = (format: string): Edit => setValue(["output", "format"], format);

export const setSchema = (path: string | null): Edit => setValue(["output", "schema"], path);

/** A schema to start from: any JSON object. Findings and verdicts are checked against MCC's own contract too. */
export const starterSchema = `{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "type": "object",
  "properties": {}
}
`;

/** A blank tool: reads the repository, takes nothing, answers in text. */
export function newToolFiles(id: string): ToolFile[] {
  return [
    {
      path: manifestPath,
      encoding: "utf-8",
      content: `# Created in the MCC dashboard.
id: ${id}
version: 0.1.0
description: Say in one sentence what this tool does.
abilities: [read]               # read | edit | run | web; [] for none
inputs: []                      # task | change | files | github:pr, github:comments, ...
output:
  format: text                  # text | json | findings | verdict
budget:
  max_turns: 20
  timeout_seconds: 600
`,
    },
    {
      path: skillPath,
      encoding: "utf-8",
      content: `---
name: ${id}
description: Say what this tool does and when to use it.
---

# ${id}

Say what the agent should do, step by step, and what a good answer looks like.
`,
    },
  ];
}

const idLine = /^id:([ \t]*)(["']?)[^\s"'#]*\2/m;
const nameLine = /^name:[ \t]*[^\r\n]*/m;

/** Another tool's files under a new id, at version 0.1.0: `id:` in tool.yaml and `name:` in SKILL.md change. */
export function copyToolFiles(files: ToolFile[], id: string): ToolFile[] {
  return files.map((file) => {
    if (file.path === manifestPath) {
      return { ...file, content: setManifestVersion(file.content.replace(idLine, (_m, space: string) => `id:${space || " "}${id}`), "0.1.0") };
    }

    if (file.path === skillPath) {
      return { ...file, content: file.content.replace(nameLine, `name: ${id}`) };
    }

    return file;
  });
}

const toolId = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;

/** Why a new tool can't have this id, or null. The same rule as the API (lowercase words joined by hyphens). */
export function newToolIdProblem(id: string, taken: string[]): string | null {
  if (!id) return "Enter an id, e.g. dependency-review";
  if (id.length > 64 || !toolId.test(id)) return "Lowercase letters and digits, words joined by hyphens";
  if (taken.includes(id)) return `${id} already exists: edit it from its page instead`;
  return null;
}
