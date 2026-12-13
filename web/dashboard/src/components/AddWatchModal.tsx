import { Alert, Anchor, Autocomplete, Button, Group, List, Modal, Select, Stack, Switch, Text } from "@mantine/core";
import { IconAlertTriangle, IconInfoCircle } from "@tabler/icons-react";
import { useState } from "react";
import { Link, useNavigate } from "react-router";
import type { Schemas } from "../api/client";
import { ApiRequestError, useClaudeSettings, useCreateWatch, useGitHubRepositories, useGitHubSettings, useInstances } from "../api/queries";

/**
 * Starts watching a repository's pull requests with a pipeline. With `pipeline`, that one; otherwise the dialog asks.
 * Posting results on pull requests is off unless the person turns it on here, with what that means spelled out.
 */
export function AddWatchModal({ pipeline, onClose }: { pipeline?: Schemas["InstanceSummary"]; onClose: () => void }) {
  const navigate = useNavigate();
  const github = useGitHubSettings();
  const claude = useClaudeSettings();
  const signedIn = github.data?.signed_in ?? false;
  const noGitHub = github.data?.origin === "none"; // the user-secrets token still works without a sign-in
  const repositories = useGitHubRepositories(signedIn);
  const instances = useInstances();
  const create = useCreateWatch();

  const [instanceId, setInstanceId] = useState<string | null>(pipeline?.id ?? null);
  const chosen = pipeline ?? instances.data?.find((i) => i.id === instanceId);
  const [repo, setRepo] = useState(pipeline?.repo ?? "");
  const [post, setPost] = useState(false);

  const choosePipeline = (id: string | null) => {
    setInstanceId(id);
    const picked = instances.data?.find((i) => i.id === id);
    if (picked?.repo && !repo) {
      setRepo(picked.repo);
    }
  };

  const submit = () => {
    if (!instanceId) {
      return;
    }

    create.mutate(
      { instance_id: instanceId, repo: repo.trim(), post_results: post },
      { onSuccess: (detail) => void navigate(`/watches/${detail.watch.id}`) },
    );
  };

  const error = create.error;
  return (
    <Modal opened onClose={onClose} title={pipeline ? `Watch a repository with ${pipeline.name}` : "Watch a repository"} size="lg">
      <form
        onSubmit={(e) => {
          e.preventDefault();
          submit();
        }}
      >
        <Stack>
          <Text size="sm" c="dimmed">
            While the dashboard is running, MCC checks the repository's open pull requests every minute. A new pull request, or a new push to one, runs
            the pipeline on it, as the pipeline's triggers say. Pull requests that are already open aren't run, and drafts wait until they're marked
            ready. Runs go one at a time and use the Claude account on the Settings page; a watch starts at most 20 a day.
          </Text>

          {!pipeline && (
            <Select
              label="Pipeline"
              placeholder="Pick a pipeline"
              data={(instances.data ?? []).filter((i) => i.config_version).map((i) => ({ value: i.id, label: i.repo ? `${i.name} (${i.repo})` : i.name }))}
              value={instanceId}
              onChange={choosePipeline}
              searchable
              nothingFoundMessage="No saved pipelines"
            />
          )}

          {noGitHub && (
            <Alert color="yellow" icon={<IconAlertTriangle />}>
              Watches read pull requests with your GitHub sign-in, and you're not signed in.{" "}
              <Anchor component={Link} to="/settings">
                Sign in on the Settings page
              </Anchor>
              .
            </Alert>
          )}
          <Autocomplete
            label="Repository"
            description="owner/name; any repository your GitHub sign-in can read"
            placeholder="owner/name"
            data={(repositories.data ?? []).map((r) => r.full_name)}
            value={repo}
            onChange={setRepo}
            limit={30}
          />

          <Switch
            label="Post results on pull requests"
            description={
              post
                ? `Runs post the pipeline's comments and statuses on each pull request, from your GitHub account${github.data?.login ? ` (@${github.data.login})` : ""}. A finding isn't posted twice.`
                : "Off: results only show here in the dashboard. You can turn this on later."
            }
            checked={post}
            onChange={(e) => setPost(e.currentTarget.checked)}
          />

          {chosen && !chosen.config_version && (
            <Alert color="yellow" icon={<IconInfoCircle />}>
              {chosen.name} has no saved version yet, so it can't run.
            </Alert>
          )}

          {claude.data && !claude.data.configured && (
            <Alert color="yellow" icon={<IconInfoCircle />}>
              No Claude account is set on the{" "}
              <Anchor component={Link} to="/settings">
                Settings page
              </Anchor>
              . The watch will still note pull requests, but pipelines that use Claude Code can't start until one is set.
            </Alert>
          )}

          {error && (
            <Alert color="red" icon={<IconAlertTriangle />} title="Not watching">
              {error.message}
              {error instanceof ApiRequestError && error.problems.length > 1 && (
                <List size="sm" mt={4}>
                  {error.problems.map((p) => (
                    <List.Item key={`${p.path}:${p.message}`}>
                      {p.path && <code>{p.path}</code>} {p.message}
                    </List.Item>
                  ))}
                </List>
              )}
            </Alert>
          )}

          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>
              Cancel
            </Button>
            <Button type="submit" loading={create.isPending} disabled={!instanceId || !repo.trim()}>
              Watch
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
