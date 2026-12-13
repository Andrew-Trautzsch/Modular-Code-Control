import { Alert, Anchor, Avatar, Badge, Button, Card, Code, CopyButton, Group, List, Loader, Modal, PasswordInput, ScrollArea, Stack, Table, Text, TextInput, Title, Tooltip } from "@mantine/core";
import { IconAlertTriangle, IconBrandGithub, IconCheck, IconExternalLink, IconSearch } from "@tabler/icons-react";
import { useEffect, useRef, useState } from "react";
import type { Schemas } from "../api/client";
import {
  useCheckClaudeCredential,
  useClaudeSettings,
  useGitHubRepositories,
  useGitHubSettings,
  usePollGitHubSignIn,
  useRemoveClaudeCredential,
  useSaveClaudeCredential,
  useSetGitHubClientId,
  useSignOutGitHub,
  useStartGitHubSignIn,
} from "../api/queries";
import { ExternalLink } from "../components/ExternalLink";
import { PageHeader } from "../components/PageHeader";
import { QueryState } from "../components/QueryState";
import { formatCost, formatDuration } from "../lib/format";
import { fullDate, timeAgo } from "../lib/time";

const safeHttps = (url: string | null | undefined) => (url && url.startsWith("https://") ? url : null);

const kindLabel: Record<NonNullable<Schemas["ClaudeCredentialKind"]>, string> = {
  oauth_token: "Claude subscription token",
  api_key: "Anthropic API key",
};

function ClaudeForm({ onDone, onCancel }: { onDone: () => void; onCancel?: () => void }) {
  const [token, setToken] = useState("");
  const [label, setLabel] = useState("");
  const save = useSaveClaudeCredential();
  return (
    <form
      onSubmit={(e) => {
        e.preventDefault();
        save.mutate({ token, label: label.trim() || null }, { onSuccess: onDone });
      }}
    >
      <Stack gap="sm">
        <TextInput label="Name (optional)" placeholder="Work account" value={label} onChange={(e) => setLabel(e.currentTarget.value)} maw={360} />
        <PasswordInput
          label="Token or API key"
          description="Stored encrypted on this machine. It's never shown again."
          placeholder="sk-ant-…"
          value={token}
          onChange={(e) => setToken(e.currentTarget.value)}
          maw={520}
          autoComplete="off"
        />
        {save.error && (
          <Alert color="red" icon={<IconAlertTriangle />}>
            {save.error.message}
          </Alert>
        )}
        <Group gap="xs">
          <Button type="submit" loading={save.isPending} disabled={!token.trim()}>
            Save
          </Button>
          {onCancel && (
            <Button variant="default" onClick={onCancel}>
              Cancel
            </Button>
          )}
        </Group>
        <Text size="xs" c="dimmed" component="div">
          Where to get one:
          <List size="xs" mt={2}>
            <List.Item>
              A Claude subscription: in a terminal, run <Code>claude setup-token</Code>, sign in with the account the app should use, and paste
              the token it prints (it starts with <Code>sk-ant-oat</Code>).
            </List.Item>
            <List.Item>
              An API key, billed per use: create one in the Anthropic Console under API keys (it starts with <Code>sk-ant-api</Code>).
            </List.Item>
          </List>
        </Text>
      </Stack>
    </form>
  );
}

