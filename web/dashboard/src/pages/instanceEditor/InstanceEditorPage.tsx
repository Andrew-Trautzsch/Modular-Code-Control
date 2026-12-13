import {
  Alert,
  Anchor,
  Autocomplete,
  Badge,
  Breadcrumbs,
  Button,
  Group,
  List,
  Loader,
  Modal,
  Stack,
  Tabs,
  Text,
  TextInput,
  Title,
  Tooltip,
} from "@mantine/core";
import { useDebouncedValue } from "@mantine/hooks";
import { IconAlertTriangle, IconCheck, IconInfoCircle } from "@tabler/icons-react";
import { useMemo, useState } from "react";
import { Link, useNavigate, useParams, useSearchParams } from "react-router";
import type { Schemas } from "../../api/client";
import {
  useDelivery,
  useInstance,
  useInstanceConfigCheck,
  useInstances,
  useInstanceVersion,
  useSaveInstanceConfig,
  useTools,
} from "../../api/queries";
import { ExternalLink } from "../../components/ExternalLink";
import { QueryState } from "../../components/QueryState";
import { useUnsavedChanges } from "../../components/UnsavedChanges";
import { CodeDiff, CodeEditor } from "../../editor";
import { errorLocation, newPipelineYaml, parsePipeline } from "../../lib/pipelineYaml";
import { type Edit, editYaml } from "../../lib/yamlEdit";
import { type BoardProblems, PipelineBoard } from "./PipelineBoard";
import { SettingsForm } from "./SettingsForm";

/** How long editing has to pause before the config is validated on the server. */
export const validateDelayMs = 500;

const repoPattern = /^[A-Za-z0-9_.-]+\/[A-Za-z0-9_.-]+$/;

type Tab = "pipeline" | "settings" | "yaml" | "changes";

interface EditorProps {
  /** The instance being edited; undefined for a new one. */
  instance?: Schemas["InstanceSummary"];
  baseYaml: string;
  /** The version the edit starts from, for display. */
  from?: Schemas["InstanceVersionDetail"];
}

function push<K>(map: Map<K, string[]>, key: K, message: string) {
  map.set(key, [...(map.get(key) ?? []), message]);
}

