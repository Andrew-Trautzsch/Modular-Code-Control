import { type Document, isMap, isScalar, isSeq, parseDocument, Scalar, type ToStringOptions, YAMLMap, YAMLSeq } from "yaml";

/*
 * The instance editor keeps the config as YAML text, its single source of truth. The pipeline board and the settings
 * form read a view of it (parseInstance) and change it through edits (editYaml) that modify the parsed document in
 * place, so comments, key order, and quoting the person wrote survive visual edits.
 */

export interface ToolRef {
  id: string;
  version: string;
  /** `when.paths_changed`: the tool runs only if a changed file matches one of these globs. Empty: always. */
  paths: string[];
}

export interface StageView {
  name: string;
  parallel: boolean;
  tools: ToolRef[];
}

export interface InstanceView {
  name: string;
  modes: string[];
  pullRequestEvents: string[];
  pushBranches: string[];
  localTriggers: string[];
  adapter: string;
  model: string;
  selection: string;
  outputs: string[];
  maxCostUsd: number | null;
  stages: StageView[];
  /** Shadow pairs exist; the visual editor leaves them alone (edit them in YAML). */
  hasShadow: boolean;
}

export type ParsedInstance = { ok: true; view: InstanceView } | { ok: false; error: string };

type Path = (string | number)[];

const stringify: ToStringOptions = { lineWidth: 0, flowCollectionPadding: false };

const text = (value: unknown): string => (typeof value === "string" ? value : value === undefined || value === null ? "" : String(value));
const texts = (value: unknown): string[] => (Array.isArray(value) ? value.map(text) : []);
const record = (value: unknown): Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value) ? (value as Record<string, unknown>) : {};

/** Reads the config for the visual editor. Fails only when the YAML itself can't be read. */
export function parseInstance(yaml: string): ParsedInstance {
  const doc = parseDocument(yaml);
  if (doc.errors.length > 0) {
    return { ok: false, error: doc.errors[0]!.message };
  }

  const js = doc.toJS() as unknown;
  if (js !== null && js !== undefined && (typeof js !== "object" || Array.isArray(js))) {
    return { ok: false, error: "The config must be a YAML mapping (name: ..., stages: ...)." };
  }

  const root = record(js);
  const triggers = record(root.triggers);
  const repo = record(triggers.repo);
  const budget = record(root.budget);
  const stages = Array.isArray(root.stages) ? root.stages : [];

  return {
    ok: true,
    view: {
      name: text(root.name),
      modes: texts(root.modes),
      pullRequestEvents: texts(repo.pull_request),
      pushBranches: texts(repo.push),
      localTriggers: texts(triggers.local),
      adapter: text(root.adapter),
      model: text(root.model) || "default",
      selection: text(root.selection) || "all",
      outputs: texts(root.outputs),
      maxCostUsd: typeof budget.max_cost_usd === "number" ? budget.max_cost_usd : null,
      hasShadow: Array.isArray(root.shadow) && root.shadow.length > 0,
      // Every item is kept (even malformed ones) so indexes match the YAML's, which edits and errors refer to.
      stages: stages.map((s) => {
        const stage = record(s);
        const tools = Array.isArray(stage.tools) ? stage.tools : [];
        return {
          name: text(stage.name),
          parallel: stage.parallel === true,
          tools: tools.map((t) => {
            const tool = record(t);
            return { id: text(tool.id), version: text(tool.version), paths: texts(record(tool.when).paths_changed) };
          }),
        };
      }),
    },
  };
}

export type Edit = (doc: Document) => void;

/** Applies an edit to the YAML. Unreadable YAML is returned unchanged (the visual editor is disabled then). */
export function editYaml(yaml: string, edit: Edit): string {
  const doc: Document = parseDocument(yaml);
  if (doc.errors.length > 0) {
    return yaml;
  }

  if (!isMap(doc.contents)) {
    doc.contents = new YAMLMap();
  }

  edit(doc);
  return keepCommentSpacing(yaml, doc.toString(stringify));
}

const commentGap = /[ \t]+#/;

