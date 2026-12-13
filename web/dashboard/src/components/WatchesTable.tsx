import { Anchor, Badge, Card, Table, Text, Tooltip } from "@mantine/core";
import type { ReactNode } from "react";
import { Link } from "react-router";
import type { Schemas } from "../api/client";
import { fullDate, timeAgo } from "../lib/time";
import { eventText, outcomes } from "../lib/watches";

/** Watching, paused, or a problem with its last check (the reason in a tooltip). */
export function WatchStateBadge({ watch }: { watch: Schemas["WatchSummary"] }) {
  if (!watch.enabled) {
    return (
      <Badge color="gray" variant="light">
        Paused
      </Badge>
    );
  }

  if (watch.last_error) {
    return (
      <Tooltip label={watch.last_error} multiline w={320}>
        <Badge color="red" variant="light">
          Problem
        </Badge>
      </Tooltip>
    );
  }

  return (
    <Badge color="teal" variant="light">
      Watching
    </Badge>
  );
}

/** Whether a watch's runs post on the pull request or only show in the dashboard. */
export function PostingBadge({ posts }: { posts: boolean }) {
  return posts ? (
    <Badge color="violet" variant="light">
      Posts on PRs
    </Badge>
  ) : (
    <Badge color="gray" variant="outline">
      Dashboard only
    </Badge>
  );
}

function LastEvent({ event }: { event: Schemas["WatchEventDto"] | null | undefined }) {
  if (!event) {
    return (
      <Text size="sm" c="dimmed">
        nothing yet
      </Text>
    );
  }

  return (
    <Text size="sm">
      #{event.number} {eventText(event.event).toLowerCase()} · {outcomes[event.outcome].label.toLowerCase()}{" "}
      <Text span size="xs" c="dimmed">
        {timeAgo(event.detected_at)}
      </Text>
    </Text>
  );
}

/** A list of watches; each row opens the watch. `showPipeline` adds the pipeline column (off on a pipeline's own page). */
export function WatchesTable({ watches, showPipeline = true, empty }: { watches: Schemas["WatchSummary"][]; showPipeline?: boolean; empty: ReactNode }) {
  if (watches.length === 0) {
    return (
      <Card withBorder padding="lg">
        {empty}
      </Card>
    );
  }

  return (
    <Table.ScrollContainer minWidth={720}>
      <Table verticalSpacing="sm" highlightOnHover>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Repository</Table.Th>
            {showPipeline && <Table.Th>Pipeline</Table.Th>}
            <Table.Th>State</Table.Th>
            <Table.Th>Results</Table.Th>
            <Table.Th>Open PRs</Table.Th>
            <Table.Th>Last check</Table.Th>
            <Table.Th>Latest</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {watches.map((w) => (
            <Table.Tr key={w.id}>
              <Table.Td>
                <Anchor component={Link} to={`/watches/${w.id}`} fw={500}>
                  {w.repo}
                </Anchor>
              </Table.Td>
              {showPipeline && (
                <Table.Td>
                  <Anchor component={Link} to={`/instances/${w.instance_id}`} size="sm">
                    {w.pipeline}
                  </Anchor>
                </Table.Td>
              )}
              <Table.Td>
                <WatchStateBadge watch={w} />
              </Table.Td>
              <Table.Td>
                <PostingBadge posts={w.post_results} />
              </Table.Td>
              <Table.Td>{w.open_pull_requests}</Table.Td>
              <Table.Td>
                {w.checked_at ? (
                  <Tooltip label={fullDate(w.checked_at)}>
                    <Text size="sm">{timeAgo(w.checked_at)}</Text>
                  </Tooltip>
                ) : (
                  <Text size="sm" c="dimmed">
                    not yet
                  </Text>
                )}
              </Table.Td>
              <Table.Td>
                <LastEvent event={w.last_event} />
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}
