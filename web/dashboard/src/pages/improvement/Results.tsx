import { Alert, Anchor, Badge, Button, Card, Code, Group, List, Modal, ScrollArea, SegmentedControl, Select, SimpleGrid, Stack, Table, Tabs, Text, Title } from "@mantine/core";
import { IconCheck, IconX } from "@tabler/icons-react";
import { useState } from "react";
import { Link } from "react-router";
import type { Schemas } from "../../api/client";
import { useImprovementAnswers, useImprovementPrompt, useOverrule, useScoreVersion, useTool } from "../../api/queries";
import { QueryState } from "../../components/QueryState";
import { CodeDiff } from "../../editor";
import { plural } from "../../lib/format";
import { bestAttempt, isComparing, percent, Refused, ResultBadge, type Detail, type GuidedTest, type Session } from "./shared";
import { PermissionName } from "./Permissions";
import { TestSituation } from "./TestReview";

type Answer = Schemas["ImprovementAnswer"];

/** The session's versions after the current one, best first choice first, with what each is. */
function otherVersions(s: Session): { version: string; label: string }[] {
  const best = bestAttempt(s);
  return [
    ...s.attempts
      .filter((a) => a.version !== null)
      .sort((a, b) => Number(b.number === best?.number) - Number(a.number === best?.number) || b.number - a.number)
      .map((a) => ({ version: a.version!, label: `${a.version} (attempt ${a.number}${a.number === best?.number ? ", the best one" : ""})` })),
    ...s.compared.map((c) => ({ version: c.version, label: `${c.version} (${c.kind === "pasted_guidance" ? "your guidance pasted in" : "compared"})` })),
  ].filter((v, i, all) => all.findIndex((o) => o.version === v.version) === i);
}

export function ResultCard({ detail }: { detail: Detail }) {
  const s = detail.session;
  const result = s.result!;
  const check = result.final_check;
  const test = (id: string) => detail.tests?.tests.find((t) => t.id === id);
  return (
    <Card withBorder padding="md">
      <Stack gap="sm">
        <Group gap="sm">
          <Title order={4}>Result</Title>
          <ResultBadge kind={result.kind} size="lg" />
        </Group>
        {check && (
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <div>
              <Text size="xs" c="dimmed">
                Before ({s.base_version})
              </Text>
              <Text fz={32} fw={600}>
                {percent(check.before)}
              </Text>
            </div>
            <div>
              <Text size="xs" c="dimmed">
                After ({bestAttempt(s)?.version})
              </Text>
              <Text fz={32} fw={600}>
                {percent(check.after)}
              </Text>
            </div>
            <div>
              <Text size="xs" c="dimmed">
                Final-check tests
              </Text>
              <Text size="sm" mt={6}>
                <b>{check.up}</b> went up, <b>{check.down}</b> went down, <b>{check.same}</b> stayed the same
              </Text>
            </div>
          </SimpleGrid>
        )}
        <Text size="sm">{result.reason}</Text>
        {result.broken.length > 0 && (
          <Alert color="red" title="No longer works">
            <List size="sm">
              {result.broken.map((b) => (
                <List.Item key={`${b.test_id}:${b.expectation_id}`}>
                  {test(b.test_id)?.title}: {test(b.test_id)?.expectations.find((e) => e.id === b.expectation_id)?.text}
                </List.Item>
              ))}
            </List>
          </Alert>
        )}
        {check && (
          <Text size="xs" c="dimmed">
            The percentages are how much of what a good answer should do was done, on {plural(check.tests, "test")} the improver never saw, each run twice. The
            difference is {Math.round(check.difference.value * 100)} points (95% range: {Math.round(check.difference.low * 100)} to {Math.round(check.difference.high * 100)}). This is a
            small sample: it shows whether the tool follows your guidance better, not that it's better in every way.
          </Text>
        )}
        {detail.corrections > 0 && s.judge_result && (
          <Text size="sm" component="div">
            You corrected {plural(detail.corrections, "verdict")}. Without your corrections the result is <ResultBadge kind={s.judge_result.kind} />
            {s.judge_result.final_check && ` (${percent(s.judge_result.final_check.before)} → ${percent(s.judge_result.final_check.after)})`}.
          </Text>
        )}
      </Stack>
    </Card>
  );
}

