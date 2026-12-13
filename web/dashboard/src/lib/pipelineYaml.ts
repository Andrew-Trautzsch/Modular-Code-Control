import { type Document, isMap, isScalar, isSeq, Pair, YAMLMap, YAMLSeq } from "yaml";
import { type Edit, type Path, readYaml, record, setList, setValue, text, texts } from "./yamlEdit";

/*
 * The pipeline editor's view of a pipeline file (format v2, ADR-0008) and the edits its board and settings make. A
 * pipeline is a train of cars; each car is a list of steps; a step is one tool (`tool: id@range`) or several at once
 * (`parallel:` with a list of tool entries). Edits change the parsed YAML in place (see yamlEdit.ts).
 */

export type Relation = "continue" | "pipe" | "independent";
export const relations: Relation[] = ["continue", "pipe", "independent"];

export type InputNeed = "required" | "optional" | "none";

export interface ToolEntryView {
  id: string;
  /** The version range after `@`; `*` when the reference has none. */
  version: string;
  /** `after:` as written; null when the default applies (see effectiveRelation). */
  after: Relation | null;
  /** This entry's model, overriding the tool's own. */
  model: string | null;
  /** `when.paths_changed`: the tool runs only if a changed file matches one of these globs. Empty: always. */
  paths: string[];
}

export interface StepView {
  /** Written as `parallel:` (several tools at once). */
  parallel: boolean;
  tools: ToolEntryView[];
}

export interface CarView {
  name: string;
  /** How the car's first step gets work from the previous car; null when the default (independent) applies. */
  after: Relation | null;
  /** This car's track, on top of the pipeline's; null when it has none. */
  track: string | null;
  steps: StepView[];
}

export interface PipelineView {
  name: string;
  description: string;
  modes: string[];
  pullRequestEvents: string[];
  pushBranches: string[];
  localTriggers: string[];
  adapter: string;
  /** The default model for tools that don't name one; null: the account's default. */
  model: string | null;
  selection: string;
  inputTask: InputNeed;
  inputChange: InputNeed;
  /** `track:` as written: null when absent (the default track), `none`, or a tool reference. */
  track: string | null;
  workspace: string;
  outputs: string[];
  maxCostUsd: number | null;
  cars: CarView[];
  /** The file still uses the old `stages:` format, which the API no longer reads. */
  oldFormat: boolean;
}

export type ParsedPipeline = { ok: true; view: PipelineView } | { ok: false; error: string };

export const defaultTrack = "mcc-default-track@^1";

/** `security-review@^1` → id and version range (`*` without one). */
export function parseRef(ref: string): { id: string; version: string } {
  const at = ref.indexOf("@");
  return at < 0 ? { id: ref.trim(), version: "*" } : { id: ref.slice(0, at).trim(), version: ref.slice(at + 1).trim() };
}

export function formatRef(id: string, version: string): string {
  return !version || version === "*" ? id : `${id}@${version}`;
}

const relation = (value: unknown): Relation | null => (relations as unknown[]).includes(value) ? (value as Relation) : null;
const need = (value: unknown): InputNeed => (value === "required" || value === "none" ? value : "optional");

function entryView(value: unknown): ToolEntryView {
  const entry = record(value);
  const { id, version } = parseRef(text(entry.tool));
  return { id, version, after: relation(entry.after), model: text(entry.model) || null, paths: texts(record(entry.when).paths_changed) };
}

/** Reads a pipeline for the editor. Fails only when the YAML itself can't be read. */
export function parsePipeline(yaml: string): ParsedPipeline {
  const read = readYaml(yaml, "A pipeline");
  if (!read.ok) return read;

  const root = read.root;
  const triggers = record(root.triggers);
  const repo = record(triggers.repo);
  const input = record(root.input);
  const cars = Array.isArray(root.cars) ? root.cars : [];
  return {
    ok: true,
    view: {
      name: text(root.name),
      description: text(root.description),
      modes: Array.isArray(root.modes) ? texts(root.modes) : ["local"],
      pullRequestEvents: texts(repo.pull_request),
      pushBranches: texts(repo.push),
      localTriggers: texts(triggers.local),
      adapter: text(root.adapter) || "claude-code",
      model: text(root.model) || null,
      selection: text(root.selection) || "all",
      inputTask: need(input.task),
      inputChange: need(input.change),
      track: root.track === undefined || root.track === null ? null : text(root.track),
      workspace: text(root.workspace) || "in-place",
      outputs: texts(root.outputs),
      maxCostUsd: typeof record(root.budget).max_cost_usd === "number" ? (record(root.budget).max_cost_usd as number) : null,
      oldFormat: root.stages !== undefined && root.cars === undefined,
      // Every item is kept (even malformed ones) so indexes match the YAML's, which edits and errors refer to.
      cars: cars.map((c) => {
        const car = record(c);
        const steps = Array.isArray(car.steps) ? car.steps : [];
        return {
          name: text(car.name),
          after: relation(car.after),
          track: car.track === undefined || car.track === null || car.track === "none" ? null : text(car.track),
          steps: steps.map((s) => {
            const step = record(s);
            return Array.isArray(step.parallel)
              ? { parallel: true, tools: step.parallel.map(entryView) }
              : { parallel: false, tools: step.tool === undefined ? [] : [entryView(step)] };
          }),
        };
      }),
    },
  };
}

