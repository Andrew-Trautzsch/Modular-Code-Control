import { Alert, Anchor, Badge, Button, Card, Group, Modal, SegmentedControl, Select, Stack, Table, Text, Title } from "@mantine/core";
import { IconFlask } from "@tabler/icons-react";
import { useState } from "react";
import { Link, useNavigate } from "react-router";
import type { Schemas } from "../api/client";
import { ApiRequestError, useEvaluationSuites, useExperiments, useImprovements, useStartExperiment, useTools } from "../api/queries";
import { PageHeader } from "../components/PageHeader";
import { QueryState } from "../components/QueryState";
import { timeAgo } from "../lib/time";
import { bestAttempt, percent, ResultBadge, StateBadge, type Session } from "./improvement/shared";

type Experiment = Schemas["Experiment"];

export const experimentState: Record<Schemas["ExperimentState"], { color: string; label: string }> = {
  queued: { color: "gray", label: "queued" },
  improving: { color: "blue", label: "improver writing" },
  evaluating: { color: "blue", label: "scoring the candidate" },
  gated: { color: "violet", label: "waiting for your decision" },
  promoted: { color: "teal", label: "promoted" },
  rejected: { color: "gray", label: "rejected" },
  failed: { color: "red", label: "failed" },
};

export function GateBadge({ experiment }: { experiment: Experiment }) {
  if (!experiment.gate) {
    return <Text size="sm" c="dimmed">–</Text>;
  }

  return (
    <Badge color={experiment.gate.passed ? "teal" : "red"} variant="light">
      {experiment.gate.passed ? "passed" : "failed"}
    </Badge>
  );
}

function StartRound() {
  const suites = useEvaluationSuites();
  const tools = useTools();
  const start = useStartExperiment();
  const navigate = useNavigate();
  const [suiteName, setSuiteName] = useState<string | null>(null);
  const [toolId, setToolId] = useState<string | null>("correctness-review");
  const [mode, setMode] = useState<"improver" | "candidate">("improver");
  const [candidate, setCandidate] = useState<string | null>(null);
  const [confirming, setConfirming] = useState(false);

  const suite = suites.data?.find((s) => s.name === (suiteName ?? suites.data?.[0]?.name));
  const reviewers = (tools.data ?? []).filter((t) => t.id !== "tool-improver" && t.versions.some((v) => v.about?.output_format === "findings"));
  const candidates = (reviewers.find((t) => t.id === toolId)?.versions ?? []).filter((v) => v.status === "candidate");
  const devRuns = suite ? (suite.cases.dev ?? 0) * (suite.repeats.dev ?? 1) : 0;

  const submit = () => {
    if (!suite || !toolId) {
      return;
    }
    start.mutate(
      { suite: suite.name, tool_id: toolId, candidate_version: mode === "candidate" ? candidate : null },
      { onSuccess: (e) => navigate(`/experiments/${e.id}`) },
    );
  };

  return (
    <Card withBorder padding="md">
      <Stack gap="sm">
        <Text fw={600}>Start a round</Text>
        <Group align="flex-end">
          <Select label="Suite" data={(suites.data ?? []).map((s) => s.name)} value={suite?.name ?? null} onChange={setSuiteName} allowDeselect={false} w={180} />
          <Select label="Tool" data={reviewers.map((t) => t.id)} value={toolId} onChange={(v) => { setToolId(v); setCandidate(null); }} allowDeselect={false} w={240} />
          <SegmentedControl
            value={mode}
            onChange={(v) => setMode(v as "improver" | "candidate")}
            data={[
              { value: "improver", label: "The improver proposes" },
              { value: "candidate", label: "Test a candidate I made" },
            ]}
          />
          {mode === "candidate" && (
            <Select label="Candidate" placeholder={candidates.length === 0 ? "no candidates" : "pick one"} data={candidates.map((v) => v.version)} value={candidate} onChange={setCandidate} w={160} />
          )}
          <Button leftSection={<IconFlask size={16} />} onClick={() => setConfirming(true)} disabled={!suite || !toolId || (mode === "candidate" && !candidate)}>
            Start round
          </Button>
        </Group>
        <Text size="xs" c="dimmed">
          The improver sees up to 10 bugs the live version missed and 10 false alarms it raised on the practice cases, never the final exam. Its proposal is saved as a
          candidate version, scored on the practice cases, and compared with the live version by the gate. Nothing is promoted without you.
        </Text>
        {start.error && (
          <Alert color="red" title="Couldn't start">
            {start.error.message}
            {start.error instanceof ApiRequestError && start.error.problems.map((p) => <div key={p.message}>{p.message}</div>)}
          </Alert>
        )}
      </Stack>
      <Modal opened={confirming} onClose={() => setConfirming(false)} title="Start a round?">
        <Stack gap="sm">
          <Text size="sm">
            This uses the Claude plan of the account on the Settings page:
            {mode === "improver" ? " one improver run on Sonnet, then" : ""} the candidate on the practice cases ({devRuns} runs, plus one per commit without the
            bug, on {suite?.model}).
          </Text>
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setConfirming(false)}>
              Cancel
            </Button>
            <Button
              loading={start.isPending}
              onClick={() => {
                setConfirming(false);
                submit();
              }}
            >
              Start
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Card>
  );
}