function PromptLink({ session, name, children }: { session: Session; name: string; children: string }) {
  const [open, setOpen] = useState(false);
  const prompt = useImprovementPrompt(session.id, name, open);
  return (
    <>
      <Anchor component="button" size="sm" onClick={() => setOpen(true)}>
        {children}
      </Anchor>
      <Modal opened={open} onClose={() => setOpen(false)} title={children} size="xl">
        <QueryState query={prompt}>
          {(p) => (
            <ScrollArea.Autosize mah="70vh">
              <Code block>{p.text}</Code>
            </ScrollArea.Autosize>
          )}
        </QueryState>
      </Modal>
    </>
  );
}

/** Every attempt's SKILL.md against the current one, with what was changed, why, and for which goal. */
export function AttemptsCard({ detail }: { detail: Detail }) {
  const s = detail.session;
  const [shown, setShown] = useState<string | null>(null);
  const best = bestAttempt(s);
  const attempt = s.attempts.find((a) => String(a.number) === shown) ?? best ?? s.attempts.at(-1)!;
  const goal = (id: string) => detail.tests?.goals.find((g) => g.id === id)?.text;

  return (
    <Card withBorder padding="md">
      <Stack gap="sm">
        <Title order={4}>What changed in SKILL.md</Title>
        <Tabs value={String(attempt.number)} onChange={setShown}>
          <Tabs.List>
            {s.attempts.map((a) => (
              <Tabs.Tab key={a.number} value={String(a.number)}>
                Attempt {a.number}
                {a.number === best?.number ? " (best)" : a.problems.length > 0 ? " (refused)" : ""}
              </Tabs.Tab>
            ))}
          </Tabs.List>
        </Tabs>
        <Group gap="sm">
          <Text size="sm" c="dimmed">
            {attempt.version ? `Saved as ${attempt.version}. ` : ""}
            {attempt.practice_score !== null
              ? `${percent(attempt.practice_score)} on the practice tests.`
              : attempt.problems.length === 0
                ? "Not tested yet."
                : ""}
          </Text>
          <PromptLink session={s} name={`attempt-${attempt.number}`}>
            What the improver was told
          </PromptLink>
        </Group>
        {attempt.problems.length > 0 && (
          <Alert color="yellow" title="Refused without being tested, because it broke the rules">
            <List size="sm">
              {attempt.problems.map((p) => (
                <List.Item key={p}>{p}</List.Item>
              ))}
            </List>
          </Alert>
        )}
        <Text size="sm">{attempt.summary}</Text>
        <List size="sm" spacing={6} aria-label="Changes">
          {attempt.changes.map((c) => (
            <List.Item key={c.what}>
              <b>{c.what}</b> {c.why}
              {goal(c.goal) && (
                <Text size="xs" c="dimmed">
                  For: {goal(c.goal)}
                </Text>
              )}
            </List.Item>
          ))}
        </List>
        <Text size="xs" c="dimmed">
          Left: the current version ({s.base_version}). Right: this attempt.{" "}
          {s.permissions.length === 0 && "Nothing else in the tool changes except its version number."}
        </Text>
        {s.permissions.length > 0 && (
          <div>
            <Text size="sm">Besides its version number, tool.yaml also gets the new permissions you allowed:</Text>
            <List size="sm" aria-label="New permissions">
              {s.permissions.map((p) => (
                <List.Item key={p.id}>
                  <PermissionName permission={p} />. {p.why}
                </List.Item>
              ))}
            </List>
          </div>
        )}
        <CodeDiff
          key={attempt.number}
          original={detail.current_skill}
          modified={attempt.skill_md}
          originalLabel={`SKILL.md in ${s.base_version}`}
          modifiedLabel={`SKILL.md in attempt ${attempt.number}`}
          language="markdown"
          height="55vh"
        />
      </Stack>
    </Card>
  );
}

