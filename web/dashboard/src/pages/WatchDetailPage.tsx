import { Alert, Anchor, Badge, Breadcrumbs, Button, Card, Code, Group, Modal, Stack, Switch, Table, Text, Title, Tooltip } from "@mantine/core";
import { IconAlertTriangle, IconPlayerPause, IconPlayerPlay, IconRefresh, IconTrash } from "@tabler/icons-react";
import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import type { Schemas } from "../api/client";
import { useCheckWatch, useDeleteWatch, useUpdateWatch, useWatch } from "../api/queries";
import { ExternalLink } from "../components/ExternalLink";
import { QueryState } from "../components/QueryState";
import { RunStatusBadge } from "../components/StatusBadges";
import { PostingBadge, WatchStateBadge } from "../components/WatchesTable";
import { shortId } from "../lib/format";
import { pullRequestUrl, repoUrl } from "../lib/github";
import { fullDate, timeAgo } from "../lib/time";
import { eventText, outcomes, triggersText } from "../lib/watches";

function When({ iso }: { iso: string }) {
  return (
    <Tooltip label={fullDate(iso)}>
      <Text size="sm">{timeAgo(iso)}</Text>
    </Tooltip>
  );
}

function RunCell({ event }: { event: Schemas["WatchEventDto"] }) {
  if (!event.run_id) {
    return null;
  }

  return (
    <Group gap="xs" wrap="nowrap">
      <Anchor component={Link} to={`/runs/${event.run_id}`} size="sm">
        Run {shortId(event.run_id)}
      </Anchor>
      {event.run_status ? (
        <RunStatusBadge status={event.run_status} />
      ) : (
        <Badge color="blue" variant="light">
          Queued or running
        </Badge>
      )}
    </Group>
  );
}

