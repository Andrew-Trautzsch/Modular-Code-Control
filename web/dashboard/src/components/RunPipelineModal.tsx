import { Alert, Anchor, Autocomplete, Button, Group, List, Modal, NumberInput, SegmentedControl, Stack, Text, Textarea, TextInput } from "@mantine/core";
import { IconAlertTriangle, IconInfoCircle } from "@tabler/icons-react";
import { useState } from "react";
import { Link, useNavigate } from "react-router";
import type { Schemas } from "../api/client";
import { ApiRequestError, useClaudeSettings, useGitHubRepositories, useGitHubSettings, useStartRun } from "../api/queries";

type Where = "repository" | "empty";
type What = "branch" | "pull-request";

/**
 * Runs a pipeline's latest saved version now, from the dashboard: on a branch or pull request of a repository (checked
 * out with the GitHub sign-in), or in an empty folder. Nothing is posted to GitHub; the run page follows it.
 */
export function RunPipelineModal({ pipeline, opened, onClose }: { pipeline: Schemas["InstanceSummary"]; opened: boolean; onClose: () => void }) {
  const navigate = useNavigate();
  const claude = useClaudeSettings();
  const github = useGitHubSettings();
  const signedIn = github.data?.signed_in ?? false;
  const repositories = useGitHubRepositories(signedIn && opened);
  const start = useStartRun(pipeline.id);

  const [where, setWhere] = useState<Where>(pipeline.repo ? "repository" : "empty");
  const [repo, setRepo] = useState(pipeline.repo ?? "");
  const [what, setWhat] = useState<What>("branch");
  const [branch, setBranch] = useState("");
  const [pullRequest, setPullRequest] = useState<number | string>("");
  const [task, setTask] = useState("");

  const close = () => {
    start.reset();
    onClose();
  };

  const submit = () => {
    const onRepo = where === "repository";
    start.mutate(
      {
        repo: onRepo ? repo.trim() || null : null,
        branch: onRepo && what === "branch" ? branch.trim() || null : null,
        pull_request: onRepo && what === "pull-request" && typeof pullRequest === "number" ? pullRequest : null,
        task: task.trim() || null,
      },
      { onSuccess: ({ run_id }) => void navigate(`/runs/${run_id}`, { state: { started: true } }) },
    );
  };

  const error = start.error;
  return (
    <Modal opened={opened} onClose={close} title={`Run ${pipeline.name}`} size="lg">
      <form
        onSubmit={(e) => {
          e.preventDefault();
          submit();
        }}
      >
        <Stack>
          <Text size="sm" c="dimmed">
            Runs the latest saved version (v{pipeline.config_version}) on this machine, in a temporary folder that's deleted afterwards. Nothing is posted to
            GitHub; the run page shows each tool's answer and any files it changed.
          </Text>

          <div>
            <Text size="sm" fw={500} mb={4}>
              Run on
            </Text>
            <SegmentedControl
              aria-label="Run on"
              value={where}
              onChange={(v) => setWhere(v as Where)}
              data={[
                { value: "repository", label: "A repository" },
                { value: "empty", label: "An empty folder" },
              ]}
            />
          </div>

          {where === "repository" ? (
            <>
              {!signedIn && github.isSuccess && (
                <Alert color="yellow" icon={<IconAlertTriangle />}>
                  Running on a repository uses your GitHub sign-in, and you're not signed in.{" "}
                  <Anchor component={Link} to="/settings">
                    Sign in on the Settings page
                  </Anchor>
                  .
                </Alert>
              )}
              <Autocomplete
                label="Repository"
                description="owner/name; MCC checks it out with your GitHub sign-in"
                placeholder="owner/name"
                data={(repositories.data ?? []).map((r) => r.full_name)}
                value={repo}
                onChange={setRepo}
                limit={30}
              />
              <SegmentedControl
                aria-label="Branch or pull request"
                value={what}
                onChange={(v) => setWhat(v as What)}
                data={[
                  { value: "branch", label: "A branch" },
                  { value: "pull-request", label: "A pull request" },
                ]}
              />
              {what === "branch" ? (
                <TextInput
                  label="Branch"
                  description="Its change is compared with the default branch. Empty: the default branch (no change)."
                  placeholder="default branch"
                  value={branch}
                  onChange={(e) => setBranch(e.currentTarget.value)}
                />
              ) : (
                <NumberInput
                  label="Pull request"
                  description="Its change is compared with the branch it goes into; tools that ask get its GitHub data."
                  placeholder="12"
                  min={1}
                  allowDecimal={false}
                  value={pullRequest}
                  onChange={setPullRequest}
                />
              )}
            </>
          ) : (
            <Text size="sm" c="dimmed">
              For pipelines that need no code, e.g. one that works from a task alone.
            </Text>
          )}

          <Textarea
            label="Task"
            description="What the pipeline should do, for pipelines that take one. Leave it empty for the others."
            autosize
            minRows={2}
            maxRows={8}
            value={task}
            onChange={(e) => setTask(e.currentTarget.value)}
          />

          {claude.data && !claude.data.configured && (
            <Alert color="yellow" icon={<IconInfoCircle />}>
              Dashboard runs use the Claude account on the{" "}
              <Anchor component={Link} to="/settings">
                Settings page
              </Anchor>
              , and none is set. Pipelines that use Claude Code won't start until one is.
            </Alert>
          )}

          {error && (
            <Alert color="red" icon={<IconAlertTriangle />} title="Not started">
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
            <Button variant="default" onClick={close}>
              Cancel
            </Button>
            <Button type="submit" loading={start.isPending}>
              Run
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
