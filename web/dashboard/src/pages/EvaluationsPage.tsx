import { Alert, Anchor, Badge, Button, Card, Checkbox, Group, NumberInput, Progress, Select, SimpleGrid, Stack, Table, Text, Title, Tooltip } from "@mantine/core";
import { IconAlertTriangle, IconPlayerPlay, IconPlayerStop } from "@tabler/icons-react";
import { useState } from "react";
import { Link } from "react-router";
import type { Schemas } from "../api/client";
import { ApiRequestError, useClaudeSettings, useEvaluationResults, useEvaluations, useEvaluationSuites, useStartEvaluation, useStopEvaluation, useTools } from "../api/queries";
import { PageHeader } from "../components/PageHeader";
import { QueryState } from "../components/QueryState";
import { formatCost, formatTokens } from "../lib/format";
import { fullDate, timeAgo } from "../lib/time";

type Status = Schemas["EvaluationStatus"];
type Usage = Schemas["PlanUsage"];

const percent = (share: number | null | undefined) => (share === null || share === undefined ? "n/a" : `${Math.round(share * 100)}%`);

const stateColor: Record<Schemas["EvaluationState"], string> = {
  queued: "gray",
  running: "blue",
  paused: "yellow",
  finished: "teal",
  stopped: "gray",
  failed: "red",
};

/** One usage window as a bar: how full it is, and when it resets. */
function Window({ label, share, resets }: { label: string; share: number | null | undefined; resets: string | null | undefined }) {
  const value = Math.round((share ?? 0) * 100);
  return (
    <div>
      <Group justify="space-between" mb={4}>
        <Text size="sm" fw={500}>
          {label}
        </Text>
        <Text size="sm">
          {percent(share)} used{resets ? ` · resets ${new Date(resets).toLocaleString(undefined, { weekday: "short", hour: "numeric", minute: "2-digit" })}` : ""}
        </Text>
      </Group>
      <Progress value={value} color={value >= 90 ? "red" : value >= 70 ? "yellow" : "teal"} aria-label={`${label} used`} />
    </div>
  );
}

/**
 * The Claude plan's usage as the latest run reported it, and what the evaluation has used so far: the gauge for how
 * fast a study eats the subscription.
 */
function PlanUsageCard({ evaluation }: { evaluation: Status | undefined }) {
  const usage: Usage | null | undefined = evaluation?.plan_usage;
  if (!evaluation || !usage) {
    return (
      <Card withBorder padding="md">
        <Text fw={600}>Claude plan usage</Text>
        <Text size="sm" c="dimmed">
          Shown after an evaluation's first run: Claude Code reports how full the plan's 5-hour and weekly windows are after every run.
        </Text>
      </Card>
    );
  }

  const ran = evaluation.done - evaluation.skipped;
  const start = evaluation.plan_usage_at_start;
  const used = start?.five_hour !== null && start?.five_hour !== undefined && usage.five_hour !== null && usage.five_hour !== undefined ? usage.five_hour - start.five_hour : null;
  const perRun = used !== null && used >= 0 && ran > 1 ? used / (ran - 1) : null; // the first run's own share isn't in the difference
  const left = evaluation.total - evaluation.done;
  return (
    <Card withBorder padding="md">
      <Group justify="space-between" mb="sm">
        <Text fw={600}>Claude plan usage</Text>
        <Text size="xs" c="dimmed">
          after the latest run of {evaluation.tool_id} {evaluation.version}
        </Text>
      </Group>
      <Stack gap="sm">
        <Window label="5-hour window" share={usage.five_hour} resets={usage.five_hour_resets_at} />
        <Window label="Weekly window" share={usage.seven_day} resets={usage.seven_day_resets_at} />
        <SimpleGrid cols={{ base: 1, sm: 3 }}>
          <Text size="sm">
            <b>{ran}</b> runs: {formatTokens(evaluation.input_tokens)} in / {formatTokens(evaluation.output_tokens)} out
          </Text>
          <Tooltip label="What these runs would cost at API prices. On a subscription it's a gauge of usage, not a bill." multiline w={260}>
            <Text size="sm">
              about {formatCost(evaluation.cost_usd)} at API prices{ran > 0 ? ` (${formatCost(evaluation.cost_usd / ran)} a run)` : ""}
            </Text>
          </Tooltip>
          <Text size="sm">
            {perRun !== null
              ? `≈ ${(perRun * 100).toFixed(1)}% of the 5-hour window a run; ${left} left ≈ ${Math.round(perRun * left * 100)}%`
              : used !== null && used < 0
                ? "the 5-hour window reset during this evaluation"
                : "per-run share: after a few runs"}
          </Text>
        </SimpleGrid>
      </Stack>
    </Card>
  );
}

