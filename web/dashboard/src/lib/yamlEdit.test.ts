import { describe, expect, test } from "vitest";
import { prReviewYaml as prReview } from "../test/fixtures";
import { editYaml, keepCommentSpacing, readYaml, setList, setValue } from "./yamlEdit";

describe("YAML edits", () => {
  test("aligned trailing comments keep their spacing on lines that didn't change", () => {
    const aligned = "name: x\nmodel: sonnet      # pinned\noutputs:\n  - pr_review_comment    # inline\n";
    expect(editYaml(aligned, setValue(["name"], "y"))).toBe("name: y\nmodel: sonnet      # pinned\noutputs:\n  - pr_review_comment    # inline\n");
    // A changed line can't be matched to its original, so it gets the library's spacing.
    expect(editYaml(aligned, setValue(["model"], "opus"))).toContain("model: opus # pinned\n");
  });

  test("a whole-line comment keeps the indentation of where it is now", () => {
    expect(keepCommentSpacing("a:\n      # moved\n", "a:\n  # moved\n")).toBe("a:\n  # moved\n");
  });

  test("removing the last trigger removes the empty sections", () => {
    let yaml = editYaml(prReview, setList(["triggers", "repo", "pull_request"], []));
    expect(yaml).toContain("triggers:\n  local: [manual]\n");
    yaml = editYaml(yaml, setList(["triggers", "local"], []));
    expect(yaml).not.toContain("triggers");
  });

  test("lists keep their style, and can be kept when empty", () => {
    expect(editYaml(prReview, setList(["modes"], ["repo"]))).toContain("modes: [repo]\n");
    expect(editYaml(prReview, setList(["outputs"], ["commit_status"]))).toContain("outputs:\n  - commit_status\n");
    expect(editYaml("abilities: [read]\n", setList(["abilities"], [], { flow: true, keepEmpty: true }))).toBe("abilities: []\n");
  });

  test("broken YAML isn't edited, and is reported", () => {
    expect(editYaml("name: [", setValue(["model"], "x"))).toBe("name: [");
    expect(readYaml("name: [", "A pipeline").ok).toBe(false);
    expect(readYaml("- a\n", "A pipeline")).toEqual({ ok: false, error: "A pipeline must be a YAML mapping (key: value lines)." });
  });
});
