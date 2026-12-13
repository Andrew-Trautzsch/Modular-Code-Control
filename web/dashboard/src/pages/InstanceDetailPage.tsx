import { Anchor, Badge, Breadcrumbs, Button, Card, Center, Code, Group, SimpleGrid, Stack, Tabs, Text, Tooltip } from "@mantine/core";
import { IconEdit, IconEye, IconPlayerPlay } from "@tabler/icons-react";
import { useState } from "react";
import { Link, useParams, useSearchParams } from "react-router";
import type { Schemas } from "../api/client";
import { useInstance, useInstanceRuns, useWatches } from "../api/queries";
import { AddWatchModal } from "../components/AddWatchModal";
import { ConfigVersions } from "../components/ConfigVersions";
import { ExternalLink } from "../components/ExternalLink";
import { PageHeader } from "../components/PageHeader";
import { QueryState } from "../components/QueryState";
import { RunPipelineModal } from "../components/RunPipelineModal";
import { RunsTable } from "../components/RunsTable";
import { StatCard } from "../components/StatCard";
import { WatchesTable } from "../components/WatchesTable";
import { formatCost, plural } from "../lib/format";
import { repoUrl } from "../lib/github";
import { timeAgo } from "../lib/time";

function Stats({ detail }: { detail: Schemas["InstanceDetail"] }) {
  const { runs, instance } = detail;
  const outcomes = [
    `${runs.succeeded} succeeded`,
    `${runs.partial} partial`,
    `${runs.failed} failed`,
    ...(runs.running > 0 ? [`${runs.running} running`] : []),
  ].join(" · ");

  return (
    <SimpleGrid cols={{ base: 2, md: 4 }} mb="lg">
      <StatCard label="Runs" value={instance.run_count} detail={outcomes} />
      <StatCard label="Findings" value={detail.findings} detail="across all runs" />
      <StatCard
        label="Total cost"
        value={formatCost(detail.cost_usd)}
        detail={detail.cost_usd === null ? "not every run reported its cost" : "across completed runs"}
      />
      <StatCard
        label="Last run"
        value={instance.last_run ? timeAgo(instance.last_run.started_at) : "never"}
        detail={instance.last_run?.trigger}
      />
    </SimpleGrid>
  );
}

function Runs({ instanceId }: { instanceId: string }) {
  const runs = useInstanceRuns(instanceId);
  return (
    <QueryState query={runs}>
      {(data) => {
        const all = data.pages.flat();
        if (all.length === 0) {
          return (
            <Card withBorder padding="lg">
              <Text fw={600}>No runs yet</Text>
              <Text size="sm" c="dimmed">
                Runs appear here once they report to the API: from the GitHub Action, or <Code>mcc run</Code> with{" "}
                <Code>MCC_API_URL</Code> set.
              </Text>
            </Card>
          );
        }

        return (
          <Stack>
            <RunsTable runs={all} />
            {runs.hasNextPage && (
              <Center>
                <Button variant="default" onClick={() => void runs.fetchNextPage()} loading={runs.isFetchingNextPage}>
                  Load older runs
                </Button>
              </Center>
            )}
          </Stack>
        );
      }}
    </QueryState>
  );
}

function Watches({ pipeline }: { pipeline: Schemas["InstanceSummary"] }) {
  const watches = useWatches(pipeline.id);
  const [adding, setAdding] = useState(false);
  return (
    <Stack>
      <QueryState query={watches}>
        {(data) => (
          <WatchesTable
            watches={data}
            showPipeline={false}
            empty={
              <>
                <Text fw={600}>Not watching any repository</Text>
                <Text size="sm" c="dimmed">
                  A watch runs this pipeline on a repository's new pull requests and pushes, while the dashboard is running.
                </Text>
              </>
            }
          />
        )}
      </QueryState>
      {pipeline.config_version ? (
        <Group>
          <Button variant="default" leftSection={<IconEye size={16} />} onClick={() => setAdding(true)}>
            Watch a repository
          </Button>
        </Group>
      ) : null}
      {adding && <AddWatchModal pipeline={pipeline} onClose={() => setAdding(false)} />}
    </Stack>
  );
}

/** One instance: totals, its runs, its watches, and its config versions. `?tab=config&version=N` opens a config version. */
export function InstanceDetailPage() {
  const { id = "" } = useParams();
  const [search, setSearch] = useSearchParams();
  const instance = useInstance(id);
  const [running, setRunning] = useState(false);
  const tab = search.get("tab") === "config" ? "config" : search.get("tab") === "watches" ? "watches" : "runs";
  const version = Number.parseInt(search.get("version") ?? "", 10);

  return (
    <QueryState query={instance}>
      {(detail) => (
        <>
          <Breadcrumbs mb="sm">
            <Anchor component={Link} to="/instances" size="sm">
              Pipelines
            </Anchor>
            <Text size="sm">{detail.instance.name}</Text>
          </Breadcrumbs>
          <PageHeader
            title={detail.instance.name}
            description={
              detail.instance.repo ? (
                <ExternalLink href={repoUrl(detail.instance.repo)}>{detail.instance.repo}</ExternalLink>
              ) : (
                "Local only (runs from a folder without a GitHub remote)"
              )
            }
            actions={
              detail.instance.config_version ? (
                <Group gap="xs">
                  <Badge variant="default" size="lg">
                    config v{detail.instance.config_version}
                  </Badge>
                  <Button variant="default" component={Link} to={`/instances/${detail.instance.id}/edit`} leftSection={<IconEdit size={16} />}>
                    Edit config
                  </Button>
                  <Button onClick={() => setRunning(true)} leftSection={<IconPlayerPlay size={16} />}>
                    Run…
                  </Button>
                </Group>
              ) : (
                <Tooltip label="Import the repository's config first (mcc instances publish), then edit it here" multiline w={260}>
                  <Badge variant="outline" color="gray" size="lg">
                    config from the repository's file
                  </Badge>
                </Tooltip>
              )
            }
          />
          <Stats detail={detail} />
          <Tabs
            value={tab}
            onChange={(value) => setSearch(value === "config" || value === "watches" ? { tab: value } : {}, { replace: true })}
            keepMounted={false}
          >
            <Tabs.List mb="md">
              <Tabs.Tab value="runs">Runs</Tabs.Tab>
              <Tabs.Tab value="watches">Watches</Tabs.Tab>
              <Tabs.Tab value="config">
                Config versions{detail.instance.config_version ? ` (${detail.instance.config_version})` : ""}
              </Tabs.Tab>
            </Tabs.List>
            <Tabs.Panel value="runs">
              <Runs instanceId={id} />
            </Tabs.Panel>
            <Tabs.Panel value="watches">
              <Watches pipeline={detail.instance} />
            </Tabs.Panel>
            <Tabs.Panel value="config">
              <ConfigVersions
                instanceId={id}
                selected={Number.isInteger(version) && version > 0 ? version : null}
                onSelect={(n) => setSearch({ tab: "config", version: String(n) }, { replace: true })}
              />
            </Tabs.Panel>
          </Tabs>
          {running && <RunPipelineModal pipeline={detail.instance} opened onClose={() => setRunning(false)} />}
          {detail.runs.running > 0 && (
            <Text size="xs" c="dimmed" mt="sm">
              {plural(detail.runs.running, "run")} in progress; this page refreshes every few seconds.
            </Text>
          )}
        </>
      )}
    </QueryState>
  );
}
