import { Alert, Anchor, Badge, Card, Code, Drawer, Group, Loader, SegmentedControl, Select, SimpleGrid, Stack, Table, Text, Title, Tooltip } from "@mantine/core";
import { IconInfoCircle } from "@tabler/icons-react";
import { useMemo } from "react";
import { Link, useSearchParams } from "react-router";
import type { Schemas } from "../api/client";
import { useEvaluationCase, useEvaluationComparison, useEvaluationReport, useEvaluationResults, useEvaluationSuites } from "../api/queries";
import { PageHeader } from "../components/PageHeader";
import { QueryState } from "../components/QueryState";
import { StatCard } from "../components/StatCard";
import { formatCost } from "../lib/format";

type Report = Schemas["VersionReport"];
type Estimate = Schemas["Estimate"];
type CaseScore = Schemas["CaseScore"];
type Comparison = Schemas["VersionComparison"];

const groupLabel: Record<string, string> = { calibration: "Calibration", dev: "Practice (dev)", heldout: "Final exam (held-out)" };

const pct = (v: number | null | undefined, digits = 0) => (v === null || v === undefined ? "–" : `${(v * 100).toFixed(digits)}%`);
const num = (v: number | null | undefined) => (v === null || v === undefined ? "–" : v.toFixed(2));

/** "73% (45–100%)": a number with its 95% interval. */
function Interval({ e, percent }: { e: Estimate | null | undefined; percent: boolean }) {
  if (!e) {
    return <>–</>;
  }

  const f = percent ? (v: number) => pct(v) : num;
  return (
    <>
      {f(e.value)}{" "}
      <Text span size="sm" c="dimmed" fw={400}>
        ({f(e.low)}–{f(e.high)})
      </Text>
    </>
  );
}

const parseVersion = (text: string | null) => {
  const at = text?.lastIndexOf("@") ?? -1;
  return text && at > 0 ? { tool: text.slice(0, at), version: text.slice(at + 1) } : null;
};

const verdictBadge: Record<Schemas["ComparisonVerdict"], { color: string; label: string }> = {
  better: { color: "teal", label: "better" },
  worse: { color: "red", label: "worse" },
  no_clear_difference: { color: "gray", label: "no clear difference" },
};

const judgmentBadge: Record<Schemas["Judgment"], { color: string; label: string }> = {
  caught: { color: "teal", label: "caught the bug" },
  already_there: { color: "gray", label: "already there" },
  false_alarm: { color: "orange", label: "false alarm" },
};

const metricLabel: Record<string, string> = {
  catch_rate: "Catch rate",
  false_alarms_per_case: "False alarms per case",
  precision: "Precision",
  category_match_rate: "Right category",
};

function ReportCard({ report }: { report: Report }) {
  const v = report.repeat_variation;
  return (
    <Stack gap="md">
      <SimpleGrid cols={{ base: 2, md: 4 }}>
        <StatCard label="Catch rate" value={<Interval e={report.catch_rate} percent />} detail={`${report.cases} cases, ${report.runs} runs`} />
        <StatCard label="False alarms per case" value={<Interval e={report.false_alarms_per_case} percent={false} />} detail="lower is better" />
        <StatCard label="Precision" value={<Interval e={report.precision} percent />} detail="findings that were the bug" />
        <StatCard label="Right category" value={<Interval e={report.category_match_rate} percent />} detail="cases caught with the bug's category" />
      </SimpleGrid>
      <SimpleGrid cols={{ base: 2, md: 4 }}>
        <StatCard label="Cost per case" value={formatCost(report.cost_per_case)} detail="at API prices, clean runs included" />
        <StatCard label="Cost per bug caught" value={report.cost_per_bug_caught === null ? "–" : formatCost(report.cost_per_bug_caught)} />
        <StatCard label="Time per run" value={`${report.average_seconds.toFixed(0)} s`} />
        <StatCard label="Failed runs" value={`${report.failed_runs} of ${report.runs}`} detail="count as misses" />
      </SimpleGrid>
      {v ? (
        <Alert variant="light" color="blue" icon={<IconInfoCircle size={18} />} title="Between repeats">
          On {v.cases} cases run twice, the two runs agreed on catching the bug {pct(v.agreement)} of the time. Repeat 2 minus repeat 1:{" "}
          {(v.catch_rate_difference.value * 100).toFixed(1)} points in catch rate ({(v.catch_rate_difference.low * 100).toFixed(1)} to{" "}
          {(v.catch_rate_difference.high * 100).toFixed(1)}), {v.false_alarms_difference.value.toFixed(2)} in false alarms per case. A difference between
          versions has to be bigger than this chance swing to count.
        </Alert>
      ) : (
        <Text size="sm" c="dimmed">
          Each case ran once here, so the swing between repeats can't be measured.
        </Text>
      )}
      <SimpleGrid cols={{ base: 1, md: 2 }}>
        <BreakdownTable title="By repository" rows={report.by_repository} />
        <BreakdownTable title="By bug type" rows={report.by_defect_type} />
      </SimpleGrid>
    </Stack>
  );
}

