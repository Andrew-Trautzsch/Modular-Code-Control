import { ActionIcon, Alert, Badge, Button, Card, Checkbox, Code, Group, List, Modal, Select, Stack, Text, Textarea, TextInput, Title } from "@mantine/core";
import { IconAlertTriangle, IconArrowBackUp, IconEdit, IconPlus, IconTrash } from "@tabler/icons-react";
import { useState } from "react";
import type { Schemas } from "../../api/client";
import { useApproveTests, useSaveImprovementTests } from "../../api/queries";
import { plural } from "../../lib/format";
import { PermissionChoices, PermissionWarning, RuleChanges } from "./Permissions";
import { checks, mostRuns, Refused, testsWith, type Detail, type Expectation, type GuidedTest, type TestSet } from "./shared";

type TestFile = Schemas["TestFile"];

/** A test's situation and what a good answer does, as read before approving and next to its answers. */
export function TestSituation({ test }: { test: GuidedTest }) {
  const history = test.history ?? [];
  const files = (title: string, list: TestFile[]) =>
    list.length > 0 && (
      <details>
        <summary>
          <Text span size="sm">
            {title}: {list.map((f) => f.path + (f.deleted ? " (deleted)" : "")).join(", ")}
          </Text>
        </summary>
        <Stack gap="xs" mt="xs">
          {list
            .filter((f) => !f.deleted)
            .map((f) => (
              <div key={f.path}>
                <Text size="xs" ff="monospace" c="dimmed">
                  {f.path}
                </Text>
                <Code block>{f.content}</Code>
              </div>
            ))}
        </Stack>
      </details>
    );

  return (
    <Stack gap={6}>
      {test.task && (
        <Text size="sm" style={{ whiteSpace: "pre-wrap" }}>
          {test.task}
        </Text>
      )}
      {files(history.length > 0 ? "Files in the first commit" : test.changed_files.length > 0 ? "Files before the change" : "Files", test.files)}
      {history.map((c, i) => (
        <div key={i}>{files(`Commit on ${c.date}, “${c.message}”`, c.files)}</div>
      ))}
      {files("Files after the change", test.changed_files)}
    </Stack>
  );
}

function ExpectationList({ expectations }: { expectations: Expectation[] }) {
  return (
    <List size="sm">
      {expectations.map((e) => (
        <List.Item key={e.id}>
          {e.text}
          {e.check !== "judge" && (
            <Text span size="xs" c="dimmed">
              {" "}
              (checked by code: {checks[e.check].say(e.value)})
            </Text>
          )}
        </List.Item>
      ))}
    </List>
  );
}

function FileFields({ label, files, deletable, onChange }: { label: string; files: TestFile[]; deletable: boolean; onChange: (files: TestFile[]) => void }) {
  const set = (index: number, change: Partial<TestFile>) => onChange(files.map((f, i) => (i === index ? { ...f, ...change } : f)));
  return (
    <Stack gap="xs">
      <Text size="sm" fw={500}>
        {label}
      </Text>
      {files.map((f, i) => (
        <Card key={i} withBorder padding="xs">
          <Group gap="xs" mb={6} wrap="nowrap">
            <TextInput aria-label={`${label}: path ${i + 1}`} value={f.path} onChange={(e) => set(i, { path: e.currentTarget.value })} size="xs" ff="monospace" style={{ flex: 1 }} />
            {deletable && (
              <Checkbox size="xs" label="deleted" checked={f.deleted} onChange={(e) => set(i, e.currentTarget.checked ? { deleted: true, content: "" } : { deleted: false })} />
            )}
            <ActionIcon variant="subtle" color="red" aria-label={`Remove ${f.path || "the file"}`} onClick={() => onChange(files.filter((_, j) => j !== i))}>
              <IconTrash size={16} />
            </ActionIcon>
          </Group>
          {!f.deleted && (
            <Textarea
              aria-label={`${label}: content of ${f.path || `file ${i + 1}`}`}
              value={f.content}
              onChange={(e) => set(i, { content: e.currentTarget.value })}
              autosize
              minRows={3}
              maxRows={14}
              size="xs"
              styles={{ input: { fontFamily: "var(--mantine-font-family-monospace)" } }}
            />
          )}
        </Card>
      ))}
      <Button variant="subtle" size="xs" leftSection={<IconPlus size={14} />} onClick={() => onChange([...files, { path: "", content: "", deleted: false }])} style={{ alignSelf: "flex-start" }}>
        Add a file
      </Button>
    </Stack>
  );
}

