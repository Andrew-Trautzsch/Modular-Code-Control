import { describe, expect, test } from "vitest";
import { devFeatureYaml as devFeature, prReviewYaml as prReview } from "../test/fixtures";
import {
  addCar,
  addStep,
  addTool,
  effectiveRelation,
  errorLocation,
  formatRef,
  freeCarName,
  moveCar,
  moveStep,
  moveTool,
  newPipelineYaml,
  parsePipeline,
  parseRef,
  removeCar,
  removeTool,
  updateCar,
  updateTool,
} from "./pipelineYaml";
import { editYaml, setValue } from "./yamlEdit";

const view = (yaml: string) => {
  const parsed = parsePipeline(yaml);
  if (!parsed.ok) throw new Error(parsed.error);
  return parsed.view;
};

const ids = (yaml: string) => view(yaml).cars.map((c) => c.steps.map((s) => s.tools.map((t) => t.id)));

describe("pipeline YAML", () => {
  test("reads the pipeline the board and settings show", () => {
    const v = view(prReview);
    expect(v).toMatchObject({
      name: "pr-review",
      modes: ["repo", "local"],
      pullRequestEvents: ["opened", "synchronize", "reopened"],
      localTriggers: ["manual"],
      adapter: "claude-code",
      model: "sonnet",
      inputTask: "optional",
      inputChange: "required",
      track: null,
      workspace: "in-place",
      outputs: ["pr_review_comment", "pr_summary_comment"],
      oldFormat: false,
    });
    expect(v.cars).toEqual([
      {
        name: "review",
        after: null,
        track: null,
        steps: [
          {
            parallel: true,
            tools: [
              { id: "security-review", version: "^1.0.0", after: null, model: null, paths: [] },
              { id: "correctness-review", version: "^1.0.0", after: null, model: null, paths: [] },
            ],
          },
        ],
      },
    ]);
  });

  test("works out each tool's relation with the parser's defaults", () => {
    const { cars } = view(devFeature);
    expect(cars[0]!.steps[0]!.tools[0]).toMatchObject({ id: "discover", model: "haiku" });
    expect(cars[1]!.track).toBe("careful-review@^1");
    expect(effectiveRelation(cars, 0, 0, 0)).toBe("independent"); // the first car's first step
    expect(effectiveRelation(cars, 0, 1, 0)).toBe("pipe");
    expect(effectiveRelation(cars, 0, 1, 1)).toBe("continue");
    expect(effectiveRelation(cars, 0, 2, 0)).toBe("pipe");
    expect(effectiveRelation(cars, 1, 0, 0)).toBe("independent"); // a car's default

    const after = editYaml(devFeature, (doc) => {
      doc.deleteIn(["cars", 0, "steps", 2, "after"]);
    });
    expect(effectiveRelation(view(after).cars, 0, 2, 0)).toBe("pipe"); // after a parallel step
  });

  test("recognizes the old stages format and unreadable YAML", () => {
    expect(view("name: x\nstages:\n  - name: review\n").oldFormat).toBe(true);
    expect(parsePipeline("name: [unclosed\n").ok).toBe(false);
    expect(parsePipeline("- just\n- a list\n").ok).toBe(false);
  });

  test("tool references", () => {
    expect(parseRef("security-review@^1.2.0")).toEqual({ id: "security-review", version: "^1.2.0" });
    expect(parseRef("notes")).toEqual({ id: "notes", version: "*" });
    expect(formatRef("notes", "*")).toBe("notes");
    expect(formatRef("notes", "1.x")).toBe("notes@1.x");
  });

  test("changing a setting keeps the comments and layout around it", () => {
    expect(editYaml(prReview, setValue(["model"], "opus"))).toBe(prReview.replace("model: sonnet", "model: opus"));
  });

  test("adding a tool to a one-tool step makes it run its tools together", () => {
    const yaml = editYaml(devFeature, addTool(0, 0, { id: "map-repo", version: "^2" }));
    expect(yaml).toContain(`      - parallel:
          - tool: discover@^1 # gathers context
            model: haiku
          - tool: map-repo@^2
`);
    expect(ids(yaml)[0]![0]).toEqual(["discover", "map-repo"]);
  });

  test("adds a tool as a new step anywhere in a car", () => {
    const yaml = editYaml(devFeature, addStep(1, { id: "notes", version: "*" }, 0));
    expect(ids(yaml)[1]).toEqual([["notes"], ["security-review"]]);
    expect(yaml).toContain("    steps:\n      - tool: notes\n      - tool: security-review@^1\n");
  });

  test("removing a tool from a group of two leaves a one-tool step with its settings", () => {
    const yaml = editYaml(devFeature, removeTool(0, 1, 0));
    expect(yaml).toContain("      - tool: build-backend@^1\n        after: continue\n");
    expect(view(yaml).cars[0]!.steps[1]!.parallel).toBe(false);

    // Removing a one-tool step's tool removes the step.
    expect(ids(editYaml(devFeature, removeTool(0, 2, 0)))[0]).toEqual([["discover"], ["build-frontend", "build-backend"]]);
  });

  test("moves tools between steps and cars, keeping their settings and comments", () => {
    // Out of a group, into the next car as a new first step: its `after` goes, since a car's first step takes the car's.
    let yaml = editYaml(devFeature, moveTool({ car: 0, step: 1, index: 1 }, { car: 1, newStepAt: 0 }));
    expect(ids(yaml)).toEqual([
      [["discover"], ["build-frontend"], ["review-changes"]],
      [["build-backend"], ["security-review"]],
    ]);
    expect(view(yaml).cars[1]!.steps[0]!.tools[0]!.after).toBeNull();

    // A one-tool step's tool into another step: the step goes, its tool joins the group.
    yaml = editYaml(devFeature, moveTool({ car: 0, step: 0, index: 0 }, { car: 0, step: 1, index: 0 }));
    expect(ids(yaml)[0]).toEqual([["discover", "build-frontend", "build-backend"], ["review-changes"]]);
    expect(yaml).toContain("          - tool: discover@^1 # gathers context\n            model: haiku\n");

    // A comment above a group's first tool stays with that tool.
    expect(editYaml(prReview, removeTool(0, 0, 1))).toContain("      # the security reviewer first\n      - tool: security-review@^1.0.0\n");
    expect(editYaml(prReview, moveTool({ car: 0, step: 0, index: 0 }, { car: 0, newStepAt: 1 }))).toContain(
      "      - tool: correctness-review@^1.0.0\n      # the security reviewer first\n      - tool: security-review@^1.0.0\n",
    );

    // Into itself, or just before itself: nothing changes.
    expect(editYaml(devFeature, moveTool({ car: 0, step: 2, index: 0 }, { car: 0, step: 2, index: 0 }))).toBe(devFeature);
    expect(editYaml(devFeature, moveTool({ car: 0, step: 2, index: 0 }, { car: 0, newStepAt: 2 }))).toBe(devFeature);
  });

  test("changes and clears a tool's version, relation, model, and paths", () => {
    let yaml = editYaml(devFeature, updateTool(0, 2, 0, { version: "2.0.0", after: "independent", model: "opus", paths: ["src/**"] }));
    expect(yaml).toContain('      - tool: review-changes@2.0.0\n        after: independent\n        model: opus\n        when:\n          paths_changed: ["src/**"]\n');

    yaml = editYaml(yaml, updateTool(0, 2, 0, { version: "*", after: null, model: null, paths: [] }));
    expect(yaml).toContain("      - tool: review-changes\n  - name: check\n");

    // Inside a group.
    yaml = editYaml(devFeature, updateTool(0, 1, 1, { after: "pipe" }));
    expect(view(yaml).cars[0]!.steps[1]!.tools[1]!.after).toBe("pipe");
  });

  test("moves steps within a car", () => {
    const yaml = editYaml(devFeature, moveStep(0, 2, 0));
    expect(ids(yaml)[0]).toEqual([["review-changes"], ["discover"], ["build-frontend", "build-backend"]]);
    expect(view(yaml).cars[0]!.steps[0]!.tools[0]!.after).toBeNull(); // now first: takes the car's relation
  });

  test("adds, renames, relates, reorders, and removes cars", () => {
    let yaml = editYaml(devFeature, addCar("ship"));
    expect(yaml).toContain("  - name: ship\n    steps: []\n");

    yaml = editYaml(yaml, updateCar(2, { name: "release", after: "pipe", track: "careful-review@^1" }));
    expect(view(yaml).cars[2]).toMatchObject({ name: "release", after: "pipe", track: "careful-review@^1" });
    yaml = editYaml(yaml, updateCar(2, { after: "independent", track: null }));
    expect(view(yaml).cars[2]).toMatchObject({ after: null, track: null });

    yaml = editYaml(yaml, updateCar(1, { after: "pipe" }));
    yaml = editYaml(yaml, moveCar(1, 0));
    expect(view(yaml).cars.map((c) => [c.name, c.after])).toEqual([
      ["check", null], // the first car can't continue or pipe
      ["feature", null],
      ["release", null],
    ]);

    yaml = editYaml(yaml, removeCar(2));
    expect(view(yaml).cars.map((c) => c.name)).toEqual(["check", "feature"]);
  });

  test("error paths point at a car, a step, or a tool", () => {
    expect(errorLocation("cars[0].steps[1].parallel[1].after")).toEqual({ car: 0, step: 1, tool: 1, field: "after" });
    expect(errorLocation("cars[0].steps[2].model")).toEqual({ car: 0, step: 2, tool: 0, field: "model" });
    expect(errorLocation("cars[0].steps[1].parallel")).toEqual({ car: 0, step: 1, field: "parallel" });
    expect(errorLocation("cars[0].steps[1]")).toEqual({ car: 0, step: 1, field: "" });
    expect(errorLocation("cars[1].after")).toEqual({ car: 1, field: "after" });
    expect(errorLocation("model")).toBeNull();
  });

  test("new pipelines start with one empty car", () => {
    const v = view(newPipelineYaml("nightly"));
    expect(v.name).toBe("nightly");
    expect(v.inputChange).toBe("required");
    expect(v.cars).toEqual([{ name: "review", after: null, track: null, steps: [] }]);
    expect(freeCarName(v.cars, "review")).toBe("review-2");
  });
});