function problemsFrom(check: Schemas["InstanceCheckResponse"] | undefined): BoardProblems {
  const problems: BoardProblems = { car: new Map(), step: new Map(), tool: new Map(), warnings: new Map() };
  for (const error of check?.errors ?? []) {
    const at = errorLocation(error.path);
    if (!at) continue;
    const message = at.field ? `${at.field}: ${error.message}` : error.message;
    if (at.step === undefined) push(problems.car, at.car, message);
    else if (at.tool === undefined) push(problems.step, `${at.car}/${at.step}`, message);
    else push(problems.tool, `${at.car}/${at.step}/${at.tool}`, message);
  }

  for (const warning of check?.warnings ?? []) {
    // Warnings start with the tool id: "x isn't published to the API", "x's live version is ...".
    const id = /^([a-z0-9-]+)(?:'s|\s)/.exec(warning)?.[1];
    if (id) push(problems.warnings, id, warning);
  }

  return problems;
}

function SaveModal({
  opened,
  onClose,
  yaml,
  repo,
  name,
  baseVersion,
  onSaved,
}: {
  opened: boolean;
  onClose: () => void;
  yaml: string;
  repo: string | null;
  name: string;
  baseVersion: number | null;
  onSaved: (version: Schemas["InstanceConfigVersion"]) => void;
}) {
  const [message, setMessage] = useState("");
  const save = useSaveInstanceConfig();
  const delivery = useDelivery();
  const result = save.data;
  const target = delivery.data?.instances;

  const close = () => {
    save.reset();
    onClose();
  };

  return (
    <Modal opened={opened} onClose={close} title={`Save ${name}`} size="lg">
      {result ? (
        <Stack>
          <Alert color="teal" icon={<IconCheck />} title={`Saved as v${result.version.version}`}>
            {result.pull_request && (
              <Text size="sm">
                {result.pull_request.reused ? "Updated" : "Opened"} pull request{" "}
                <ExternalLink href={result.pull_request.url.startsWith("https://") ? result.pull_request.url : null}>
                  #{result.pull_request.number}
                </ExternalLink>
                . Runs in the repository use the new config once it's merged; <code>mcc run</code> with the API uses it now.
              </Text>
            )}
            {result.note && <Text size="sm">{result.note}</Text>}
          </Alert>
          <Group justify="flex-end">
            <Button onClick={() => onSaved(result.version)}>Done</Button>
          </Group>
        </Stack>
      ) : (
        <form
          onSubmit={(e) => {
            e.preventDefault();
            save.mutate({ repo, yaml, base_version: baseVersion, message: message.trim() || null });
          }}
        >
          <Stack>
            <TextInput
              label="What changed"
              description="Goes into the commit, the pull request description, and the version history"
              placeholder="e.g. Pipe the discovery notes into the builders"
              value={message}
              onChange={(e) => setMessage(e.currentTarget.value)}
              data-autofocus
            />
            {repo ? (
              target?.configured ? (
                <Text size="sm">
                  First, a pull request is opened (or updated) in <b>{repo}</b> changing <code>.mcc/instances/{name}.yaml</code>. If
                  GitHub refuses, nothing is saved.
                </Text>
              ) : (
                target && (
                  <Alert color="yellow" icon={<IconAlertTriangle />}>
                    No pull request will be opened: {target.reason}. The repository's file stays as it is until you change it.
                  </Alert>
                )
              )
            ) : (
              <Text size="sm">
                This pipeline is local only, so there's no repository to open a pull request in. <code>mcc run {name}</code> picks up
                the saved version from the API.
              </Text>
            )}
            {save.error && (
              <Alert color="red" icon={<IconAlertTriangle />} title="Not saved">
                {save.error.message}
              </Alert>
            )}
            <Group justify="flex-end">
              <Button variant="default" onClick={close}>
                Cancel
              </Button>
              <Button type="submit" loading={save.isPending}>
                Save
              </Button>
            </Group>
          </Stack>
        </form>
      )}
    </Modal>
  );
}

function Status({
  parseError,
  checking,
  check,
  checkError,
  unchanged,
  renamed,
}: {
  parseError: string | null;
  checking: boolean;
  check: Schemas["InstanceCheckResponse"] | undefined;
  checkError: Error | null;
  unchanged: boolean;
  renamed: string | null;
}) {
  if (parseError) {
    return (
      <Alert color="red" icon={<IconAlertTriangle />} title="The YAML can't be read">
        {parseError} Fix it in the YAML tab; the other tabs need readable YAML.
      </Alert>
    );
  }

  if (checking || !check) {
    return checkError && !checking ? (
      <Alert color="red" icon={<IconAlertTriangle />}>
        Couldn't validate: {checkError.message}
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

  return (
    <Stack gap="xs">
      {renamed && (
        <Alert color="yellow" icon={<IconAlertTriangle />}>
          The name changed from {renamed}: saving creates a separate pipeline, and {renamed} keeps its versions and history.
        </Alert>
      )}
      {!check.valid ? (
        <Alert color="red" icon={<IconAlertTriangle />} title={check.errors.length === 1 ? "1 problem" : `${check.errors.length} problems`}>
          <List size="sm">
            {check.errors.map((e) => (
              <List.Item key={`${e.path}:${e.message}`}>
                {e.path && <code>{e.path}</code>}
                {e.path ? ": " : ""}
                {e.message}
              </List.Item>
            ))}
          </List>
        </Alert>
      ) : (
        <Alert color="teal" icon={<IconCheck />}>
          <Text size="sm">
            Valid{unchanged ? " · no changes yet" : ""}
          </Text>
        </Alert>
      )}
      {check.warnings.length > 0 && (
        <Alert color="yellow" icon={<IconInfoCircle />} title="Warnings (saving is still allowed)">
          <List size="sm">
            {check.warnings.map((w) => (
              <List.Item key={w}>{w}</List.Item>
            ))}
          </List>
        </Alert>
      )}
    </Stack>
  );
}

function Editor({ instance, baseYaml, from }: EditorProps) {
  const navigate = useNavigate();
  const tools = useTools();
  const instances = useInstances();
  const [yaml, setYaml] = useState(baseYaml);
  const [repo, setRepo] = useState(instance?.repo ?? "");
  const [tab, setTab] = useState<Tab>("pipeline");
  const [notice, setNotice] = useState<string | null>(null);
  const [saving, setSaving] = useState(false);

  const parsed = useMemo(() => parsePipeline(yaml), [yaml]);
  const [checked] = useDebouncedValue(yaml, validateDelayMs);
  const check = useInstanceConfigCheck(checked, parsed.ok);
  const checking = checked !== yaml || check.isFetching;
  const result = checking ? undefined : check.data;
  const problems = useMemo(() => problemsFrom(result), [result]);

  const dirty = yaml !== baseYaml;
  const unsaved = useUnsavedChanges(dirty, "Your config");
  const name = parsed.ok ? parsed.view.name : "";
  const renamed = instance && parsed.ok && name !== instance.name ? instance.name : null;
  const repoValue = repo.trim();
  const repoProblem = !instance && repoValue && !repoPattern.test(repoValue) ? "Use owner/name, or leave empty for local only" : null;
  const unchanged = !dirty || (!!from && result?.content_hash === from.content_hash);
  const existing = !instance && instances.data?.find((i) => i.name === name && (i.repo ?? "") === repoValue);
  const canSave = parsed.ok && !!result?.valid && !unchanged && !repoProblem;

  const edit = (change: Edit) => {
    setNotice(null);
    setYaml((current) => editYaml(current, change));
  };

  const title = instance ? `Edit ${instance.name}` : "New pipeline";
  return (
    <>
      <Breadcrumbs mb="sm">
        <Anchor component={Link} to="/instances" size="sm">
          Pipelines
        </Anchor>
        {instance && (
          <Anchor component={Link} to={`/instances/${instance.id}?tab=config`} size="sm">
            {instance.name}
          </Anchor>
        )}
        <Text size="sm">{instance ? "Edit" : "New"}</Text>
      </Breadcrumbs>
      <Group justify="space-between" align="flex-start" mb="md">
        <Stack gap={4}>
          <Title order={2}>{title}</Title>
          {instance ? (
            <Group gap={6}>
              <Text size="sm" c="dimmed">
                {instance.repo ?? "local only"} · starting from
              </Text>
              <Badge variant="default" tt="none">
                v{from?.number}
              </Badge>
              {from && instance.config_version && from.number !== instance.config_version && (
                <Text size="xs" c="dimmed">
                  (latest is v{instance.config_version}; saving makes this the new latest)
                </Text>
              )}
            </Group>
          ) : (
            <Autocomplete
              label="Repository"
              description="owner/name: saving opens a pull request there. Empty: a local-only pipeline."
              placeholder="owner/name"
              data={[...new Set((instances.data ?? []).map((i) => i.repo).filter((r): r is string => !!r))]}
              value={repo}
              onChange={setRepo}
              error={repoProblem}
              w={360}
            />
          )}
        </Stack>
        <Group gap="xs">
          <Button variant="default" component={Link} to={instance ? `/instances/${instance.id}?tab=config` : "/instances"}>
            Cancel
          </Button>
          <Tooltip label={unchanged ? "Nothing has changed yet" : "Fix the problems first"} disabled={canSave}>
            <Button onClick={() => setSaving(true)} disabled={!canSave}>
              Save…
            </Button>
          </Tooltip>
        </Group>
      </Group>

      <Status
        parseError={parsed.ok ? null : parsed.error}
        checking={parsed.ok && checking}
        check={result}
        checkError={check.error}
        unchanged={unchanged}
        renamed={renamed}
      />
      {existing && (
        <Alert color="yellow" icon={<IconInfoCircle />} mt="xs">
          {name} already exists{repoValue ? ` in ${repoValue}` : " locally"}: saving adds a new version of it.
        </Alert>
      )}
      {parsed.ok && parsed.view.oldFormat && (
        <Alert color="yellow" icon={<IconAlertTriangle />} mt="xs" title="Old pipeline format">
          This version uses <code>stages:</code>, which MCC no longer runs. Pipelines are now cars of steps (<code>cars:</code>); rewrite it
          in the YAML tab, or start a new pipeline and build it on the board.
        </Alert>
      )}
      {notice && (
        <Alert color="blue" icon={<IconInfoCircle />} mt="xs" withCloseButton onClose={() => setNotice(null)}>
          {notice}
        </Alert>
      )}

      <Tabs value={tab} onChange={(v) => setTab((v as Tab) ?? "pipeline")} mt="md" keepMounted={false}>
        <Tabs.List mb="md">
          <Tabs.Tab value="pipeline" disabled={!parsed.ok}>
            Pipeline
          </Tabs.Tab>
          <Tabs.Tab value="settings" disabled={!parsed.ok}>
            Settings
          </Tabs.Tab>
          <Tabs.Tab value="yaml">YAML</Tabs.Tab>
          <Tabs.Tab value="changes">Changes</Tabs.Tab>
        </Tabs.List>
        <Tabs.Panel value="pipeline">
          {parsed.ok && (
            <QueryState query={tools}>
              {(library) => (
                <PipelineBoard cars={parsed.view.cars} track={parsed.view.track} library={library} problems={problems} onEdit={edit} onNotice={setNotice} />
              )}
            </QueryState>
          )}
        </Tabs.Panel>
        <Tabs.Panel value="settings">
          {parsed.ok && <SettingsForm view={parsed.view} canRename={!instance} library={tools.data ?? []} onEdit={edit} />}
        </Tabs.Panel>
        <Tabs.Panel value="yaml">
          <CodeEditor path={`instance/${instance?.id ?? "new"}.yaml`} value={yaml} language="yaml" label="Pipeline YAML" onChange={setYaml} />
        </Tabs.Panel>
        <Tabs.Panel value="changes">
          <CodeDiff
            original={baseYaml}
            modified={yaml}
            language="yaml"
            originalLabel={from ? `v${from.number}` : "template"}
            modifiedLabel="your edit"
          />
        </Tabs.Panel>
      </Tabs>

      {saving && parsed.ok && (
        <SaveModal
          opened
          onClose={() => setSaving(false)}
          yaml={yaml}
          repo={instance ? (instance.repo ?? null) : repoValue || null}
          name={name}
          // Optimistic concurrency against the latest version, so a save made elsewhere meanwhile isn't overwritten.
          // A renamed config is a different instance, with no versions yet.
          baseVersion={instance && !renamed ? (instance.config_version ?? null) : null}
          onSaved={(version) => {
            unsaved.allowLeaving();
            void navigate(`/instances/${version.instance_id}?tab=config&version=${version.version}`);
          }}
        />
      )}
      {unsaved.prompt}
    </>
  );
}

/** Edits an instance's config, starting from `?from=N` (the latest version by default). */
export function EditInstancePage() {
  const { id = "" } = useParams();
  const [search] = useSearchParams();
  const instance = useInstance(id);
  const requested = Number.parseInt(search.get("from") ?? "", 10);
  const latest = instance.data?.instance.config_version ?? null;
  const from = Number.isInteger(requested) && requested > 0 ? requested : latest;
  const version = useInstanceVersion(id, from);

  return (
    <QueryState query={instance}>
      {(detail) =>
        from === null ? (
          <Alert color="yellow" icon={<IconAlertTriangle />} title="No saved version to edit">
            {detail.instance.name}'s runs use the repository's <code>.mcc/instances/{detail.instance.name}.yaml</code>. Import it first
            (run <code>mcc instances publish</code> in the repository with <code>MCC_API_URL</code> set), then edit it here.
          </Alert>
        ) : (
          <QueryState query={version}>
            {(v) => <Editor key={`${id}:${v.number}`} instance={detail.instance} baseYaml={v.yaml} from={v} />}
          </QueryState>
        )
      }
    </QueryState>
  );
}

/** Creates a pipeline from a template. */
export function NewInstancePage() {
  const template = useMemo(() => newPipelineYaml("new-pipeline"), []);
  return <Editor baseYaml={template} />;
}