/** The first id of the form e1, e2, … that isn't taken. */
function nextExpectationId(expectations: Expectation[]): string {
  let n = 1;
  while (expectations.some((e) => e.id === `e${n}`)) {
    n++;
  }
  return `e${n}`;
}

function EditTest({ test, saving, error, onSave, onClose }: { test: GuidedTest; saving: boolean; error: Error | null; onSave: (test: GuidedTest) => void; onClose: () => void }) {
  const [draft, setDraft] = useState(test);
  const set = (change: Partial<GuidedTest>) => setDraft((d) => ({ ...d, ...change }));
  const setExpectation = (index: number, change: Partial<Expectation>) => set({ expectations: draft.expectations.map((e, i) => (i === index ? { ...e, ...change } : e)) });

  return (
    <Modal opened onClose={onClose} title={`Edit test ${test.id}`} size="xl">
      <Stack>
        <TextInput label="Title" value={draft.title} onChange={(e) => set({ title: e.currentTarget.value })} />
        <Textarea label="What the tool is asked" autosize minRows={2} maxRows={12} value={draft.task} onChange={(e) => set({ task: e.currentTarget.value })} />
        <Stack gap="xs">
          <Text size="sm" fw={500}>
            What a good answer does
          </Text>
          {draft.expectations.map((e, i) => {
            const value = checks[e.check].value;
            return (
              <Card key={e.id} withBorder padding="xs">
                <Group gap="xs" align="flex-start" wrap="nowrap">
                  <Textarea aria-label={`Expectation ${i + 1}`} autosize minRows={1} value={e.text} onChange={(ev) => setExpectation(i, { text: ev.currentTarget.value })} style={{ flex: 1 }} />
                  <ActionIcon variant="subtle" color="red" mt={6} aria-label={`Remove expectation ${i + 1}`} onClick={() => set({ expectations: draft.expectations.filter((_, j) => j !== i) })}>
                    <IconTrash size={16} />
                  </ActionIcon>
                </Group>
                <Group gap="xs" mt={6}>
                  <Select
                    aria-label={`How expectation ${i + 1} is checked`}
                    size="xs"
                    w={260}
                    allowDeselect={false}
                    data={Object.entries(checks).map(([check, c]) => ({ value: check, label: c.label }))}
                    value={e.check}
                    onChange={(check) => check && setExpectation(i, { check: check as Expectation["check"], value: checks[check as Expectation["check"]].value ? e.value : "" })}
                  />
                  {value && <TextInput aria-label={`${value} for expectation ${i + 1}`} placeholder={value} size="xs" value={e.value} onChange={(ev) => setExpectation(i, { value: ev.currentTarget.value })} />}
                </Group>
              </Card>
            );
          })}
          <Button
            variant="subtle"
            size="xs"
            leftSection={<IconPlus size={14} />}
            style={{ alignSelf: "flex-start" }}
            onClick={() => set({ expectations: [...draft.expectations, { id: nextExpectationId(draft.expectations), text: "", check: "judge", value: "" }] })}
          >
            Add an expectation
          </Button>
        </Stack>
        <FileFields label={draft.changed_files.length > 0 ? "Files before the change" : "Files"} files={draft.files} deletable={false} onChange={(files) => set({ files })} />
        {test.changed_files.length > 0 && <FileFields label="Files after the change" files={draft.changed_files} deletable onChange={(changed_files) => set({ changed_files })} />}
        {(test.history ?? []).length > 0 && (
          <Text size="sm" c="dimmed">
            Its {plural(test.history!.length, "past commit")} can't be edited here and stay as they are. If they're wrong, remove the test.
          </Text>
        )}
        <Refused error={error} title="Couldn't save the test" />
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>
            Cancel
          </Button>
          <Button loading={saving} onClick={() => onSave(draft)}>
            Save test
          </Button>
        </Group>
      </Stack>
    </Modal>
  );
}

