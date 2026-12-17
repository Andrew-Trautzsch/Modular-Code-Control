import { Alert, Anchor, Badge, Button, Card, Code, Group, List, Modal, ScrollArea, SimpleGrid, Stack, Text, Title } from "@mantine/core";
import { IconAlertTriangle, IconCheck, IconX } from "@tabler/icons-react";
import { useState } from "react";
import { Link, useParams } from "react-router";
import type { Schemas } from "../api/client";
import { ApiRequestError, useDecideExperiment, useExperiment, useExperimentPrompt } from "../api/queries";
import { PageHeader } from "../components/PageHeader";
import { QueryState } from "../components/QueryState";
import { StatCard } from "../components/StatCard";
import { CodeDiff } from "../editor";
import { formatCost } from "../lib/format";
import { fullDate } from "../lib/time";
import { ComparisonCard } from "./AnalyticsPage";
import { experimentState } from "./ExperimentsPage";

type Experiment = Schemas["Experiment"];

function GateCard({ e }: { e: Experiment }) {
  const gate = e.gate!;
  return (
    <Card withBorder padding="md">
      <Stack gap="sm">
        <Group gap="sm">
          <Title order={4}>The gate</Title>
          <Badge size="lg" color={gate.passed ? "teal" : "red"} leftSection={gate.passed ? <IconCheck size={14} /> : <IconX size={14} />}>
            {gate.passed ? "passed" : "failed"}
          </Badge>
          <Anchor
            component={Link}
            size="sm"
            to={`/analytics?suite=${encodeURIComponent(e.suite)}&version=${encodeURIComponent(`${e.tool_id}@${e.candidate_version}`)}&compare=${encodeURIComponent(`${e.tool_id}@${e.base_version}`)}&group=dev`}
          >
            open in Analytics
          </Anchor>
        </Group>
        <List size="sm">
          {gate.reasons.map((r) => (
            <List.Item key={r}>{r}</List.Item>
          ))}
        </List>
        <Text size="xs" c="dimmed">
          The rule: nothing clearly worse (a 95% interval entirely on the wrong side of 0), and at least 5 points more caught or 0.10 fewer false alarms per case,
          on the practice cases.
        </Text>
        {e.comparison && <ComparisonCard comparison={e.comparison} />}
      </Stack>
    </Card>
  );
}

function ImproverCard({ e }: { e: Experiment }) {
  const [showPrompt, setShowPrompt] = useState(false);
  const prompt = useExperimentPrompt(e.id, showPrompt);
  const improver = e.improver!;
  return (
    <Card withBorder padding="md">
      <Stack gap="sm">
        <Group gap="sm">
          <Title order={4}>What the improver proposed</Title>
          {improver.run_id && (
            <Anchor component={Link} to={`/runs/${improver.run_id}`} size="sm">
              open its run
            </Anchor>
          )}
          <Anchor component="button" size="sm" onClick={() => setShowPrompt(true)}>
            what it was shown
          </Anchor>
        </Group>
        <Text size="sm" c="dimmed">
          Shown {improver.misses_shown} of {improver.misses_available} misses and {improver.false_alarms_shown} of {improver.false_alarms_available} false alarms
          from the practice cases. {improver.tool_id} {improver.version}
          {improver.cost_usd !== null ? `, ${formatCost(improver.cost_usd)} at API prices` : ""}.
        </Text>
        {improver.summary && <Text size="sm">{improver.summary}</Text>}
        {improver.changes.length > 0 && (
          <List size="sm" spacing={6}>
            {improver.changes.map((c) => (
              <List.Item key={c.what}>
                <b>{c.what}</b> {c.why}
              </List.Item>
            ))}
          </List>
        )}
        {improver.rule_problems.length > 0 && (
          <Alert color="red" icon={<IconAlertTriangle size={18} />} title="It broke the improver's rules">
            <List size="sm">
              {improver.rule_problems.map((p) => (
                <List.Item key={p}>{p}</List.Item>
              ))}
            </List>
          </Alert>
        )}
      </Stack>
      <Modal opened={showPrompt} onClose={() => setShowPrompt(false)} title="What the improver was shown" size="xl">
        <QueryState query={prompt}>
          {(p) => (
            <ScrollArea.Autosize mah="70vh">
              <Code block>{p.text}</Code>
            </ScrollArea.Autosize>
          )}
        </QueryState>
      </Modal>
    </Card>
  );
}

