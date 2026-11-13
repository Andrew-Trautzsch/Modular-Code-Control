import { Alert, Anchor, Badge, Breadcrumbs, Card, Code, Group, List, SimpleGrid, Stack, Table, Text, Title, Tooltip } from "@mantine/core";
import { IconAlertTriangle } from "@tabler/icons-react";
import type { ReactNode } from "react";
import { Link, useParams } from "react-router";
import type { Schemas } from "../api/client";
import { useRun } from "../api/queries";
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

function ToolRuns({ toolRuns }: { toolRuns: Schemas["ToolRunDetail"][] }) {
  if (toolRuns.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        No tools ran.
      </Text>
    );
  }

  return (
    <Table.ScrollContainer minWidth={820}>
      <Table verticalSpacing="xs">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Tool</Table.Th>
            <Table.Th>Stage</Table.Th>
            <Table.Th>Agent</Table.Th>
            <Table.Th>Output</Table.Th>
            <Table.Th ta="right">Findings</Table.Th>
            <Table.Th ta="right">Duration</Table.Th>
            <Table.Th ta="right">Tokens</Table.Th>
            <Table.Th ta="right">Cost</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {toolRuns.map((t) => (
            <Table.Tr key={t.id}>
              <Table.Td>
                <Group gap={6} wrap="nowrap">
                  <Text size="sm" fw={500}>
                    {t.tool_id}
                  </Text>
                  {t.is_shadow && <ShadowBadge />}
                </Group>
                <Tooltip label={`content hash ${t.content_hash}`}>
                  <Text size="xs" c="dimmed">
                    {t.version}
                  </Text>
                </Tooltip>
              </Table.Td>
              <Table.Td>{t.stage}</Table.Td>
              <Table.Td>
                <ExitStatusBadge status={t.exit_status} />
                {t.model && (
                  <Text size="xs" c="dimmed">
                    {t.model}
                  </Text>
                )}
              </Table.Td>
              <Table.Td>
                <Group gap={6}>
                  {t.valid_output ? (
                    <Badge color="teal" variant="light">
                      valid
                    </Badge>
                  ) : (
                    <Badge color="red" variant="light">
                      invalid
                    </Badge>
                  )}
                  <VerdictBadge verdict={t.verdict} />
                </Group>
                {t.validation_errors.length > 0 && (
                  <List size="xs" mt={4} c="red">
                    {t.validation_errors.map((e) => (
                      <List.Item key={e}>{e}</List.Item>
                    ))}
                  </List>
                )}
              </Table.Td>
              <Table.Td ta="right">{t.finding_count}</Table.Td>
              <Table.Td ta="right">{formatDuration(t.duration_ms)}</Table.Td>
              <Table.Td ta="right">
                {t.input_tokens === null && t.output_tokens === null
                  ? notAvailable
                  : `${formatTokens(t.input_tokens)} / ${formatTokens(t.output_tokens)}`}
              </Table.Td>
              <Table.Td ta="right">{formatCost(t.cost_usd)}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

function Skipped({ skipped }: { skipped: Schemas["SkipDetail"][] }) {
  return (
    <Table.ScrollContainer minWidth={560}>
      <Table verticalSpacing="xs">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Tool</Table.Th>
            <Table.Th>Stage</Table.Th>
            <Table.Th>Why it was skipped</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {skipped.map((s) => (
            <Table.Tr key={`${s.stage}:${s.tool_id}`}>
              <Table.Td>
                <Text size="sm" fw={500}>
                  {s.tool_id}
                </Text>
                <Text size="xs" c="dimmed">
                  {s.version}
                </Text>
              </Table.Td>
              <Table.Td>{s.stage}</Table.Td>
              <Table.Td>
                <Text size="sm">{skipReasonLabel[s.reason]}</Text>
                {s.detail && (
                  <Text size="xs" c="dimmed">
                    {s.detail}
                  </Text>
                )}
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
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

/** One run: what it reviewed, each tool's result, skipped tools, findings, and what it posted. */
export function RunDetailPage() {
  const { id = "" } = useParams();
  const run = useRun(id);

  return (
    <QueryState query={run}>
      {(detail) => {
        const posted = new Set(detail.outputs.flatMap((o) => o.finding_ids));
        const running = !detail.run.status;
        return (
          <>
            <Breadcrumbs mb="sm">
              <Anchor component={Link} to="/instances" size="sm">
                Instances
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

            <Overview detail={detail} />

            <Section title="Tool runs" count={detail.tool_runs.length}>
              <ToolRuns toolRuns={detail.tool_runs} />
            </Section>

            {detail.skipped.length > 0 && (
              <Section title="Skipped tools" count={detail.skipped.length}>
                <Skipped skipped={detail.skipped} />
              </Section>
            )}

            <Section title="Findings" count={detail.findings.length}>
              <FindingsList findings={detail.findings} posted={posted} />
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