function StartForm({ suites }: { suites: Schemas["SuiteInfo"][] }) {
  const tools = useTools();
  const claude = useClaudeSettings();
  const start = useStartEvaluation();
  const [suiteName, setSuiteName] = useState<string | null>(suites[0]?.name ?? null);
  const [toolId, setToolId] = useState<string | null>("correctness-review");
  const [version, setVersion] = useState<string | null>(null);
  const [groups, setGroups] = useState<string[]>(["calibration"]);
  const [fiveHour, setFiveHour] = useState<number | string>(90);
  const [weekly, setWeekly] = useState<number | string>(90);
  const [concurrency, setConcurrency] = useState<number | string>(4);

  const suite = suites.find((s) => s.name === suiteName);
  // Tools that answer with findings, and their versions that can run (not ones only seen in telemetry).
  const reviewers = (tools.data ?? []).filter((t) => t.versions.some((v) => v.about?.output_format === "findings"));
  const versions = (reviewers.find((t) => t.id === toolId)?.versions ?? []).filter((v) => v.status !== "observed" && v.has_content);
  const chosen = version ?? versions.find((v) => v.status === "live")?.version ?? null;

  const submit = () => {
    if (!suiteName || !toolId || !chosen) {
      return;
    }
    start.mutate({
      suite: suiteName,
      tool_id: toolId,
      version: chosen,
      groups,
      pause_at_five_hour: Number(fiveHour) / 100,
      pause_at_seven_day: Number(weekly) / 100,
      concurrency: Number(concurrency),
    });
  };

  return (
    <Card withBorder padding="md">
      <Text fw={600} mb={4}>
        Evaluate a tool version
      </Text>
      <Text size="sm" c="dimmed" mb="sm">
        Runs the version on every case of the chosen groups, as many times as the suite says, in the suite's fixed pipeline. It uses the Claude
        account on the Settings page, runs one at a time, pauses at the thresholds below or when the plan refuses, and continues when the window
        resets. Results already there are skipped, so starting again continues.
      </Text>
      <Stack gap="sm">
        <SimpleGrid cols={{ base: 1, sm: 3 }}>
          <Select label="Suite" data={suites.map((s) => s.name)} value={suiteName} onChange={setSuiteName} allowDeselect={false} />
          <Select
            label="Tool"
            data={reviewers.map((t) => t.id)}
            value={toolId}
            onChange={(v) => {
              setToolId(v);
              setVersion(null);
            }}
            searchable
          />
          <Select
            label="Version"
            data={versions.map((v) => ({ value: v.version, label: `${v.version} (${v.status})` }))}
            value={chosen}
            onChange={setVersion}
            allowDeselect={false}
          />
        </SimpleGrid>
        {suite && (
          <Group gap="lg">
            {(["calibration", "dev", "heldout"] as const).map((group) => (
              <Checkbox
                key={group}
                label={`${group === "dev" ? "practice (dev)" : group === "heldout" ? "final exam (heldout)" : "calibration"}: ${suite.cases[group] ?? 0} cases × ${suite.repeats[group] ?? 1}`}
                checked={groups.includes(group)}
                disabled={!suite.cases[group]}
                onChange={(e) => setGroups(e.currentTarget.checked ? [...groups, group] : groups.filter((g) => g !== group))}
              />
            ))}
          </Group>
        )}
        {suite?.problem && (
          <Alert color="yellow" icon={<IconAlertTriangle />}>
            {suite.problem}
          </Alert>
        )}
        <Group align="flex-end">
          <NumberInput label="Pause at 5-hour window (%)" min={5} max={100} value={fiveHour} onChange={setFiveHour} w={200} />
          <NumberInput label="Pause at weekly window (%)" min={5} max={100} value={weekly} onChange={setWeekly} w={200} />
          <Tooltip label="Runs going at the same time. The total usage is the same; it only finishes sooner.">
            <NumberInput label="Runs at once" min={1} max={8} value={concurrency} onChange={setConcurrency} w={130} />
          </Tooltip>
          <Button leftSection={<IconPlayerPlay size={16} />} onClick={submit} loading={start.isPending} disabled={!suiteName || !toolId || !chosen || groups.length === 0}>
            Start
          </Button>
        </Group>
        {claude.data && !claude.data.configured && (
          <Alert color="yellow" icon={<IconAlertTriangle />}>
            No Claude account is set on the{" "}
            <Anchor component={Link} to="/settings">
              Settings page
            </Anchor>
            ; evaluations can't start until one is.
          </Alert>
        )}
        {start.error && (
          <Alert color="red" icon={<IconAlertTriangle />} title="Not started">
            {start.error.message}
            {start.error instanceof ApiRequestError && start.error.problems.length > 1 && <Text size="xs">{start.error.problems.map((p) => p.message).join("; ")}</Text>}
          </Alert>
        )}
      </Stack>
    </Card>
  );
}