function Decision({ e }: { e: Experiment }) {
  const decide = useDecideExperiment(e.id);
  const [asking, setAsking] = useState<"promote" | "reject" | "resume" | null>(null);
  const canPromote = e.state === "gated" && e.gate?.passed;
  const canReject = e.state === "gated" || (e.state === "failed" && !!e.candidate_version_id);
  // A failed round continues; a gated one is scored again (e.g. after cases were added), skipping runs already done.
  const canResume = (e.state === "failed" || e.state === "gated") && !!e.candidate_version;
  const resumeLabel = e.state === "gated" ? "Re-score" : "Resume";
  if (!canPromote && !canReject && !canResume) {
    return null;
  }

  return (
    <Card withBorder padding="md">
      <Group justify="space-between">
        <Text size="sm">
          {canPromote
            ? `${e.candidate_version} passed the gate. Promote it to make it the live version, or reject it.`
            : canResume && e.state === "failed"
              ? `${e.candidate_version} was saved before the round stopped. Resume to score it with the Settings page's current Claude account (runs already done are kept), or reject it.`
              : `${e.candidate_version ?? "The candidate"} can't be promoted${e.gate ? ": it failed the gate" : ""}. Reject it to retire the candidate.`}
        </Text>
        <Group gap="xs">
          {canReject && (
            <Button variant="default" color="red" onClick={() => setAsking("reject")}>
              Reject
            </Button>
          )}
          {canResume && (
            <Button variant="light" onClick={() => setAsking("resume")}>
              {resumeLabel}
            </Button>
          )}
          {canPromote && <Button onClick={() => setAsking("promote")}>Promote {e.candidate_version}</Button>}
        </Group>
      </Group>
      {decide.error && (
        <Alert color="red" mt="sm" title="That didn't work">
          {decide.error.message}
          {decide.error instanceof ApiRequestError && decide.error.problems.map((p) => <div key={p.message}>{p.message}</div>)}
        </Alert>
      )}
      <Modal
        opened={asking !== null}
        onClose={() => setAsking(null)}
        title={asking === "promote" ? `Promote ${e.tool_id} ${e.candidate_version}?` : asking === "resume" ? `${resumeLabel} this round?` : "Reject this round?"}
      >
        <Stack gap="sm">
          <Text size="sm">
            {asking === "promote"
              ? `It becomes the live version of ${e.tool_id}, replacing ${e.base_version}. If GitHub delivery is set up, this first opens a pull request on GitHub updating the tool's folder.`
              : asking === "resume"
                ? `${e.candidate_version} is scored on the practice cases with the Settings page's Claude account (this spends its plan), skipping runs already done, and then gated again. The improver doesn't run again.`
                : `${e.candidate_version ?? "The candidate"} is retired. The round stays in the history.`}
          </Text>
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setAsking(null)}>
              Cancel
            </Button>
            <Button
              color={asking === "reject" ? "red" : undefined}
              loading={decide.isPending}
              onClick={() => decide.mutate(asking!, { onSettled: () => setAsking(null) })}
            >
              {asking === "promote" ? "Promote" : asking === "resume" ? resumeLabel : "Reject"}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Card>
  );
}

/** One round of the improvement loop: what the improver proposed, the gate's comparison, and the decision. */
export function ExperimentDetailPage() {
  const { id = "" } = useParams();
  const experiment = useExperiment(id);
  return (
    <QueryState query={experiment}>
      {(e) => (
        <>
          <PageHeader
            title={`Round ${e.round}: ${e.tool_id} ${e.base_version} → ${e.candidate_version ?? "…"}`}
            description={
              <>
                <Anchor component={Link} to="/experiments">
                  Experiments
                </Anchor>{" "}
                · {e.suite} on {e.model} · {e.kind === "improver" ? "proposed by the improver" : "your candidate"} · started {fullDate(e.created_at)}
              </>
            }
            actions={
              <Badge size="lg" color={experimentState[e.state].color} variant="light">
                {experimentState[e.state].label}
              </Badge>
            }
          />
          <Stack gap="lg">
            {e.error && (
              <Alert color="red" icon={<IconAlertTriangle size={18} />} title="This round failed">
                {e.error}
              </Alert>
            )}
            {e.state === "evaluating" && (
              <Alert color="blue" title="Scoring the candidate on the practice cases">
                Its progress and the plan's usage are on the{" "}
                <Anchor component={Link} to="/evaluations">
                  Evaluations
                </Anchor>{" "}
                page.
              </Alert>
            )}
            {e.pull_request_url && (
              <Alert color="teal" title="Promoted">
                Pull request:{" "}
                <Anchor href={e.pull_request_url} target="_blank" rel="noreferrer">
                  {e.pull_request_url}
                </Anchor>
              </Alert>
            )}
            <Decision e={e} />
            {e.gate && <GateCard e={e} />}
            {e.improver && <ImproverCard e={e} />}
            {e.old_skill && e.new_skill && (
              <Card withBorder padding="md">
                <Stack gap="sm">
                  <Title order={4}>The instructions: live (left) and candidate (right)</Title>
                  <SimpleGrid cols={2}>
                    <StatCard label="Live SKILL.md" value={`${e.old_skill.length.toLocaleString()} characters`} />
                    <StatCard label="Candidate SKILL.md" value={`${e.new_skill.length.toLocaleString()} characters`} detail="at most twice the live length" />
                  </SimpleGrid>
                  <CodeDiff original={e.old_skill} modified={e.new_skill} originalLabel={`${e.tool_id} ${e.base_version} SKILL.md`} modifiedLabel={`${e.tool_id} ${e.candidate_version ?? "candidate"} SKILL.md`} language="markdown" height="60vh" />
                </Stack>
              </Card>
            )}
          </Stack>
        </>
      )}
    </QueryState>
  );
}
