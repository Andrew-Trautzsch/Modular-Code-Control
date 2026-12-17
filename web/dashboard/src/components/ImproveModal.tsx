import { Alert, Anchor, Button, Group, Modal, Stack, Text, Textarea } from "@mantine/core";
import { IconInfoCircle } from "@tabler/icons-react";
import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { useClaudeSettings, useStartImprovement } from "../api/queries";
import { Refused } from "../pages/improvement/shared";

/** Says what a tool should do better, and has MCC write tests from it. The tests then wait for approval. */
export function ImproveModal({ toolId, version, opened, onClose }: { toolId: string; version: string; opened: boolean; onClose: () => void }) {
  const navigate = useNavigate();
  const claude = useClaudeSettings();
  const start = useStartImprovement();
  const [request, setRequest] = useState("");
  const [guidance, setGuidance] = useState("");

  const close = () => {
    start.reset();
    onClose();
  };

  return (
    <Modal opened={opened} onClose={close} title={`Improve ${toolId} ${version}`} size="lg">
      <form
        onSubmit={(e) => {
          e.preventDefault();
          start.mutate(
            { tool_id: toolId, request: request.trim(), guidance: guidance.trim() || null, pause_at_five_hour: 0.9, pause_at_seven_day: 0.9, concurrency: 4 },
            { onSuccess: (s) => void navigate(`/improvements/${s.id}`) },
          );
        }}
      >
        <Stack>
          <Textarea
            label="What should be better?"
            description="In your own words: what should it do that it doesn't do now, or not well enough?"
            placeholder="e.g. Plans should say how to check each step and how to undo it."
            required
            data-autofocus
            autosize
            minRows={3}
            maxRows={10}
            value={request}
            onChange={(e) => setRequest(e.currentTarget.value)}
          />
          <Textarea
            label="Guidance"
            description="Optional: rules, examples of good and bad answers, or things that must not change."
            autosize
            minRows={3}
            maxRows={12}
            value={guidance}
            onChange={(e) => setGuidance(e.currentTarget.value)}
          />
          <Text size="sm" c="dimmed">
            MCC writes 20 small tests from this, and you check them before anything else happens. This first step is one run on your Claude plan. The tool itself
            doesn't change until you promote a new version.
          </Text>
          {claude.data && !claude.data.configured && (
            <Alert color="yellow" icon={<IconInfoCircle />}>
              This uses the Claude account on the{" "}
              <Anchor component={Link} to="/settings">
                Settings page
              </Anchor>
              , and none is set.
            </Alert>
          )}
          <Refused error={start.error} title="Couldn't start" />
          <Group justify="flex-end">
            <Button variant="default" onClick={close}>
              Cancel
            </Button>
            <Button type="submit" loading={start.isPending} disabled={request.trim() === ""}>
              Write the tests
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