function ApproveModal({ detail, tests, allowed, opened, onClose }: { detail: Detail; tests: TestSet; allowed: string[]; opened: boolean; onClose: () => void }) {
  const approve = useApproveTests(detail.session.id);
  const kept = testsWith(tests.tests, allowed);
  const leftOut = tests.tests.length - kept.length;
  const permissions = (tests.permissions ?? []).filter((p) => allowed.includes(p.id));
  const { practice, finalCheck, runs } = mostRuns(kept);
  return (
    <Modal opened={opened} onClose={onClose} title="Approve the tests and start?" size="lg">
      <Stack gap="sm">
        <Text size="sm">
          The tests are locked from here on, and the rest runs by itself: MCC tests the current version, rewrites the instructions up to 3 times, and checks the best
          attempt. You decide at the end whether to promote it.
        </Text>
        <List size="sm">
          <List.Item>
            <b>{practice} practice tests</b> are what the improver learns from.
          </List.Item>
          <List.Item>
            <b>{finalCheck} final-check tests</b> decide the result. The improver never sees them, so it can't just learn the answers.
          </List.Item>
          <List.Item>
            It uses your Claude plan: at most <b>{runs} runs of the tool</b> on {detail.session.model}, and an AI check of each answer. It pauses by itself when
            the plan is 90% used.
          </List.Item>
          {leftOut > 0 && (
            <List.Item>
              <b>{plural(leftOut, "test")} left out</b>, because you didn't allow what {leftOut === 1 ? "it needs" : "they need"}.
            </List.Item>
          )}
        </List>
        <PermissionWarning toolId={detail.session.tool_id} permissions={permissions} />
        {(detail.session.runs_commands || permissions.some((p) => p.ability === "run")) && (
          <Alert color="yellow" icon={<IconAlertTriangle />} title="This tool can run commands">
            During the tests it runs them on this computer, in temporary folders, as it does in any run.
          </Alert>
        )}
        <Refused error={approve.error} title="Couldn't start" />
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>
            Cancel
          </Button>
          <Button loading={approve.isPending} onClick={() => approve.mutate(allowed, { onSuccess: onClose })}>
            Approve and start
          </Button>
        </Group>
      </Stack>
    </Modal>
  );
}