function Events({ detail }: { detail: Schemas["WatchDetail"] }) {
  const { watch, events, pull_requests } = detail;
  if (events.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        Nothing has happened since the watch started. New pull requests and new pushes show up here within a minute or so.
      </Text>
    );
  }

  const titles = new Map(pull_requests.map((p) => [p.number, p.title]));
  return (
    <Table.ScrollContainer minWidth={720}>
      <Table verticalSpacing="sm" aria-label="Events">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>When</Table.Th>
            <Table.Th>Pull request</Table.Th>
            <Table.Th>What happened</Table.Th>
            <Table.Th>What the watch did</Table.Th>
            <Table.Th>Run</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {events.map((e) => (
            <Table.Tr key={e.id}>
              <Table.Td>
                <When iso={e.detected_at} />
              </Table.Td>
              <Table.Td>
                <ExternalLink href={pullRequestUrl(watch.repo, e.number)}>#{e.number}</ExternalLink>{" "}
                <Text span size="sm" c="dimmed">
                  {titles.get(e.number)}
                </Text>
              </Table.Td>
              <Table.Td>
                <Text size="sm">{eventText(e.event)}</Text>
                <Text size="xs" c="dimmed" ff="monospace">
                  {e.head_sha.slice(0, 7)}
                </Text>
              </Table.Td>
              <Table.Td>
                <Badge color={outcomes[e.outcome].color} variant="light">
                  {outcomes[e.outcome].label}
                </Badge>
                {e.detail && (
                  <Text size="xs" c="dimmed" mt={2}>
                    {e.detail}
                  </Text>
                )}
              </Table.Td>
              <Table.Td>
                <RunCell event={e} />
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

function PullRequests({ detail }: { detail: Schemas["WatchDetail"] }) {
  if (detail.pull_requests.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        No open pull requests at the last check.
      </Text>
    );
  }

  return (
    <Table.ScrollContainer minWidth={600}>
      <Table verticalSpacing="xs" aria-label="Pull requests">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Pull request</Table.Th>
            <Table.Th>Author</Table.Th>
            <Table.Th>State</Table.Th>
            <Table.Th>Head</Table.Th>
            <Table.Th>Last seen</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {detail.pull_requests.map((p) => (
            <Table.Tr key={p.number}>
              <Table.Td>
                <ExternalLink href={pullRequestUrl(detail.watch.repo, p.number)}>#{p.number}</ExternalLink> {p.title}
              </Table.Td>
              <Table.Td>{p.author ?? "n/a"}</Table.Td>
              <Table.Td>
                <Badge color={!p.open ? "gray" : p.draft ? "yellow" : "teal"} variant="light">
                  {!p.open ? "Closed" : p.draft ? "Draft" : "Open"}
                </Badge>
              </Table.Td>
              <Table.Td>
                <Text size="sm" ff="monospace">
                  {p.head_sha.slice(0, 7)}
                </Text>
              </Table.Td>
              <Table.Td>
                <When iso={p.last_seen_at} />
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

/** Turning posting on asks first: from then on, runs comment on real pull requests as the signed-in account. */
function Posting({ watch }: { watch: Schemas["WatchSummary"] }) {
  const update = useUpdateWatch(watch.id);
  const [confirming, setConfirming] = useState(false);
  const turnOn = () => update.mutate({ post_results: true }, { onSuccess: () => setConfirming(false) });

  return (
    <>
      <Switch
        label="Post results on pull requests"
        description={
          watch.post_results
            ? "Runs post the pipeline's comments and statuses on the pull request, from your GitHub account."
            : "Off: results only show here in the dashboard."
        }
        checked={watch.post_results}
        disabled={update.isPending}
        onChange={(e) => (e.currentTarget.checked ? setConfirming(true) : update.mutate({ post_results: false }))}
      />
      {update.error && !confirming && (
        <Alert color="red" icon={<IconAlertTriangle />} mt="xs">
          {update.error.message}
        </Alert>
      )}
      <Modal opened={confirming} onClose={() => setConfirming(false)} title="Post results on pull requests?">
        <Stack>
          <Text size="sm">
            From the next run on, runs started by this watch post {watch.pipeline}'s comments and statuses on {watch.repo}'s pull requests, from your
            GitHub account. Anyone who can see those pull requests sees them. A finding already posted isn't posted again.
          </Text>
          {update.error && (
            <Alert color="red" icon={<IconAlertTriangle />}>
              {update.error.message}
            </Alert>
          )}
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setConfirming(false)}>
              Cancel
            </Button>
            <Button onClick={turnOn} loading={update.isPending}>
              Turn on posting
            </Button>
          </Group>
        </Stack>
      </Modal>
    </>
  );
}

function Actions({ watch }: { watch: Schemas["WatchSummary"] }) {
  const navigate = useNavigate();
  const check = useCheckWatch(watch.id);
  const update = useUpdateWatch(watch.id);
  const remove = useDeleteWatch(watch.id);
  const [deleting, setDeleting] = useState(false);

  return (
    <Group gap="xs">
      <Button variant="default" leftSection={<IconRefresh size={16} />} onClick={() => check.mutate()} loading={check.isPending} disabled={!watch.enabled}>
        Check now
      </Button>
      <Button
        variant="default"
        leftSection={watch.enabled ? <IconPlayerPause size={16} /> : <IconPlayerPlay size={16} />}
        onClick={() => update.mutate({ enabled: !watch.enabled })}
        loading={update.isPending}
      >
        {watch.enabled ? "Pause" : "Resume"}
      </Button>
      <Button variant="default" color="red" leftSection={<IconTrash size={16} />} onClick={() => setDeleting(true)}>
        Stop watching
      </Button>
      <Modal opened={deleting} onClose={() => setDeleting(false)} title="Stop watching?">
        <Stack>
          <Text size="sm">
            {watch.pipeline} stops watching {watch.repo}. Its history here is deleted; the runs it started stay.
          </Text>
          {remove.error && (
            <Alert color="red" icon={<IconAlertTriangle />}>
              {remove.error.message}
            </Alert>
          )}
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setDeleting(false)}>
              Cancel
            </Button>
            <Button color="red" loading={remove.isPending} onClick={() => remove.mutate(undefined, { onSuccess: () => void navigate("/watches") })}>
              Stop watching
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Group>
  );
}

/** One watch: its state and settings, what happened to the repository's pull requests, and the runs that started. */
export function WatchDetailPage() {
  const { id = "" } = useParams();
  const watch = useWatch(id);

  return (
    <QueryState query={watch}>
      {(detail) => {
        const w = detail.watch;
        return (
          <>
            <Breadcrumbs mb="sm">
              <Anchor component={Link} to="/watches" size="sm">
                Watches
              </Anchor>
              <Text size="sm">{w.repo}</Text>
            </Breadcrumbs>
            <Group justify="space-between" align="flex-start" mb="lg">
              <Stack gap={4}>
                <Title order={2}>{w.repo}</Title>
                <Text size="sm" c="dimmed">
                  Watched by{" "}
                  <Anchor component={Link} to={`/instances/${w.instance_id}`} size="sm">
                    {w.pipeline}
                  </Anchor>{" "}
                  · <ExternalLink href={repoUrl(w.repo)}>on GitHub</ExternalLink>
                </Text>
              </Stack>
              <Actions watch={w} />
            </Group>

            {w.last_error && (
              <Alert color="red" icon={<IconAlertTriangle />} title="The last check didn't work" mb="md">
                {w.last_error}
              </Alert>
            )}

            <Card withBorder padding="md" mb="lg">
              <Stack gap="sm">
                <Group gap="xs">
                  <WatchStateBadge watch={w} />
                  <PostingBadge posts={w.post_results} />
                  <Text size="sm" c="dimmed">
                    {w.checked_at ? `checked ${timeAgo(w.checked_at)}` : "not checked yet"} · {w.open_pull_requests} open pull request
                    {w.open_pull_requests === 1 ? "" : "s"}
                  </Text>
                </Group>
                <Text size="sm">
                  Runs on: {triggersText(w.triggers)}{" "}
                  <Text span size="xs" c="dimmed">
                    (the pipeline's <Code>triggers.repo.pull_request</Code>)
                  </Text>
                </Text>
                <Posting watch={w} />
              </Stack>
            </Card>

            <Title order={4} mb="sm">
              Events
            </Title>
            <Events detail={detail} />

            <Title order={4} mt="xl" mb="sm">
              Pull requests
            </Title>
            <PullRequests detail={detail} />
          </>
        );
      }}
    </QueryState>
  );
}
