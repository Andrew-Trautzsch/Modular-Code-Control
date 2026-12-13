import {
  ActionIcon,
  Alert,
  Anchor,
  Badge,
  Box,
  Breadcrumbs,
  Card,
  Code,
  CopyButton,
  Group,
  List,
  Loader,
  Paper,
  ScrollArea,
  SimpleGrid,
  Spoiler,
  Stack,
  Table,
  Text,
  Title,
  Tooltip,
} from "@mantine/core";
import { IconAlertTriangle, IconArrowDown, IconCheck, IconCopy } from "@tabler/icons-react";
import type { ReactNode } from "react";
import { Link, useLocation, useParams } from "react-router";
import type { Schemas } from "../api/client";
import { ApiRequestError, useLaunch, useRun } from "../api/queries";
import { ExternalLink } from "../components/ExternalLink";
import { FindingsList } from "../components/FindingsList";
import { QueryState } from "../components/QueryState";
import {
  ExitStatusBadge,
  outputLabel,
  RunStatusBadge,
  ShadowBadge,
  skipReasonLabel,
  VerdictBadge,
} from "../components/StatusBadges";
import { formatCost, formatDuration, formatTokens, notAvailable, plural, shortId, shortSha } from "../lib/format";
import { commitUrl, outputUrl, pullRequestUrl, repoUrl } from "../lib/github";
import { fullDate, timeAgo } from "../lib/time";

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div>
      <Text size="xs" c="dimmed" fw={600} tt="uppercase">
        {label}
      </Text>
      <Text size="sm" component="div">
        {children}
      </Text>
    </div>
  );
}

function Section({ title, count, children }: { title: string; count?: number; children: ReactNode }) {
  return (
    <Stack gap="xs" mt="xl">
      <Title order={4}>
        {title}
        {count !== undefined && (
          <Text span c="dimmed" fw={400} ml={6}>
            ({count})
          </Text>
        )}
      </Title>
      {children}
    </Stack>
  );
}

function ConfigField({ detail }: { detail: Schemas["RunDetail"] }) {
  const { run } = detail;
  if (detail.config_version) {
    return (
      <Anchor component={Link} to={`/instances/${run.instance_id}?tab=config&version=${detail.config_version}`} size="sm">
        v{detail.config_version}
      </Anchor>
    );
  }

  if (detail.instance_hash) {
    return (
      <Tooltip label="The run's config file doesn't match any saved version (it was edited locally, or never imported).">
        <Text size="sm" span>
          unsaved <Code>{detail.instance_hash.slice(0, 8)}</Code>
        </Text>
      </Tooltip>
    );
  }

  return <>{notAvailable}</>;
}

function Overview({ detail }: { detail: Schemas["RunDetail"] }) {
  const { run } = detail;
  const pr = pullRequestUrl(run.repo, run.pull_request);
  const tokens =
    detail.input_tokens === null && detail.output_tokens === null
      ? notAvailable
      : `${formatTokens(detail.input_tokens)} in / ${formatTokens(detail.output_tokens)} out`;

  return (
    <Card withBorder padding="md">
      <SimpleGrid cols={{ base: 2, sm: 3, lg: 4 }} spacing="md" verticalSpacing="md">
        <Field label="Repository">
          {run.repo ? <ExternalLink href={repoUrl(run.repo)}>{run.repo}</ExternalLink> : "local only"}
        </Field>
        <Field label="Trigger">
          {run.trigger}
          {pr && (
            <>
              {" "}
              <ExternalLink href={pr}>PR #{run.pull_request}</ExternalLink>
            </>
          )}
          {detail.watch && (
            <Text size="xs" c="dimmed">
              started by{" "}
              <Anchor component={Link} to={`/watches/${detail.watch.watch_id}`} size="xs">
                a watch
              </Anchor>
              {detail.watch.post_results ? ", which posts on the pull request" : " (dashboard only)"}
            </Text>
          )}
        </Field>
        <Field label="Commit">
          {run.commit_sha ? (
            <ExternalLink href={commitUrl(run.repo, run.commit_sha)}>
              <Text span ff="monospace" size="sm">
                {shortSha(run.commit_sha)}
              </Text>
            </ExternalLink>
          ) : (
            notAvailable
          )}
          {run.diff_base && (
            <Text span size="xs" c="dimmed">
              {" "}
              vs {run.diff_base}
            </Text>
          )}
        </Field>
        <Field label="Config">
          <ConfigField detail={detail} />
        </Field>
        <Field label="Started">
          <Tooltip label={fullDate(run.started_at)}>
            <span>{timeAgo(run.started_at)}</span>
          </Tooltip>
          {detail.actor && (
            <Text span size="xs" c="dimmed">
              {" "}
              by {detail.actor}
            </Text>
          )}
        </Field>
        <Field label="Duration">{run.status ? formatDuration(run.duration_ms) : "in progress"}</Field>
        <Field label="Agent">
          {run.adapter}
          {run.model && (
            <Text span size="xs" c="dimmed">
              {" "}
              ({run.model})
            </Text>
          )}
        </Field>
        <Field label="Mode">{run.mode}</Field>
        <Field label="Tokens">{tokens}</Field>
        <Field label="Cost">{formatCost(run.cost_usd)}</Field>
        <Field label="MCC version">{detail.mcc_version}</Field>
      </SimpleGrid>
    </Card>
  );
}