function EvaluationCard({ evaluation }: { evaluation: Status }) {
  const stop = useStopEvaluation();
  const active = evaluation.state === "queued" || evaluation.state === "running" || evaluation.state === "paused";
  const value = evaluation.total > 0 ? (evaluation.done / evaluation.total) * 100 : 0;
  return (
    <Card withBorder padding="md" role="group" aria-label={`Evaluation of ${evaluation.tool_id} ${evaluation.version}`}>
      <Group justify="space-between" mb="xs">
        <Group gap="xs">
          <Text fw={600}>
            {evaluation.tool_id} {evaluation.version}
          </Text>
          <Text size="sm" c="dimmed">
            on {evaluation.suite} · {evaluation.groups.join(", ")}
          </Text>
          <Badge color={stateColor[evaluation.state]} variant="light">
            {evaluation.state}
          </Badge>
        </Group>
        {active && (
          <Button size="xs" variant="default" color="red" leftSection={<IconPlayerStop size={14} />} onClick={() => stop.mutate(evaluation.id)} loading={stop.isPending}>
            Stop
          </Button>
        )}
      </Group>
      <Progress value={value} mb={6} aria-label="Runs done" />
      <Text size="sm">
        {evaluation.done} of {evaluation.total} runs
        {evaluation.skipped > 0 ? ` (${evaluation.skipped} already there)` : ""}
        {evaluation.failed > 0 ? ` · ${evaluation.failed} failed (count as misses)` : ""}
        {evaluation.current ? ` · now: ${evaluation.current}` : ""}
      </Text>
      {evaluation.state === "paused" && evaluation.paused_until && (
        <Text size="sm" c="yellow.8">
          Paused: {evaluation.reason}. Continues {timeAgo(evaluation.paused_until)} ({fullDate(evaluation.paused_until)}).
        </Text>
      )}
      {(evaluation.state === "failed" || evaluation.state === "stopped") && evaluation.reason && (
        <Text size="sm" c={evaluation.state === "failed" ? "red" : "dimmed"}>
          {evaluation.reason}
        </Text>
      )}
      <Text size="xs" c="dimmed">
        {evaluation.concurrency} at once · pauses at {percent(evaluation.pause_at_five_hour)} of the 5-hour window or {percent(evaluation.pause_at_seven_day)} of the weekly one · updated{" "}
        {timeAgo(evaluation.updated_at)}
      </Text>
    </Card>
  );
}