/**
 * How a tool actually gets work from the step before it, with the parser's defaults: a car's first step takes the car's
 * relation (independent by default, always for the first car); later steps continue, or pipe after a step with
 * several tools.
 */
export function effectiveRelation(cars: CarView[], car: number, step: number, tool: number): Relation {
  if (step === 0) {
    return car === 0 ? "independent" : (cars[car]?.after ?? "independent");
  }

  return cars[car]?.steps[step]?.tools[tool]?.after ?? (cars[car]?.steps[step - 1]?.parallel ? "pipe" : "continue");
}

// Nodes

function seqAt(doc: Document, path: Path): YAMLSeq {
  const node = doc.getIn(path, true);
  if (isSeq(node)) {
    node.flow = false; // a block list once it holds mappings
    return node;
  }

  const seq = new YAMLSeq();
  doc.setIn(path, seq);
  return seq;
}

const carsSeq = (doc: Document) => seqAt(doc, ["cars"]);
const stepsSeq = (doc: Document, car: number) => seqAt(doc, ["cars", car, "steps"]);

function stepMap(doc: Document, car: number, step: number): YAMLMap | undefined {
  const node = stepsSeq(doc, car).items[step];
  return isMap(node) ? node : undefined;
}

/** A step's `parallel:` list, if it's written that way. */
function parallelOf(step: YAMLMap): YAMLSeq | undefined {
  const node = step.get("parallel", true);
  return isSeq(node) ? node : undefined;
}

/** The YAML path of a tool entry: the step itself for a one-tool step, or its place in `parallel:`. */
function entryPath(doc: Document, car: number, step: number, index: number): Path {
  const map = stepMap(doc, car, step);
  return map && parallelOf(map) ? ["cars", car, "steps", step, "parallel", index] : ["cars", car, "steps", step];
}

function entryNode(doc: Document, id: string, version: string): YAMLMap {
  const map = new YAMLMap();
  map.set(doc.createNode("tool"), doc.createNode(formatRef(id, version)));
  return map;
}

/** Turns a one-tool step into `parallel:` holding that tool, keeping the step's node (and its comments). */
function toParallel(doc: Document, step: YAMLMap): YAMLSeq {
  const existing = parallelOf(step);
  if (existing) return existing;

  const first = new YAMLMap();
  first.items = step.items;
  const seq = new YAMLSeq();
  seq.items = [first];
  step.items = [new Pair(doc.createNode("parallel"), seq)];
  return seq;
}

/** Turns `parallel:` with one tool left back into a one-tool step, keeping the comments written above that tool. */
function collapse(step: YAMLMap) {
  const seq = parallelOf(step);
  const only = seq?.items[0];
  if (seq && seq.items.length === 1 && isMap(only)) {
    const comments = [step.commentBefore, seq.commentBefore, only.commentBefore].filter(Boolean).join("\n");
    step.items = only.items;
    step.commentBefore = comments || undefined;
  }
}

/**
 * Takes the tool at `index` out of a `parallel:` list. `yaml` attaches a comment written above a list's first item to
 * the list; it's about that item, so it goes with it.
 */
function takeFrom(seq: YAMLSeq, index: number): unknown {
  const [node] = seq.items.splice(index, 1);
  if (index === 0 && seq.commentBefore && isMap(node)) {
    node.commentBefore = node.commentBefore ? `${seq.commentBefore}\n${node.commentBefore}` : seq.commentBefore;
    seq.commentBefore = undefined;
  }

  return node;
}