/** Pretty-prints JSON answers; anything else as it is. */
function readable(output: string | null): string {
  if (output === null) {
    return "(no answer)";
  }

  try {
    const parsed: unknown = JSON.parse(output);
    return typeof parsed === "object" && parsed !== null ? JSON.stringify(parsed, null, 2) : output;
  } catch {
    return output;
  }
}

function AnswerColumn({ session, test, title, answer }: { session: Session; test: GuidedTest; title: string; answer: Answer | undefined }) {
  const overrule = useOverrule(session.id, test.id);
  return (
    <Stack gap="xs" role="group" aria-label={title} style={{ minWidth: 0 }}>
      <Group justify="space-between">
        <Text fw={600} size="sm">
          {title}
        </Text>
        {answer && (
          <Anchor component={Link} to={`/runs/${answer.run_id}`} size="xs">
            open the run
          </Anchor>
        )}
      </Group>
      {!answer ? (
        <Text size="sm" c="dimmed">
          This version wasn't run on this test.
        </Text>
      ) : (
        <>
          {!answer.succeeded && (
            <Alert color="red" title="The run failed">
              {answer.errors.join("; ") || "It gave no usable answer."}
            </Alert>
          )}
          {answer.checks.map((c) => (
            <Group key={c.expectation_id} gap="xs" align="flex-start" wrap="nowrap">
              {c.passed ? <IconCheck size={18} color="var(--mantine-color-teal-6)" aria-label="met" /> : <IconX size={18} color="var(--mantine-color-red-6)" aria-label="not met" />}
              <div style={{ flex: 1, minWidth: 0 }}>
                <Text size="sm">{test.expectations.find((e) => e.id === c.expectation_id)?.text}</Text>
                <Text size="xs" c="dimmed">
                  {c.overruled ? "You corrected this. The check said: " : ""}
                  {c.reason} {c.by_code || c.evidence === "nothing found" ? c.evidence : `“${c.evidence}”`}
                </Text>
              </div>
              {session.state === "ready" && (
                <Button
                  size="compact-xs"
                  variant="subtle"
                  loading={overrule.isPending && overrule.variables?.expectation_id === c.expectation_id}
                  onClick={() => overrule.mutate({ answer_key: answer.answer_key, expectation_id: c.expectation_id, passed: !c.passed })}
                >
                  {c.overruled ? "Undo" : c.passed ? "Mark as not met" : "Mark as met"}
                </Button>
              )}
            </Group>
          ))}
          <Refused error={overrule.error} title="Couldn't correct it" />
          <ScrollArea.Autosize mah="45vh">
            <Code block style={{ whiteSpace: "pre-wrap" }}>
              {readable(answer.output)}
            </Code>
          </ScrollArea.Autosize>
          {answer.diff && (
            <details>
              <summary>
                <Text span size="sm">
                  Files it changed: {answer.changed_files.join(", ")}
                </Text>
              </summary>
              <Code block>{answer.diff}</Code>
            </details>
          )}
        </>
      )}
    </Stack>
  );
}

function AnswersModal({ session, test, other, onClose }: { session: Session; test: GuidedTest; other: string | null; onClose: () => void }) {
  const answers = useImprovementAnswers(session.id, test.id);
  const [run, setRun] = useState("1");
  return (
    <Modal opened onClose={onClose} title={test.title} size="90%">
      <Stack>
        <TestSituation test={test} />
        <SegmentedControl
          aria-label="Run"
          value={run}
          onChange={setRun}
          style={{ alignSelf: "flex-start" }}
          data={[
            { value: "1", label: "First run" },
            { value: "2", label: "Second run" },
          ]}
        />
        <QueryState query={answers}>
          {(list) => {
            const find = (version: string | null) => list.find((a) => a.version === version && String(a.repeat) === run);
            return (
              <SimpleGrid cols={{ base: 1, md: other ? 2 : 1 }}>
                <AnswerColumn session={session} test={test} title={`Before (${session.base_version})`} answer={find(session.base_version)} />
                {other && <AnswerColumn session={session} test={test} title={`After (${other})`} answer={find(other)} />}
              </SimpleGrid>
            );
          }}
        </QueryState>
      </Stack>
    </Modal>
  );
}

