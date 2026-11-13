import { describe, expect, test } from "vitest";
import {
  addStage,
  addTool,
  editYaml,
  errorLocation,
  freeStageName,
  moveStage,
  moveTool,
  newInstanceYaml,
  parseInstance,
  removeStage,
  removeTool,
  setList,
  setValue,
  updateStage,
  updateTool,
} from "./instanceYaml";
import { prReviewYaml as prReview } from "../test/fixtures";

const view = (yaml: string) => {
  const parsed = parseInstance(yaml);
  if (!parsed.ok) throw new Error(parsed.error);
  return parsed.view;
};

describe("instance YAML", () => {
  test("reads the config the board and form show", () => {
    expect(view(prReview)).toEqual({
      name: "pr-review",
      modes: ["repo", "local"],
      pullRequestEvents: ["opened", "synchronize", "reopened"],
      pushBranches: [],
      localTriggers: ["manual"],
      adapter: "claude-code",
      model: "sonnet",
      selection: "all",
      outputs: ["pr_review_comment", "pr_summary_comment"],
      maxCostUsd: null,
      hasShadow: false,
      stages: [
        {
          name: "review",
          parallel: true,
          tools: [
            { id: "security-review", version: "^1.0.0", paths: [] },
            { id: "correctness-review", version: "^1.0.0", paths: [] },
          ],
        },
      ],
    });
  });

  test("reports YAML it can't read", () => {
    const parsed = parseInstance("name: [unclosed\n");
    expect(parsed.ok).toBe(false);
    expect(parseInstance("- just\n- a list\n").ok).toBe(false);
  });

  test("changing a value keeps the comments and layout around it", () => {
    const edited = editYaml(prReview, setValue(["model"], "opus"));
    expect(edited).toBe(prReview.replace("model: sonnet", "model: opus"));
  });

  test("aligned comments keep their spacing on lines that didn't change", () => {
    const aligned = "name: x\nmodel: sonnet      # pinned\noutputs:\n  - pr_review_comment    # inline\n";
    const edited = editYaml(aligned, setValue(["name"], "y"));
    expect(edited).toBe("name: y\nmodel: sonnet      # pinned\noutputs:\n  - pr_review_comment    # inline\n");
    // A changed line can't be matched to its original, so it gets the library's spacing.
    expect(editYaml(aligned, setValue(["model"], "opus"))).toContain("model: opus # pinned\n");
  });

  test("removing the last trigger removes the empty sections", () => {
    let yaml = editYaml(prReview, setList(["triggers", "repo", "pull_request"], []));
    expect(yaml).toContain("triggers:\n  local: [manual]\n");
    yaml = editYaml(yaml, setList(["triggers", "local"], []));
    expect(yaml).not.toContain("triggers");
  });

  test("lists keep their style", () => {
    const yaml = editYaml(prReview, setList(["modes"], ["repo"]));
    expect(yaml).toContain("modes: [repo]\n");
    expect(editYaml(prReview, setList(["outputs"], ["commit_status"]))).toContain("outputs:\n  - commit_status\n");
  });

  test("adds tools with quoted versions and globs", () => {
    const yaml = editYaml(prReview, addTool(0, { id: "sql-review", version: "*", paths: ["**/*.sql"] }, 1));
    expect(yaml).toContain(`      - id: sql-review
        version: "*"
        when:
          paths_changed: ["**/*.sql"]
      - id: correctness-review`);
    expect(view(yaml).stages[0]!.tools.map((t) => t.id)).toEqual(["security-review", "sql-review", "correctness-review"]);
  });

  test("moves tools within and between stages, keeping their comments", () => {
    let yaml = editYaml(prReview, addStage("gate"));
    yaml = editYaml(yaml, moveTool({ stage: 0, index: 0 }, { stage: 1, index: 0 }));
    expect(view(yaml).stages.map((s) => s.tools.map((t) => t.id))).toEqual([["correctness-review"], ["security-review"]]);
    expect(yaml).toContain("    tools:\n      # the security reviewer first\n      - id: security-review");

    yaml = editYaml(prReview, moveTool({ stage: 0, index: 1 }, { stage: 0, index: 0 }));
    expect(view(yaml).stages[0]!.tools.map((t) => t.id)).toEqual(["correctness-review", "security-review"]);
  });

  test("changes and removes a tool's version pin and paths", () => {
    let yaml = editYaml(prReview, updateTool(0, 1, { version: "1.0.0", paths: ["src/**", "lib/**"] }));
    expect(view(yaml).stages[0]!.tools[1]).toEqual({ id: "correctness-review", version: "1.0.0", paths: ["src/**", "lib/**"] });
    expect(yaml).toContain('version: "1.0.0"');

    yaml = editYaml(yaml, updateTool(0, 1, { paths: [] }));
    expect(yaml).not.toContain("when");

    yaml = editYaml(yaml, removeTool(0, 0));
    expect(view(yaml).stages[0]!.tools.map((t) => t.id)).toEqual(["correctness-review"]);
  });

  test("adds, renames, reorders, and removes stages", () => {
    let yaml = editYaml(prReview, addStage("gate"));
    expect(yaml).toContain("  - name: gate\n    parallel: true\n    tools: []\n");

    yaml = editYaml(yaml, updateStage(1, { name: "verdict", parallel: false }));
    yaml = editYaml(yaml, moveStage(1, 0));
    expect(view(yaml).stages.map((s) => [s.name, s.parallel])).toEqual([
      ["verdict", false],
      ["review", true],
    ]);

    yaml = editYaml(yaml, removeStage(0));
    expect(view(yaml).stages.map((s) => s.name)).toEqual(["review"]);
  });

  test("an empty stage's tools become a block list once a tool is added", () => {
    let yaml = editYaml(prReview, addStage("gate"));
    yaml = editYaml(yaml, addTool(1, { id: "x", version: "^1.0.0", paths: [] }));
    expect(yaml).toContain('  - name: gate\n    parallel: true\n    tools:\n      - id: x\n        version: "^1.0.0"\n');
  });

  test("broken YAML isn't edited", () => {
    expect(editYaml("name: [", setValue(["model"], "x"))).toBe("name: [");
  });

  test("new instances start from a valid shape with no tools", () => {
    const v = view(newInstanceYaml("nightly"));
    expect(v.name).toBe("nightly");
    expect(v.stages).toEqual([{ name: "review", parallel: true, tools: [] }]);
  });

  test("helpers", () => {
    expect(freeStageName([{ name: "stage", parallel: false, tools: [] }])).toBe("stage-2");
    expect(errorLocation("stages[1].tools[0].version")).toEqual({ stage: 1, tool: 0 });
    expect(errorLocation("stages[2].name")).toEqual({ stage: 2, tool: undefined });
    expect(errorLocation("model")).toBeNull();
  });
});
