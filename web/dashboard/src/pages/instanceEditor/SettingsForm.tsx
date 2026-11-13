import { Alert, Autocomplete, Checkbox, Group, MultiSelect, NumberInput, SegmentedControl, SimpleGrid, Stack, TagsInput, Text, TextInput } from "@mantine/core";
import { useState } from "react";
import type { Schemas } from "../../api/client";
import { outputLabel } from "../../components/StatusBadges";
import { type Edit, type InstanceView, setList, setValue } from "../../lib/instanceYaml";

/** Pull request events the runner accepts (InstanceConfigParser.KnownPullRequestEvents). */
const pullRequestEvents = ["opened", "synchronize", "reopened", "ready_for_review"];
const adapters = ["claude-code", "mock"];
const models = ["default", "sonnet", "opus", "haiku"];
const outputs = Object.keys(outputLabel) as Schemas["ApprovedOutput"][];

const outputHelp: Record<Schemas["ApprovedOutput"], string> = {
  pr_review_comment: "Findings as inline comments on the changed lines",
  pr_summary_comment: "One comment summarizing the run",
  commit_status: "A pass/fail status on the PR's head commit (from gate tools)",
};

/** A text field that changes the YAML when it loses focus or Enter is pressed, not on every keystroke. */
function CommitField({ label, description, value, onCommit, disabled, data }: {
  label: string;
  description?: string;
  value: string;
  onCommit: (value: string) => void;
  disabled?: boolean;
  data?: string[];
}) {
  const [draft, setDraft] = useState(value);
  const commit = () => draft.trim() !== value && onCommit(draft.trim());
  const shared = {
    label,
    description,
    value: draft,
    disabled,
    onBlur: commit,
    onKeyDown: (e: React.KeyboardEvent) => e.key === "Enter" && commit(),
  };
  return data ? (
    <Autocomplete {...shared} data={data} onChange={setDraft} onOptionSubmit={(v) => v !== value && onCommit(v)} />
  ) : (
    <TextInput {...shared} onChange={(e) => setDraft(e.currentTarget.value)} />
  );
}

interface SettingsFormProps {
  view: InstanceView;
  /** False when editing an existing instance: renaming would create a different instance. */
  canRename: boolean;
  onEdit: (edit: Edit) => void;
}

/** Everything about the instance except its stages. Each field edits the YAML in place. */
export function SettingsForm({ view, canRename, onEdit }: SettingsFormProps) {
  const repoMode = view.modes.includes("repo");
  return (
    <Stack gap="lg" maw={760}>
      <SimpleGrid cols={{ base: 1, sm: 2 }}>
        <CommitField
          key={`name:${view.name}`}
          label="Name"
          description={canRename ? "Lowercase letters, digits, and hyphens; also the file name" : "Fixed for an existing instance (edit it in YAML to create a copy)"}
          value={view.name}
          disabled={!canRename}
          onCommit={(v) => onEdit(setValue(["name"], v))}
        />
        <div>
          <Text size="sm" fw={500}>
            Selection
          </Text>
          <Text size="xs" c="dimmed" mb={4}>
            Adaptive (picking tools by their track record) isn't implemented yet
          </Text>
          <SegmentedControl
            value={view.selection}
            onChange={(v) => onEdit(setValue(["selection"], v))}
            data={[
              { value: "all", label: "All matching tools" },
              { value: "adaptive", label: "Adaptive", disabled: true },
            ]}
          />
        </div>
      </SimpleGrid>

      <Stack gap={6}>
        <Text size="sm" fw={500}>
          Where it runs
        </Text>
        <Group>
          <Checkbox
            label="Pull requests (GitHub Action)"
            checked={repoMode}
            onChange={(e) =>
              onEdit(setList(["modes"], e.currentTarget.checked ? ["repo", ...view.modes.filter((m) => m !== "repo")] : view.modes.filter((m) => m !== "repo"), { flow: true }))
            }
          />
          <Checkbox
            label="Locally (mcc run)"
            checked={view.modes.includes("local")}
            onChange={(e) =>
              onEdit(setList(["modes"], e.currentTarget.checked ? [...view.modes.filter((m) => m !== "local"), "local"] : view.modes.filter((m) => m !== "local"), { flow: true }))
            }
          />
        </Group>
      </Stack>

      {repoMode && (
        <SimpleGrid cols={{ base: 1, sm: 2 }}>
          <MultiSelect
            label="Pull request events"
            description="Which pull request activity starts a run"
            data={pullRequestEvents}
            value={view.pullRequestEvents.filter((e) => pullRequestEvents.includes(e))}
            onChange={(events) => onEdit(setList(["triggers", "repo", "pull_request"], events, { flow: true }))}
          />
          <TagsInput
            label="Pushes to branches"
            description="Branch patterns, e.g. main"
            value={view.pushBranches}
            onChange={(branches) => onEdit(setList(["triggers", "repo", "push"], branches, { flow: true, quote: true }))}
          />
        </SimpleGrid>
      )}

      <SimpleGrid cols={{ base: 1, sm: 2 }}>
        <CommitField
          key={`adapter:${view.adapter}`}
          label="Agent runtime"
          description="claude-code runs Claude Code; mock answers from .mcc/mock (free, for demos)"
          value={view.adapter}
          data={adapters}
          onCommit={(v) => onEdit(setValue(["adapter"], v))}
        />
        <CommitField
          key={`model:${view.model}`}
          label="Model"
          description="Pin one so local and CI runs are comparable; default lets the runtime choose"
          value={view.model}
          data={models}
          onCommit={(v) => onEdit(setValue(["model"], v || "default"))}
        />
      </SimpleGrid>

      <Stack gap={6}>
        <Text size="sm" fw={500}>
          What it may post
        </Text>
        <Text size="xs" c="dimmed">
          A tool's output is posted only if both the tool and the instance allow it. Local runs only preview.
        </Text>
        {outputs.map((o) => (
          <Checkbox
            key={o}
            label={outputLabel[o]}
            description={outputHelp[o]}
            checked={view.outputs.includes(o)}
            onChange={(e) =>
              onEdit(setList(["outputs"], e.currentTarget.checked ? [...view.outputs, o] : view.outputs.filter((x) => x !== o)))
            }
          />
        ))}
      </Stack>

      <NumberInput
        label="Budget per run (USD)"
        description="Stops starting tools once a run has cost this much (where the runtime reports cost). Empty: no limit."
        min={0}
        step={0.5}
        decimalScale={2}
        w={260}
        value={view.maxCostUsd ?? ""}
        onChange={(v) => onEdit(setValue(["budget", "max_cost_usd"], typeof v === "number" && v > 0 ? v : null))}
      />

      {view.hasShadow && (
        <Alert color="gray">This instance has shadow runs configured; edit them in the YAML tab.</Alert>
      )}
    </Stack>
  );
}
