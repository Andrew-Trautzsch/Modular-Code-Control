import { describe, expect, test } from "vitest";
import {
  compareFiles,
  hasManifestVersion,
  languageFor,
  newFileProblem,
  nextFreeVersion,
  orderFiles,
  readManifestVersion,
  setManifestVersion,
} from "./toolFiles";

const file = (path: string, content = "") => ({ path, content, encoding: "utf-8" });

describe("tool files", () => {
  test("reads and replaces the manifest version, keeping quotes and comments", () => {
    const yaml = "id: security-review\nversion: 1.0.0   # bump on every change\ndescription: Reviews.\n";
    expect(readManifestVersion(yaml)).toBe("1.0.0");
    expect(setManifestVersion(yaml, "1.0.1")).toBe("id: security-review\nversion: 1.0.1   # bump on every change\ndescription: Reviews.\n");

    const quoted = 'id: x\nversion: "2.1.0"\n';
    expect(readManifestVersion(quoted)).toBe("2.1.0");
    expect(setManifestVersion(quoted, "2.1.1")).toBe('id: x\nversion: "2.1.1"\n');
  });

  test("an emptied version can be typed again without swallowing the comment", () => {
    const emptied = setManifestVersion("version: 1.0.0   # note\n", "");
    expect(readManifestVersion(emptied)).toBeNull();
    expect(hasManifestVersion(emptied)).toBe(true);
    const retyped = setManifestVersion(emptied, "2.0.0");
    expect(readManifestVersion(retyped)).toBe("2.0.0");
    expect(retyped).toMatch(/2\.0\.0 +# note/);
  });

  test("ignores nested version keys and missing versions", () => {
    const yaml = "id: x\nbudget:\n  version: 3.0.0\n";
    expect(readManifestVersion(yaml)).toBeNull();
    expect(setManifestVersion(yaml, "1.0.0")).toBe(yaml);
  });

  test("finds the next free patch version", () => {
    expect(nextFreeVersion("1.0.0", [])).toBe("1.0.1");
    expect(nextFreeVersion("1.0.0", ["1.0.0", "1.0.1", "1.0.2"])).toBe("1.0.3");
    expect(nextFreeVersion("1.2.9-beta.1", [])).toBe("1.2.10");
    expect(nextFreeVersion("latest", [])).toBeNull();
  });

  test("orders the manifest and instructions first", () => {
    const ordered = orderFiles([file("references/b.md"), file("output.schema.json"), file("SKILL.md"), file("tool.yaml"), file("a.txt")]);
    expect(ordered.map((f) => f.path)).toEqual(["tool.yaml", "SKILL.md", "output.schema.json", "a.txt", "references/b.md"]);
  });

  test("languages by extension", () => {
    expect(languageFor("tool.yaml")).toBe("yaml");
    expect(languageFor("SKILL.md")).toBe("markdown");
    expect(languageFor("output.schema.json")).toBe("json");
    expect(languageFor("notes.txt")).toBe("plaintext");
  });

  test("compares two sets of files", () => {
    const changes = compareFiles(
      [file("tool.yaml", "a"), file("SKILL.md", "b"), file("old.md", "c")],
      [file("tool.yaml", "a"), file("SKILL.md", "b2"), file("new.md", "d")],
    );
    expect(Object.fromEntries(changes)).toEqual({ "tool.yaml": "unchanged", "SKILL.md": "modified", "new.md": "added", "old.md": "removed" });
  });

  test.each([
    ["", "Enter a path"],
    ["/abs.md", "relative"],
    ["C:/x.md", "relative"],
    ["a\\b.md", "relative"],
    ["../x.md", ".."],
    [".hidden", "hidden"],
    ["a//b.md", "empty"],
    ["SKILL.md", "already exists"],
  ])("new file path %j is refused", (path, problem) => {
    expect(newFileProblem(path, ["SKILL.md"])).toContain(problem);
  });

  test("a good new file path is accepted", () => {
    expect(newFileProblem("references/checklist.md", ["SKILL.md"])).toBeNull();
  });
});