function ResultsTable({ results }: { results: Schemas["EvaluationResult"][] }) {
  const rows = results.flatMap((r) => r.groups.map((g) => ({ ...g, suite: r.suite, tool: `${r.tool_id} ${r.version}`, ref: `${r.tool_id}@${r.version}` })));
  if (rows.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        No results yet.
      </Text>
    );
  }

  return (
    <Table.ScrollContainer minWidth={860}>
      <Table verticalSpacing="xs" aria-label="Results">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Tool version</Table.Th>
            <Table.Th>Suite · group</Table.Th>
            <Table.Th>Cases</Table.Th>
            <Table.Th>Catch rate</Table.Th>
            <Table.Th>False alarms / case</Table.Th>
            <Table.Th>Precision</Table.Th>
            <Table.Th>Right category</Table.Th>
            <Table.Th>Failed runs</Table.Th>
            <Table.Th>Cost (API prices)</Table.Th>
            <Table.Th>Avg time</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map((r) => (
            <Table.Tr key={`${r.suite}:${r.tool}:${r.group}`}>
              <Table.Td>
                <Anchor component={Link} to={`/analytics?suite=${encodeURIComponent(r.suite)}&version=${encodeURIComponent(r.ref)}&group=${r.group}`} size="sm">
                  {r.tool}
                </Anchor>
              </Table.Td>
              <Table.Td>
                {r.suite} · {r.group}
              </Table.Td>
              <Table.Td>
                {r.cases} ({r.runs} runs, {r.clean_runs} clean)
              </Table.Td>
              <Table.Td>{percent(r.catch_rate)}</Table.Td>
              <Table.Td>{r.false_alarms_per_case.toFixed(2)}</Table.Td>
              <Table.Td>{percent(r.precision)}</Table.Td>
              <Table.Td>{percent(r.category_match_rate)}</Table.Td>
              <Table.Td>{r.failed_runs}</Table.Td>
              <Table.Td>{formatCost(r.cost_usd)}</Table.Td>
              <Table.Td>{r.average_seconds.toFixed(0)} s</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

/** Evaluations (milestone 7): start one, watch its progress and the Claude plan's usage, and see results so far. */
export function EvaluationsPage() {
  const suites = useEvaluationSuites();
  const evaluations = useEvaluations();
  const list = evaluations.data ?? [];
  const active = list.some((e) => e.state === "queued" || e.state === "running" || e.state === "paused");
  const results = useEvaluationResults(active);
  const latest = list.find((e) => e.plan_usage);

  return (
    <>
      <PageHeader
        title="Evaluations"
        description="Run a tool version on a test suite's cases and score it: bugs caught, false alarms, and what it costs (docs/adr/0010-evaluation-rules.md)."
      />
      <Stack gap="lg">
        <PlanUsageCard evaluation={latest} />
        <QueryState query={suites}>
          {(data) =>
            data.length === 0 ? (
              <Alert color="yellow">No suites found in benchmark/suites.</Alert>
            ) : (
              <StartForm suites={data} />
            )
          }
        </QueryState>
        {list.length > 0 && (
          <div>
            <Title order={4} mb="sm">
              Since the API started
            </Title>
            <Stack gap="sm">
              {list.map((e) => (
                <EvaluationCard key={e.id} evaluation={e} />
              ))}
            </Stack>
          </div>
        )}
        <div>
          <Title order={4} mb="sm">
            Results so far
          </Title>
          <QueryState query={results}>{(data) => <ResultsTable results={data} />}</QueryState>
          <Text size="xs" c="dimmed" mt="xs">
            Plain averages; confidence intervals and version comparisons come with the reports. Failed runs count as misses with no false alarms.
          </Text>
        </div>
      </Stack>
    </>
  );
}