function RoundsTable({ experiments }: { experiments: Experiment[] }) {
  if (experiments.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        No rounds yet.
      </Text>
    );
  }

  return (
    <Table.ScrollContainer minWidth={800}>
      <Table verticalSpacing="xs" highlightOnHover aria-label="Rounds">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Round</Table.Th>
            <Table.Th>Tool</Table.Th>
            <Table.Th>Live → candidate</Table.Th>
            <Table.Th>From</Table.Th>
            <Table.Th>State</Table.Th>
            <Table.Th>Gate</Table.Th>
            <Table.Th>Started</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {experiments.map((e) => (
            <Table.Tr key={e.id}>
              <Table.Td>
                <Anchor component={Link} to={`/experiments/${e.id}`} size="sm">
                  Round {e.round}
                </Anchor>
              </Table.Td>
              <Table.Td>{e.tool_id}</Table.Td>
              <Table.Td>
                {e.base_version} → {e.candidate_version ?? "…"}
              </Table.Td>
              <Table.Td>{e.kind === "improver" ? "improver" : "your candidate"}</Table.Td>
              <Table.Td>
                <Badge color={experimentState[e.state].color} variant="light">
                  {experimentState[e.state].label}
                </Badge>
              </Table.Td>
              <Table.Td>
                <GateBadge experiment={e} />
              </Table.Td>
              <Table.Td>{timeAgo(e.created_at)}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

function SessionsTable({ sessions }: { sessions: Session[] }) {
  if (sessions.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        No sessions yet. Open a tool and press Improve.
      </Text>
    );
  }

  return (
    <Table.ScrollContainer minWidth={800}>
      <Table verticalSpacing="xs" highlightOnHover aria-label="Guided improvement">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Tool</Table.Th>
            <Table.Th>What should be better</Table.Th>
            <Table.Th>Versions</Table.Th>
            <Table.Th>State</Table.Th>
            <Table.Th>Result</Table.Th>
            <Table.Th>Started</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {sessions.map((s) => (
            <Table.Tr key={s.id}>
              <Table.Td>
                <Anchor component={Link} to={`/improvements/${s.id}`} size="sm">
                  {s.tool_id}
                </Anchor>
              </Table.Td>
              <Table.Td maw={320}>
                <Text size="sm" lineClamp={2}>
                  {s.request}
                </Text>
              </Table.Td>
              <Table.Td>
                {s.base_version}
                {bestAttempt(s)?.version ? ` → ${bestAttempt(s)!.version}` : ""}
              </Table.Td>
              <Table.Td>
                <StateBadge session={s} />
              </Table.Td>
              <Table.Td>
                {s.result ? (
                  <Group gap="xs" wrap="nowrap">
                    <ResultBadge kind={s.result.kind} />
                    {s.result.final_check && (
                      <Text size="sm">
                        {percent(s.result.final_check.before)} → {percent(s.result.final_check.after)}
                      </Text>
                    )}
                  </Group>
                ) : (
                  "–"
                )}
              </Table.Td>
              <Table.Td>{timeAgo(s.created_at)}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

/** Guided improvement's sessions (any tool), then the planted-bug loop's rounds (tools that find bugs). */
export function ExperimentsPage() {
  const experiments = useExperiments();
  const improvements = useImprovements();
  return (
    <>
      <PageHeader
        title="Experiments"
        description="Making tools better, with the evidence for it. Nothing goes live unless you promote it."
      />
      <Stack gap="lg">
        <Stack gap="sm">
          <Group justify="space-between">
            <div>
              <Title order={3}>Guided improvement</Title>
              <Text size="sm" c="dimmed">
                For any tool: say what it should do better, check the tests, and compare its answers before and after.
              </Text>
            </div>
            <Button component={Link} to="/tools" variant="light">
              Pick a tool to improve
            </Button>
          </Group>
          <QueryState query={improvements}>{(list) => <SessionsTable sessions={list} />}</QueryState>
        </Stack>
        <div>
          <Title order={3}>Planted-bug rounds</Title>
          <Text size="sm" c="dimmed">
            For tools that find bugs: the improver works from the bugs a tool missed, and a gate compares the candidate with the live version.
          </Text>
        </div>
        <StartRound />
        <QueryState query={experiments}>{(list) => <RoundsTable experiments={list} />}</QueryState>
      </Stack>
    </>
  );
}
