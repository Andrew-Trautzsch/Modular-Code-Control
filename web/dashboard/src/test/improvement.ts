import type { Schemas } from "../api/client";

export const sessionId = "01a29000-0000-7000-8000-0000000000a1";

const session: Schemas["ImprovementSession"] = {
  id: sessionId, tool_id: "plan", base_version: "1.0.0", base_version_id: "01a29000-0000-7000-8000-0000000000b0", base_content_hash: "h0", model: "haiku",
  request: "Plans should say how to undo each change.", guidance: "One sentence per step is enough.", runs_commands: false,
  agents: { writer: "1.1.0", improver: "1.0.0", judge: "1.0.0" }, state: "waiting_for_approval", approved_at: null, permissions: [], attempts: [], best_attempt: null, result: null,
  judge_result: null, compared: [], agent_runs: [], progress: null, plan_usage: null, plan_usage_at_start: null, paused_until: null, reason: null,
  pull_request_url: null, pause_at_five_hour: 0.9, pause_at_seven_day: 0.9, concurrency: 4, created_at: "2026-12-17T03:00:00Z", updated_at: "2026-12-17T03:10:00Z",
};

const goals = [
  { id: "g1", text: "Every risky step says how to undo it." },
  { id: "g2", text: "Undo steps are concrete commands." },
];

const situations = [
  ["g1", "Adding a database column", "Add a status column to the orders table."],
  ["g1", "Renaming a setting", "Rename the timeout setting to request_timeout."],
  ["g2", "Moving files", "Move the images into an assets folder."],
  ["g2", "Upgrading a library", "Upgrade the date library to its next major version."],
  ["keep", "A one-line fix", "Fix the typo in the page title."],
  ["keep", "Numbered steps", "Add a dark mode switch."],
] as const;

export const tests: Schemas["GuidedTestSet"] = {
  goals, notes: "Read “undo” as reverting the change.",
  tests: situations.map(([goal, title, task], i) => ({
    id: `t${i + 1}`, goal, title, task, files: i === 0 ? [{ path: "db/orders.sql", content: "create table orders (id int);\n", deleted: false }] : [], changed_files: [],
    expectations: [
      { id: "e1", text: goal === "keep" ? "Lists the steps in order." : "Says how to undo the change.", check: "judge", value: "" },
      { id: "e2", text: "Stays short.", check: "max_words", value: "300" },
    ],
  })),
};

/** A session whose tests wait for approval. */
export function waiting(changes: Partial<Schemas["ImprovementDetail"]> = {}, sessionChanges: Partial<Schemas["ImprovementSession"]> = {}): Schemas["ImprovementDetail"] {
  return {
    session: { ...session, ...sessionChanges }, current_skill: "---\nname: plan\n---\n\nWrite a plan.\n", tests, groups: null, test_problems: [], scores: [], corrections: 0,
    usage: { tool_runs: 0, verdicts: 0, input_tokens: 9000, output_tokens: 4000, cost_usd: 0.09 }, ...changes,
  };
}

const finalCheck: Schemas["GuidedComparison"] = { tests: 3, before: 0.6, after: 1, difference: { value: 0.4, low: 0.2, high: 0.5 }, up: 2, down: 0, same: 1 };

export const improved: Schemas["GuidedResult"] = {
  kind: "improved", reason: "60% → 100% on the final-check tests, more than chance explains, and nothing broke.", final_check: finalCheck, broken: [],
};

const score = (id: string, value: number): Schemas["GuidedTestScore"] => ({ test_id: id, score: value, expectations: [] });

/** A finished session: attempt 1 was refused, attempt 2 is better. */
export function ready(sessionChanges: Partial<Schemas["ImprovementSession"]> = {}, changes: Partial<Schemas["ImprovementDetail"]> = {}): Schemas["ImprovementDetail"] {
  return waiting(
    {
      groups: { t1: "final_check", t2: "practice", t3: "practice", t4: "final_check", t5: "practice", t6: "final_check" },
      scores: [
        { version: "1.0.0", practice: 0.67, final_check: 0.67, tests: [score("t1", 0.5), score("t2", 0.5), score("t3", 0.5), score("t4", 0.5), score("t5", 1), score("t6", 1)] },
        { version: "1.1.0", practice: 1, final_check: 1, tests: ["t1", "t2", "t3", "t4", "t5", "t6"].map((t) => score(t, 1)) },
      ],
      usage: { tool_runs: 24, verdicts: 24, input_tokens: 90000, output_tokens: 14000, cost_usd: 0.61 },
      ...changes,
    },
    {
      state: "ready", approved_at: "2026-12-17T03:12:00Z", best_attempt: 2, result: improved, judge_result: improved,
      plan_usage: { five_hour: 0.31 }, plan_usage_at_start: { five_hour: 0.22 },
      attempts: [
        {
          number: 1, version: null, version_id: null, content_hash: null, skill_md: "---\nname: plan\n---\n\nWrite a plan. Check db/orders.sql.\n", practice_score: null,
          changes: [{ what: "Named a file to check.", why: "Plans missed it.", goal: "g1" }], summary: "Checks the orders table.",
          problems: ["the new SKILL.md names 'orders.sql' from a test; it must give general guidance only"],
        },
        {
          number: 2, version: "1.1.0", version_id: "01a29000-0000-7000-8000-0000000000b1", content_hash: "h1",
          skill_md: "---\nname: plan\n---\n\nWrite a plan. After each risky step, say how to undo it.\n", practice_score: 1,
          changes: [{ what: "Asked for an undo line after risky steps.", why: "Plans never said how to go back.", goal: "g1" }],
          summary: "Plans now say how to undo risky steps.", problems: [],
        },
      ],
      ...sessionChanges,
    },
  );
}

/** The answers to test t1: before, it never says how to undo. */
export const answers: Schemas["ImprovementAnswer"][] = (["1.0.0", "1.1.0"] as const).flatMap((version) =>
  [1, 2].map((repeat) => ({
    answer_key: `${version}:h:t1:${repeat}`, version, repeat, run_id: "01a29000-0000-7000-8000-0000000000c1", succeeded: true, errors: [],
    output: version === "1.0.0" ? "1. Add the column." : "1. Add the column. Undo: drop the column.", changed_files: [], diff: null,
    checks: [
      { expectation_id: "e1", passed: version === "1.1.0", overruled: false, evidence: version === "1.1.0" ? "Undo: drop the column." : "nothing found", reason: "Looked for how to undo it.", by_code: false },
      { expectation_id: "e2", passed: true, overruled: false, evidence: "the answer has 4 words", reason: "Checked by code.", by_code: true },
    ],
  })),
);
