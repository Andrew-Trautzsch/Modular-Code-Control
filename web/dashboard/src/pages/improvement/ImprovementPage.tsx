import { Alert, Anchor, Button, Card, Group, Modal, Progress, SimpleGrid, Stack, Stepper, Text, Title } from "@mantine/core";
import { IconAlertTriangle, IconPlayerPause } from "@tabler/icons-react";
import { useState } from "react";
import { Link, useParams } from "react-router";
import { useDelivery, useImprovement, useImprovementAction, type ImprovementAction } from "../../api/queries";
import { ExternalLink } from "../../components/ExternalLink";
import { PageHeader } from "../../components/PageHeader";
import { QueryState } from "../../components/QueryState";
import { StatCard } from "../../components/StatCard";
import { formatCost, plural } from "../../lib/format";
import { fullDate } from "../../lib/time";
import { ApprovedTests, AttemptsCard, ResultCard, TestsCard, VersionsCard } from "./Results";
import { PermissionWarning, RuleChanges } from "./Permissions";
import { bestAttempt, isClosed, isComparing, isGoing, percent, Refused, StateBadge, type Detail, type Session } from "./shared";
import { TestReview } from "./TestReview";

const steps = ["Write tests", "You check them", "Test the current version", "Improve it", "Final check"];

/** Which step a session is at; for one that stopped, the step it stopped in. */
function currentStep({ session: s, tests }: Detail): number {
  if (s.result) {
    return steps.length;
  }

  if (!tests) {
    return 0;
  }

  if (!s.approved_at) {
    return 1;
  }

  if (s.best_attempt !== null) {
    return 4;
  }

  return s.attempts.length > 0 || s.state === "improving" ? 3 : 2;
}

/** What MCC is doing right now, in a sentence. */
function doing(s: Session): string {
  const comparing = s.compared.find((c) => c.state === "queued" || c.state === "scoring");
  if (comparing) {
    return `Testing ${comparing.version} for comparison.`;
  }

  switch (s.state) {
    case "writing_tests":
      return "The test writer is turning your request into goals and tests.";
    case "scoring_current":
      return "Running the current version on every test, twice, to see what it does now.";
    case "improving": {
      const trying = s.attempts.find((a) => a.version !== null && a.practice_score === null);
      return trying ? `Trying attempt ${trying.number} on the practice tests.` : `Writing attempt ${s.attempts.length + 1}: new instructions from the tests that failed.`;
    }
    case "final_check":
      return "Running the best attempt on the tests the improver never saw.";
    default:
      return "Waiting for another session to finish, or about to start.";
  }
}

function ProgressCard({ detail }: { detail: Detail }) {
  const s = detail.session;
  const stop = useImprovementAction(s.id);
  const share = s.progress && s.progress.total > 0 ? (100 * s.progress.done) / s.progress.total : null;
  return (
    <Card withBorder padding="md">
      <Group justify="space-between" align="flex-start" wrap="nowrap">
        <Stack gap={6} style={{ flex: 1 }}>
          <Text size="sm" fw={600}>
            {doing(s)}
          </Text>
          {share !== null && s.progress && (
            <>
              <Progress value={share} animated={!s.paused_until} aria-label="Progress of this step" />
              <Text size="xs" c="dimmed">
                {s.progress.done} of {s.progress.total} (each run counts twice: its answer, and the check of it)
              </Text>
            </>
          )}
          {s.paused_until && (
            <Alert color="yellow" icon={<IconPlayerPause size={18} />} title={`Paused until ${fullDate(s.paused_until)}`}>
              {s.reason}. It continues by itself; keep the API running.
            </Alert>
          )}
          <Refused error={stop.error} title="Couldn't stop it" />
        </Stack>
        <Button variant="default" onClick={() => stop.mutate("stop")} loading={stop.isPending}>
          Stop
        </Button>
      </Group>
    </Card>
  );
}

