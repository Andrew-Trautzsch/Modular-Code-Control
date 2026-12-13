import { Checkbox, Group, MultiSelect, NumberInput, SegmentedControl, SimpleGrid, Stack, TagsInput, Text } from "@mantine/core";
import type { Schemas } from "../../api/client";
import { CommitField } from "../../components/CommitField";
import { outputLabel } from "../../components/StatusBadges";
import { defaultTrack, type InputNeed, type PipelineView } from "../../lib/pipelineYaml";
import { type Edit, setList, setValue } from "../../lib/yamlEdit";
import { defaultPin } from "./PipelineBoard";

/** Pull request events the runner accepts (PipelineParser.KnownPullRequestEvents). */
const pullRequestEvents = ["opened", "synchronize", "reopened", "ready_for_review"];
const adapters = ["claude-code", "mock"];
const models = ["haiku", "sonnet", "opus"];
const outputs = Object.keys(outputLabel) as Schemas["ApprovedOutput"][];

const outputHelp: Record<Schemas["ApprovedOutput"], string> = {
  pr_review_comment: "Findings as inline comments on the changed lines",
  pr_summary_comment: "One comment for findings elsewhere",
  commit_status: "A pass/fail status on the PR's head commit (from verdict tools)",
};

const needs: { value: InputNeed; label: string }[] = [
  { value: "required", label: "Required" },
  { value: "optional", label: "Optional" },
  { value: "none", label: "None" },
];

function Need({ label, description, value, onChange }: { label: string; description: string; value: InputNeed; onChange: (value: InputNeed) => void }) {
  return (
    <div>
      <Text size="sm" fw={500}>
        {label}
      </Text>
      <Text size="xs" c="dimmed" mb={4}>
        {description}
      </Text>
      <SegmentedControl value={value} onChange={(v) => onChange(v as InputNeed)} data={needs} aria-label={label} />
    </div>
  );
}

interface SettingsFormProps {
  view: PipelineView;
  /** False when editing an existing pipeline: renaming would create a different one. */
  canRename: boolean;
  library: Schemas["ToolSummary"][];
  onEdit: (edit: Edit) => void;
}

/** Everything about the pipeline except its cars. Each field edits the YAML in place. */
export function SettingsForm({ view, canRename, library, onEdit }: SettingsFormProps) {
  const repoMode = view.modes.includes("repo");
  const trackChoices = ["none", ...library.map((t) => (defaultPin(t) === "*" ? t.id : `${t.id}@${defaultPin(t)}`))];
  return (
    <Stack gap="lg" maw={760}>
      <SimpleGrid cols={{ base: 1, sm: 2 }}>
        <CommitField
          key={`name:${view.name}`}
          label="Name"
          description={canRename ? "Lowercase letters, digits, and hyphens; also the file name" : "Fixed for an existing pipeline (edit it in YAML to create a copy)"}
          value={view.name}
          disabled={!canRename}
          onCommit={(v) => onEdit(setValue(["name"], v))}
        />
        <CommitField
          key={`description:${view.description}`}
          label="Description"
          description="What the pipeline is for, in a sentence"
          value={view.description}
          onCommit={(v) => onEdit(setValue(["description"], v || null))}
        />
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
        <Need
          label="Task"
          description="A description of what to do (mcc run --task). None: the pipeline refuses one."
          value={view.inputTask}
          onChange={(v) => onEdit(setValue(["input", "task"], v === "optional" ? null : v))}
        />
        <Need
          label="Code change"
          description="The diff to work on. Required: tools are skipped without one. None: works in any folder."
          value={view.inputChange}
          onChange={(v) => onEdit(setValue(["input", "change"], v === "optional" ? null : v))}
        />
      </SimpleGrid>

      <SimpleGrid cols={{ base: 1, sm: 2 }}>
        <CommitField
          key={`adapter:${view.adapter}`}
          label="Agent runtime"
          description="claude-code runs Claude Code; mock answers from .mcc/mock (free, for demos)"
          value={view.adapter}
          data={adapters}
          onCommit={(v) => onEdit(setValue(["adapter"], v || null))}
        />
        <CommitField
          key={`model:${view.model ?? ""}`}
          label="Default model"
          description="For tools that don't name one. Empty: the account's default"
          value={view.model ?? ""}
          data={models}
          onCommit={(v) => onEdit(setValue(["model"], v || null))}
        />
      </SimpleGrid>

      <SimpleGrid cols={{ base: 1, sm: 2 }}>
        <CommitField
          key={`track:${view.track ?? ""}`}
          label="Track"
          description={`A tool whose instructions go into every agent. Empty: the default, ${defaultTrack} (no commits, pushes, or other permanent actions). none: no track.`}
          placeholder={defaultTrack}
          value={view.track ?? ""}
          data={trackChoices}
          onCommit={(v) => onEdit(setValue(["track"], v || null))}
        />
        <div>
          <Text size="sm" fw={500}>
            Workspace
          </Text>
          <Text size="xs" c="dimmed" mb={4}>
            In place: agents change the run's folder (mcc undo puts it back). Isolated: they work in a temporary copy, and the changes are kept aside for mcc apply
          </Text>
          <SegmentedControl
            value={view.workspace}
            onChange={(v) => onEdit(setValue(["workspace"], v === "in-place" ? null : v))}
            data={[
              { value: "in-place", label: "In place" },
              { value: "isolated", label: "Isolated" },
            ]}
            aria-label="Workspace"
          />
        </div>
      </SimpleGrid>

      <Stack gap={6}>
        <Text size="sm" fw={500}>
          What it may post
        </Text>
        <Text size="xs" c="dimmed">
          In pull request runs, MCC posts these for tools whose output allows them (findings, verdicts). Local runs only preview.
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
        description="Stops starting steps once a run has cost this much (where the runtime reports cost). Empty: no limit."
        min={0}
        step={0.5}
        decimalScale={2}
        w={260}
        value={view.maxCostUsd ?? ""}
        onChange={(v) => onEdit(setValue(["budget", "max_cost_usd"], typeof v === "number" && v > 0 ? v : null))}
      />
    </Stack>
  );
}