/** Every test with its score before and after; a row opens both answers side by side. */
export function TestsCard({ detail }: { detail: Detail }) {
  const s = detail.session;
  const versions = otherVersions(s).filter((v) => detail.scores.some((x) => x.version === v.version && x.tests.length > 0));
  const [picked, setPicked] = useState<string | null>(null);
  const [open, setOpen] = useState<string | null>(null);
  const other = versions.find((v) => v.version === picked)?.version ?? versions[0]?.version ?? null;
  const score = (version: string | null, test: string) => detail.scores.find((x) => x.version === version)?.tests.find((t) => t.test_id === test)?.score;
  const tests = detail.tests!.tests;
  const opened = tests.find((t) => t.id === open);

  const rows = (group: Schemas["TestGroup"]) =>
    tests
      .filter((t) => detail.groups![t.id] === group)
      .map((t) => {
        const before = score(s.base_version, t.id);
        const after = score(other, t.id);
        const change = before !== undefined && after !== undefined ? after - before : 0;
        return (
          <Table.Tr key={t.id}>
            <Table.Td>
              <Anchor component="button" size="sm" ta="left" onClick={() => setOpen(t.id)}>
                {t.title}
              </Anchor>
            </Table.Td>
            <Table.Td>
              <Text size="xs" c="dimmed">
                {t.goal === "keep" ? "keep working" : detail.tests!.goals.find((g) => g.id === t.goal)?.text}
              </Text>
            </Table.Td>
            <Table.Td ta="right">{before === undefined ? "–" : percent(before)}</Table.Td>
            {other && (
              <Table.Td ta="right">
                <Text span size="sm" fw={Math.abs(change) > 0.001 ? 600 : undefined} c={change > 0.001 ? "teal" : change < -0.001 ? "red" : undefined}>
                  {after === undefined ? "–" : percent(after)}
                  {change > 0.001 ? " ▲" : change < -0.001 ? " ▼" : ""}
                </Text>
              </Table.Td>
            )}
          </Table.Tr>
        );
      });

  const table = (title: string, note: string, group: Schemas["TestGroup"]) => (
    <div>
      <Group gap="xs" mb={4}>
        <Text fw={600} size="sm">
          {title}
        </Text>
        <Text size="xs" c="dimmed">
          {note}
        </Text>
      </Group>
      <Table.ScrollContainer minWidth={640}>
        <Table verticalSpacing={6} layout="fixed" aria-label={title}>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Test</Table.Th>
              <Table.Th>For</Table.Th>
              <Table.Th ta="right" w={110}>
                {s.base_version}
              </Table.Th>
              {other && (
                <Table.Th ta="right" w={110}>
                  {other}
                </Table.Th>
              )}
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>{rows(group)}</Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </div>
  );

  return (
    <Card withBorder padding="md">
      <Stack gap="md">
        <Group justify="space-between" align="flex-end">
          <div>
            <Title order={4}>Every test, before and after</Title>
            <Text size="xs" c="dimmed">
              Open a test to read both answers and how each was checked{s.state === "ready" ? ", and to correct a check you disagree with" : ""}.
            </Text>
          </div>
          {versions.length > 1 && (
            <Select label="Compare with" size="xs" w={300} allowDeselect={false} data={versions.map((v) => ({ value: v.version, label: v.label }))} value={other} onChange={setPicked} />
          )}
        </Group>
        {table("Final check", "the improver never saw these; they decide the result", "final_check")}
        {table("Practice", "what the improver learned from", "practice")}
      </Stack>
      {opened && <AnswersModal key={opened.id} session={s} test={opened} other={other} onClose={() => setOpen(null)} />}
    </Card>
  );
}

const comparedState: Record<Schemas["ComparedVersionState"], string> = {
  queued: "waiting to start",
  scoring: "being tested",
  done: "done",
  stopped: "stopped",
  failed: "failed",
};

