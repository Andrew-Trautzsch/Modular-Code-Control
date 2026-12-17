import { Alert, Badge } from "@mantine/core";
import { IconAlertTriangle } from "@tabler/icons-react";
import type { Schemas } from "../../api/client";
import { ApiRequestError } from "../../api/queries";

export type Session = Schemas["ImprovementSession"];
export type Detail = Schemas["ImprovementDetail"];
export type GuidedTest = Schemas["GuidedTest"];
export type TestSet = Schemas["GuidedTestSet"];
export type Expectation = Schemas["Expectation"];
export type Permission = Schemas["ToolPermission"];

/** The tests that stay when only these new permissions are allowed. */
export const testsWith = (tests: GuidedTest[], allowed: string[]) => tests.filter((t) => (t.needs ?? []).every((n) => allowed.includes(n)));

export const sessionState: Record<Schemas["ImprovementState"], { color: string; label: string }> = {
  queued: { color: "gray", label: "waiting to start" },
  writing_tests: { color: "blue", label: "writing tests" },
  waiting_for_approval: { color: "violet", label: "waiting for you: check the tests" },
  scoring_current: { color: "blue", label: "testing the current version" },
  improving: { color: "blue", label: "improving" },
  final_check: { color: "blue", label: "final check" },
  ready: { color: "violet", label: "waiting for your decision" },
  already_good: { color: "gray", label: "nothing to improve" },
  promoted: { color: "teal", label: "promoted" },
  rejected: { color: "gray", label: "rejected" },
  stopped: { color: "yellow", label: "stopped" },
  failed: { color: "red", label: "failed" },
};

export const isGoing = (s: Session) => ["queued", "writing_tests", "scoring_current", "improving", "final_check"].includes(s.state);

export const isClosed = (s: Session) => s.state === "promoted" || s.state === "rejected" || s.state === "already_good";

export const isComparing = (s: Session) => s.compared.some((c) => c.state === "queued" || c.state === "scoring");

export const bestAttempt = (s: Session) => s.attempts.find((a) => a.number === s.best_attempt);

const resultLook: Record<Schemas["GuidedResultKind"], { color: string; label: string }> = {
  improved: { color: "teal", label: "Improved" },
  looks_better: { color: "blue", label: "Looks better" },
  not_better: { color: "gray", label: "Not better" },
};

export function ResultBadge({ kind, size }: { kind: Schemas["GuidedResultKind"]; size?: "lg" }) {
  return (
    <Badge color={resultLook[kind].color} variant="light" size={size}>
      {resultLook[kind].label}
    </Badge>
  );
}

export function StateBadge({ session, size }: { session: Session; size?: "lg" }) {
  return (
    <Badge color={sessionState[session.state].color} variant="light" size={size}>
      {session.paused_until ? "paused" : sessionState[session.state].label}
    </Badge>
  );
}

export const percent = (share: number) => `${Math.round(share * 100)}%`;

/** Why a request was refused, with every problem the API listed. */
export function Refused({ error, title }: { error: Error | null; title: string }) {
  return error ? (
    <Alert color="red" icon={<IconAlertTriangle size={18} />} title={title}>
      {error.message}
      {error instanceof ApiRequestError && error.problems.filter((p) => p.message !== error.message).map((p) => <div key={p.message}>{p.message}</div>)}
    </Alert>
  ) : null;
}

/** Each kind of check, as the choice in the editor and as a sentence next to the expectation. */
export const checks: Record<Schemas["ExpectationCheck"], { label: string; say: (value: string) => string; value: string | null }> = {
  judge: { label: "The AI judge decides", say: () => "judged", value: null },
  contains: { label: "The answer contains a text", say: (v) => `the answer contains “${v}”`, value: "Text to look for" },
  not_contains: { label: "The answer doesn't contain a text", say: (v) => `the answer doesn't contain “${v}”`, value: "Text that must not appear" },
  max_words: { label: "At most this many words", say: (v) => `at most ${v} words`, value: "Number of words" },
  min_words: { label: "At least this many words", say: (v) => `at least ${v} words`, value: "Number of words" },
  file_changed: { label: "A file was changed", say: (v) => `${v} was changed`, value: "File path" },
  file_unchanged: { label: "A file wasn't changed", say: (v) => `${v} wasn't changed`, value: "File path" },
};

/** The most runs of the tool a session can take: each test twice per version, up to 3 attempts, one final check. */
export function mostRuns(tests: GuidedTest[]): { practice: number; finalCheck: number; runs: number } {
  const perGoal = new Map<string, number>();
  for (const t of tests) {
    perGoal.set(t.goal, (perGoal.get(t.goal) ?? 0) + 1);
  }

  const finalCheck = [...perGoal.values()].reduce((sum, n) => sum + Math.floor(n / 2), 0);
  const practice = tests.length - finalCheck;
  return { practice, finalCheck, runs: 2 * (tests.length + 3 * practice + finalCheck) };
}
