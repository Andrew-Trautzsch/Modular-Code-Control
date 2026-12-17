import {
  Alert,
  Anchor,
  Breadcrumbs,
  Button,
  Card,
  Group,
  Modal,
  Select,
  Stack,
  Table,
  Tabs,
  Text,
  Title,
  Tooltip,
} from "@mantine/core";
import { IconAlertTriangle, IconCheck, IconCopy, IconEdit, IconSparkles } from "@tabler/icons-react";
import { useState } from "react";
import { Link, useLocation, useNavigate, useParams, useSearchParams } from "react-router";
import type { Schemas } from "../api/client";
import { useDelivery, useImprovements, usePromote, useRetire, useTool, useToolFiles, useToolVersion } from "../api/queries";
import { ExternalLink } from "../components/ExternalLink";
import { ImproveModal } from "../components/ImproveModal";
import { QueryState } from "../components/QueryState";
import { ExitStatusBadge, VersionStatusBadge } from "../components/StatusBadges";
import { CodeDiff, CodeEditor } from "../editor";
import { plural } from "../lib/format";
import { fullDate, timeAgo } from "../lib/time";
import { compareFiles, languageFor, orderFiles, type FileChange, type ToolFile } from "../lib/toolFiles";
import { isClosed } from "./improvement/shared";

type Version = Schemas["ToolVersionDetail"];

export const sourceLabel: Record<Schemas["ToolVersionSource"], string> = {
  imported: "seen in a run",
  human: "by a person",
  proposal: "AI proposal",
};

const changeColor: Record<FileChange, string> = { added: "teal", removed: "red", modified: "yellow", unchanged: "dimmed" };

/** Whether a version's files are known: its full package, or at least its run's snapshot. */
export const hasContent = (v: Version) => v.has_package || v.manifest !== null;

function safeUrl(url: string | null | undefined): string | null {
  return url && url.startsWith("https://") ? url : null;
}