/** A car's first step takes the car's relation, so its tools can't have their own `after`. */
function clearFirstStepRelations(doc: Document, car: number) {
  const first = stepMap(doc, car, 0);
  if (!first) return;
  const entries = parallelOf(first)?.items ?? [first];
  for (const entry of entries) {
    if (isMap(entry)) entry.delete("after");
  }
}

// Tools

/** Adds a tool to an existing step at `index` (the end by default), making the step run its tools together. */
export function addTool(car: number, step: number, tool: { id: string; version: string }, index?: number): Edit {
  return (doc) => {
    const map = stepMap(doc, car, step);
    if (!map) return;
    const seq = toParallel(doc, map);
    seq.flow = false;
    seq.items.splice(Math.min(index ?? seq.items.length, seq.items.length), 0, entryNode(doc, tool.id, tool.version));
  };
}

/** Adds a tool as a new step at position `at` in a car (the end by default). */
export function addStep(car: number, tool: { id: string; version: string }, at?: number): Edit {
  return (doc) => {
    const seq = stepsSeq(doc, car);
    seq.items.splice(Math.min(at ?? seq.items.length, seq.items.length), 0, entryNode(doc, tool.id, tool.version));
    clearFirstStepRelations(doc, car);
  };
}

export interface ToolSlot {
  car: number;
  step: number;
  index: number;
}

/** Where a tool goes: into an existing step at `index`, or as a new step before step `newStepAt` (the car's length for the end). */
export type Target = { car: number; step: number; index: number } | { car: number; newStepAt: number };

/** Removes a tool; a one-tool step goes with it, and a group left with one tool becomes a one-tool step. */
export function removeTool(car: number, step: number, index: number): Edit {
  return (doc) => {
    const map = stepMap(doc, car, step);
    const seq = map && parallelOf(map);
    if (map && seq && seq.items.length > 1) {
      takeFrom(seq, index);
      collapse(map);
    } else {
      stepsSeq(doc, car).items.splice(step, 1);
      clearFirstStepRelations(doc, car);
    }
  };
}

/** Moves a tool (with its settings and comments) into another step, or into a new step, in any car. */
export function moveTool(from: ToolSlot, to: Target): Edit {
  return (doc) => {
    const sourceStep = stepMap(doc, from.car, from.step);
    if (!sourceStep) return;

    // Remember the target by node, since taking the tool out can shift step indexes.
    const targetCar = carsSeq(doc).items[to.car];
    const targetStep = "step" in to ? stepMap(doc, to.car, to.step) : undefined;
    const anchor = "newStepAt" in to ? stepsSeq(doc, to.car).items[to.newStepAt] : undefined;
    if (!isMap(targetCar) || ("step" in to && !targetStep)) return;

    // A one-tool step is the tool's own node: moving it into itself, or to just before itself, changes nothing.
    const sourceParallel = parallelOf(sourceStep);
    const alone = !sourceParallel || sourceParallel.items.length <= 1;
    if (alone && (targetStep === sourceStep || anchor === sourceStep)) return;

    // Take it out.
    let node: YAMLMap;
    if (sourceParallel && sourceParallel.items.length > 1) {
      const taken = takeFrom(sourceParallel, from.index);
      if (!isMap(taken)) return;
      node = taken;
      collapse(sourceStep);
    } else {
      const steps = stepsSeq(doc, from.car);
      steps.items.splice(steps.items.indexOf(sourceStep), 1);
      node = sourceStep;
    }

    // Put it in.
    const carIndex = carsSeq(doc).items.indexOf(targetCar);
    const steps = stepsSeq(doc, carIndex);
    if (targetStep) {
      const seq = toParallel(doc, targetStep);
      seq.flow = false;
      seq.items.splice(Math.min("index" in to ? to.index : seq.items.length, seq.items.length), 0, node);
    } else {
      const at = anchor === undefined ? steps.items.length : steps.items.indexOf(anchor);
      steps.items.splice(at < 0 ? steps.items.length : at, 0, node);
    }

    clearFirstStepRelations(doc, from.car);
    clearFirstStepRelations(doc, carIndex);
  };
}