type ToolRun = Schemas["ToolRunDetail"];
type Skip = Schemas["SkipDetail"];

interface StepGroup {
  step: number;
  runs: ToolRun[];
  skips: Skip[];
}

interface CarGroup {
  name: string;
  steps: StepGroup[];
}

/**
 * The run as its train: cars in the order they ran (by their first tool), each with its steps in order. Runs from
 * before pipelines v2 have no step numbers, so their tools are one step per car.
 */
export function groupByCar(toolRuns: ToolRun[], skipped: Skip[]): CarGroup[] {
  const cars = new Map<string, Map<number, StepGroup>>();
  const stepOf = (car: string, step: number) => {
    const steps = cars.get(car) ?? new Map<number, StepGroup>();
    cars.set(car, steps);
    const group = steps.get(step) ?? { step, runs: [], skips: [] };
    steps.set(step, group);
    return group;
  };
  for (const run of toolRuns) stepOf(run.stage, run.step ?? 1).runs.push(run);
  for (const skip of skipped) stepOf(skip.stage, skip.step ?? 1).skips.push(skip);
  return [...cars].map(([name, steps]) => ({ name, steps: [...steps.values()].sort((a, b) => a.step - b.step) }));
}

const relationText: Record<NonNullable<Schemas["Relation"]>, { label: string; help: string; color: string }> = {
  independent: { label: "independent", help: "A fresh agent; nothing was passed on from the step before.", color: "gray" },
  pipe: { label: "piped", help: "A fresh agent that got the previous step's answers.", color: "blue" },
  continue: { label: "continued", help: "Continued (a copy of) the previous tool's conversation.", color: "violet" },
};

function Copy({ value, label }: { value: string; label: string }) {
  return (
    <CopyButton value={value}>
      {({ copied, copy }) => (
        <Tooltip label={copied ? "Copied" : label}>
          <ActionIcon variant="subtle" color={copied ? "teal" : "gray"} size="xs" onClick={copy} aria-label={label}>
            {copied ? <IconCheck size={12} /> : <IconCopy size={12} />}
          </ActionIcon>
        </Tooltip>
      )}
    </CopyButton>
  );
}

function FileChanges({ files }: { files: Schemas["FileChange"][] }) {
  return (
    <List size="xs" spacing={2} listStyleType="none">
      {files.map((f) => (
        <List.Item key={f.path}>
          <Text span size="xs" c="dimmed" w={60} display="inline-block">
            {f.status}
          </Text>
          <Text span size="xs" ff="monospace">
            {f.path}
          </Text>
          {f.added !== null && (
            <Text span size="xs" ml={6}>
              <Text span c="teal" size="xs">
                +{f.added}
              </Text>{" "}
              <Text span c="red" size="xs">
                −{f.removed}
              </Text>
            </Text>
          )}
        </List.Item>
      ))}
    </List>
  );
}

