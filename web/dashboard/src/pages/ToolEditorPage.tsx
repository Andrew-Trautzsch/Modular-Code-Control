import {
  ActionIcon,
  Alert,
  Anchor,
  Breadcrumbs,
  Button,
  Group,
  List,
  Loader,
  Modal,
  SegmentedControl,
  Stack,
  Tabs,
  Text,
  TextInput,
  Title,
  Tooltip,
} from "@mantine/core";
import { useDebouncedValue } from "@mantine/hooks";
import { IconAlertTriangle, IconCheck, IconFilePlus, IconTrash } from "@tabler/icons-react";
import { useMemo, useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import type { Schemas } from "../api/client";
import { useSaveCandidate, useTool, useToolCheck, useToolFiles } from "../api/queries";
import { QueryState } from "../components/QueryState";
import { useUnsavedChanges } from "../components/UnsavedChanges";
import { VersionStatusBadge } from "../components/StatusBadges";
import { CodeDiff, CodeEditor } from "../editor";
import {
  compareFiles,
  hasManifestVersion,
  isRequiredFile,
  languageFor,
  manifestPath,
  newFileProblem,
  nextFreeVersion,
  orderFiles,
  readManifestVersion,
  setManifestVersion,
  skillPath,
  type ToolFile,
} from "../lib/toolFiles";

type Version = Schemas["ToolVersionDetail"];

/** How long typing has to pause before the edit is validated on the server. */
export const validateDelayMs = 500;

const marker = { added: " +", modified: " •", removed: "", unchanged: "" } as const;

function AddFileModal({ opened, existing, onAdd, onClose }: { opened: boolean; existing: string[]; onAdd: (path: string) => void; onClose: () => void }) {
  const [path, setPath] = useState("");
  const [touched, setTouched] = useState(false);
  const problem = newFileProblem(path, existing);
  const close = () => {
    setPath("");
    setTouched(false);
    onClose();
  };

  return (
    <Modal opened={opened} onClose={close} title="Add a file">
      <form
        onSubmit={(e) => {
          e.preventDefault();
          setTouched(true);
          if (!problem) {
            onAdd(path.trim());
            close();
          }
        }}
      >
        <Stack>
          <TextInput
            label="Path in the tool's folder"
            placeholder="references/checklist.md"
            value={path}
            onChange={(e) => setPath(e.currentTarget.value)}
            error={touched ? problem : null}
            data-autofocus
          />
          <Group justify="flex-end">
            <Button variant="default" onClick={close}>
              Cancel
            </Button>
            <Button type="submit">Add</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}

/** The files of `base` with tool.yaml's version moved to the next free version, so saving creates a new version. */
function startingFiles(base: ToolFile[], versions: Version[]): ToolFile[] {
  return orderFiles(base).map((file) => {
    if (file.path !== manifestPath) {
      return file;
    }

    const current = readManifestVersion(file.content);
    const next = current ? nextFreeVersion(current, versions.map((v) => v.version)) : null;
    return next ? { ...file, content: setManifestVersion(file.content, next) } : file;
  });
}

interface EditorProps {
  toolId: string;
  versions: Version[];
  base: Version;
  baseFiles: Schemas["ToolVersionFiles"];
}

function Editor({ toolId, versions, base, baseFiles }: EditorProps) {
  const navigate = useNavigate();
  const initial = useMemo(() => startingFiles(baseFiles.files, versions), [baseFiles, versions]);
  const [files, setFiles] = useState(initial);
  const [active, setActive] = useState(files.some((f) => f.path === skillPath) ? skillPath : (files[0]?.path ?? ""));
  const [mode, setMode] = useState<"edit" | "changes">("edit");
  const [adding, setAdding] = useState(false);
  const save = useSaveCandidate(toolId);

  const [checked] = useDebouncedValue(files, validateDelayMs);
  const check = useToolCheck(toolId, checked);
  const checking = checked !== files || check.isFetching;

  const manifest = files.find((f) => f.path === manifestPath);
  const version = manifest ? readManifestVersion(manifest.content) : null;
  const dirty = files !== initial;
  const changes = compareFiles(baseFiles.files, files);

  // Content changes other than the version number: a new version that only renumbers the old one isn't worth saving.
  const baseVersion = readManifestVersion(baseFiles.files.find((f) => f.path === manifestPath)?.content ?? "");
  const renumbered = baseVersion && manifest ? files.map((f) => (f === manifest ? { ...f, content: setManifestVersion(f.content, baseVersion) } : f)) : files;
  const changedContent = [...compareFiles(baseFiles.files, renumbered).values()].some((c) => c !== "unchanged");

  const result = checking ? undefined : check.data;
  const clash = result?.valid
    ? versions.find((v) => v.version === result.version && v.status !== "observed" && v.content_hash !== result.content_hash)
    : undefined;
  const identical = result?.valid ? versions.find((v) => v.content_hash === result.content_hash && v.status !== "observed") : undefined;
  const canSave = !!result?.valid && !clash && !identical && changedContent && !save.isPending;

  const unsaved = useUnsavedChanges(dirty);

  const update = (path: string, content: string) =>
    setFiles((current) => current.map((f) => (f.path === path && f.content !== content ? { ...f, content } : f)));

  const remove = (path: string) => {
    setFiles((current) => current.filter((f) => f.path !== path));
    setActive(manifestPath);
  };

  const submit = () =>
    save.mutate(
      { files, base_version_id: base.id },
      {
        onSuccess: (saved) => {
          unsaved.allowLeaving();
          void navigate(`/tools/${toolId}?version=${saved.version_id}`, {
            state: {
              saved: saved.changed
                ? `Saved ${saved.version} as a candidate. Compare it under Changes, then promote it when it's ready.`
                : `${saved.version} was already saved with this content.`,
            },
          });
        },
      },
    );

  const shown = files.find((f) => f.path === active) ?? files[0];
  const removed = [...changes].filter(([, c]) => c === "removed").map(([p]) => p);
  const errorFile = (path: string) => files.find((f) => path === f.path || path.startsWith(`${f.path}:`))?.path;

  return (
    <>
      <Breadcrumbs mb="sm">
        <Anchor component={Link} to="/tools" size="sm">
          Tools
        </Anchor>
        <Anchor component={Link} to={`/tools/${toolId}?version=${base.id}`} size="sm">
          {toolId}
        </Anchor>
        <Text size="sm">Edit</Text>
      </Breadcrumbs>
      <Group justify="space-between" align="flex-start" mb="md">
        <Stack gap={4}>
          <Title order={2}>Edit {toolId}</Title>
          <Group gap={6}>
            <Text size="sm" c="dimmed">
              Starting from {base.version}
            </Text>
            <VersionStatusBadge status={base.status} />
          </Group>
        </Stack>
        <Group gap="xs">
          <Button variant="default" component={Link} to={`/tools/${toolId}?version=${base.id}`}>
            Cancel
          </Button>
          <Tooltip label="Fix the problems first" disabled={canSave || !result || result.valid}>
            <Button onClick={submit} disabled={!canSave} loading={save.isPending}>
              Save as candidate
            </Button>
          </Tooltip>
        </Group>
      </Group>

      {!baseFiles.complete && (
        <Alert color="yellow" icon={<IconAlertTriangle />} mb="sm">
          {base.version} was only seen in a run, so its files are rebuilt from the run's snapshot. Any other files it had
          aren't known; add them before saving if it needs them.
        </Alert>
      )}

      <Group gap="md" mb="sm" align="flex-end">
        <TextInput
          label="Version"
          description="Saved versions never change, so an edit gets a new number"
          w={260}
          value={version ?? ""}
          disabled={!manifest || !hasManifestVersion(manifest.content)}
          onChange={(e) => manifest && update(manifestPath, setManifestVersion(manifest.content, e.currentTarget.value.trim()))}
          error={clash ? `${clash.version} is already saved with different content` : undefined}
        />
        <SegmentedControl
          value={mode}
          onChange={(v) => setMode(v as "edit" | "changes")}
          data={[
            { value: "edit", label: "Edit" },
            { value: "changes", label: `Changes from ${base.version}` },
          ]}
        />
        <Button variant="default" leftSection={<IconFilePlus size={16} />} onClick={() => setAdding(true)}>
          Add file
        </Button>
      </Group>

      <ValidationStatus
        checking={checking}
        error={check.error}
        result={result}
        identical={identical}
        changedContent={changedContent}
        saveError={save.error}
        onPath={(path) => {
          const file = errorFile(path);
          if (file) setActive(file);
        }}
      />

      <Tabs value={shown?.path ?? null} onChange={(p) => p && setActive(p)} mt="sm">
        <Tabs.List>
          {files.map((f) => (
            <Tabs.Tab key={f.path} value={f.path} ff="monospace" fz="xs">
              {f.path}
              {marker[changes.get(f.path) ?? "unchanged"]}
            </Tabs.Tab>
          ))}
        </Tabs.List>
      </Tabs>
      {removed.length > 0 && (
        <Text size="xs" c="dimmed" mt={4}>
          Removed: {removed.join(", ")}
        </Text>
      )}

      {shown && (
        <Stack gap={4} mt="xs">
          {!isRequiredFile(shown.path) && (
            <Group justify="flex-end">
              <Tooltip label={`Delete ${shown.path}`}>
                <ActionIcon variant="subtle" color="red" aria-label={`Delete ${shown.path}`} onClick={() => remove(shown.path)}>
                  <IconTrash size={16} />
                </ActionIcon>
              </Tooltip>
            </Group>
          )}
          {shown.encoding === "base64" ? (
            <Text size="sm" c="dimmed">
              Binary file; it's kept as it is.
            </Text>
          ) : mode === "edit" ? (
            <CodeEditor
              path={`edit/${toolId}/${shown.path}`}
              value={shown.content}
              language={languageFor(shown.path)}
              label={shown.path}
              onChange={(content) => update(shown.path, content)}
            />
          ) : (
            <CodeDiff
              original={baseFiles.files.find((f) => f.path === shown.path)?.content ?? ""}
              modified={shown.content}
              language={languageFor(shown.path)}
              originalLabel={`${shown.path} in ${base.version}`}
              modifiedLabel={`${shown.path} (your edit)`}
            />
          )}
        </Stack>
      )}

      <AddFileModal
        opened={adding}
        existing={files.map((f) => f.path)}
        onClose={() => setAdding(false)}
        onAdd={(path) => {
          setFiles((current) => [...current, { path, content: "", encoding: "utf-8" }]);
          setActive(path);
          setMode("edit");
        }}
      />

      {unsaved.prompt}
    </>
  );
}

interface ValidationStatusProps {
  checking: boolean;
  error: Error | null;
  result: Schemas["ToolCheckResponse"] | undefined;
  identical: Version | undefined;
  changedContent: boolean;
  saveError: Error | null;
  onPath: (path: string) => void;
}

function ValidationStatus({ checking, error, result, identical, changedContent, saveError, onPath }: ValidationStatusProps) {
  if (saveError) {
    return (
      <Alert color="red" icon={<IconAlertTriangle />} title="Not saved">
        {saveError.message}
      </Alert>
    );
  }

  if (checking || !result) {
    return error && !checking ? (
      <Alert color="red" icon={<IconAlertTriangle />}>
        Couldn't validate: {error.message}
      </Alert>
    ) : (
      <Group gap="xs" h={36}>
        <Loader size="xs" />
        <Text size="sm" c="dimmed">
          Checking…
        </Text>
      </Group>
    );
  }

  if (!result.valid) {
    return (
      <Alert color="red" icon={<IconAlertTriangle />} title={`${result.errors.length === 1 ? "1 problem" : `${result.errors.length} problems`}`}>
        <List size="sm">
          {result.errors.map((e) => (
            <List.Item key={`${e.path}:${e.message}`}>
              {e.path ? (
                <Anchor component="button" type="button" size="sm" ff="monospace" onClick={() => onPath(e.path)}>
                  {e.path}
                </Anchor>
              ) : null}
              {e.path ? ": " : ""}
              {e.message}
            </List.Item>
          ))}
        </List>
      </Alert>
    );
  }

  if (identical) {
    return (
      <Alert color="yellow" icon={<IconAlertTriangle />}>
        Identical to version {identical.version}: nothing new to save.
      </Alert>
    );
  }

  return (
    <Alert color="teal" icon={<IconCheck />}>
      <Text size="sm">
        Valid: {result.tool_id} {result.version}
        <Text span size="xs" c="dimmed" ff="monospace" ml={8}>
          {result.content_hash?.slice(0, 12)}
        </Text>
        {!changedContent && (
          <Text span size="sm" c="dimmed">
            {" "}
            · no changes yet
          </Text>
        )}
      </Text>
    </Alert>
  );
}

/** Edits a tool, starting from `?from=<version id>` (the live version by default), and saves it as a candidate. */
export function ToolEditorPage() {
  const { id = "" } = useParams();
  const [search] = useSearchParams();
  const tool = useTool(id);
  const live = tool.data?.versions.find((v) => v.status === "live");
  const fromId = search.get("from") ?? live?.id ?? tool.data?.versions[0]?.id;
  const files = useToolFiles(id, fromId);

  return (
    <QueryState query={tool}>
      {(detail) => {
        const base = detail.versions.find((v) => v.id === fromId);
        if (!base) {
          return (
            <Alert color="red" icon={<IconAlertTriangle />} title="Nothing to edit">
              {detail.id} has no version {fromId ? "with that id" : "yet"}.
            </Alert>
          );
        }

        return (
          <QueryState query={files}>
            {(baseFiles) => <Editor key={base.id} toolId={detail.id} versions={detail.versions} base={base} baseFiles={baseFiles} />}
          </QueryState>
        );
      }}
    </QueryState>
  );
}
