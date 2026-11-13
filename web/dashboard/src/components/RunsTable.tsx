import { Anchor, Badge, Group, Stack, Table, Text, Tooltip } from "@mantine/core";
import { Link, useNavigate } from "react-router";
import type { Schemas } from "../api/client";
import { formatCost, formatDuration, shortId, shortSha } from "../lib/format";
import { commitUrl, pullRequestUrl } from "../lib/github";
import { fullDate, timeAgo } from "../lib/time";
import { ExternalLink } from "./ExternalLink";
import { RunStatusBadge } from "./StatusBadges";

function RunRow({ run }: { run: Schemas["RunSummary"] }) {
  const navigate = useNavigate();
  const to = `/runs/${run.id}`;
  const pr = pullRequestUrl(run.repo, run.pull_request);
  return (
    <Table.Tr
      style={{ cursor: "pointer" }}
      onClick={(event) => {
        // Links inside the row (the run, the PR, the commit) handle their own clicks.
        if (!(event.target as HTMLElement).closest("a")) {
          void navigate(to);
        }
      }}
    >
      <Table.Td>
        <Tooltip label={fullDate(run.started_at)}>
          <Anchor component={Link} to={to} size="sm" fw={500}>
            {timeAgo(run.started_at)}
          </Anchor>
        </Tooltip>
        <Text size="xs" c="dimmed" ff="monospace">
          {shortId(run.id)}
        </Text>
      </Table.Td>
      <Table.Td>
        <RunStatusBadge status={run.status} />
      </Table.Td>
      <Table.Td>
        <Stack gap={2}>
          <Group gap={6} wrap="nowrap">
            <Text size="sm">{run.trigger}</Text>
            {run.mode === "local" && (
              <Badge size="xs" variant="default">
                local
              </Badge>
            )}
          </Group>
          {pr && <ExternalLink href={pr} size="xs">PR #{run.pull_request}</ExternalLink>}
        </Stack>
      </Table.Td>
      <Table.Td>
        {run.commit_sha ? (
          <ExternalLink href={commitUrl(run.repo, run.commit_sha)}>
            <Text span ff="monospace" size="sm">
              {shortSha(run.commit_sha)}
            </Text>
          </ExternalLink>
        ) : (
          <Text size="sm" c="dimmed">
            —
          </Text>
        )}
      </Table.Td>
      <Table.Td>{run.duration_ms === null ? "—" : formatDuration(run.duration_ms)}</Table.Td>
      <Table.Td ta="right">{run.tool_runs}</Table.Td>
      <Table.Td ta="right">{run.findings}</Table.Td>
      <Table.Td ta="right">{run.status ? formatCost(run.cost_usd) : "—"}</Table.Td>
    </Table.Tr>
  );
}

/** Runs, newest first. Clicking a row opens the run. */
export function RunsTable({ runs }: { runs: Schemas["RunSummary"][] }) {
  return (
    <Table.ScrollContainer minWidth={760}>
      <Table verticalSpacing="xs" highlightOnHover>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Started</Table.Th>
            <Table.Th>Status</Table.Th>
            <Table.Th>Trigger</Table.Th>
            <Table.Th>Commit</Table.Th>
            <Table.Th>Duration</Table.Th>
            <Table.Th ta="right">Tools</Table.Th>
            <Table.Th ta="right">Findings</Table.Th>
            <Table.Th ta="right">Cost</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {runs.map((run) => (
            <RunRow key={run.id} run={run} />
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}