/**
 * `yaml` writes one space before a trailing comment, which would turn every aligned comment into a changed line. Lines
 * that differ from an original line only in that spacing get the original back, so diffs show only real changes.
 */
export function keepCommentSpacing(original: string, edited: string): string {
  const byNormalized = new Map<string, string>();
  for (const line of original.split("\n")) {
    if (commentGap.test(line)) {
      const key = line.replace(commentGap, " #");
      if (!byNormalized.has(key)) byNormalized.set(key, line);
    }
  }

  return edited
    .split("\n")
    .map((line) => (commentGap.test(line) ? (byNormalized.get(line.replace(commentGap, " #")) ?? line) : line))
    .join("\n");
}

function quoted(value: string): Scalar<string> {
  // Always quoted: versions like `*` and globs like `**/*.sql` are YAML syntax (aliases) when plain.
  const scalar = new Scalar(value);
  scalar.type = Scalar.QUOTE_DOUBLE;
  return scalar;
}

/** Removes empty mappings left behind on the way up from `path`, so deleting the last trigger also removes `triggers:`. */
function pruneEmpty(doc: Document, path: Path) {
  for (let length = path.length - 1; length > 0; length--) {
    const parent = path.slice(0, length);
    const node = doc.getIn(parent, true);
    if (isMap(node) && node.items.length === 0) {
      doc.deleteIn(parent);
    } else {
      return;
    }
  }
}

/** Sets a single value in place (keeping its comment), or removes the key when the value is null or empty. */
export function setValue(path: Path, value: string | number | boolean | null): Edit {
  return (doc) => {
    if (value === null || value === "") {
      doc.deleteIn(path);
      pruneEmpty(doc, path);
      return;
    }

    const node = doc.getIn(path, true);
    if (isScalar(node)) {
      node.value = value;
    } else {
      doc.setIn(path, value);
    }
  };
}

/** Sets a list (keeping an existing list's style and comment), or removes the key when it's empty. */
export function setList(path: Path, values: string[], options: { flow?: boolean; quote?: boolean } = {}): Edit {
  return (doc) => {
    if (values.length === 0) {
      doc.deleteIn(path);
      pruneEmpty(doc, path);
      return;
    }

    const items = values.map((v) => (options.quote ? quoted(v) : doc.createNode(v)));
    const node = doc.getIn(path, true);
    if (isSeq(node)) {
      node.items = items;
    } else {
      const seq = new YAMLSeq();
      seq.flow = options.flow ?? false;
      seq.items = items;
      doc.setIn(path, seq);
    }
  };
}

function stagesSeq(doc: Document): YAMLSeq {
  const node = doc.getIn(["stages"], true);
  if (isSeq(node)) {
    node.flow = false;
    return node;
  }

  const seq = new YAMLSeq();
  doc.setIn(["stages"], seq);
  return seq;
}

function toolsSeq(doc: Document, stage: number): YAMLSeq {
  const node = doc.getIn(["stages", stage, "tools"], true);
  if (isSeq(node)) {
    node.flow = false; // a block list once it holds mappings
    return node;
  }

  const seq = new YAMLSeq();
  doc.setIn(["stages", stage, "tools"], seq);
  return seq;
}

function toolNode(doc: Document, tool: ToolRef): YAMLMap {
  const map = new YAMLMap();
  map.set(doc.createNode("id"), doc.createNode(tool.id));
  map.set(doc.createNode("version"), quoted(tool.version));
  if (tool.paths.length > 0) {
    const paths = new YAMLSeq();
    paths.flow = true;
    paths.items = tool.paths.map(quoted);
    const when = new YAMLMap();
    when.set(doc.createNode("paths_changed"), paths);
    map.set(doc.createNode("when"), when);
  }

  return map;
}

/** Adds a tool to a stage at `index` (the end by default). */
export function addTool(stage: number, tool: ToolRef, index?: number): Edit {
  return (doc) => {
    const seq = toolsSeq(doc, stage);
    seq.items.splice(Math.min(index ?? seq.items.length, seq.items.length), 0, toolNode(doc, tool));
  };
}

