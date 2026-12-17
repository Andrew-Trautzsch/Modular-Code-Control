import { describe, expect, test } from "vitest";
import { copyToolFiles, newToolFiles, newToolIdProblem, parseManifest, setAbilities, setCommands, setFormat, setInputs, setSchema } from "./toolManifest";
import { readManifestVersion } from "./toolFiles";
import { editYaml, setValue } from "./yamlEdit";

const reviewer = `id: security-review
version: 1.1.0   # bump on every change
description: Reviews a change for security problems.
abilities: [read]
inputs:
  - change
output:
  format: findings              # can become PR comments
  schema: output.schema.json
`;

const view = (yaml: string) => {
  const parsed = parseManifest(yaml);
  if (!parsed.ok) throw new Error(parsed.error);
  return parsed.view;
};

describe("tool manifest", () => {
  test("reads what the form shows, with the format's defaults", () => {
    expect(view(reviewer)).toEqual({
      id: "security-review",
      description: "Reviews a change for security problems.",
      model: null,
      abilities: ["read"],
      commands: null,
      inputs: ["change"],
      format: "findings",
      schema: "output.schema.json",
    });
    expect(view("id: x\nversion: 1.0.0\n")).toMatchObject({ abilities: ["read"], inputs: [], format: "text", schema: null });
    expect(parseManifest("id: [").ok).toBe(false);
  });

  test("edits keep comments and write empty abilities explicitly", () => {
    let yaml = editYaml(reviewer, setAbilities(["read", "edit"]));
    yaml = editYaml(yaml, setInputs(["change", "github:pr"]));
    yaml = editYaml(yaml, setValue(["model"], "opus"));
    expect(yaml).toContain("version: 1.1.0   # bump on every change\n");
    expect(yaml).toContain("abilities: [read, edit]\n");
    expect(yaml).toContain("inputs:\n  - change\n  - github:pr\n");
    expect(view(yaml)).toMatchObject({ model: "opus", inputs: ["change", "github:pr"] });

    expect(editYaml(reviewer, setAbilities([]))).toContain("abilities: []\n");

    yaml = editYaml(reviewer, setFormat("text"));
    yaml = editYaml(yaml, setSchema(null));
    expect(yaml).toContain("output:\n  format: text # can become PR comments\n");
    expect(view(yaml).schema).toBeNull();
  });

  test("commands go below the abilities, and an empty list is left out", () => {
    const some = editYaml(reviewer, setCommands(["git log", "git blame"]));
    expect(some).toContain('abilities: [read]\ncommands: ["git log", "git blame"]\ninputs:\n');
    expect(view(some).commands).toEqual(["git log", "git blame"]);
    expect(editYaml(some, setCommands([]))).toBe(reviewer);
  });

  test("a blank tool is a valid shape with the given id", () => {
    const files = newToolFiles("dependency-review");
    expect(view(files[0]!.content)).toMatchObject({ id: "dependency-review", abilities: ["read"], format: "text" });
    expect(files[1]!.content).toContain("name: dependency-review\n");
  });

  test("a copy gets the new id and starts at 0.1.0", () => {
    const copy = copyToolFiles(
      [
        { path: "tool.yaml", content: reviewer, encoding: "utf-8" },
        { path: "SKILL.md", content: "---\nname: security-review\ndescription: d\n---\nBody mentions security-review.\n", encoding: "utf-8" },
        { path: "output.schema.json", content: "{}", encoding: "utf-8" },
      ],
      "secrets-review",
    );
    expect(view(copy[0]!.content).id).toBe("secrets-review");
    expect(readManifestVersion(copy[0]!.content)).toBe("0.1.0");
    expect(copy[0]!.content).toContain("version: 0.1.0   # bump on every change\n");
    expect(copy[1]!.content).toBe("---\nname: secrets-review\ndescription: d\n---\nBody mentions security-review.\n");
    expect(copy[2]!.content).toBe("{}");
  });

  test("new tool ids follow the API's rule and must be free", () => {
    expect(newToolIdProblem("", [])).toMatch(/Enter an id/);
    expect(newToolIdProblem("Bad_Id", [])).toMatch(/Lowercase/);
    expect(newToolIdProblem("security-review", ["security-review"])).toMatch(/already exists/);
    expect(newToolIdProblem("secrets-review", ["security-review"])).toBeNull();
  });
});
