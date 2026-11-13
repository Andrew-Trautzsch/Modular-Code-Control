import { describe, expect, test } from "vitest";
import type { Schemas } from "../api/client";
import { commitUrl, outputUrl, pullRequestUrl, repoUrl } from "./github";

const output = (output_type: Schemas["ApprovedOutput"], target: string): Schemas["OutputDetail"] => ({
  id: "o",
  output_type,
  target,
  finding_ids: [],
  executed_at: "2026-11-09T00:00:00Z",
});

describe("GitHub links", () => {
  test("repository, pull request, and commit", () => {
    expect(repoUrl("acme/widgets")).toBe("https://github.com/acme/widgets");
    expect(pullRequestUrl("acme/widgets", 12)).toBe("https://github.com/acme/widgets/pull/12");
    expect(commitUrl("acme/widgets", "abc1234")).toBe("https://github.com/acme/widgets/commit/abc1234");
  });

  test("posted comments and commit statuses link to where they landed", () => {
    expect(outputUrl(output("pr_review_comment", "987"), "acme/widgets", 12)).toBe(
      "https://github.com/acme/widgets/pull/12#discussion_r987",
    );
    expect(outputUrl(output("pr_summary_comment", "654"), "acme/widgets", 12)).toBe(
      "https://github.com/acme/widgets/pull/12#issuecomment-654",
    );
    expect(outputUrl(output("commit_status", "mcc/pr-review@abc1234def"), "acme/widgets", 12)).toBe(
      "https://github.com/acme/widgets/commit/abc1234def",
    );
  });

  test("no link without the pull request number", () => {
    expect(outputUrl(output("pr_review_comment", "987"), "acme/widgets", null)).toBeNull();
  });

  test.each([
    ["javascript:alert(1)//x/y"],
    ["acme/widgets/../../evil"],
    ["../evil"],
    ["acme/.."],
    ["acme"],
    [null],
  ])("unexpected repository %s gets no link", (repo) => {
    expect(repoUrl(repo)).toBeNull();
    expect(pullRequestUrl(repo, 1)).toBeNull();
  });

  test("unexpected ids and SHAs get no link", () => {
    expect(commitUrl("acme/widgets", "not-a-sha")).toBeNull();
    expect(pullRequestUrl("acme/widgets", -1)).toBeNull();
    expect(outputUrl(output("pr_review_comment", "987\"><script>"), "acme/widgets", 12)).toBeNull();
  });
});
