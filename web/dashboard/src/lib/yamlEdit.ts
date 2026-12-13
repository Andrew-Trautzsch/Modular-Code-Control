import { type Document, isMap, isScalar, isSeq, parseDocument, Scalar, type ToStringOptions, YAMLMap, YAMLSeq } from "yaml";

/*
 * Editors that show YAML visually (the pipeline editor, the tool.yaml form) keep the text as the single source of
 * truth: they read a view of it and change it through edits that modify the parsed document in place, so comments,
 * key order, and quoting the person wrote survive visual edits.
 */

export type Path = (string | number)[];

export type Edit = (doc: Document) => void;

const stringify: ToStringOptions = { lineWidth: 0, flowCollectionPadding: false };

export const text = (value: unknown): string => (typeof value === "string" ? value : value === undefined || value === null ? "" : String(value));
export const texts = (value: unknown): string[] => (Array.isArray(value) ? value.map(text) : []);
export const record = (value: unknown): Record<string, unknown> =>
  typeof value === "object" && value !== null && !Array.isArray(value) ? (value as Record<string, unknown>) : {};

/** The YAML as plain data, or the first parse error. A document that isn't a mapping is an error too. */
export function readYaml(yaml: string, what: string): { ok: true; root: Record<string, unknown> } | { ok: false; error: string } {
  const doc = parseDocument(yaml);
  if (doc.errors.length > 0) {
    return { ok: false, error: doc.errors[0]!.message };
  }

  const js = doc.toJS() as unknown;
  if (js !== null && js !== undefined && (typeof js !== "object" || Array.isArray(js))) {
    return { ok: false, error: `${what} must be a YAML mapping (key: value lines).` };
  }

  return { ok: true, root: record(js) };
}

/** Applies an edit to the YAML. Unreadable YAML is returned unchanged (visual editing is disabled then). */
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

// The spacing before a comment that follows content on the same line. Whole-line comments don't match: their
// indentation is their position, which an edit may have changed on purpose.
const commentGap = /(\S)[ \t]+#/;

/**
 * `yaml` writes one space before a trailing comment, which would turn every aligned comment into a changed line. Lines
 * that differ from an original line only in that spacing get the original back, so diffs show only real changes.
 */
export function keepCommentSpacing(original: string, edited: string): string {
  const byNormalized = new Map<string, string>();
  for (const line of original.split("\n")) {
    if (commentGap.test(line)) {
      const key = line.replace(commentGap, "$1 #");
      if (!byNormalized.has(key)) byNormalized.set(key, line);
    }
  }

  return edited
    .split("\n")
    .map((line) => (commentGap.test(line) ? (byNormalized.get(line.replace(commentGap, "$1 #")) ?? line) : line))
    .join("\n");
}

/** A double-quoted scalar: globs like `**\/*.sql` and versions like `*` are YAML syntax (aliases) when plain. */
export function quoted(value: string): Scalar<string> {
  const scalar = new Scalar(value);
  scalar.type = Scalar.QUOTE_DOUBLE;
  return scalar;
}

/** Removes empty mappings left behind on the way up from `path`, so deleting the last trigger also removes `triggers:`. */
export function pruneEmpty(doc: Document, path: Path) {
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
export function setList(path: Path, values: string[], options: { flow?: boolean; quote?: boolean; keepEmpty?: boolean } = {}): Edit {
  return (doc) => {
    if (values.length === 0 && !options.keepEmpty) {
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