function Decision({ detail }: { detail: Detail }) {
  const s = detail.session;
  const action = useImprovementAction(s.id);
  const delivery = useDelivery();
  const [asking, setAsking] = useState<ImprovementAction | null>(null);
  const best = bestAttempt(s);
  const canPromote = s.state === "ready" && s.result !== null && s.result.kind !== "not_better" && best !== undefined;
  const canResume = s.state === "stopped" || s.state === "failed";
  const target = delivery.data?.tools;

  const say = canPromote
    ? `Promote ${best.version} to make it the live version, or reject it to keep ${s.base_version}.`
    : s.state === "ready"
      ? `It didn't do better than ${s.base_version}, so it can't be promoted from here. Reject it to close the session.`
      : canResume
        ? "Resume to continue where it was, with the Settings page's current Claude account. Nothing that's done runs again."
        : "Don't want to go on with these? Reject the session and start again with other guidance.";

  const confirm: Partial<Record<ImprovementAction, { title: string; text: string; button: string }>> = {
    promote: {
      title: `Promote ${s.tool_id} ${best?.version}?`,
      text:
        `It becomes the live version, and ${s.base_version} is retired (you can roll back on the tool's page). ` +
        (target?.configured
          ? `First, a pull request is opened on GitHub in ${target.target} with the new version. If GitHub refuses, nothing changes.`
          : `No pull request will be opened${target?.reason ? `: ${target.reason}` : ""}.`),
      button: "Promote",
    },
    reject: { title: "Reject this session?", text: `${s.tool_id} stays at ${s.base_version}. The attempts are retired, and everything stays in the history.`, button: "Reject" },
    resume: { title: "Resume this session?", text: "It continues with the Claude account on the Settings page and uses its plan.", button: "Resume" },
  };

  return (
    <Card withBorder padding="md">
      <Group justify="space-between">
        <Text size="sm" style={{ flex: 1 }}>
          {say}
        </Text>
        <Group gap="xs">
          <Button variant="default" color="red" onClick={() => setAsking("reject")}>
            Reject
          </Button>
          {canResume && <Button onClick={() => setAsking("resume")}>Resume</Button>}
          {canPromote && <Button onClick={() => setAsking("promote")}>Promote {best.version}</Button>}
        </Group>
      </Group>
      {action.error && (
        <div style={{ marginTop: "var(--mantine-spacing-sm)" }}>
          <Refused error={action.error} title="That didn't work" />
        </div>
      )}
      <Modal opened={asking !== null} onClose={() => setAsking(null)} title={asking && confirm[asking]?.title}>
        <Stack gap="sm">
          <Text size="sm">{asking && confirm[asking]?.text}</Text>
          {asking === "promote" && <PermissionWarning toolId={s.tool_id} permissions={s.permissions} />}
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setAsking(null)}>
              Cancel
            </Button>
            <Button color={asking === "reject" ? "red" : undefined} loading={action.isPending} onClick={() => action.mutate(asking!, { onSettled: () => setAsking(null) })}>
              {asking && confirm[asking]?.button}
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Card>
  );
}

function RequestCard({ detail }: { detail: Detail }) {
  const s = detail.session;
  return (
    <Card withBorder padding="md">
      <Title order={4}>What you asked for</Title>
      <Text size="sm" mt="xs" style={{ whiteSpace: "pre-wrap" }}>
        {s.request}
      </Text>
      {s.guidance && (
        <Text size="sm" mt="xs" c="dimmed" style={{ whiteSpace: "pre-wrap" }}>
          {s.guidance}
        </Text>
      )}
      {s.approved_at && detail.tests && (detail.tests.rule_changes ?? []).length > 0 && (
        <details style={{ marginTop: "var(--mantine-spacing-xs)" }}>
          <summary>
            <Text span size="sm">
              Rules it changes
            </Text>
          </summary>
          <RuleChanges tests={detail.tests} />
        </details>
      )}
    </Card>
  );
}