function ToolRunCard({ run, dashboard }: { run: ToolRun; dashboard: boolean }) {
  const relation = run.relation ? relationText[run.relation] : null;
  const notable = (run.abilities ?? []).filter((a) => a !== "read");
  return (
    <Card withBorder padding="sm" miw={300} style={{ flex: "1 1 300px", maxWidth: 560 }} data-testid={`tool-run-${run.tool_id}`}>
      <Stack gap={6}>
        <Group justify="space-between" wrap="nowrap" align="flex-start">
          <div>
            <Group gap={6}>
              <Text fw={600} size="sm">
                {run.tool_id}
              </Text>
              {run.is_shadow && <ShadowBadge />}
            </Group>
            <Tooltip label={`content hash ${run.content_hash}`}>
              <Text size="xs" c="dimmed">
                {run.version}
              </Text>
            </Tooltip>
          </div>
          <Group gap={4}>
            <ExitStatusBadge status={run.exit_status} />
            {run.valid_output ? (
              <Badge color="teal" variant="light">
                valid
              </Badge>
            ) : (
              <Badge color="red" variant="light">
                invalid
              </Badge>
            )}
            <VerdictBadge verdict={run.verdict} />
          </Group>
        </Group>

        <Group gap={4}>
          {relation && (
            <Tooltip label={relation.help} multiline w={240}>
              <Badge size="sm" variant="light" color={relation.color} tt="none">
                {relation.label}
              </Badge>
            </Tooltip>
          )}
          {run.output_format && (
            <Badge size="sm" variant="outline" color="gray" tt="none">
              {run.output_format}
            </Badge>
          )}
          {notable.map((a) => (
            <Badge key={a} size="sm" variant="light" color="orange" tt="none">
              {a}
            </Badge>
          ))}
        </Group>

        <Text size="xs" c="dimmed">
          {[run.model ?? "model n/a", formatDuration(run.duration_ms), formatCost(run.cost_usd),
            run.input_tokens === null && run.output_tokens === null ? null : `${formatTokens(run.input_tokens)} / ${formatTokens(run.output_tokens)} tokens`,
            run.finding_count > 0 ? plural(run.finding_count, "finding") : null]
            .filter(Boolean)
            .join(" · ")}
        </Text>

        {run.session_id && (
          <Group gap={4} wrap="nowrap">
            <Text size="xs" c="dimmed">
              session
            </Text>
            <Tooltip
              multiline
              w={300}
              label={
                dashboard
                  ? "Kept in MCC's own Claude Code folder. The run's temporary folder is gone, so it can't be reopened with claude --resume."
                  : "Open it with claude --resume <id>, from the folder the run used."
              }
            >
              <Text size="xs" ff="monospace" truncate>
                {run.session_id}
              </Text>
            </Tooltip>
            <Copy value={dashboard ? run.session_id : `claude --resume ${run.session_id}`} label={dashboard ? "Copy the session id" : "Copy the resume command"} />
          </Group>
        )}

        {run.validation_errors.length > 0 && (
          <List size="xs" c="red">
            {run.validation_errors.map((e) => (
              <List.Item key={e}>{e}</List.Item>
            ))}
          </List>
        )}

        {run.denied_tools && run.denied_tools.length > 0 && (
          <Text size="xs" c="yellow.8">
            Tried tools its abilities don't allow: {run.denied_tools.join(", ")}
          </Text>
        )}

        {run.output && (run.output_format === "text" || run.output_format === "json") && (
          <Paper withBorder p="xs" bg="var(--mantine-color-default-hover)">
            <Spoiler maxHeight={140} showLabel="Show all" hideLabel="Show less">
              <Text size="sm" style={{ whiteSpace: "pre-wrap", wordBreak: "break-word" }} ff={run.output_format === "json" ? "monospace" : undefined}>
                {run.output}
              </Text>
            </Spoiler>
          </Paper>
        )}

        {run.changed_files && run.changed_files.length > 0 && (
          <div>
            <Text size="xs" fw={600}>
              {run.changes_shared ? "Files its step changed (shared with the other tools in the step)" : "Files it changed"}
            </Text>
            <FileChanges files={run.changed_files} />
          </div>
        )}
      </Stack>
    </Card>
  );
}

function SkipCard({ skip }: { skip: Skip }) {
  return (
    <Card withBorder padding="sm" miw={240} style={{ flex: "1 1 240px", maxWidth: 420, borderStyle: "dashed" }}>
      <Text fw={600} size="sm" c="dimmed">
        {skip.tool_id}{" "}
        <Text span size="xs">
          {skip.version} · skipped
        </Text>
      </Text>
      <Text size="sm">{skipReasonLabel[skip.reason]}</Text>
      {skip.detail && (
        <Text size="xs" c="dimmed">
          {skip.detail}
        </Text>
      )}
    </Card>
  );
}

