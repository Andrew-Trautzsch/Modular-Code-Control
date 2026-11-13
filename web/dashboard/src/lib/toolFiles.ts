import type { Schemas } from "../api/client";

export type ToolFile = Schemas["ToolFileDto"];

export const manifestPath = "tool.yaml";
export const skillPath = "SKILL.md";

/** The files every tool needs; the editor doesn't offer to delete them. */
export function isRequiredFile(path: string): boolean {
  return path === manifestPath || path === skillPath;
}

export function isText(file: ToolFile): boolean {
  return file.encoding !== "base64";
}

/** Monaco's language for a file, by extension. */
export function languageFor(path: string): string {
  const lower = path.toLowerCase();
  if (lower.endsWith(".yaml") || lower.endsWith(".yml")) return "yaml";
  if (lower.endsWith(".md")) return "markdown";
  if (lower.endsWith(".json")) return "json";
  return "plaintext";
}

/** tool.yaml and SKILL.md first, then JSON schemas, then everything else alphabetically. */
export function orderFiles<T extends { path: string }>(files: T[]): T[] {
  const rank = (path: string) => (path === manifestPath ? 0 : path === skillPath ? 1 : path.endsWith(".json") ? 2 : 3);
  return [...files].sort((a, b) => rank(a.path) - rank(b.path) || a.path.localeCompare(b.path));
}

// `version: 1.2.3`, optionally quoted, optionally followed by a comment, at the top level of the manifest.
const versionLine = /^version:([ \t]*)(["']?)([^\s"'#]*)\2(.*)$/m;

/** The `version:` in a tool.yaml, or null if there isn't a plain one. */
export function readManifestVersion(yaml: string): string | null {
  return versionLine.exec(yaml)?.[3] || null;
}

/** Whether a tool.yaml has a top-level `version:` line (possibly empty while it's being edited). */
export function hasManifestVersion(yaml: string): boolean {
  return versionLine.test(yaml);
}

/** tool.yaml with its `version:` replaced, keeping quotes and comments. Unchanged if it has no `version:` line. */
export function setManifestVersion(yaml: string, version: string): string {
  return yaml.replace(versionLine, (_line, space: string, quote: string, _old: string, rest: string) => {
    // A comment needs whitespace before it, or YAML reads it as part of the value.
    const tail = rest.startsWith("#") ? ` ${rest}` : rest;
    return `version:${space || " "}${quote}${version}${quote}${tail}`;
  });
}

const semver = /^(\d+)\.(\d+)\.(\d+)(?:[-+].*)?$/;

/** The next patch version after `version` that isn't taken, e.g. 1.0.0 -> 1.0.1 (or 1.0.2 if 1.0.1 exists). */
export function nextFreeVersion(version: string, taken: Iterable<string>): string | null {
  const match = semver.exec(version);
  if (!match) {
    return null;
  }

  const used = new Set(taken);
  const [major, minor] = [match[1], match[2]];
  for (let patch = Number(match[3]) + 1; ; patch++) {
    const candidate = `${major}.${minor}.${patch}`;
    if (!used.has(candidate)) {
      return candidate;
    }
  }
}

export type FileChange = "added" | "removed" | "modified" | "unchanged";

/** How each file differs between two sets of files, by path. */
export function compareFiles(base: ToolFile[], current: ToolFile[]): Map<string, FileChange> {
  const before = new Map(base.map((f) => [f.path, f]));
  const after = new Map(current.map((f) => [f.path, f]));
  const changes = new Map<string, FileChange>();
  for (const [path, file] of after) {
    const old = before.get(path);
    changes.set(path, !old ? "added" : old.content === file.content && old.encoding === file.encoding ? "unchanged" : "modified");
  }

  for (const path of before.keys()) {
    if (!after.has(path)) {
      changes.set(path, "removed");
    }
  }

  return changes;
}

/** A safe relative path for a new file: no leading slash, no `..`, no backslashes, no hidden files. */
export function newFileProblem(path: string, existing: string[]): string | null {
  const trimmed = path.trim();
  if (!trimmed) return "Enter a path, e.g. references/checklist.md";
  if (trimmed.startsWith("/") || trimmed.includes("\\") || /^[A-Za-z]:/.test(trimmed)) return "Use a path relative to the tool's folder, with forward slashes";
  if (trimmed.split("/").some((part) => part === "" || part === "." || part === ".." || part.startsWith("."))) {
    return "No empty, hidden, or .. path segments";
  }
  if (existing.includes(trimmed)) return "That file already exists";
  return null;
}