export interface Slot {
  stage: number;
  index: number;
}

/** Moves a tool (with its comments) to another position, in the same stage or another one. */
export function moveTool(from: Slot, to: Slot): Edit {
  return (doc) => {
    const source = toolsSeq(doc, from.stage);
    const [node] = source.items.splice(from.index, 1);
    if (node === undefined) {
      return;
    }

    // `yaml` attaches a comment above a list's first item to the list; it's about that item, so it moves with it.
    if (from.index === 0 && source.commentBefore && (isMap(node) || isScalar(node))) {
      node.commentBefore = node.commentBefore ? `${source.commentBefore}\n${node.commentBefore}` : source.commentBefore;
      source.commentBefore = undefined;
    }

    const target = toolsSeq(doc, to.stage);
    target.items.splice(Math.min(to.index, target.items.length), 0, node);
  };
}

export function removeTool(stage: number, index: number): Edit {
  return (doc) => void toolsSeq(doc, stage).items.splice(index, 1);
}

/** Changes a tool's version pin and/or its `when.paths_changed` (removing `when` when no paths are left). */
export function updateTool(stage: number, index: number, change: { version?: string; paths?: string[] }): Edit {
  return (doc) => {
    const path: Path = ["stages", stage, "tools", index];
    if (change.version !== undefined) {
      const node = doc.getIn([...path, "version"], true);
      if (isScalar(node)) {
        node.value = change.version;
        node.type = Scalar.QUOTE_DOUBLE;
      } else {
        doc.setIn([...path, "version"], quoted(change.version));
      }
    }

    if (change.paths !== undefined) {
      setList([...path, "when", "paths_changed"], change.paths, { flow: true, quote: true })(doc);
    }
  };
}

export function addStage(name: string): Edit {
  return (doc) => {
    const stage = new YAMLMap();
    stage.set(doc.createNode("name"), doc.createNode(name));
    stage.set(doc.createNode("parallel"), doc.createNode(true));
    const tools = new YAMLSeq();
    tools.flow = true;
    stage.set(doc.createNode("tools"), tools);
    stagesSeq(doc).items.push(stage);
  };
}

export function removeStage(index: number): Edit {
  return (doc) => void stagesSeq(doc).items.splice(index, 1);
}

export function moveStage(from: number, to: number): Edit {
  return (doc) => {
    const seq = stagesSeq(doc);
    const [node] = seq.items.splice(from, 1);
    if (node !== undefined) {
      seq.items.splice(Math.min(to, seq.items.length), 0, node);
    }
  };
}

export function updateStage(index: number, change: { name?: string; parallel?: boolean }): Edit {
  return (doc) => {
    if (change.name !== undefined) {
      setValue(["stages", index, "name"], change.name)(doc);
    }

    if (change.parallel !== undefined) {
      setValue(["stages", index, "parallel"], change.parallel)(doc);
    }
  };
}

/** A stage name not used yet: review, review-2, ... */
export function freeStageName(stages: StageView[], base = "stage"): string {
  const used = new Set(stages.map((s) => s.name));
  if (!used.has(base)) return base;
  for (let n = 2; ; n++) {
    if (!used.has(`${base}-${n}`)) return `${base}-${n}`;
  }
}

/** Where a validation error points: `stages[1].tools[0].version` is stage 1, tool 0. */
export function errorLocation(path: string): { stage: number; tool?: number } | null {
  const match = /^stages\[(\d+)\](?:\.tools\[(\d+)\])?/.exec(path);
  return match ? { stage: Number(match[1]), tool: match[2] === undefined ? undefined : Number(match[2]) } : null;
}

/** A starting config for a new instance: the usual review pipeline with no tools yet. */
export function newInstanceYaml(name: string): string {
  return `# Created in the MCC dashboard.
name: ${name}
modes: [repo, local]
triggers:
  repo:
    pull_request: [opened, synchronize, reopened]
  local: [manual]
adapter: claude-code
model: default
stages:
  - name: review
    parallel: true
    tools: []
outputs:
  - pr_review_comment
  - pr_summary_comment
`;
}