function UsageRow({ detail }: { detail: Detail }) {
  const { usage, session: s } = detail;
  const [start, now] = [s.plan_usage_at_start?.five_hour, s.plan_usage?.five_hour];
  return (
    <SimpleGrid cols={{ base: 1, sm: 3 }}>
      <StatCard label="Runs of the tool" value={usage.tool_runs} detail={`on ${s.model}, plus ${plural(usage.verdicts, "check")} of an answer`} />
      <StatCard label="Cost at API prices" value={formatCost(usage.cost_usd)} detail="a gauge: a Claude plan isn't billed per run" />
      <StatCard
        label="Claude plan, 5-hour window"
        value={now === null || now === undefined ? "n/a" : percent(now)}
        detail={start !== null && start !== undefined ? `was ${percent(start)} when this started` : "reported after the first run"}
      />
    </SimpleGrid>
  );
}

/** One tool being improved from its owner's guidance (ADR-0011): approve the tests, follow it, see the result, decide. */
export function ImprovementPage() {
  const { id = "" } = useParams();
  const improvement = useImprovement(id);
  return (
    <QueryState query={improvement}>
      {(detail) => {
        const s = detail.session;
        const best = bestAttempt(s);
        const scored = detail.scores.some((v) => v.tests.length > 0);
        return (
          <>
            <PageHeader
              title={`Improving ${s.tool_id}`}
              description={
                <>
                  <Anchor component={Link} to="/experiments">
                    Experiments
                  </Anchor>{" "}
                  · from{" "}
                  <Anchor component={Link} to={`/tools/${s.tool_id}?version=${s.base_version_id}`}>
                    {s.base_version}
                  </Anchor>
                  {best?.version && (
                    <>
                      {" "}
                      to{" "}
                      <Anchor component={Link} to={`/tools/${s.tool_id}?version=${best.version_id}`}>
                        {best.version}
                      </Anchor>
                    </>
                  )}{" "}
                  · started {fullDate(s.created_at)}
                </>
              }
              actions={<StateBadge session={s} size="lg" />}
            />
            <Stack gap="lg">
              {!isClosed(s) && s.state !== "ready" && (
                <Stepper active={currentStep(detail)} size="sm" aria-label="Steps">
                  {steps.map((label) => (
                    <Stepper.Step key={label} label={label} />
                  ))}
                </Stepper>
              )}
              {(s.state === "failed" || s.state === "stopped") && (
                <Alert color={s.state === "failed" ? "red" : "yellow"} icon={<IconAlertTriangle size={18} />} title={s.state === "failed" ? "Something went wrong" : "Stopped"}>
                  {s.reason}
                </Alert>
              )}
              {s.state === "already_good" && (
                <Alert color="blue" title="There's little left to improve">
                  {s.reason}
                </Alert>
              )}
              {s.state === "promoted" && (
                <Alert color="teal" title={`${best?.version} is live`}>
                  {s.pull_request_url?.startsWith("https://") ? (
                    <>
                      Merge its <ExternalLink href={s.pull_request_url}>pull request</ExternalLink> so runs that read the tools folder get it too.
                    </>
                  ) : (
                    "Runs that get their tools from the API use it from their next run."
                  )}
                </Alert>
              )}
              {(isGoing(s) || isComparing(s)) && <ProgressCard detail={detail} />}
              {s.result && <ResultCard detail={detail} />}
              {!isGoing(s) && !isClosed(s) && !isComparing(s) && s.state !== "waiting_for_approval" && <Decision detail={detail} />}
              <RequestCard detail={detail} />
              {s.state === "waiting_for_approval" && detail.tests && (
                <>
                  <TestReview detail={detail} tests={detail.tests} />
                  <Decision detail={detail} />
                </>
              )}
              {s.attempts.length > 0 && <AttemptsCard detail={detail} />}
              {detail.groups && (scored ? <TestsCard detail={detail} /> : <ApprovedTests detail={detail} />)}
              {s.result && <VersionsCard detail={detail} />}
              {detail.usage.tool_runs > 0 && <UsageRow detail={detail} />}
            </Stack>
          </>
        );
      }}
    </QueryState>
  );
}
