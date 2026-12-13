import type { Schemas } from "../api/client";

/** Synthetic API responses shared by page tests. */

export const healthy: Schemas["HealthStatus"] = { status: "healthy", database: "connected" };

export const instanceId = "01a16620-7131-78be-bf42-4130617a96d9";
export const runId = "01a1a98d-82c3-7fb0-bd84-d0a2f341ea4d";
export const repo = "acme/widgets";

const minutesAgo = (minutes: number) => new Date(Date.now() - minutes * 60_000).toISOString();

export function runSummary(overrides: Partial<Schemas["RunSummary"]> = {}): Schemas["RunSummary"] {
  return {
    id: runId,
    instance_id: instanceId,
    instance: "pr-review",
    repo,
    pull_request: 12,
    mode: "repo",
    trigger: "pull_request.opened",
    status: "partial",
    adapter: "claude-code",
    model: "default",
    commit_sha: "abc1234def5678",
    diff_base: "main",
    started_at: minutesAgo(5),
    completed_at: minutesAgo(4),
    duration_ms: 27_000,
    cost_usd: 0.4,
    tool_runs: 2,
    findings: 3,
    ...overrides,
  };
}

export const instanceSummary: Schemas["InstanceSummary"] = {
  id: instanceId,
  name: "pr-review",
  repo,
  first_seen_at: "2026-10-29T20:00:00Z",
  run_count: 4,
  config_version: 3,
  last_run: { id: runId, started_at: minutesAgo(5), status: "partial", mode: "repo", trigger: "pull_request.opened", findings: 3 },
};

export const instanceDetail: Schemas["InstanceDetail"] = {
  instance: instanceSummary,
  runs: { succeeded: 2, partial: 1, failed: 1, running: 0 },
  findings: 9,
  cost_usd: 1.25,
  recent_runs: [runSummary()],
};

export const configVersions: Schemas["InstanceVersionSummary"][] = [
  {
    number: 3,
    content_hash: "c3".repeat(32),
    source: "human",
    message: "Use opus for security",
    pull_request_url: `https://github.com/${repo}/pull/4`,
    created_at: minutesAgo(60),
    runs: 1,
  },
  { number: 2, content_hash: "c2".repeat(32), source: "imported", message: null, pull_request_url: null, created_at: minutesAgo(600), runs: 3 },
];

export function configVersion(number: number, yaml: string): Schemas["InstanceVersionDetail"] {
  const summary = configVersions.find((v) => v.number === number)!;
  return { instance_id: instanceId, name: "pr-review", repo, yaml, ...summary };
}

const securityRun = "11111111-0000-7000-8000-000000000001";
const correctnessRun = "11111111-0000-7000-8000-000000000002";

function finding(id: string, overrides: Partial<Schemas["FindingDetail"]>): Schemas["FindingDetail"] {
  return {
    id,
    tool_run_id: securityRun,
    tool_id: "security-review",
    tool_version: "1.0.0",
    file: "src/db.ts",
    line_start: 10,
    line_end: 10,
    severity: "medium",
    category: "security",
    confidence: 0.8,
    title: "A finding",
    message: "Details.",
    suggested_fix: null,
    fingerprint: "f".repeat(64),
    in_diff: true,
    is_shadow: false,
    commit_sha: "abc1234def5678",
    ...overrides,
  };
}