function ClaudeCard() {
  const settings = useClaudeSettings();
  const check = useCheckClaudeCredential();
  const remove = useRemoveClaudeCredential();
  const [replacing, setReplacing] = useState(false);
  const [confirmRemove, setConfirmRemove] = useState(false);

  return (
    <Card withBorder padding="lg">
      <Title order={4}>Claude account</Title>
      <Text size="sm" c="dimmed" mb="md">
        The account runs started from the dashboard use. <Code>mcc</Code> in a terminal keeps using your Claude Code login, so work and personal
        usage can stay separate. Without one, runs started here use the Claude Code login on this machine.
      </Text>
      <QueryState query={settings}>
        {(claude) =>
          !claude.configured || replacing ? (
            <ClaudeForm onDone={() => { setReplacing(false); check.reset(); }} onCancel={claude.configured ? () => setReplacing(false) : undefined} />
          ) : (
            <Stack gap="sm">
              <Group gap="sm">
                <IconCheck size={18} color="var(--mantine-color-teal-6)" />
                <Text fw={600}>{claude.label ?? "Claude account"}</Text>
                {claude.kind && <Badge variant="light">{kindLabel[claude.kind]}</Badge>}
                <Code>{claude.hint}</Code>
                {claude.updated_at && (
                  <Tooltip label={fullDate(claude.updated_at)}>
                    <Text size="xs" c="dimmed">
                      saved {timeAgo(claude.updated_at)}
                    </Text>
                  </Tooltip>
                )}
              </Group>
              <Group gap="xs">
                <Tooltip label="Sends one tiny request with this account (uses a little of its usage)">
                  <Button variant="default" onClick={() => check.mutate()} loading={check.isPending}>
                    Check
                  </Button>
                </Tooltip>
                <Button variant="default" onClick={() => setReplacing(true)}>
                  Replace
                </Button>
                <Button variant="default" color="red" onClick={() => setConfirmRemove(true)}>
                  Remove
                </Button>
              </Group>
              {check.data &&
                (check.data.ok ? (
                  <Alert color="teal" icon={<IconCheck />}>
                    It works: answered{check.data.model ? ` with ${check.data.model}` : ""} in {formatDuration(check.data.duration_ms)}
                    {check.data.cost_usd !== null ? `, about ${formatCost(check.data.cost_usd)}` : ""}.
                  </Alert>
                ) : (
                  <Alert color="red" icon={<IconAlertTriangle />} title="Claude refused it">
                    {check.data.error}
                  </Alert>
                ))}
              {check.error && (
                <Alert color="red" icon={<IconAlertTriangle />}>
                  {check.error.message}
                </Alert>
              )}
            </Stack>
          )
        }
      </QueryState>
      <Modal opened={confirmRemove} onClose={() => setConfirmRemove(false)} title="Remove the Claude account?">
        <Stack>
          <Text size="sm">Runs started from the dashboard will use the Claude Code login on this machine instead.</Text>
          <Group justify="flex-end">
            <Button variant="default" onClick={() => setConfirmRemove(false)}>
              Cancel
            </Button>
            <Button color="red" loading={remove.isPending} onClick={() => remove.mutate(undefined, { onSuccess: () => { setConfirmRemove(false); check.reset(); } })}>
              Remove
            </Button>
          </Group>
        </Stack>
      </Modal>
    </Card>
  );
}

function ClientIdForm({ current, onDone }: { current: string | null; onDone: () => void }) {
  const [clientId, setClientId] = useState(current ?? "");
  const save = useSetGitHubClientId();
  return (
    <form onSubmit={(e) => { e.preventDefault(); save.mutate(clientId, { onSuccess: onDone }); }}>
      <Stack gap="sm">
        <Text size="sm">
          To sign in, MCC needs a GitHub <b>OAuth app</b> of your own. It's set up once:
        </Text>
        <List size="sm" type="ordered">
          <List.Item>
            On github.com, open{" "}
            <ExternalLink href="https://github.com/settings/applications/new">Settings → Developer settings → OAuth Apps → New OAuth App</ExternalLink>.
          </List.Item>
          <List.Item>
            Name it (e.g. <Code>MCC (local)</Code>) and use <Code>http://localhost:5173</Code> for both the homepage and the callback URL (the
            callback isn't used).
          </List.Item>
          <List.Item>
            Register it, tick <b>Enable Device Flow</b>, and save.
          </List.Item>
          <List.Item>Copy its Client ID here. It isn't a secret; no client secret is needed.</List.Item>
        </List>
        <Group align="flex-end" gap="xs">
          <TextInput label="Client ID" placeholder="Ov23li…" value={clientId} onChange={(e) => setClientId(e.currentTarget.value)} w={320} />
          <Button type="submit" loading={save.isPending} disabled={!clientId.trim()}>
            Save
          </Button>
        </Group>
        {save.error && (
          <Alert color="red" icon={<IconAlertTriangle />}>
            {save.error.message}
          </Alert>
        )}
      </Stack>
    </form>
  );
}

