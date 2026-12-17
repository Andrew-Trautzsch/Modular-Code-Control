import {
  ActionIcon,
  Alert,
  Anchor,
  Breadcrumbs,
  Button,
  Checkbox,
  Group,
  List,
  Loader,
  Modal,
  MultiSelect,
  Paper,
  SegmentedControl,
  Select,
  SimpleGrid,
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
import { useSaveCandidate, useTool, useToolCheck, useToolFiles, useTools } from "../api/queries";
import { CommitField } from "../components/CommitField";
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
import {
  abilities,
  abilityHelp,
  copyToolFiles,
  formatHelp,
  newToolFiles,
  newToolIdProblem,
  outputFormats,
  parseManifest,
  setAbilities,
  setCommands,
  setFormat,
  setInputs,
  setSchema,
  starterSchema,
  toolInputs,
} from "../lib/toolManifest";
import { editYaml, setValue } from "../lib/yamlEdit";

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

const defaultSchemaPath = "output.schema.json";

/**
 * tool.yaml's v2 settings as a form: description, model, abilities, inputs, and output. Each change rewrites tool.yaml
 * in place (comments kept), so the form and the code editor below it always agree.
 */
function ManifestForm({ yaml, paths, onChange, onAddFile }: {
  yaml: string;
  paths: string[];
  onChange: (yaml: string) => void;
  onAddFile: (path: string, content: string) => void;
}) {
  const parsed = parseManifest(yaml);
  if (!parsed.ok) {
    return (
      <Alert color="yellow" icon={<IconAlertTriangle />}>
        tool.yaml can't be read ({parsed.error}), so its form is hidden until it can.
      </Alert>
    );
  }

  const view = parsed.view;
  const edit = (...edits: Parameters<typeof editYaml>[1][]) => onChange(edits.reduce((text, e) => editYaml(text, e), yaml));
  const structured = view.format !== "text";
  const missingSchema = structured && view.schema && !paths.includes(view.schema) ? view.schema : null;

  return (
    <Paper withBorder p="sm" aria-label="tool.yaml settings" role="group">
      <SimpleGrid cols={{ base: 1, md: 2 }} spacing="md">
        <CommitField
          key={`description:${view.description}`}
          label="Description"
          description="One sentence: what the tool does"
          value={view.description}
          onCommit={(v) => edit(setValue(["description"], v))}
        />
        <CommitField
          key={`model:${view.model ?? ""}`}
          label="Model"
          description="The model it prefers; a pipeline can override it. Empty: the pipeline's"
          value={view.model ?? ""}
          data={["haiku", "sonnet", "opus"]}
          onCommit={(v) => edit(setValue(["model"], v || null))}
        />
        <Checkbox.Group
          label="Abilities"
          description="What the agent can do. None: it only answers from its input"
          value={view.abilities}
          onChange={(values) => {
            // Only a tool that may run commands can list them.
            const keep = values.includes("run") || view.commands === null;
            edit(setAbilities(abilities.filter((a) => values.includes(a))), ...(keep ? [] : [setCommands([])]));
          }}
        >
          <Stack gap={4} mt={6}>
            {abilities.map((a) => (
              <Checkbox key={a} value={a} label={a} description={abilityHelp[a]} />
            ))}
            {view.abilities.includes("run") && (
              <CommitField
                key={`commands:${view.commands?.join() ?? ""}`}
                label="Only these commands"
                description="Separated by commas, e.g. git log, npm test. Each is allowed with any options. Empty: any command"
                value={view.commands?.join(", ") ?? ""}
                onCommit={(v) => edit(setCommands(v.split(",").map((c) => c.trim()).filter(Boolean)))}
              />
            )}
          </Stack>
        </Checkbox.Group>
        <Stack gap="sm">
          <MultiSelect
            label="Inputs"
            description="What MCC prepares for it (GitHub data is fetched by MCC; the agent never gets a token)"
            data={toolInputs}
            value={view.inputs}
            onChange={(values) => edit(setInputs(values))}
          />
          <Select
            label="Output"
            description={formatHelp[view.format as keyof typeof formatHelp] ?? ""}
            data={[...outputFormats]}
            value={view.format}
            allowDeselect={false}
            onChange={(format) => {
              if (!format) return;
              // Structured output needs a schema file; text output can't have one.
              if (format === "text") edit(setFormat(format), setSchema(null));
              else edit(setFormat(format), setSchema(view.schema ?? defaultSchemaPath));
            }}
          />
          {structured && (
            <CommitField
              key={`schema:${view.schema ?? ""}`}
              label="Schema file"
              description="The JSON Schema its answer must match, in the tool's folder"
              value={view.schema ?? ""}
              onCommit={(v) => edit(setSchema(v || null))}
            />
          )}
          {missingSchema && (
            <Group gap="xs">
              <Text size="sm" c="yellow.8">
                {missingSchema} doesn't exist yet.
              </Text>
              <Button size="xs" variant="light" onClick={() => onAddFile(missingSchema, starterSchema)}>
                Create it
              </Button>
            </Group>
          )}
        </Stack>
      </SimpleGrid>
    </Paper>
  );
}

interface EditorProps {
  toolId: string;
  versions: Version[];
  /** The version the edit starts from; undefined for a new tool. */
  base?: Version;
  /** The files to start from. */
  baseFiles: ToolFile[];
  /** False when the base version's files were rebuilt from a run's snapshot. */
  complete?: boolean;
  /** For a new tool: what it started from, e.g. "a blank tool". */
  startLabel?: string;
}

function Editor({ toolId, versions, base, baseFiles, complete = true, startLabel }: EditorProps) {
  const navigate = useNavigate();
  const isNew = !base;
  const initial = useMemo(() => (isNew ? orderFiles(baseFiles) : startingFiles(baseFiles, versions)), [isNew, baseFiles, versions]);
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
  const changes = compareFiles(baseFiles, files);

  // Content changes other than the version number: a new version that only renumbers the old one isn't worth saving.
  // A new tool is new content however much it was changed.
  const baseVersion = readManifestVersion(baseFiles.find((f) => f.path === manifestPath)?.content ?? "");
  const renumbered = baseVersion && manifest ? files.map((f) => (f === manifest ? { ...f, content: setManifestVersion(f.content, baseVersion) } : f)) : files;
  const changedContent = isNew || [...compareFiles(baseFiles, renumbered).values()].some((c) => c !== "unchanged");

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
      { files, base_version_id: base?.id ?? null },
      {
        onSuccess: (saved) => {
          unsaved.allowLeaving();
          void navigate(`/tools/${toolId}?version=${saved.version_id}`, {
            state: {
              saved: !saved.changed
                ? `${saved.version} was already saved with this content.`
                : isNew
                  ? `Created ${toolId} ${saved.version} as a candidate. Add it to a pipeline by its exact version to try it, then promote it when it's ready.`
                  : `Saved ${saved.version} as a candidate. Compare it under Changes, then promote it when it's ready.`,
            },
          });
        },
      },
    );

  const addFile = (path: string, content = "") => {
    setFiles((current) => [...current, { path, content, encoding: "utf-8" }]);
    setActive(path);
    setMode("edit");
  };

  const shown = files.find((f) => f.path === active) ?? files[0];
  const removed = [...changes].filter(([, c]) => c === "removed").map(([p]) => p);
  const errorFile = (path: string) => files.find((f) => path === f.path || path.startsWith(`${f.path}:`))?.path;

  return (
    <>
      <Breadcrumbs mb="sm">
        <Anchor component={Link} to="/tools" size="sm">
          Tools
        </Anchor>
        {base ? (
          <Anchor component={Link} to={`/tools/${toolId}?version=${base.id}`} size="sm">
            {toolId}
          </Anchor>
        ) : null}
        <Text size="sm">{base ? "Edit" : "New"}</Text>
      </Breadcrumbs>
      <Group justify="space-between" align="flex-start" mb="md">
        <Stack gap={4}>
          <Title order={2}>{base ? `Edit ${toolId}` : `New tool ${toolId}`}</Title>
          <Group gap={6}>
            <Text size="sm" c="dimmed">
              Starting from {base ? base.version : startLabel}
            </Text>
            {base && <VersionStatusBadge status={base.status} />}
          </Group>
        </Stack>
        <Group gap="xs">
          <Button variant="default" component={Link} to={base ? `/tools/${toolId}?version=${base.id}` : "/tools"}>
            Cancel
          </Button>
          <Tooltip label="Fix the problems first" disabled={canSave || !result || result.valid}>
            <Button onClick={submit} disabled={!canSave} loading={save.isPending}>
              Save as candidate
            </Button>
          </Tooltip>
        </Group>
      </Group>

      {!complete && base && (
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
            { value: "changes", label: base ? `Changes from ${base.version}` : "Changes from the start" },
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
            <>
              {shown.path === manifestPath && (
                <ManifestForm yaml={shown.content} paths={files.map((f) => f.path)} onChange={(content) => update(manifestPath, content)} onAddFile={addFile} />
              )}
              <CodeEditor
              path={`edit/${toolId}/${shown.path}`}
              value={shown.content}
              language={languageFor(shown.path)}
              label={shown.path}
              onChange={(content) => update(shown.path, content)}
              />
            </>
          ) : (
            <CodeDiff
              original={baseFiles.find((f) => f.path === shown.path)?.content ?? ""}
              modified={shown.content}
              language={languageFor(shown.path)}
              originalLabel={`${shown.path} in ${base ? base.version : "the start"}`}
              modifiedLabel={`${shown.path} (your edit)`}
            />
          )}
        </Stack>
      )}

      <AddFileModal
        opened={adding}
        existing={files.map((f) => f.path)}
        onClose={() => setAdding(false)}
        onAdd={(path) => addFile(path)}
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
            {(baseFiles) => (
              <Editor key={base.id} toolId={detail.id} versions={detail.versions} base={base} baseFiles={baseFiles.files} complete={baseFiles.complete} />
            )}
          </QueryState>
        );
      }}
    </QueryState>
  );
}

