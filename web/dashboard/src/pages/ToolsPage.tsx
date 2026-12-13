import { Anchor, Button, Card, Code, Group, Stack, Table, Text } from "@mantine/core";
import { IconPlus } from "@tabler/icons-react";
import { Link, useNavigate } from "react-router";
import type { Schemas } from "../api/client";
import { useTools } from "../api/queries";
import { PageHeader } from "../components/PageHeader";
import { QueryState } from "../components/QueryState";
import { VersionStatusBadge } from "../components/StatusBadges";

function EmptyState() {
  return (
    <Card withBorder padding="lg">
      <Stack gap="xs">
        <Text fw={600}>No tools yet</Text>
        <Text size="sm" c="dimmed">
          Tools appear once they're published, or once a run that used them reports to the API. To publish the tool
          folders from the MCC repository:
        </Text>
        <Code block>mcc tools publish</Code>
      </Stack>
    </Card>
  );
}

function ToolRow({ tool }: { tool: Schemas["ToolSummary"] }) {
  const live = tool.versions.find((v) => v.status === "live");
  const candidates = tool.versions.filter((v) => v.status === "candidate").length;
  const navigate = useNavigate();
  const to = `/tools/${tool.id}`;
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
          {tool.id}
        </Anchor>
      </Table.Td>
      <Table.Td>
        {live ? (
          <Group gap="xs" wrap="nowrap">
            <Text size="sm">{live.version}</Text>
            <VersionStatusBadge status="live" />
          </Group>
        ) : (
          <Text size="sm" c="dimmed">
            not published
          </Text>
        )}
      </Table.Td>
      <Table.Td>{candidates > 0 ? <VersionStatusBadge status="candidate" /> : "—"}</Table.Td>
      <Table.Td>{tool.versions.length}</Table.Td>
    </Table.Tr>
  );
}

export function ToolsPage() {
  const tools = useTools();
  return (
    <>
      <PageHeader
        title="Tools"
        description="Versioned agent tasks: what an agent does, what it can do, what it gets, and what it returns. Runs get each tool's live version."
        actions={
          <Button component={Link} to="/tools/new" leftSection={<IconPlus size={16} />}>
            New tool
          </Button>
        }
      />
      <QueryState query={tools}>
        {(list) =>
          list.length === 0 ? (
            <EmptyState />
          ) : (
            <Table.ScrollContainer minWidth={520}>
              <Table verticalSpacing="sm" highlightOnHover>
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th>Tool</Table.Th>
                    <Table.Th>Live version</Table.Th>
                    <Table.Th>Candidates</Table.Th>
                    <Table.Th>Versions</Table.Th>
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>
                  {list.map((tool) => (
                    <ToolRow key={tool.id} tool={tool} />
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