/** Shows the code to enter on github.com and polls until the person approves (or the code expires). */
function SignInModal({ opened, onClose }: { opened: boolean; onClose: () => void }) {
  const start = useStartGitHubSignIn();
  const poll = usePollGitHubSignIn();
  const [outcome, setOutcome] = useState<Schemas["GitHubSignInPoll"] | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const flowId = start.data?.flow_id;

  // Start a flow each time the dialog opens.
  useEffect(() => {
    if (opened) {
      setOutcome(null);
      start.mutate();
    }
    return () => {
      if (timer.current) clearTimeout(timer.current);
    };
  }, [opened]);

  // Poll at the interval GitHub allows, until the flow isn't pending.
  useEffect(() => {
    if (!opened || !flowId) return;
    let cancelled = false;
    const ask = (delaySeconds: number) => {
      timer.current = setTimeout(() => {
        poll.mutate(flowId, {
          onSuccess: (result) => {
            if (cancelled) return;
            if (result.status === "pending") ask(result.interval_seconds);
            else setOutcome(result);
          },
          onError: () => !cancelled && ask(5),
        });
      }, delaySeconds * 1000);
    };
    ask(start.data?.interval_seconds ?? 5);
    return () => {
      cancelled = true;
      if (timer.current) clearTimeout(timer.current);
    };
  }, [opened, flowId]);

  const signedIn = outcome?.status === "signed_in";
  return (
    <Modal opened={opened} onClose={onClose} title="Sign in with GitHub">
      {start.error ? (
        <Alert color="red" icon={<IconAlertTriangle />} title="Couldn't start">
          {start.error.message}
        </Alert>
      ) : !start.data ? (
        <Group gap="xs">
          <Loader size="sm" />
          <Text size="sm">Asking GitHub for a code…</Text>
        </Group>
      ) : signedIn ? (
        <Stack>
          <Alert color="teal" icon={<IconCheck />}>
            Signed in as <b>{outcome.login}</b>.
          </Alert>
          <Group justify="flex-end">
            <Button onClick={onClose}>Done</Button>
          </Group>
        </Stack>
      ) : outcome ? (
        <Stack>
          <Alert color="red" icon={<IconAlertTriangle />} title="Not signed in">
            {outcome.message ?? outcome.status}
          </Alert>
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>
              Close
            </Button>
            <Button onClick={() => { setOutcome(null); start.mutate(); }}>Try again</Button>
          </Group>
        </Stack>
      ) : (
        <Stack gap="sm">
          <Text size="sm">Enter this code on GitHub:</Text>
          <Group gap="sm">
            <Text fz={28} fw={700} ff="monospace" aria-label="Your code">
              {start.data.user_code}
            </Text>
            <CopyButton value={start.data.user_code}>
              {({ copied, copy }) => (
                <Button size="xs" variant="default" onClick={copy}>
                  {copied ? "Copied" : "Copy"}
                </Button>
              )}
            </CopyButton>
          </Group>
          <Button
            component="a"
            href={safeHttps(start.data.verification_uri) ?? undefined}
            target="_blank"
            rel="noopener noreferrer"
            leftSection={<IconExternalLink size={16} />}
            w="fit-content"
          >
            Open {start.data.verification_uri.replace(/^https:\/\//, "")}
          </Button>
          <Group gap="xs">
            <Loader size="xs" />
            <Text size="sm" c="dimmed">
              Waiting for you to approve on GitHub…
            </Text>
          </Group>
        </Stack>
      )}
    </Modal>
  );
}

function Repositories() {
  const repositories = useGitHubRepositories(true);
  const [search, setSearch] = useState("");
  return (
    <Stack gap="xs" mt="lg">
      <Group justify="space-between" align="flex-end">
        <Text fw={600}>Repositories you can access</Text>
        <TextInput
          size="xs"
          placeholder="Search"
          leftSection={<IconSearch size={14} />}
          value={search}
          onChange={(e) => setSearch(e.currentTarget.value)}
          aria-label="Search repositories"
          w={240}
        />
      </Group>
      <QueryState query={repositories}>
        {(list) => {
          const shown = list.filter((r) => r.full_name.toLowerCase().includes(search.trim().toLowerCase()));
          return (
            <>
              <Text size="xs" c="dimmed">
                {list.length} repositories{list.length >= 500 ? " (the 500 most recently updated)" : ""}. Organization repositories appear when the
                organization allows this OAuth app.
              </Text>
              {/* Scrolls both ways inside a fixed height (Table.ScrollContainer only scrolls sideways, so a height cut the list off). */}
              <ScrollArea.Autosize mah={480} type="auto" offsetScrollbars aria-label="Repositories you can access">
                <Table verticalSpacing={6} stickyHeader miw={560}>
                  <Table.Thead>
                    <Table.Tr>
                      <Table.Th>Repository</Table.Th>
                      <Table.Th>Visibility</Table.Th>
                      <Table.Th>Access</Table.Th>
                      <Table.Th>Last push</Table.Th>
                    </Table.Tr>
                  </Table.Thead>
                  <Table.Tbody>
                    {shown.map((r) => (
                      <Table.Tr key={r.full_name}>
                        <Table.Td>
                          <ExternalLink href={safeHttps(r.url)}>{r.full_name}</ExternalLink>
                        </Table.Td>
                        <Table.Td>
                          <Badge size="sm" variant={r.private ? "light" : "outline"} color={r.private ? "gray" : "blue"}>
                            {r.private ? "private" : "public"}
                          </Badge>
                        </Table.Td>
                        <Table.Td>
                          <Text size="sm">{r.can_push ? "can push" : "read only"}</Text>
                        </Table.Td>
                        <Table.Td>
                          <Text size="sm">{r.pushed_at ? timeAgo(r.pushed_at) : "—"}</Text>
                        </Table.Td>
                      </Table.Tr>
                    ))}
                  </Table.Tbody>
                </Table>
              </ScrollArea.Autosize>
            </>
          );
        }}
      </QueryState>
    </Stack>
  );
}

function GitHubCard() {
  const settings = useGitHubSettings();
  const signOut = useSignOutGitHub();
  const [signingIn, setSigningIn] = useState(false);
  const [editingClientId, setEditingClientId] = useState(false);

  return (
    <Card withBorder padding="lg">
      <Title order={4}>GitHub</Title>
      <Text size="sm" c="dimmed" mb="md">
        The account MCC acts as on GitHub: it opens the pull requests for promoted tools and saved instance configs, and lists the repositories you
        can work with.
      </Text>
      <QueryState query={settings}>
        {(github) => (
          <Stack gap="sm">
            {github.origin === "sign_in" && (
              <Group gap="sm">
                <Avatar src={safeHttps(github.avatar_url)} alt="" size="md" radius="xl" />
                <Stack gap={0}>
                  <Text fw={600}>
                    Signed in as {github.login}
                    {github.name ? ` (${github.name})` : ""}
                  </Text>
                  <Text size="xs" c="dimmed">
                    Access granted: {github.scopes.length > 0 ? github.scopes.join(", ") : "none listed"}
                    {github.signed_in_at ? ` · since ${timeAgo(github.signed_in_at)}` : ""}
                  </Text>
                </Stack>
              </Group>
            )}
            {github.origin === "configuration" && (
              <Alert color="yellow" icon={<IconAlertTriangle />}>
                Using the token stored with <Code>dotnet user-secrets</Code> (<Code>GitHub:Token</Code>). Sign in to use your GitHub account instead;
                the sign-in takes priority.
              </Alert>
            )}
            {github.origin === "none" && <Text size="sm">Not signed in.</Text>}

            {!github.client_id || editingClientId ? (
              <ClientIdForm current={github.client_id} onDone={() => setEditingClientId(false)} />
            ) : (
              <Group gap="xs">
                {github.signed_in ? (
                  <Button variant="default" color="red" onClick={() => signOut.mutate()} loading={signOut.isPending}>
                    Sign out
                  </Button>
                ) : (
                  <Button leftSection={<IconBrandGithub size={18} />} onClick={() => setSigningIn(true)}>
                    Sign in with GitHub
                  </Button>
                )}
                <Anchor component="button" type="button" size="xs" onClick={() => setEditingClientId(true)}>
                  Change the OAuth app
                </Anchor>
              </Group>
            )}
            {github.signed_in && (
              <Text size="xs" c="dimmed">
                Signing out deletes the token here. To end MCC's access on GitHub too, revoke the app under{" "}
                <ExternalLink href="https://github.com/settings/applications" size="xs">
                  Settings → Applications
                </ExternalLink>
                .
              </Text>
            )}
            {github.origin !== "none" && <Repositories />}
          </Stack>
        )}
      </QueryState>
      <SignInModal opened={signingIn} onClose={() => setSigningIn(false)} />
    </Card>
  );
}

/** Accounts MCC uses: Claude for runs started here, GitHub for pull requests and repositories. */
export function SettingsPage() {
  return (
    <>
      <PageHeader
        title="Settings"
        description="The accounts MCC uses. Secrets are stored encrypted on this machine and never shown again."
      />
      <Stack gap="lg" maw={1000}>
        <ClaudeCard />
        <GitHubCard />
      </Stack>
    </>
  );
}