interface Started {
  id: string;
  files: ToolFile[];
  label: string;
}

/**
 * Creates a tool: pick an id and a starting point (a blank tool, or a copy of any saved tool version), then edit it like
 * any tool and save it as a candidate. `?from=<tool id>&version=<version id>` starts from a copy.
 */
export function NewToolPage() {
  const [search] = useSearchParams();
  const tools = useTools();
  const [id, setId] = useState("");
  const [touched, setTouched] = useState(false);
  const [start, setStart] = useState<"blank" | "copy">(search.get("from") ? "copy" : "blank");
  const [source, setSource] = useState<string | null>(search.get("from"));
  const [chosenVersion, setChosenVersion] = useState<string | null>(search.get("version"));
  const [started, setStarted] = useState<Started | null>(null);

  const library = tools.data ?? [];
  const sourceTool = library.find((t) => t.id === source);
  const copyable = (sourceTool?.versions ?? []).filter((v) => v.has_content);
  const defaultVersion = copyable.find((v) => v.status === "live") ?? copyable[0];
  const versionId = start === "copy" ? (chosenVersion && copyable.some((v) => v.id === chosenVersion) ? chosenVersion : (defaultVersion?.id ?? null)) : null;
  const sourceFiles = useToolFiles(source ?? "", versionId);
  const problem = newToolIdProblem(id.trim(), library.map((t) => t.id));

  if (started) {
    return <Editor key={started.id} toolId={started.id} versions={[]} baseFiles={started.files} startLabel={started.label} />;
  }

  const begin = () => {
    setTouched(true);
    const toolId = id.trim();
    if (problem) return;
    if (start === "blank") {
      setStarted({ id: toolId, files: newToolFiles(toolId), label: "a blank tool" });
    } else if (sourceFiles.data && sourceTool) {
      const version = copyable.find((v) => v.id === versionId);
      setStarted({ id: toolId, files: copyToolFiles(sourceFiles.data.files, toolId), label: `a copy of ${sourceTool.id} ${version?.version ?? ""}`.trim() });
    }
  };

  return (
    <>
      <Breadcrumbs mb="sm">
        <Anchor component={Link} to="/tools" size="sm">
          Tools
        </Anchor>
        <Text size="sm">New</Text>
      </Breadcrumbs>
      <Title order={2} mb="md">
        New tool
      </Title>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          begin();
        }}
      >
        <Stack maw={520}>
          <TextInput
            label="Tool id"
            description="Lowercase words joined by hyphens, e.g. dependency-review. It can't change later."
            value={id}
            onChange={(e) => setId(e.currentTarget.value)}
            error={touched ? problem : null}
            data-autofocus
          />
          <div>
            <Text size="sm" fw={500} mb={4}>
              Start from
            </Text>
            <SegmentedControl
              value={start}
              onChange={(v) => setStart(v as "blank" | "copy")}
              data={[
                { value: "blank", label: "A blank tool" },
                { value: "copy", label: "A copy of a tool" },
              ]}
              aria-label="Start from"
            />
          </div>
          {start === "copy" && (
            <SimpleGrid cols={2}>
              <Select
                label="Tool"
                placeholder="Pick a tool"
                data={library.filter((t) => t.versions.some((v) => v.has_content)).map((t) => t.id)}
                value={source}
                onChange={(v) => {
                  setSource(v);
                  setChosenVersion(null);
                }}
                searchable
              />
              <Select
                label="Version"
                data={copyable.map((v) => ({ value: v.id, label: `${v.version} (${v.status})` }))}
                value={versionId}
                onChange={setChosenVersion}
                disabled={!sourceTool}
              />
            </SimpleGrid>
          )}
          <Text size="sm" c="dimmed">
            {start === "blank"
              ? "A tool that reads the repository and answers in text. Set its abilities, inputs, and output in the form above tool.yaml."
              : "Its files under the new id, at version 0.1.0. Copying a findings tool (like security-review) gives you its output schema."}
          </Text>
          <Group>
            <Button type="submit" disabled={start === "copy" && !sourceFiles.data} loading={start === "copy" && !!versionId && sourceFiles.isLoading}>
              Start editing
            </Button>
            <Button variant="default" component={Link} to="/tools">
              Cancel
            </Button>
          </Group>
        </Stack>
      </form>
    </>
  );
}