export const runDetail: Schemas["RunDetail"] = {
  run: runSummary(),
  actor: "dev",
  mcc_version: "0.1.0",
  input_tokens: 120_000,
  output_tokens: 2_900,
  error: null,
  instance_hash: "c3".repeat(32),
  config_version: 3,
  tool_runs: [
    {
      id: securityRun,
      tool_id: "security-review",
      version: "1.0.0",
      content_hash: "3819",
      stage: "review",
      exit_status: "ok",
      valid_output: true,
      validation_errors: [],
      finding_count: 2,
      verdict: null,
      model: "claude-opus-5-5",
      duration_ms: 7_000,
      input_tokens: 30_000,
      output_tokens: 500,
      cost_usd: 0.16,
      is_shadow: false,
    },
    {
      id: correctnessRun,
      tool_id: "correctness-review",
      version: "1.0.0",
      content_hash: "77aa",
      stage: "review",
      exit_status: "ok",
      valid_output: false,
      validation_errors: ["findings[0].severity: is required"],
      finding_count: 0,
      verdict: null,
      model: null,
      duration_ms: 23_000,
      input_tokens: null,
      output_tokens: null,
      cost_usd: null,
      is_shadow: false,
    },
  ],
  skipped: [{ tool_id: "migration-check", version: "1.0.0", stage: "review", reason: "condition", detail: "no migrations changed" }],
  findings: [
    finding("f-low", { title: "Unused import", severity: "low", file: "src/a.ts", line_start: 3, line_end: 3 }),
    finding("f-critical", {
      title: "SQL injection",
      severity: "critical",
      line_start: 40,
      line_end: 42,
      message: "User input reaches the query.",
      suggested_fix: "Use a parameterized query.",
    }),
    finding("f-shadow", { title: "Shadow-only finding", severity: "high", is_shadow: true, tool_id: "security-review" }),
  ],
  outputs: [
    { id: "o1", output_type: "pr_review_comment", target: "987", finding_ids: ["f-critical"], executed_at: minutesAgo(4) },
    { id: "o2", output_type: "commit_status", target: "mcc/pr-review@abc1234def5678", finding_ids: [], executed_at: minutesAgo(4) },
  ],
};

// Tools

export const toolId = "security-review";
export const liveId = "22222222-0000-7000-8000-000000000001";
export const candidateId = "22222222-0000-7000-8000-000000000002";
export const retiredId = "22222222-0000-7000-8000-000000000003";

export function manifest(version: string): string {
  return `id: ${toolId}\nversion: ${version}   # bump on every change\ndescription: Reviews for security problems.\n`;
}

export const liveSkill = `---\nname: ${toolId}\n---\nReview the change for security problems.\n`;
export const candidateSkill = `${liveSkill}Also check logging for secrets.\n`;

function toolFiles(versionId: string, version: string, skill: string): Schemas["ToolVersionFiles"] {
  return {
    version_id: versionId,
    tool_id: toolId,
    version,
    content_hash: version.replaceAll(".", "").padEnd(64, "a"),
    complete: true,
    files: [
      { path: "output.schema.json", content: "{}\n", encoding: "utf-8" },
      { path: "SKILL.md", content: skill, encoding: "utf-8" },
      { path: "tool.yaml", content: manifest(version), encoding: "utf-8" },
    ],
  };
}

export const filesByVersion: Record<string, Schemas["ToolVersionFiles"]> = {
  [liveId]: toolFiles(liveId, "1.0.0", liveSkill),
  [candidateId]: toolFiles(candidateId, "1.0.1", candidateSkill),
  [retiredId]: toolFiles(retiredId, "0.9.0", "---\nname: security-review\n---\nOld.\n"),
};

function toolVersion(id: string, overrides: Partial<Schemas["ToolVersionDetail"]>): Schemas["ToolVersionDetail"] {
  const files = filesByVersion[id]!;
  return {
    id,
    tool_id: toolId,
    version: files.version,
    content_hash: files.content_hash,
    status: "candidate",
    source: "human",
    first_seen_at: minutesAgo(60 * 24),
    published_at: minutesAgo(60 * 24),
    promoted_at: null,
    base_version_id: null,
    pull_request_url: null,
    has_package: true,
    manifest: files.files.find((f) => f.path === "tool.yaml")!.content,
    instructions: files.files.find((f) => f.path === "SKILL.md")!.content,
    output_schema: "{}\n",
    usage: { tool_runs: 0, invalid_outputs: 0, findings: 0, last_used_at: null },
    ...overrides,
  };
}

export const toolDetail: Schemas["ToolDetail"] = {
  id: toolId,
  first_seen_at: "2026-10-29T20:00:00Z",
  versions: [
    toolVersion(candidateId, { status: "candidate", base_version_id: liveId, published_at: minutesAgo(30) }),
    toolVersion(liveId, {
      status: "live",
      promoted_at: minutesAgo(60 * 24),
      usage: { tool_runs: 4, invalid_outputs: 1, findings: 7, last_used_at: minutesAgo(10) },
    }),
    toolVersion(retiredId, { status: "retired", source: "imported" }),
  ],
};

export const toolSummary: Schemas["ToolSummary"] = {
  id: toolId,
  first_seen_at: toolDetail.first_seen_at,
  versions: toolDetail.versions.map((v) => ({
    id: v.id,
    version: v.version,
    content_hash: v.content_hash,
    status: v.status,
    source: v.source,
    has_content: true,
    first_seen_at: v.first_seen_at,
  })),
};

