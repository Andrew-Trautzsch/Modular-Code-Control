import { Badge } from "@mantine/core";
import type { Schemas } from "../api/client";

const runStatus: Record<string, { color: string; label: string }> = {
  succeeded: { color: "teal", label: "Succeeded" },
  partial: { color: "yellow", label: "Partial" },
  failed: { color: "red", label: "Failed" },
};

/** A run's outcome. No status yet means the run's completion hasn't been recorded. */
export function RunStatusBadge({ status }: { status: Schemas["RunStatus"] | undefined }) {
  const { color, label } = (status && runStatus[status]) || { color: "blue", label: "Running" };
  return (
    <Badge color={color} variant="light">
      {label}
    </Badge>
  );
}

const versionStatus: Record<Schemas["ToolVersionStatus"], { color: string; label: string }> = {
  live: { color: "teal", label: "Live" },
  candidate: { color: "violet", label: "Candidate" },
  retired: { color: "gray", label: "Retired" },
  observed: { color: "gray", label: "Observed" },
};

/** A tool version's status: live (what runs get), candidate (a saved edit), retired, or observed (seen only in telemetry). */
export function VersionStatusBadge({ status }: { status: Schemas["ToolVersionStatus"] }) {
  const { color, label } = versionStatus[status];
  return (
    <Badge color={color} variant={status === "observed" ? "outline" : "light"}>
      {label}
    </Badge>
  );
}

/** Most severe first: the order findings are listed in. */
export const severities: Schemas["Severity"][] = ["critical", "high", "medium", "low", "info"];

const severityColor: Record<Schemas["Severity"], string> = {
  critical: "red",
  high: "orange",
  medium: "yellow",
  low: "blue",
  info: "gray",
};

export function SeverityBadge({ severity }: { severity: Schemas["Severity"] }) {
  return (
    <Badge color={severityColor[severity]} variant={severity === "critical" ? "filled" : "light"} miw={72}>
      {severity}
    </Badge>
  );
}

const exitStatus: Record<Schemas["ToolExitStatus"], { color: string; label: string }> = {
  ok: { color: "teal", label: "Finished" },
  timeout: { color: "orange", label: "Timed out" },
  error: { color: "red", label: "Error" },
};

/** Whether the tool's agent finished, timed out, or failed (separate from whether its output was valid). */
export function ExitStatusBadge({ status }: { status: Schemas["ToolExitStatus"] }) {
  const { color, label } = exitStatus[status];
  return (
    <Badge color={color} variant="light">
      {label}
    </Badge>
  );
}

/** A gate tool's pass/fail. Reviewers have none. */
export function VerdictBadge({ verdict }: { verdict: Schemas["Verdict"] | undefined }) {
  if (!verdict) {
    return null;
  }

  return (
    <Badge color={verdict === "pass" ? "teal" : "red"} variant="outline">
      {verdict}
    </Badge>
  );
}

/** Marks a shadow run or finding: recorded for comparison, never posted. */
export function ShadowBadge() {
  return (
    <Badge color="grape" variant="outline" size="sm">
      shadow
    </Badge>
  );
}

export const skipReasonLabel: Record<Schemas["SkipReason"], string> = {
  condition: "Its `when` condition didn't match",
  adaptive: "Adaptive selection left it out",
  budget: "Over the run's budget",
  missing_input: "Needs an input this run doesn't have",
  earlier_step_failed: "An earlier step it depends on failed",
  no_earlier_result: "Nothing ran in the step it continues or pipes from",
};

export const outputLabel: Record<Schemas["ApprovedOutput"], string> = {
  pr_review_comment: "Inline PR comment",
  pr_summary_comment: "PR summary comment",
  commit_status: "Commit status",
};
