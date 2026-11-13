import type { Schemas } from "../api/client";

/*
 * Links to github.com built from what runs report. Repository names, commit SHAs, and comment IDs come from
 * telemetry, so each is checked against a strict pattern before it becomes part of a URL; anything else gets no link.
 */

const github = "https://github.com";
const repoPattern = /^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/;
const shaPattern = /^[0-9a-f]{7,64}$/i;
const idPattern = /^[0-9]+$/;

function isRepo(repo: string | null | undefined): repo is string {
  return typeof repo === "string" && repoPattern.test(repo) && !repo.split("/").some((part) => part === "." || part === "..");
}

export function repoUrl(repo: string | null | undefined): string | null {
  return isRepo(repo) ? `${github}/${repo}` : null;
}

export function pullRequestUrl(repo: string | null | undefined, number: number | null | undefined): string | null {
  return isRepo(repo) && Number.isInteger(number) && number! > 0 ? `${github}/${repo}/pull/${number}` : null;
}

export function commitUrl(repo: string | null | undefined, sha: string | null | undefined): string | null {
  return isRepo(repo) && typeof sha === "string" && shaPattern.test(sha) ? `${github}/${repo}/commit/${sha}` : null;
}

/** Where an approved output landed: the PR comment it posted, or the commit its status is on. */
export function outputUrl(output: Schemas["OutputDetail"], repo: string | null | undefined, pr: number | null | undefined): string | null {
  switch (output.output_type) {
    case "pr_review_comment": {
      const base = pullRequestUrl(repo, pr);
      return base && idPattern.test(output.target) ? `${base}#discussion_r${output.target}` : null;
    }
    case "pr_summary_comment": {
      const base = pullRequestUrl(repo, pr);
      return base && idPattern.test(output.target) ? `${base}#issuecomment-${output.target}` : null;
    }
    case "commit_status": {
      // Target is "<status context>@<head sha>".
      const sha = output.target.slice(output.target.lastIndexOf("@") + 1);
      return commitUrl(repo, sha);
    }
    default:
      return null;
  }
}