/** Other versions on the same tests. Comparisons don't change the session's result. */
export function VersionsCard({ detail }: { detail: Detail }) {
  const s = detail.session;
  const score = useScoreVersion(s.id);
  const tool = useTool(s.tool_id);
  const [version, setVersion] = useState<string | null>(null);
  const [asking, setAsking] = useState<"pasted" | "version" | null>(null);
  const runs = detail.tests!.tests.length * 2;
  const pasted = s.compared.find((c) => c.kind === "pasted_guidance");
  const tested = new Set([s.base_version, bestAttempt(s)?.version, ...s.compared.filter((c) => c.state === "done").map((c) => c.version)]);
  const choices = (tool.data?.versions ?? []).filter((v) => v.has_package && v.status !== "observed" && !tested.has(v.version)).map((v) => v.version);
  const comparing = isComparing(s);

  return (
    <Card withBorder padding="md">
      <Stack gap="sm">
        <div>
          <Title order={4}>Other versions on the same tests</Title>
          <Text size="xs" c="dimmed">
            To see whether the improver did better than simply pasting your guidance in, or how another version does. This doesn't change the result above.
          </Text>
        </div>
        {s.compared.length > 0 && (
          <Table verticalSpacing={6} aria-label="Compared versions">
            <Table.Thead>
              <Table.Tr>
                <Table.Th>Version</Table.Th>
                <Table.Th>Final check</Table.Th>
                <Table.Th>Compared with {s.base_version}</Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {s.compared.map((c) => (
                <Table.Tr key={c.version}>
                  <Table.Td>
                    {c.version}
                    <Text size="xs" c="dimmed">
                      {c.kind === "pasted_guidance" ? "your guidance pasted onto the old instructions" : "an existing version"}
                    </Text>
                  </Table.Td>
                  <Table.Td>{c.result?.final_check ? `${percent(c.result.final_check.before)} → ${percent(c.result.final_check.after)}` : comparedState[c.state]}</Table.Td>
                  <Table.Td>{c.result ? <ResultBadge kind={c.result.kind} /> : <Text size="sm">{c.error}</Text>}</Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        )}
        <Group align="flex-end">
          {pasted?.state !== "done" && (
            <Button variant="light" disabled={comparing} onClick={() => setAsking("pasted")}>
              Test my guidance pasted in
            </Button>
          )}
          {choices.length > 0 && (
            <>
              <Select label="Another version" size="xs" w={160} placeholder="pick one" data={choices} value={version} onChange={setVersion} />
              <Button variant="light" disabled={comparing || !version} onClick={() => setAsking("version")}>
                Test it
              </Button>
            </>
          )}
        </Group>
        <Refused error={score.error} title="Couldn't test it" />
      </Stack>
      <Modal opened={asking !== null} onClose={() => setAsking(null)} title={asking === "pasted" ? "Test your guidance pasted in?" : `Test ${version}?`}>
        <Stack gap="sm">
          <Text size="sm">
            {asking === "pasted" && `MCC pastes your words onto the end of ${s.base_version}'s instructions, exactly as you wrote them. `}
            It runs on all the tests with your Claude plan: {runs} runs on {s.model}, and an AI check of each answer.
          </Text>
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setAsking(null)}>
              Cancel
            </Button>
            <Button
              loading={score.isPending}
              onClick={() =>
                score.mutate(asking === "pasted" ? { paste_guidance: true } : { version, paste_guidance: false }, {
                  onSettled: () => {
                    setAsking(null);
                    setVersion(null);
                  },
                })
              }
            >
              Start
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Card>
  );
}

/** The tests as approved, for a session that has no scores to show yet. */
export function ApprovedTests({ detail }: { detail: Detail }) {
  return (
    <Card withBorder padding="md">
      <Group gap="xs" mb="xs">
        <Title order={4}>The tests</Title>
        <Badge variant="default">locked</Badge>
      </Group>
      <List size="sm">
        {detail.tests!.tests.map((t) => (
          <List.Item key={t.id}>{t.title}</List.Item>
        ))}
      </List>
    </Card>
  );
}
