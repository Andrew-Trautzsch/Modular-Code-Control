import { Anchor, Badge, Button, Card, Code, Group, Stack, Table, Text, Tooltip } from "@mantine/core";
import { IconPlus } from "@tabler/icons-react";
import { Link, useNavigate } from "react-router";
import type { Schemas } from "../api/client";
import { useInstances } from "../api/queries";
import { PageHeader } from "../components/PageHeader";
import { QueryState } from "../components/QueryState";
import { RunStatusBadge } from "../components/StatusBadges";
import { fullDate, timeAgo } from "../lib/time";

function EmptyState() {
  return (
    <Card withBorder padding="lg">
      <Stack gap="xs">
        <Text fw={600}>No pipelines yet</Text>
        <Text size="sm" c="dimmed">
          An instance shows up here after its first run reports to the API, or when its config is imported. From a
          repository with MCC set up, with <Code>MCC_API_URL</Code> set (<Code>.\dev-start.ps1</Code> does that):
        </Text>
        <Code block>{"mcc instances publish\nmcc run pr-review"}</Code>
      </Stack>
    </Card>
  );
}

function InstanceRow({ instance }: { instance: Schemas["InstanceSummary"] }) {
  const last = instance.last_run;
  const navigate = useNavigate();
  const to = `/instances/${instance.id}`;
  return (
    <Table.Tr
      style={{ cursor: "pointer" }}
      onClick={(event) => {
        if (!(event.target as HTMLElement).closest("a")) {
          void navigate(to);
        }
      }}
    >
      <Table.Td>
        <Anchor component={Link} to={to} fw={500}>
          {instance.name}
        </Anchor>
        <Text size="xs" c="dimmed">
          {instance.repo ?? "local only"}
        </Text>
      </Table.Td>
      <Table.Td>
        {last ? (
          <Group gap="xs" wrap="nowrap">
            <RunStatusBadge status={last.status} />
            <Tooltip label={fullDate(last.started_at)}>
              <Anchor component={Link} to={`/runs/${last.id}`} size="sm" c="dimmed">
                {timeAgo(last.started_at)}
              </Anchor>
            </Tooltip>
          </Group>
        ) : (
          <Text size="sm" c="dimmed">
            never run
          </Text>
        )}
      </Table.Td>
      <Table.Td>{last ? `${last.findings} finding${last.findings === 1 ? "" : "s"}` : "—"}</Table.Td>
      <Table.Td>{instance.run_count}</Table.Td>
      <Table.Td>
        {instance.config_version ? (
          <Badge variant="default">v{instance.config_version}</Badge>
        ) : (
          <Tooltip label="No version saved in the API yet; runs use the repository's file. Import it with mcc instances publish.">
            <Text size="sm" c="dimmed">
              file only
            </Text>
          </Tooltip>
        )}
      </Table.Td>
    </Table.Tr>
  );
}

export function InstancesPage() {
  const instances = useInstances();
  return (
    <>
      <PageHeader
        title="Pipelines"
        description="Pipelines that run MCC's tools, most recently active first."
        actions={
          <Button component={Link} to="/instances/new" leftSection={<IconPlus size={16} />}>
            New pipeline
          </Button>
        }
      />
      <QueryState query={instances}>
        {(list) =>
          list.length === 0 ? (
            <EmptyState />
          ) : (
            <Table.ScrollContainer minWidth={640}>
              <Table verticalSpacing="sm" highlightOnHover>
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th>Pipeline</Table.Th>
                    <Table.Th>Last run</Table.Th>
                    <Table.Th>Last run's findings</Table.Th>
                    <Table.Th>Runs</Table.Th>
                    <Table.Th>Config</Table.Th>
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>
                  {list.map((instance) => (
                    <InstanceRow key={instance.id} instance={instance} />
                  ))}
                </Table.Tbody>
              </Table>
            </Table.ScrollContainer>
          )
        }
      </QueryState>
    </>
  );
}
