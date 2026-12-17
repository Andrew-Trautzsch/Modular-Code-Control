import { Alert, Checkbox, Code, List, Stack, Text } from "@mantine/core";
import { IconAlertTriangle } from "@tabler/icons-react";
import { useToolPipelines } from "../../api/queries";
import type { Permission, TestSet } from "./shared";

const readsHistory = /^git (log|blame|show|diff|status|ls-files)( |$)/;

/** Permissions that deserve a real warning: changing files, or running anything but git commands that only look. */
const isBig = (p: Permission) => p.ability !== "run" || !(p.commands ?? []).every((c) => readsHistory.test(c));

/** A permission in words, e.g. "Run `git log`, `git blame`". */
export function PermissionName({ permission: p }: { permission: Permission }) {
  return p.ability === "run" ? (
    <>
      Run{" "}
      {(p.commands ?? []).map((c, i) => (
        <span key={c}>
          {i > 0 && ", "}
          <Code>{c}</Code>
        </span>
      ))}
    </>
  ) : (
    <>Change files</>
  );
}

/** Which pipelines would get the permission too: it belongs to the tool, not to this session. */
function UsedBy({ toolId }: { toolId: string }) {
  const pipelines = useToolPipelines(toolId);
  if (!pipelines.data) {
    return pipelines.error ? <>Couldn't look up which of your pipelines use {toolId}: {pipelines.error.message}</> : null;
  }

  return pipelines.data.length === 0 ? (
    <>None of your published pipelines use {toolId} yet.</>
  ) : (
    <>
      Your pipelines that use {toolId}: <b>{pipelines.data.map((p) => (p.repo ? `${p.name} (${p.repo})` : p.name)).join(", ")}</b>. They get it too once you promote,
      unless they ask for an older version.
    </>
  );
}

/** What the permissions allow, in plain words, with a stronger warning for the big ones. */
export function PermissionWarning({ toolId, permissions }: { toolId: string; permissions: Permission[] }) {
  if (permissions.length === 0) {
    return null;
  }

  const edits = permissions.some((p) => p.ability === "edit");
  const commands = permissions.flatMap((p) => p.commands ?? []);
  const big = permissions.some(isBig);
  return (
    <Alert color={big ? "orange" : "blue"} icon={big ? <IconAlertTriangle /> : undefined} title={big ? "This lets the tool do more on your computer" : "What this allows"}>
      <Stack gap={6}>
        {edits && <Text size="sm">It can create, change, and delete files in the folder a pipeline works in.</Text>}
        {commands.length > 0 && (
          <Text size="sm">
            It can run {commands.map((c) => `“${c}”`).join(", ")} with any options, and no other new commands.
            {!commands.every((c) => readsHistory.test(c)) && " A command like that can run code from the project it's working on."}
          </Text>
        )}
        <Text size="sm">
          <UsedBy toolId={toolId} />
        </Text>
      </Stack>
    </Alert>
  );
}

/** The current rules the request replaces: for information, since replacing them is what was asked for. */
export function RuleChanges({ tests }: { tests: TestSet }) {
  return (
    <List size="sm" spacing={6} aria-label="Rules your request changes">
      {(tests.rule_changes ?? []).map((r) => (
        <List.Item key={r.current}>
          <Text span size="sm" c="dimmed">
            Now: “{r.current}”
          </Text>
          <Text size="sm">Will be: {r.becomes}</Text>
        </List.Item>
      ))}
    </List>
  );
}

/** A tick box per new permission, off until the person allows it. */
export function PermissionChoices({ tests, allowed, onChange }: { tests: TestSet; allowed: string[]; onChange: (allowed: string[]) => void }) {
  return (
    <Checkbox.Group value={allowed} onChange={onChange} aria-label="New permissions">
      <Stack gap="xs">
        {(tests.permissions ?? []).map((p) => {
          const needing = tests.tests.filter((t) => t.needs?.includes(p.id)).length;
          return (
            <Checkbox
              key={p.id}
              value={p.id}
              label={<PermissionName permission={p} />}
              description={`${p.why} ${needing === 1 ? "1 test needs" : `${needing} tests need`} it, and ${needing === 1 ? "is" : "are"} left out if you don't allow it.`}
            />
          );
        })}
      </Stack>
    </Checkbox.Group>
  );
}