function VersionsTable({ versions, selected, onSelect }: { versions: Version[]; selected: string; onSelect: (id: string) => void }) {
  const byId = new Map(versions.map((v) => [v.id, v]));
  return (
    <Table.ScrollContainer minWidth={720}>
      <Table verticalSpacing="xs" highlightOnHover>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Version</Table.Th>
            <Table.Th>Status</Table.Th>
            <Table.Th>Saved</Table.Th>
            <Table.Th ta="right">Runs</Table.Th>
            <Table.Th ta="right">Invalid output</Table.Th>
            <Table.Th ta="right">Findings</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {versions.map((v) => {
            const base = v.base_version_id ? byId.get(v.base_version_id) : undefined;
            const saved = v.published_at ?? v.first_seen_at;
            return (
              <Table.Tr
                key={v.id}
                onClick={() => onSelect(v.id)}
                style={{ cursor: "pointer" }}
                bg={v.id === selected ? "var(--mantine-color-default-hover)" : undefined}
                aria-selected={v.id === selected}
              >
                <Table.Td>
                  <Text size="sm" fw={600}>
                    {v.version}
                  </Text>
                  <Text size="xs" c="dimmed">
                    {sourceLabel[v.source]}
                    {base ? `, edited from ${base.version}` : ""}
                  </Text>
                </Table.Td>
                <Table.Td>
                  <VersionStatusBadge status={v.status} />
                </Table.Td>
                <Table.Td>
                  <Tooltip label={fullDate(saved)}>
                    <Text size="sm">{timeAgo(saved)}</Text>
                  </Tooltip>
                </Table.Td>
                <Table.Td ta="right">{v.usage.tool_runs}</Table.Td>
                <Table.Td ta="right">
                  {v.usage.tool_runs === 0
                    ? "—"
                    : `${v.usage.invalid_outputs} (${Math.round((100 * v.usage.invalid_outputs) / v.usage.tool_runs)}%)`}
                </Table.Td>
                <Table.Td ta="right">{v.usage.findings}</Table.Td>
              </Table.Tr>
            );
          })}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

function FilesView({ toolId, version, file, onFile }: { toolId: string; version: Version; file: string | null; onFile: (path: string) => void }) {
  const files = useToolFiles(toolId, version.id);
  return (
    <QueryState query={files}>
      {(data) => {
        const ordered = orderFiles(data.files);
        const shown = ordered.find((f) => f.path === file) ?? ordered[0];
        return (
          <Stack gap="xs">
            {!data.complete && (
              <Alert color="yellow" icon={<IconAlertTriangle />}>
                This version was only seen in a run, so these files are rebuilt from its snapshot (manifest, instructions,
                output schema). Any other files it had aren't known.
              </Alert>
            )}
            <Tabs value={shown?.path ?? null} onChange={(p) => p && onFile(p)}>
              <Tabs.List>
                {ordered.map((f) => (
                  <Tabs.Tab key={f.path} value={f.path} ff="monospace" fz="xs">
                    {f.path}
                  </Tabs.Tab>
                ))}
              </Tabs.List>
            </Tabs>
            {shown && <FileContent file={shown} versionId={version.id} />}
          </Stack>
        );
      }}
    </QueryState>
  );
}

function FileContent({ file, versionId }: { file: ToolFile; versionId: string }) {
  if (file.encoding === "base64") {
    return (
      <Text size="sm" c="dimmed">
        Binary file; not shown.
      </Text>
    );
  }

  return (
    <CodeEditor
      path={`view/${versionId}/${file.path}`}
      value={file.content}
      language={languageFor(file.path)}
      label={`${file.path} (read-only)`}
      readOnly
    />
  );
}

/** Compares this version's files with another version's (by default, the one it was edited from). */
function ChangesView({ toolId, version, versions }: { toolId: string; version: Version; versions: Version[] }) {
  const others = versions.filter((v) => v.id !== version.id && hasContent(v));
  const index = versions.findIndex((v) => v.id === version.id);
  const fallback = versions.slice(index + 1).find((v) => hasContent(v)) ?? others[0];
  const [against, setAgainst] = useState<string | null>(
    version.base_version_id && others.some((v) => v.id === version.base_version_id) ? version.base_version_id : (fallback?.id ?? null),
  );
  const [file, setFile] = useState<string | null>(null);
  const current = useToolFiles(toolId, version.id);
  const base = useToolFiles(toolId, against);

  if (others.length === 0) {
    return (
      <Text size="sm" c="dimmed">
        There's no other version with content to compare with.
      </Text>
    );
  }

  const baseVersion = versions.find((v) => v.id === against);
  return (
    <Stack gap="xs">
      <Select
        label="Compare with"
        size="xs"
        w={260}
        data={others.map((v) => ({
          value: v.id,
          label: `${v.version} (${v.status})${v.id === version.base_version_id ? ", edited from" : ""}`,
        }))}
        value={against}
        onChange={setAgainst}
        allowDeselect={false}
      />
      {current.data && base.data ? (
        (() => {
          const changes = compareFiles(base.data.files, current.data.files);
          const paths = orderFiles([...changes.keys()].map((path) => ({ path })))
            .map((f) => f.path)
            .sort((a, b) => Number(changes.get(a) === "unchanged") - Number(changes.get(b) === "unchanged"));
          const shown = paths.includes(file ?? "") ? file! : paths[0]!;
          const before = base.data.files.find((f) => f.path === shown);
          const after = current.data.files.find((f) => f.path === shown);
          const changed = paths.filter((p) => changes.get(p) !== "unchanged").length;
          return (
            <>
              <Text size="sm" c="dimmed">
                {changed === 0
                  ? `No differences from ${baseVersion?.version}.`
                  : `${plural(changed, "file")} changed since ${baseVersion?.version}.`}
              </Text>
              <Tabs value={shown} onChange={(p) => p && setFile(p)}>
                <Tabs.List>
                  {paths.map((p) => (
                    <Tabs.Tab key={p} value={p} ff="monospace" fz="xs" c={changeColor[changes.get(p)!]}>
                      {p}
                      {changes.get(p) !== "unchanged" ? ` (${changes.get(p)})` : ""}
                    </Tabs.Tab>
                  ))}
                </Tabs.List>
              </Tabs>
              <CodeDiff
                original={before?.content ?? ""}
                modified={after?.content ?? ""}
                language={languageFor(shown)}
                originalLabel={`${shown} in ${baseVersion?.version}`}
                modifiedLabel={`${shown} in ${version.version}`}
              />
            </>
          );
        })()
      ) : (
        <QueryState query={current.data ? base : current}>{() => null}</QueryState>
      )}
    </Stack>
  );
}

function RunsView({ toolId, version }: { toolId: string; version: Version }) {
  const detail = useToolVersion(toolId, version.id);
  return (
    <QueryState query={detail}>
      {(data) =>
        data.recent_runs.length === 0 ? (
          <Text size="sm" c="dimmed">
            No runs have used this version yet.
          </Text>
        ) : (
          <Table.ScrollContainer minWidth={560}>
            <Table verticalSpacing="xs">
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Run</Table.Th>
                  <Table.Th>Instance</Table.Th>
                  <Table.Th>Agent</Table.Th>
                  <Table.Th>Output</Table.Th>
                  <Table.Th ta="right">Findings</Table.Th>
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {data.recent_runs.map((r) => (
                  <Table.Tr key={r.tool_run_id}>
                    <Table.Td>
                      <Anchor component={Link} to={`/runs/${r.run_id}`} size="sm">
                        {timeAgo(r.started_at)}
                      </Anchor>
                    </Table.Td>
                    <Table.Td>
                      <Text size="sm">{r.instance}</Text>
                      <Text size="xs" c="dimmed">
                        {r.repo ?? "local only"}
                      </Text>
                    </Table.Td>
                    <Table.Td>
                      <ExitStatusBadge status={r.exit_status} />
                    </Table.Td>
                    <Table.Td>{r.valid_output ? "valid" : "invalid"}</Table.Td>
                    <Table.Td ta="right">{r.finding_count}</Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        )
      }
    </QueryState>
  );
}

function PromoteModal({ toolId, version, live, opened, onClose }: { toolId: string; version: Version; live: Version | undefined; opened: boolean; onClose: () => void }) {
  const delivery = useDelivery();
  const promote = usePromote(toolId);
  const target = delivery.data?.tools;
  const result = promote.data;

  const close = () => {
    promote.reset();
    onClose();
  };

  return (
    <Modal opened={opened} onClose={close} title={`Promote ${toolId} ${version.version}`} size="lg">
      {result ? (
        <Stack>
          <Alert color="teal" icon={<IconCheck />} title={`${result.version.version} is live`}>
            {result.previously_live && <Text size="sm">{result.previously_live} was retired.</Text>}
            {result.pull_request && (
              <Text size="sm">
                {result.pull_request.reused ? "Updated" : "Opened"} pull request{" "}
                <ExternalLink href={safeUrl(result.pull_request.url)}>#{result.pull_request.number}</ExternalLink>. Merge it so
                runs that read the tools folder get this version too.
              </Text>
            )}
            {result.note && <Text size="sm">{result.note}</Text>}
          </Alert>
          <Group justify="flex-end">
            <Button onClick={close}>Done</Button>
          </Group>
        </Stack>
      ) : (
        <Stack>
          <Text size="sm">
            Runs that get their tools from the API use {version.version} from their next run.
            {live && live.id !== version.id && ` ${live.version} is retired; promote it again to roll back.`}
          </Text>
          {target &&
            (target.configured ? (
              <Text size="sm">
                First, a pull request is opened in <b>{target.target}</b> updating <code>{toolId}/</code>. If GitHub refuses,
                nothing changes.
              </Text>
            ) : (
              <Alert color="yellow" icon={<IconAlertTriangle />}>
                No pull request will be opened: {target.reason}. Runs that read the tools folder keep the old version until
                it's updated.
              </Alert>
            ))}
          {promote.error && (
            <Alert color="red" icon={<IconAlertTriangle />} title="Not promoted">
              {promote.error.message}
            </Alert>
          )}
          <Group justify="flex-end">
            <Button variant="default" onClick={close}>
              Cancel
            </Button>
            <Button onClick={() => promote.mutate(version.id)} loading={promote.isPending}>
              Promote
            </Button>
          </Group>
        </Stack>
      )}
    </Modal>
  );
}

function RetireModal({ toolId, version, opened, onClose }: { toolId: string; version: Version; opened: boolean; onClose: () => void }) {
  const retire = useRetire(toolId);
  const close = () => {
    retire.reset();
    onClose();
  };

  return (
    <Modal opened={opened} onClose={close} title={`Retire ${toolId} ${version.version}`}>
      <Stack>
        <Text size="sm">
          The candidate stays in the history (and can still be promoted later), but it's no longer offered for promotion.
        </Text>
        {retire.error && (
          <Alert color="red" icon={<IconAlertTriangle />}>
            {retire.error.message}
          </Alert>
        )}
        <Group justify="flex-end">
          <Button variant="default" onClick={close}>
            Cancel
          </Button>
          <Button color="red" loading={retire.isPending} onClick={() => retire.mutate(version.id, { onSuccess: close })}>
            Retire
          </Button>
        </Group>
      </Stack>
    </Modal>
  );
}

type View = "files" | "changes" | "runs";

function VersionPanel({ toolId, version, versions }: { toolId: string; version: Version; versions: Version[] }) {
  const [search, setSearch] = useSearchParams();
  const [modal, setModal] = useState<"promote" | "retire" | null>(null);
  const view: View = (["files", "changes", "runs"] as const).find((v) => v === search.get("view")) ?? "files";
  const live = versions.find((v) => v.status === "live");
  const base = versions.find((v) => v.id === version.base_version_id);
  const canPromote = version.has_package && (version.status === "candidate" || version.status === "retired");

  const update = (changes: Record<string, string | null>) =>
    setSearch(
      (current) => {
        const next = new URLSearchParams(current);
        for (const [key, value] of Object.entries(changes)) {
          if (value === null) next.delete(key);
          else next.set(key, value);
        }
        return next;
      },
      { replace: true },
    );

  return (
    <Card withBorder padding="md" mt="lg">
      <Group justify="space-between" align="flex-start" mb="sm">
        <Stack gap={4}>
          <Group gap="xs">
            <Title order={3}>{version.version}</Title>
            <VersionStatusBadge status={version.status} />
          </Group>
          <Text size="xs" c="dimmed">
            {sourceLabel[version.source]}
            {base && `, edited from ${base.version}`}
            {version.published_at && ` · saved ${timeAgo(version.published_at)}`}
            {version.promoted_at && ` · promoted ${timeAgo(version.promoted_at)}`}
            {" · "}
            <Text span ff="monospace" size="xs">
              {version.content_hash.slice(0, 12)}
            </Text>
          </Text>
          {safeUrl(version.pull_request_url) && (
            <ExternalLink href={safeUrl(version.pull_request_url)} size="xs">
              pull request
            </ExternalLink>
          )}
        </Stack>
        <Group gap="xs">
          <Tooltip label="Edits start from this version's files and are saved as a new candidate" disabled={!hasContent(version)}>
            <Button
              component={Link}
              to={`/tools/${toolId}/edit?from=${version.id}`}
              variant="default"
              leftSection={<IconEdit size={16} />}
              disabled={!hasContent(version)}
            >
              Edit
            </Button>
          </Tooltip>
          <Button
            component={Link}
            to={`/tools/new?from=${toolId}&version=${version.id}`}
            variant="default"
            leftSection={<IconCopy size={16} />}
            disabled={!hasContent(version)}
          >
            Copy as new tool
          </Button>
          {version.status === "candidate" && (
            <Button variant="default" color="red" onClick={() => setModal("retire")}>
              Retire
            </Button>
          )}
          {canPromote && (
            <Button onClick={() => setModal("promote")}>{version.status === "retired" ? "Roll back to this version" : "Promote"}</Button>
          )}
        </Group>
      </Group>

      {version.status === "observed" && (
        <Alert color="gray" mb="sm">
          Only seen in a run (a tool folder that wasn't published). Edit it to save it as a candidate.
        </Alert>
      )}

      {!hasContent(version) ? (
        <Text size="sm" c="dimmed">
          This version's content hasn't been recorded (its run didn't report a snapshot).
        </Text>
      ) : (
        <Tabs value={view} onChange={(v) => update({ view: v === "files" ? null : v, file: null })} keepMounted={false}>
          <Tabs.List mb="sm">
            <Tabs.Tab value="files">Files</Tabs.Tab>
            <Tabs.Tab value="changes">Changes</Tabs.Tab>
            <Tabs.Tab value="runs">Runs ({version.usage.tool_runs})</Tabs.Tab>
          </Tabs.List>
          <Tabs.Panel value="files">
            <FilesView toolId={toolId} version={version} file={search.get("file")} onFile={(file) => update({ file })} />
          </Tabs.Panel>
          <Tabs.Panel value="changes">
            <ChangesView key={version.id} toolId={toolId} version={version} versions={versions} />
          </Tabs.Panel>
          <Tabs.Panel value="runs">
            <RunsView toolId={toolId} version={version} />
          </Tabs.Panel>
        </Tabs>
      )}

      <PromoteModal toolId={toolId} version={version} live={live} opened={modal === "promote"} onClose={() => setModal(null)} />
      {version.status === "candidate" && (
        <RetireModal toolId={toolId} version={version} opened={modal === "retire"} onClose={() => setModal(null)} />
      )}
    </Card>
  );
}

/** Starts improving the live version from the owner's guidance, or opens the session that's already going. */
function ImproveButton({ toolId, version }: { toolId: string; version: string }) {
  const improvements = useImprovements();
  const [asking, setAsking] = useState(false);
  const open = improvements.data?.find((s) => s.tool_id === toolId && !isClosed(s));
  return open ? (
    <Button component={Link} to={`/improvements/${open.id}`} variant="light" leftSection={<IconSparkles size={16} />}>
      Open its improvement session
    </Button>
  ) : (
    <>
      <Button leftSection={<IconSparkles size={16} />} onClick={() => setAsking(true)}>
        Improve…
      </Button>
      <ImproveModal toolId={toolId} version={version} opened={asking} onClose={() => setAsking(false)} />
    </>
  );
}

/** One tool: its versions with usage, and the selected version's files, changes, and runs. `?version=<id>` selects. */
export function ToolDetailPage() {
  const { id = "" } = useParams();
  const [search, setSearch] = useSearchParams();
  const navigate = useNavigate();
  const location = useLocation();
  const tool = useTool(id);
  const saved = (location.state as { saved?: string } | null)?.saved;

  return (
    <QueryState query={tool}>
      {(detail) => {
        const versions = detail.versions;
        const live = versions.find((v) => v.status === "live");
        const selected = versions.find((v) => v.id === search.get("version")) ?? live ?? versions[0];
        return (
          <>
            <Breadcrumbs mb="sm">
              <Anchor component={Link} to="/tools" size="sm">
                Tools
              </Anchor>
              <Text size="sm">{detail.id}</Text>
            </Breadcrumbs>
            <Group justify="space-between" align="flex-start" mb="lg">
              <Stack gap={4}>
                <Title order={2}>{detail.id}</Title>
                <Text size="sm" c="dimmed">
                  {live ? `Live: ${live.version}` : "No live version"} · {plural(versions.length, "version")}
                </Text>
              </Stack>
              {live && <ImproveButton toolId={detail.id} version={live.version} />}
            </Group>
            {saved && (
              <Alert color="teal" icon={<IconCheck />} mb="md" withCloseButton onClose={() => void navigate({ search: location.search }, { replace: true, state: null })}>
                {saved}
              </Alert>
            )}
            <VersionsTable
              versions={versions}
              selected={selected?.id ?? ""}
              onSelect={(versionId) => setSearch({ version: versionId }, { replace: true })}
            />
            {selected && <VersionPanel key={selected.id} toolId={detail.id} version={selected} versions={versions} />}
          </>
        );
      }}
    </QueryState>
  );
}