function BreakdownTable({ title, rows }: { title: string; rows: Schemas["Breakdown"][] }) {
  return (
    <Card withBorder padding="sm">
      <Text fw={600} size="sm" mb="xs">
        {title}
      </Text>
      <Table verticalSpacing={4} aria-label={title}>
        <Table.Thead>
          <Table.Tr>
            <Table.Th />
            <Table.Th>Cases</Table.Th>
            <Table.Th>Catch rate</Table.Th>
            <Table.Th>False alarms / case</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map((r) => (
            <Table.Tr key={r.key}>
              <Table.Td>{r.key}</Table.Td>
              <Table.Td>{r.cases}</Table.Td>
              <Table.Td>{pct(r.catch_rate)}</Table.Td>
              <Table.Td>{num(r.false_alarms_per_case)}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Card>
  );
}

export function ComparisonCard({ comparison }: { comparison: Comparison }) {
  return (
    <Stack gap="md">
      <Text size="sm" c="dimmed">
        <b>{comparison.b}</b> against <b>{comparison.a}</b> on the same {comparison.paired_cases} cases. The difference is B minus A with its 95% interval; an interval
        that includes 0 is "no clear difference".
      </Text>
      <Table verticalSpacing="xs" aria-label="Comparison">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Number</Table.Th>
            <Table.Th>A</Table.Th>
            <Table.Th>B</Table.Th>
            <Table.Th>B − A (95% interval)</Table.Th>
            <Table.Th>Verdict</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {comparison.metrics.map((m) => {
            const percent = m.metric !== "false_alarms_per_case";
            const f = (x: number) => (percent ? `${(x * 100).toFixed(1)} pts` : x.toFixed(2));
            return (
              <Table.Tr key={m.metric}>
                <Table.Td>{metricLabel[m.metric] ?? m.metric}</Table.Td>
                <Table.Td>{percent ? pct(m.a) : num(m.a)}</Table.Td>
                <Table.Td>{percent ? pct(m.b) : num(m.b)}</Table.Td>
                <Table.Td>{m.difference ? `${f(m.difference.value)} (${f(m.difference.low)} to ${f(m.difference.high)})` : "–"}</Table.Td>
                <Table.Td>
                  <Badge color={verdictBadge[m.verdict].color} variant="light">
                    {verdictBadge[m.verdict].label}
                  </Badge>
                </Table.Td>
              </Table.Tr>
            );
          })}
        </Table.Tbody>
      </Table>
      <SimpleGrid cols={{ base: 1, md: 2 }}>
        <ChangeList title="Caught more often by B" changes={comparison.gains} color="teal" />
        <ChangeList title="Caught less often by B" changes={comparison.losses} color="red" />
      </SimpleGrid>
    </Stack>
  );
}

function ChangeList({ title, changes, color }: { title: string; changes: Schemas["CaseChange"][]; color: string }) {
  return (
    <Card withBorder padding="sm">
      <Group gap="xs" mb="xs">
        <Text fw={600} size="sm">
          {title}
        </Text>
        <Badge color={color} variant="light">
          {changes.length}
        </Badge>
      </Group>
      {changes.length === 0 ? (
        <Text size="sm" c="dimmed">
          None.
        </Text>
      ) : (
        <Stack gap={2}>
          {changes.map((c) => (
            <Text key={c.case_id} size="sm">
              <Code>{c.case_id}</Code> {c.repo} · {c.defect_type}: {pct(c.caught_a)} → {pct(c.caught_b)}
            </Text>
          ))}
        </Stack>
      )}
    </Card>
  );
}

function CasesTable({ scores, other, onOpen }: { scores: CaseScore[]; other?: Map<string, CaseScore>; onOpen: (caseId: string) => void }) {
  return (
    <Table.ScrollContainer minWidth={760}>
      <Table verticalSpacing={6} highlightOnHover aria-label="Cases">
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Case</Table.Th>
            <Table.Th>Repository</Table.Th>
            <Table.Th>Bug type</Table.Th>
            {other && <Table.Th>Caught (A)</Table.Th>}
            <Table.Th>{other ? "Caught (B)" : "Caught"}</Table.Th>
            <Table.Th>False alarms</Table.Th>
            <Table.Th>Already there</Table.Th>
            <Table.Th>Failed</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {scores.map((s) => {
            const a = other?.get(s.case_id);
            const changed = a && a.caught_share !== s.caught_share;
            return (
              <Table.Tr key={s.case_id} style={{ cursor: "pointer" }} onClick={() => onOpen(s.case_id)}>
                <Table.Td>
                  <Anchor component="button" size="sm" onClick={() => onOpen(s.case_id)}>
                    {s.case_id}
                  </Anchor>
                </Table.Td>
                <Table.Td>{s.repo}</Table.Td>
                <Table.Td>{s.defect_type}</Table.Td>
                {other && <Table.Td>{a ? pct(a.caught_share) : "–"}</Table.Td>}
                <Table.Td>
                  <Text size="sm" c={changed ? (s.caught_share > a!.caught_share ? "teal" : "red") : s.caught_share === 1 ? "teal" : s.caught_share === 0 ? "red" : undefined} fw={changed ? 700 : 400}>
                    {pct(s.caught_share)}
                  </Text>
                </Table.Td>
                <Table.Td>{s.false_alarms.toFixed(1)}</Table.Td>
                <Table.Td>{s.already_there.toFixed(1)}</Table.Td>
                <Table.Td>{s.failed_runs}</Table.Td>
              </Table.Tr>
            );
          })}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

function FindingRow({ finding, judgment }: { finding: Schemas["RecordedFinding"]; judgment?: Schemas["Judgment"] }) {
  return (
    <Card withBorder padding="xs">
      <Group gap="xs" wrap="nowrap" align="flex-start">
        {judgment && (
          <Badge color={judgmentBadge[judgment].color} variant="light" style={{ flexShrink: 0 }}>
            {judgmentBadge[judgment].label}
          </Badge>
        )}
        <Stack gap={2}>
          <Text size="sm" fw={600}>
            {finding.title}
          </Text>
          <Text size="xs" c="dimmed">
            {finding.file}:{finding.line_start}
            {finding.line_end !== finding.line_start ? `–${finding.line_end}` : ""} · {finding.severity} · {finding.category}
          </Text>
          <Text size="xs">{finding.message}</Text>
        </Stack>
      </Group>
    </Card>
  );
}

function CaseDrawer({ suite, caseId, version, onClose }: { suite: string; caseId: string | null; version: { tool: string; version: string } | null; onClose: () => void }) {
  const detail = useEvaluationCase(suite, caseId, version);
  const d = detail.data;
  const location = d?.case.locations[0];
  return (
    <Drawer opened={!!caseId} onClose={onClose} position="right" size="xl" title={caseId ? `Case ${caseId}` : ""}>
      {detail.isLoading && <Loader size="sm" />}
      {d && (
        <Stack gap="md">
          <Stack gap={4}>
            <Text size="sm">
              <b>{d.case.defect_type}</b> planted in{" "}
              <Anchor href={`https://github.com/${d.case.repo}/commit/${d.case.host_commit}`} target="_blank" rel="noreferrer">
                {d.case.repo}@{d.case.host_commit.slice(0, 10)}
              </Anchor>
              {d.case.host_date ? ` (${d.case.host_date})` : ""}
            </Text>
            {d.case.description && <Text size="sm">{d.case.description}</Text>}
            {location && (
              <Text size="sm" c="dimmed">
                The bug: {location.file}:{location.line_start}
                {location.line_end !== location.line_start ? `–${location.line_end}` : ""}
              </Text>
            )}
            <Code block>{d.case.patch}</Code>
          </Stack>
          <Title order={5}>
            {d.tool_id} {d.version}: {d.runs.length} run{d.runs.length === 1 ? "" : "s"}
          </Title>
          {d.runs.map((r) => (
            <Stack key={r.run_id} gap={6}>
              <Group gap="xs">
                <Text size="sm" fw={600}>
                  Repeat {r.repeat}
                </Text>
                <Badge color={r.failed ? "red" : r.caught ? "teal" : "orange"} variant="light">
                  {r.failed ? "failed run" : r.caught ? "caught" : "missed"}
                </Badge>
                <Anchor component={Link} to={`/runs/${r.run_id}`} size="sm">
                  open run
                </Anchor>
              </Group>
              {r.errors.length > 0 && <Text size="xs" c="red">{r.errors.join("; ")}</Text>}
              {r.findings.length === 0 && !r.failed && (
                <Text size="sm" c="dimmed">
                  No findings.
                </Text>
              )}
              {r.findings.map((f) => (
                <FindingRow key={f.finding.id} finding={f.finding} judgment={f.judgment} />
              ))}
            </Stack>
          ))}
          <Title order={5}>Without the planted bug</Title>
          <Text size="xs" c="dimmed">
            The same commit reviewed without the bug. A finding that matches one of these counts as "already there", not as a false alarm.
          </Text>
          {d.clean_runs.length === 0 && (
            <Text size="sm" c="dimmed">
              No clean run yet.
            </Text>
          )}
          {d.clean_runs.map((r) => (
            <Stack key={r.run_id} gap={6}>
              <Group gap="xs">
                <Text size="sm" fw={600}>
                  Clean run {r.repeat}
                </Text>
                <Anchor component={Link} to={`/runs/${r.run_id}`} size="sm">
                  open run
                </Anchor>
              </Group>
              {r.clean_findings.length === 0 && (
                <Text size="sm" c="dimmed">
                  No findings.
                </Text>
              )}
              {r.clean_findings.map((f) => (
                <FindingRow key={f.id} finding={f} />
              ))}
            </Stack>
          ))}
        </Stack>
      )}
    </Drawer>
  );
}

/**
 * Analytics (milestone 7, step 5): a tool version's report card on an evaluation suite, with 95% intervals, and two
 * versions compared on the same cases. Everything comes from the results files; nothing runs here.
 */
export function AnalyticsPage() {
  const [params, setParams] = useSearchParams();
  const suites = useEvaluationSuites();
  const results = useEvaluationResults(false);

  const suiteName = params.get("suite") ?? suites.data?.[0]?.name ?? null;
  const versions = useMemo(
    () => (results.data ?? []).filter((r) => r.suite === suiteName).map((r) => ({ value: `${r.tool_id}@${r.version}`, label: `${r.tool_id} ${r.version}` })),
    [results.data, suiteName],
  );
  const selected = params.get("version") ?? versions[0]?.value ?? null;
  const compareWith = params.get("compare");
  const report = useEvaluationReport(suiteName, parseVersion(selected));
  const groups = (report.data ?? []).map((r) => r.group);
  const group = params.get("group") && groups.includes(params.get("group")!) ? params.get("group")! : (groups.includes("dev") ? "dev" : groups[0]) ?? "dev";
  const card = report.data?.find((r) => r.group === group);
  // In a comparison, A is the "compare with" version and B the one selected; the case table shows both.
  const comparison = useEvaluationComparison(suiteName, compareWith, selected, group);
  const otherReport = useEvaluationReport(suiteName, parseVersion(compareWith));
  const otherScores = useMemo(
    () => new Map((otherReport.data?.find((r) => r.group === group)?.case_scores ?? []).map((s) => [s.case_id, s])),
    [otherReport.data, group],
  );
  const openCase = params.get("case");
  const model = (results.data ?? []).find((r) => r.suite === suiteName)?.model ?? suites.data?.find((s) => s.name === suiteName)?.model;

  const set = (changes: Record<string, string | null>) => {
    const next = new URLSearchParams(params);
    for (const [k, v] of Object.entries(changes)) {
      if (v === null) {
        next.delete(k);
      } else {
        next.set(k, v);
      }
    }
    setParams(next, { replace: true });
  };

  return (
    <>
      <PageHeader
        title="Analytics"
        description={
          <>
            How a tool version did on an evaluation suite, with 95% intervals, and two versions compared on the same cases. Computed from the results of the{" "}
            <Anchor component={Link} to="/evaluations">
              evaluations
            </Anchor>
            ; nothing runs here.
          </>
        }
      />
      <QueryState query={results}>
        {() =>
          versions.length === 0 ? (
            <Text c="dimmed">
              No results yet. Start an evaluation on the{" "}
              <Anchor component={Link} to="/evaluations">
                Evaluations
              </Anchor>{" "}
              page.
            </Text>
          ) : (
            <Stack gap="lg">
              <Group align="flex-end" gap="md">
                <Select
                  label="Suite"
                  data={(suites.data ?? []).map((s) => s.name)}
                  value={suiteName}
                  onChange={(v) => set({ suite: v, version: null, compare: null, case: null })}
                  allowDeselect={false}
                  w={180}
                />
                <Select label="Tool version" data={versions} value={selected} onChange={(v) => set({ version: v, case: null })} allowDeselect={false} w={260} />
                <Select
                  label="Compare with"
                  placeholder="nothing"
                  data={versions.filter((v) => v.value !== selected)}
                  value={compareWith}
                  onChange={(v) => set({ compare: v })}
                  clearable
                  w={260}
                />
                {model && (
                  <Tooltip label="Every run in a suite uses this pinned model">
                    <Badge variant="outline" size="lg">
                      {model}
                    </Badge>
                  </Tooltip>
                )}
              </Group>
              {groups.length > 0 && (
                <SegmentedControl
                  value={group}
                  onChange={(v) => set({ group: v })}
                  data={groups.map((g) => ({ value: g, label: groupLabel[g] ?? g }))}
                  w="fit-content"
                />
              )}
              <QueryState query={report}>
                {() =>
                  card ? (
                    <Stack gap="lg">
                      {compareWith ? (
                        <QueryState query={comparison}>{(c) => <ComparisonCard comparison={c} />}</QueryState>
                      ) : (
                        <ReportCard report={card} />
                      )}
                      <Stack gap="xs">
                        <Title order={4}>Cases</Title>
                        <Text size="sm" c="dimmed">
                          Click a case to see the planted bug and every finding with how it was judged.
                        </Text>
                        <CasesTable scores={card.case_scores} other={compareWith ? otherScores : undefined} onOpen={(id) => set({ case: id })} />
                      </Stack>
                    </Stack>
                  ) : (
                    <Text c="dimmed">This version has no runs in this group.</Text>
                  )
                }
              </QueryState>
            </Stack>
          )
        }
      </QueryState>
      {suiteName && <CaseDrawer suite={suiteName} caseId={openCase} version={parseVersion(selected)} onClose={() => set({ case: null })} />}
    </>
  );
}