/** Changes a tool entry's version range, relation, model, or `when.paths_changed`. Null removes a setting (the default applies). */
export function updateTool(
  car: number,
  step: number,
  index: number,
  change: { version?: string; after?: Relation | null; model?: string | null; paths?: string[] },
): Edit {
  return (doc) => {
    const path = entryPath(doc, car, step, index);
    const entry = doc.getIn(path, true);
    if (!isMap(entry)) return;

    if (change.version !== undefined) {
      const ref = entry.get("tool", true);
      const value = formatRef(parseRef(text(isScalar(ref) ? ref.value : "")).id, change.version);
      if (isScalar(ref)) ref.value = value;
      else entry.set("tool", value);
    }

    if (change.after !== undefined) setValue([...path, "after"], change.after)(doc);
    if (change.model !== undefined) setValue([...path, "model"], change.model)(doc);
    if (change.paths !== undefined) setList([...path, "when", "paths_changed"], change.paths, { flow: true, quote: true })(doc);
  };
}

// Steps

export function moveStep(car: number, from: number, to: number): Edit {
  return (doc) => {
    const seq = stepsSeq(doc, car);
    const [node] = seq.items.splice(from, 1);
    if (node !== undefined) {
      seq.items.splice(Math.min(to, seq.items.length), 0, node);
      clearFirstStepRelations(doc, car);
    }
  };
}

// Cars

export function addCar(name: string): Edit {
  return (doc) => {
    const car = new YAMLMap();
    car.set(doc.createNode("name"), doc.createNode(name));
    const steps = new YAMLSeq();
    steps.flow = true;
    car.set(doc.createNode("steps"), steps);
    carsSeq(doc).items.push(car);
  };
}

export function removeCar(index: number): Edit {
  return (doc) => void carsSeq(doc).items.splice(index, 1);
}

export function moveCar(from: number, to: number): Edit {
  return (doc) => {
    const seq = carsSeq(doc);
    const [node] = seq.items.splice(from, 1);
    if (node !== undefined) {
      seq.items.splice(Math.min(to, seq.items.length), 0, node);
    }

    // The first car has nothing before it to continue or pipe from.
    const first = seq.items[0];
    if (isMap(first)) first.delete("after");
  };
}

/** Renames a car or sets its relation or track. Null removes the setting (independent; no car track). */
export function updateCar(index: number, change: { name?: string; after?: Relation | null; track?: string | null }): Edit {
  return (doc) => {
    if (change.name !== undefined) setValue(["cars", index, "name"], change.name)(doc);
    if (change.after !== undefined) setValue(["cars", index, "after"], change.after === "independent" ? null : change.after)(doc);
    if (change.track !== undefined) setValue(["cars", index, "track"], change.track)(doc);
  };
}

/** A car name not used yet: review, review-2, ... */
export function freeCarName(cars: CarView[], base = "car"): string {
  const used = new Set(cars.map((c) => c.name));
  if (!used.has(base)) return base;
  for (let n = 2; ; n++) {
    if (!used.has(`${base}-${n}`)) return `${base}-${n}`;
  }
}

export interface ErrorLocation {
  car: number;
  step?: number;
  /** The tool within the step: 0 for a one-tool step's own fields. */
  tool?: number;
  /** What's left of the path, e.g. `after` or `tool`. */
  field: string;
}

/**
 * Where a validation error points: `cars[0].steps[1].parallel[0].after` is car 0, step 1, tool 0. A one-tool step's
 * fields (`cars[0].steps[1].model`) belong to its tool; `cars[0].steps[1]` and `...parallel` to the step.
 */
export function errorLocation(path: string): ErrorLocation | null {
  const match = /^cars\[(\d+)\](?:\.steps\[(\d+)\](?:\.parallel\[(\d+)\])?)?\.?(.*)$/.exec(path);
  if (!match) return null;
  const car = Number(match[1]);
  const field = match[4] ?? "";
  if (match[2] === undefined) return { car, field };
  const step = Number(match[2]);
  if (match[3] !== undefined) return { car, step, tool: Number(match[3]), field };
  return field === "" || field.startsWith("parallel") ? { car, step, field } : { car, step, tool: 0, field };
}

/** A starting pipeline: a review of the change in one car, with no tools yet. */
export function newPipelineYaml(name: string): string {
  return `# Created in the MCC dashboard.
name: ${name}
modes: [repo, local]
triggers:
  repo:
    pull_request: [opened, synchronize, reopened]
  local: [manual]
input:
  change: required
cars:
  - name: review
    steps: []
outputs:
  - pr_review_comment
  - pr_summary_comment
`;
}