/** The one stop of a session: read the tests, edit or remove the ones that miss the point, and approve them. */
export function TestReview({ detail, tests }: { detail: Detail; tests: TestSet }) {
  const save = useSaveImprovementTests(detail.session.id);
  const [editing, setEditing] = useState<GuidedTest | null>(null);
  const [approving, setApproving] = useState(false);
  const [removed, setRemoved] = useState<{ before: TestSet; title: string } | null>(null);
  const [allowed, setAllowed] = useState<string[]>([]);
  const problems = detail.test_problems;
  const permissions = tests.permissions ?? [];
  const ruleChanges = tests.rule_changes ?? [];

  const remove = (test: GuidedTest) =>
    save.mutate({ ...tests, tests: tests.tests.filter((t) => t.id !== test.id) }, { onSuccess: () => setRemoved({ before: tests, title: test.title }) });

  const sections = [...tests.goals.map((g) => ({ id: g.id, title: g.text })), { id: "keep", title: "Keep working: what it already does and must not lose" }];
  return (
    <Stack gap="lg">
      <Card withBorder padding="md">
        <Group justify="space-between" align="flex-start" wrap="nowrap">
          <Stack gap={6}>
            <Title order={4}>Check the tests</Title>
            <Text size="sm">
              These {tests.tests.length} tests are how MCC understood your request. Edit or remove any that miss the point. This is the only time it stops to ask you.
            </Text>
            {tests.notes && (
              <Text size="sm" c="dimmed">
                The test writer's notes: {tests.notes}
              </Text>
            )}
          </Stack>
          <Button onClick={() => setApproving(true)} disabled={problems.length > 0 || save.isPending}>
            Approve and start…
          </Button>
        </Group>
        {problems.length > 0 && (
          <Alert color="yellow" icon={<IconAlertTriangle />} title="Fix these before starting" mt="sm">
            <List size="sm">
              {problems.map((p) => (
                <List.Item key={p}>{p}</List.Item>
              ))}
            </List>
          </Alert>
        )}
        {removed && (
          <Group gap="xs" mt="sm">
            <Text size="sm">Removed “{removed.title}”.</Text>
            <Button size="compact-sm" variant="light" leftSection={<IconArrowBackUp size={14} />} loading={save.isPending} onClick={() => save.mutate(removed.before, { onSuccess: () => setRemoved(null) })}>
              Undo
            </Button>
          </Group>
        )}
        {!editing && <Refused error={save.error} title="Couldn't save the tests" />}
      </Card>

      {(ruleChanges.length > 0 || permissions.length > 0) && (
        <Card withBorder padding="md">
          <Stack gap="md">
            {ruleChanges.length > 0 && (
              <div>
                <Title order={4}>Rules your request changes</Title>
                <Text size="sm" mb="xs">
                  The tool follows these rules now. Your request replaces them, so check that this is what you meant.
                </Text>
                <RuleChanges tests={tests} />
              </div>
            )}
            {permissions.length > 0 && (
              <div>
                <Title order={4}>New permissions it needs</Title>
                <Text size="sm" mb="xs">
                  The tool isn't allowed to do this yet. Tick what you want to allow.
                </Text>
                <PermissionChoices tests={tests} allowed={allowed} onChange={setAllowed} />
              </div>
            )}
            <PermissionWarning toolId={detail.session.tool_id} permissions={permissions.filter((p) => allowed.includes(p.id))} />
          </Stack>
        </Card>
      )}

      {sections.map((section) => {
        const list = tests.tests.filter((t) => t.goal === section.id);
        return (
          <section key={section.id} aria-label={section.title}>
            <Group gap="xs" mb="xs">
              <Title order={5}>{section.title}</Title>
              <Badge variant="default">{plural(list.length, "test")}</Badge>
            </Group>
            <Stack gap="sm">
              {list.map((t) => (
                <Card key={t.id} withBorder padding="sm">
                  <Group justify="space-between" align="flex-start" wrap="nowrap">
                    <Stack gap={6} style={{ minWidth: 0 }}>
                      <Group gap="xs">
                        <Text fw={600} size="sm">
                          {t.title}
                        </Text>
                        {testsWith([t], allowed).length === 0 && (
                          <Badge variant="light" color="orange" tt="none">
                            left out: needs a permission you haven't allowed
                          </Badge>
                        )}
                      </Group>
                      <TestSituation test={t} />
                      <Text size="xs" c="dimmed">
                        A good answer:
                      </Text>
                      <ExpectationList expectations={t.expectations} />
                    </Stack>
                    <Group gap={4} wrap="nowrap">
                      <ActionIcon variant="subtle" aria-label={`Edit ${t.title}`} onClick={() => { save.reset(); setEditing(t); }}>
                        <IconEdit size={18} />
                      </ActionIcon>
                      <ActionIcon variant="subtle" color="red" aria-label={`Remove ${t.title}`} disabled={save.isPending} onClick={() => remove(t)}>
                        <IconTrash size={18} />
                      </ActionIcon>
                    </Group>
                  </Group>
                </Card>
              ))}
            </Stack>
          </section>
        );
      })}

      {editing && (
        <EditTest
          key={editing.id}
          test={editing}
          saving={save.isPending}
          error={save.error}
          onClose={() => setEditing(null)}
          onSave={(test) =>
            save.mutate(
              { ...tests, tests: tests.tests.map((t) => (t.id === test.id ? test : t)) },
              {
                onSuccess: () => {
                  setEditing(null);
                  setRemoved(null);
                },
              },
            )
          }
        />
      )}
      <ApproveModal detail={detail} tests={tests} allowed={allowed} opened={approving} onClose={() => setApproving(false)} />
    </Stack>
  );
}