/** Every car with its steps; each step's tools side by side, as they ran. */
function Train({ detail }: { detail: Schemas["RunDetail"] }) {
  const cars = groupByCar(detail.tool_runs, detail.skipped);
  if (cars.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        No tools ran.
      </Text>
    );
  }

  const dashboard = ranInTheApi(detail);
  return (
    <Stack gap="md">
      {cars.map((car) => (
        <Paper key={car.name} withBorder p="sm" role="group" aria-label={`Car ${car.name}`}>
          <Text fw={600} mb="xs">
            {car.name}
          </Text>
          <Stack gap={4}>
            {car.steps.map((step, i) => (
              <Stack key={step.step} gap={4}>
                {i > 0 && <IconArrowDown size={16} color="var(--mantine-color-dimmed)" aria-hidden style={{ alignSelf: "center" }} />}
                <Box role="group" aria-label={`${car.name} step ${step.step}`}>
                  <Text size="xs" c="dimmed" fw={600} mb={4}>
                    Step {step.step}
                    {step.runs.length + step.skips.length > 1 ? ` · ${step.runs.length + step.skips.length} tools at once` : ""}
                  </Text>
                  <Group gap="sm" align="stretch">
                    {step.runs.map((run) => (
                      <ToolRunCard key={run.id} run={run} dashboard={dashboard} />
                    ))}
                    {step.skips.map((skip) => (
                      <SkipCard key={`${skip.tool_id}:${skip.reason}`} skip={skip} />
                    ))}
                  </Group>
                </Box>
              </Stack>
            ))}
          </Stack>
        </Paper>
      ))}
    </Stack>
  );
}

/** A unified diff with added lines in green, removed in red, and hunk headers in blue. Shown as text, never as markup. */
function DiffView({ diff }: { diff: string }) {
  const lines = diff.replace(/\n$/, "").split("\n");
  const color = (line: string) =>
    line.startsWith("+++") || line.startsWith("---") || line.startsWith("diff ") || line.startsWith("index ")
      ? { c: "dimmed", fw: 600 }
      : line.startsWith("+")
        ? { bg: "var(--mantine-color-teal-light)" }
        : line.startsWith("-")
          ? { bg: "var(--mantine-color-red-light)" }
          : line.startsWith("@@")
            ? { c: "blue" }
            : {};
  return (
    <ScrollArea.Autosize mah={520} type="auto">
      <Box component="pre" m={0} fz="xs" ff="monospace" aria-label="The run's diff">
        {lines.map((line, i) => (
          <Box key={i} px={6} {...color(line)}>
            {line || " "}
          </Box>
        ))}
      </Box>
    </ScrollArea.Autosize>
  );
}

/** Runs from the Run button or a watch: they ran in the API, in a temporary checkout that's deleted now. */
function ranInTheApi(detail: Schemas["RunDetail"]): boolean {
  return detail.run.trigger === "dashboard" || !!detail.watch;
}

function Changes({ detail, changes }: { detail: Schemas["RunDetail"]; changes: Schemas["RunChangesDetail"] }) {
  const id = detail.run.id;
  const command = changes.workspace === "isolated" ? `mcc apply ${id}` : `mcc undo ${id}`;
  return (
    <Stack gap="sm">
      {ranInTheApi(detail) ? (
        <Text size="sm" c="dimmed">
          The run worked in a temporary checkout, which is deleted now; its changes are kept here.
        </Text>
      ) : (
        <Group gap={6}>
          <Text size="sm" c="dimmed">
            {changes.workspace === "isolated"
              ? "The run worked in a temporary copy, so your files are unchanged. Apply these changes in the repository with"
              : "These changes are in the folder the run used. Undo them there with"}
          </Text>
          <Code>{command}</Code>
          <Copy value={command} label="Copy the command" />
        </Group>
      )}
      {changes.files.length === 0 ? (
        <Text size="sm" c="dimmed">
          No files changed.
        </Text>
      ) : (
        <>
          <FileChanges files={changes.files} />
          {changes.diff && (
            <Card withBorder padding={0}>
              <DiffView diff={changes.diff} />
            </Card>
          )}
          {changes.diff_truncated && (
            <Text size="xs" c="dimmed">
              The diff is cut off at 100,000 characters.
            </Text>
          )}
        </>
      )}
    </Stack>
  );
}