export const delivery: Schemas["DeliveryStatus"] = {
  tools: { configured: true, target: "acme/mcc@main:tools/", reason: null },
  instances: { configured: true, target: null, reason: null },
};

/** Every GET the tool pages make, keyed by path. */
export function toolRoutes(): Record<string, object> {
  const routes: Record<string, object> = {
    "/health": healthy,
    "/api/tools": [toolSummary],
    [`/api/tools/${toolId}`]: toolDetail,
    "/api/delivery": delivery,
  };
  for (const [id, files] of Object.entries(filesByVersion)) {
    routes[`/api/tools/${toolId}/versions/${id}/files`] = files;
    routes[`/api/tools/${toolId}/versions/${id}`] = { version: toolDetail.versions.find((v) => v.id === id)!, recent_runs: [] };
  }
  return routes;
}

// Pipelines (called instance configs in the API)

/** A pipeline with comments in the places editors must keep them. */
export const prReviewYaml = `# Default review pipeline.
name: pr-review
modes: [repo, local]
triggers:
  repo:
    pull_request: [opened, synchronize, reopened]
  local: [manual]
input:
  change: required
adapter: claude-code
model: sonnet # pinned for comparable analytics
selection: all
cars:
  - name: review
    steps:
      - parallel:
          # the security reviewer first
          - tool: security-review@^1.0.0
          - tool: correctness-review@^1.0.0
outputs:
  - pr_review_comment
  - pr_summary_comment
`;

/** ADR-0008's example: discover, two builders at once, a review of both; then an independent car with its own track. */
export const devFeatureYaml = `name: dev-feature
input:
  task: required
model: sonnet
cars:
  - name: feature
    steps:
      - tool: discover@^1 # gathers context
        model: haiku
      - parallel:
          - tool: build-frontend@^1
            after: pipe
          - tool: build-backend@^1
            after: continue
      - tool: review-changes@^1
        after: pipe
  - name: check
    track: careful-review@^1
    steps:
      - tool: security-review@^1
`;

export const watchId = "01a27110-29e7-7caa-b3ec-71166750538b";

export function watchSummary(overrides: Partial<Schemas["WatchSummary"]> = {}): Schemas["WatchSummary"] {
  return {
    id: watchId,
    instance_id: instanceId,
    pipeline: "pr-review",
    repo,
    enabled: true,
    post_results: false,
    triggers: ["opened", "synchronize", "reopened", "ready_for_review"],
    created_at: minutesAgo(60),
    checked_at: minutesAgo(1),
    last_error: null,
    open_pull_requests: 2,
    last_event: {
      id: "01a27110-2a17-7932-a0f6-74570162577d",
      number: 12,
      event: "synchronize",
      head_sha: "abc1234def5678",
      detected_at: minutesAgo(2),
      outcome: "started",
      detail: null,
      run_id: runId,
      run_status: "succeeded",
    },
    ...overrides,
  };
}

export function watchDetail(overrides: Partial<Schemas["WatchSummary"]> = {}): Schemas["WatchDetail"] {
  return {
    watch: watchSummary(overrides),
    pull_requests: [
      { number: 12, title: "Add dark mode", author: "octocat", head_sha: "abc1234def5678", draft: false, open: true, last_seen_at: minutesAgo(1) },
      { number: 13, title: "WIP: settings", author: "hubot", head_sha: "def5678abc1234", draft: true, open: true, last_seen_at: minutesAgo(1) },
    ],
    events: [
      {
        id: "01a27110-2a17-7932-a0f6-74570162577d", number: 12, event: "synchronize", head_sha: "abc1234def5678", detected_at: minutesAgo(2),
        outcome: "started", detail: null, run_id: runId, run_status: "succeeded",
      },
      {
        id: "01a27110-2a17-7932-a0f6-74570162577e", number: 13, event: "opened", head_sha: "def5678abc1234", detected_at: minutesAgo(3),
        outcome: "draft", detail: "it's a draft; it runs when it's marked ready for review", run_id: null, run_status: null,
      },
      {
        id: "01a27110-2a17-7932-a0f6-74570162577f", number: 12, event: "opened", head_sha: "0001111222333", detected_at: minutesAgo(9),
        outcome: "not_started", detail: "runs from the dashboard use the Claude account on the Settings page, and none is set", run_id: null, run_status: null,
      },
    ],
  };
}
