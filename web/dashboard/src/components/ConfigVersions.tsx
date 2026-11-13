import { Badge, Card, Code, CopyButton, Grid, Group, Button, Stack, Table, Text, Tooltip } from "@mantine/core";
import { Link } from "react-router";
import type { Schemas } from "../api/client";
import { useInstanceVersion, useInstanceVersions } from "../api/queries";
import { plural } from "../lib/format";
import { fullDate, timeAgo } from "../lib/time";
import { ExternalLink } from "./ExternalLink";
import { QueryState } from "./QueryState";

const sourceLabel: Record<Schemas["InstanceVersionSource"], string> = {
  imported: "Imported from the repository",
  human: "Saved in the dashboard",
};

function VersionYaml({ instanceId, number }: { instanceId: string; number: number }) {
  const version = useInstanceVersion(instanceId, number);
  return (
    <QueryState query={version}>
      {(v) => (
        <Card withBorder padding="sm">
          <Group justify="space-between" mb="xs">
            <Stack gap={0}>
              <Text fw={600}>v{v.number}</Text>
              <Text size="xs" c="dimmed" ff="monospace">
                {v.content_hash.slice(0, 12)}
              </Text>
            </Stack>
            <Group gap="xs">
              <CopyButton value={v.yaml}>
                {({ copied, copy }) => (
                  <Button size="xs" variant="default" onClick={copy}>
                    {copied ? "Copied" : "Copy YAML"}
                  </Button>
                )}
              </CopyButton>
              <Button size="xs" component={Link} to={`/instances/${instanceId}/edit?from=${v.number}`}>
                Edit from v{v.number}
              </Button>
            </Group>
          </Group>
          <Code block style={{ maxHeight: 560, overflow: "auto" }}>
            {v.yaml}
          </Code>
        </Card>
      )}
    </QueryState>
  );
}

interface ConfigVersionsProps {
  instanceId: string;
  /** The version whose YAML is shown; null shows the latest. */
  selected: number | null;
  onSelect: (number: number) => void;
}

/** An instance's saved config versions, newest first, with the selected version's YAML. */
export function ConfigVersions({ instanceId, selected, onSelect }: ConfigVersionsProps) {
  const versions = useInstanceVersions(instanceId);
  return (
    <QueryState query={versions}>
      {(list) => {
        if (list.length === 0) {
          return (
            <Card withBorder padding="lg">
              <Text fw={600}>No saved config</Text>
              <Text size="sm" c="dimmed">
                Runs use the repository's <Code>.mcc/instances</Code> file. Import it with{" "}
                <Code>mcc instances publish</Code> to track its versions here.
              </Text>
            </Card>
          );
        }

        const shown = selected ?? list[0]!.number;
        return (
          <Grid>
            <Grid.Col span={{ base: 12, lg: 6 }}>
              <Table.ScrollContainer minWidth={480}>
                <Table verticalSpacing="xs" highlightOnHover>
                  <Table.Thead>
                    <Table.Tr>
                      <Table.Th>Version</Table.Th>
                      <Table.Th>Change</Table.Th>
                      <Table.Th>Saved</Table.Th>
                      <Table.Th ta="right">Runs</Table.Th>
                    </Table.Tr>
                  </Table.Thead>
                  <Table.Tbody>
                    {list.map((v, index) => (
                      <Table.Tr
                        key={v.number}
                        onClick={() => onSelect(v.number)}
                        style={{ cursor: "pointer" }}
                        bg={v.number === shown ? "var(--mantine-color-default-hover)" : undefined}
                        aria-selected={v.number === shown}
                      >
                        <Table.Td>
                          <Group gap={6} wrap="nowrap">
                            <Badge variant={v.number === shown ? "filled" : "default"}>v{v.number}</Badge>
                            {index === 0 && (
                              <Text size="xs" c="dimmed">
                                latest
                              </Text>
                            )}
                          </Group>
                        </Table.Td>
                        <Table.Td>
                          <Text size="sm">{v.message ?? sourceLabel[v.source]}</Text>
                          {v.message && (
                            <Text size="xs" c="dimmed">
                              {sourceLabel[v.source]}
                            </Text>
                          )}
                          {v.pull_request_url && (
                            <ExternalLink href={v.pull_request_url.startsWith("https://") ? v.pull_request_url : null} size="xs">
                              pull request
                            </ExternalLink>
                          )}
                        </Table.Td>
                        <Table.Td>
                          <Tooltip label={fullDate(v.created_at)}>
                            <Text size="sm">{timeAgo(v.created_at)}</Text>
                          </Tooltip>
                        </Table.Td>
                        <Table.Td ta="right">
                          <Tooltip label={`${plural(v.runs, "run")} used exactly this config`}>
                            <Text size="sm">{v.runs}</Text>
                          </Tooltip>
                        </Table.Td>
                      </Table.Tr>
                    ))}
                  </Table.Tbody>
                </Table>
              </Table.ScrollContainer>
            </Grid.Col>
            <Grid.Col span={{ base: 12, lg: 6 }}>
              <VersionYaml instanceId={instanceId} number={shown} />
            </Grid.Col>
          </Grid>
        );
      }}
    </QueryState>
  );
}