function Outputs({ detail }: { detail: Schemas["RunDetail"] }) {
  const { run, outputs } = detail;
  if (outputs.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        {run.mode === "local"
          ? "Nothing was posted: local runs only preview what they would post."
          : "Nothing was posted."}
      </Text>
    );
  }

  return (
    <Table.ScrollContainer minWidth={560}>
      <Table verticalSpacing="xs">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Output</Table.Th>
            <Table.Th>Where</Table.Th>
            <Table.Th ta="right">Findings</Table.Th>
            <Table.Th>When</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {outputs.map((o) => (
            <Table.Tr key={o.id}>
              <Table.Td>{outputLabel[o.output_type]}</Table.Td>
              <Table.Td>
                <ExternalLink href={outputUrl(o, run.repo, run.pull_request)}>
                  <Text span size="sm" ff="monospace">
                    {o.target}
                  </Text>
                </ExternalLink>
              </Table.Td>
              <Table.Td ta="right">{o.finding_ids.length}</Table.Td>
              <Table.Td>
                <Tooltip label={fullDate(o.executed_at)}>
                  <Text size="sm">{timeAgo(o.executed_at)}</Text>
                </Tooltip>
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

const launchText: Record<Schemas["LaunchState"], string> = {
  queued: "Queued: runs from the dashboard and watches go one at a time, and another one is running.",
  preparing: "Getting ready: checking out the repository.",
  running: "Running; the first results appear here in a moment.",
  finished: "Finished; loading the results.",
  failed: "It couldn't start.",
  superseded: "It never ran: a newer push to the pull request replaced it before it started.",
};

/** A run started from the dashboard that the API hasn't recorded yet: where it is. */
function Starting({ id, launch }: { id: string; launch: Schemas["LaunchStatus"] | undefined }) {
  return (
    <>
      <Breadcrumbs mb="sm">
        <Anchor component={Link} to="/instances" size="sm">
          Pipelines
        </Anchor>
        <Text size="sm">Run {shortId(id)}</Text>
      </Breadcrumbs>
      <Title order={2} mb="lg">
        Run {shortId(id)}
      </Title>
      {launch?.state === "failed" ? (
        <Alert color="red" icon={<IconAlertTriangle />} title="The run couldn't start">
          {launch.error}
        </Alert>
      ) : launch?.state === "superseded" ? (
        <Alert color="gray" title="This run never ran">
          {`${launch.pipeline}${launch.target ? ` on ${launch.target}` : ""}. ${launchText.superseded}`}
        </Alert>
      ) : (
        <Group gap="sm">
          <Loader size="sm" />
          <Text size="sm">
            {launch ? `${launch.pipeline}${launch.target ? ` on ${launch.target}` : ""}. ${launchText[launch.state]}` : "Starting…"}
          </Text>
        </Group>
      )}
    </>
  );
}

/** One run: what it worked on, its train of tools with their answers, what it changed, its findings, and what it posted. */
export function RunDetailPage() {
  const { id = "" } = useParams();
  const location = useLocation();
  const launch = useLaunch(id);
  const justStarted = (location.state as { started?: boolean } | null)?.started === true;
  const run = useRun(id, justStarted || launch.isSuccess);

  const notYet = run.error instanceof ApiRequestError && run.error.status === 404;
  if (notYet && (justStarted || launch.data)) {
    return <Starting id={id} launch={launch.data} />;
  }

  return (
    <QueryState query={run}>
      {(detail) => {
        const posted = new Set(detail.outputs.flatMap((o) => o.finding_ids));
        const running = !detail.run.status;
        return (
          <>
            <Breadcrumbs mb="sm">
              <Anchor component={Link} to="/instances" size="sm">
                Pipelines
              </Anchor>
              <Anchor component={Link} to={`/instances/${detail.run.instance_id}`} size="sm">
                {detail.run.instance}
              </Anchor>
              <Text size="sm">Run {shortId(detail.run.id)}</Text>
            </Breadcrumbs>
            <Group gap="sm" mb="lg">
              <Title order={2}>Run {shortId(detail.run.id)}</Title>
              <RunStatusBadge status={detail.run.status} />
              {running && (
                <Text size="xs" c="dimmed">
                  in progress; refreshing every few seconds
                </Text>
              )}
            </Group>

            {detail.error && (
              <Alert color="red" icon={<IconAlertTriangle />} title="The run failed" mb="md">
                <Text size="sm" style={{ whiteSpace: "pre-wrap" }}>
                  {detail.error}
                </Text>
              </Alert>
            )}

            {detail.task && (
              <Card withBorder padding="md" mb="md">
                <Text size="xs" c="dimmed" fw={600} tt="uppercase">
                  Task
                </Text>
                <Text size="sm" style={{ whiteSpace: "pre-wrap" }}>
                  {detail.task}
                </Text>
              </Card>
            )}

            <Overview detail={detail} />

            <Section title="Tools" count={detail.tool_runs.length}>
              <Train detail={detail} />
            </Section>

            {detail.changes && (
              <Section title="Changes" count={detail.changes.files.length}>
                <Changes detail={detail} changes={detail.changes} />
              </Section>
            )}

            <Section title="Findings" count={detail.findings.length}>
              <FindingsList findings={detail.findings} posted={posted} compared={!!detail.run.diff_base} />
            </Section>

            <Section title="Posted" count={detail.outputs.length}>
              <Outputs detail={detail} />
              {detail.outputs.length > 0 && (
                <Text size="xs" c="dimmed">
                  {plural(posted.size, "finding")} posted to GitHub.
                </Text>
              )}
            </Section>
          </>
        );
      }}
    </QueryState>
  );
}
