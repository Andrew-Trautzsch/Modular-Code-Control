import { Accordion, Badge, Card, Chip, Code, Group, Select, Stack, Switch, Text } from "@mantine/core";
import { useMemo, useState } from "react";
import type { Schemas } from "../api/client";
import { plural } from "../lib/format";
import { SeverityBadge, severities, ShadowBadge } from "./StatusBadges";

type Finding = Schemas["FindingDetail"];

const rank = (f: Finding) => severities.indexOf(f.severity);

/** Most severe first, then by file and line. */
export function sortFindings(findings: Finding[]): Finding[] {
  return [...findings].sort(
    (a, b) => rank(a) - rank(b) || a.file.localeCompare(b.file) || a.line_start - b.line_start,
  );
}

function location(f: Finding): string {
  return f.line_end > f.line_start ? `${f.file}:${f.line_start}-${f.line_end}` : `${f.file}:${f.line_start}`;
}

// Finding text comes from an agent reading untrusted code, so it is shown as plain text only (never as HTML or markdown).
function FindingItem({ finding, posted, compared }: { finding: Finding; posted: boolean; compared: boolean }) {
  return (
    <Accordion.Item value={finding.id}>
      <Accordion.Control>
        <Group gap="sm" wrap="nowrap" align="flex-start">
          <SeverityBadge severity={finding.severity} />
          <Stack gap={2} style={{ minWidth: 0 }}>
            <Group gap={6}>
              <Text fw={500} size="sm">
                {finding.title}
              </Text>
              {posted && (
                <Badge size="xs" color="teal" variant="light">
                  posted
                </Badge>
              )}
              {compared && !finding.in_diff && (
                <Badge size="xs" color="gray" variant="outline">
                  outside the diff
                </Badge>
              )}
              {finding.is_shadow && <ShadowBadge />}
            </Group>
            <Text size="xs" c="dimmed" ff="monospace" style={{ wordBreak: "break-all" }}>
              {location(finding)}
            </Text>
          </Stack>
        </Group>
      </Accordion.Control>
      <Accordion.Panel>
        <Stack gap="sm">
          <Text size="sm" style={{ whiteSpace: "pre-wrap" }}>
            {finding.message}
          </Text>
          {finding.suggested_fix && (
            <div>
              <Text size="xs" c="dimmed" fw={600} mb={4}>
                Suggested fix
              </Text>
              <Code block>{finding.suggested_fix}</Code>
            </div>
          )}
          <Text size="xs" c="dimmed">
            {finding.tool_id} {finding.tool_version} · {finding.category} · confidence {Math.round(finding.confidence * 100)}% ·
            fingerprint <Code>{finding.fingerprint.slice(0, 12)}</Code>
          </Text>
        </Stack>
      </Accordion.Panel>
    </Accordion.Item>
  );
}

interface FindingsListProps {
  findings: Finding[];
  /** IDs of findings an approved output posted. */
  posted: Set<string>;
  /** Whether the run compared a code change: only then does "outside the diff" mean something. */
  compared?: boolean;
}

/** A run's findings with severity and tool filters. Shadow findings (never posted) are hidden unless asked for. */
export function FindingsList({ findings, posted, compared = true }: FindingsListProps) {
  const [shownSeverities, setShownSeverities] = useState<string[]>([...severities]);
  const [tool, setTool] = useState<string | null>(null);
  const [showShadow, setShowShadow] = useState(false);

  const present = useMemo(() => severities.filter((s) => findings.some((f) => f.severity === s)), [findings]);
  const tools = useMemo(() => [...new Set(findings.map((f) => f.tool_id))].sort(), [findings]);
  const shadowCount = findings.filter((f) => f.is_shadow).length;

  const visible = sortFindings(
    findings.filter(
      (f) => shownSeverities.includes(f.severity) && (tool === null || f.tool_id === tool) && (showShadow || !f.is_shadow),
    ),
  );

  if (findings.length === 0) {
    return (
      <Card withBorder padding="md">
        <Text size="sm" c="dimmed">
          No findings.
        </Text>
      </Card>
    );
  }

  return (
    <Stack gap="sm">
      <Group gap="md">
        <Chip.Group multiple value={shownSeverities} onChange={setShownSeverities}>
          <Group gap={6}>
            {present.map((s) => (
              <Chip key={s} value={s} size="xs">
                {s} ({findings.filter((f) => f.severity === s && (showShadow || !f.is_shadow)).length})
              </Chip>
            ))}
          </Group>
        </Chip.Group>
        {tools.length > 1 && (
          <Select
            size="xs"
            placeholder="All tools"
            aria-label="Filter by tool"
            data={tools}
            value={tool}
            onChange={setTool}
            clearable
            w={200}
          />
        )}
        {shadowCount > 0 && (
          <Switch
            size="xs"
            label={`Show ${plural(shadowCount, "shadow finding")}`}
            checked={showShadow}
            onChange={(e) => setShowShadow(e.currentTarget.checked)}
          />
        )}
      </Group>
      {visible.length === 0 ? (
        <Text size="sm" c="dimmed">
          No findings match these filters.
        </Text>
      ) : (
        <Accordion multiple variant="separated">
          {visible.map((f) => (
            <FindingItem key={f.id} finding={f} posted={posted.has(f.id)} compared={compared} />
          ))}
        </Accordion>
      )}
    </Stack>
  );
}
