import {
  closestCorners,
  DndContext,
  type DragEndEvent,
  DragOverlay,
  type DragStartEvent,
  KeyboardSensor,
  PointerSensor,
  useDraggable,
  useDroppable,
  useSensor,
  useSensors,
} from "@dnd-kit/core";
import {
  horizontalListSortingStrategy,
  SortableContext,
  sortableKeyboardCoordinates,
  useSortable,
  verticalListSortingStrategy,
} from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import {
  ActionIcon,
  Autocomplete,
  Badge,
  Button,
  Card,
  Group,
  List,
  Menu,
  Paper,
  Popover,
  ScrollArea,
  Select,
  Stack,
  Switch,
  TagsInput,
  Text,
  TextInput,
  Tooltip,
} from "@mantine/core";
import {
  IconAlertTriangle,
  IconArrowRight,
  IconGripVertical,
  IconPlus,
  IconSearch,
  IconSettings,
  IconTrash,
} from "@tabler/icons-react";
import { type ReactNode, useState } from "react";
import type { Schemas } from "../../api/client";
import {
  addStage,
  addTool,
  type Edit,
  freeStageName,
  moveStage,
  moveTool,
  removeStage,
  removeTool,
  type StageView,
  type ToolRef,
  updateStage,
  updateTool,
} from "../../lib/instanceYaml";

type Library = Schemas["ToolSummary"][];

/** Problems the server reported, by where they point. */
export interface BoardProblems {
  stage: Map<number, string[]>;
  tool: Map<string, string[]>; // key: `${stage}/${index}`
  /** Warnings about a tool id (e.g. not published), shown on every card of that tool. */
  warnings: Map<string, string[]>;
}

type DragData =
  | { type: "library"; toolId: string }
  | { type: "tool"; stage: number; index: number }
  | { type: "column"; stage: number }
  | { type: "stage"; stage: number };

const toolKey = (stage: number, index: number) => `tool:${stage}:${index}`;

/** The version pin a tool gets when it's added: follow its live version's major (`^1.2.0`). */
export function defaultPin(tool: Schemas["ToolSummary"] | undefined): string {
  const live = tool?.versions.find((v) => v.status === "live");
  const any = tool?.versions.find((v) => v.status !== "observed") ?? tool?.versions[0];
  return live ? `^${live.version}` : any ? `^${any.version}` : "*";
}

function versionChoices(tool: Schemas["ToolSummary"] | undefined): string[] {
  const choices = new Set<string>();
  const live = tool?.versions.find((v) => v.status === "live");
  if (live) choices.add(`^${live.version}`);
  for (const v of tool?.versions ?? []) {
    if (v.status !== "observed") choices.add(v.version);
  }
  choices.add("*");
  return [...choices];
}

interface ToolSettingsProps {
  tool: ToolRef;
  stage: number;
  index: number;
  stages: StageView[];
  summary: Schemas["ToolSummary"] | undefined;
  onEdit: (edit: Edit) => void;
  onNotice: (message: string) => void;
}

function ToolSettings({ tool, stage, index, stages, summary, onEdit, onNotice }: ToolSettingsProps) {
  const [version, setVersion] = useState(tool.version);
  const stageName = stages[stage]?.name ?? "";
  const commitVersion = () => version.trim() && version.trim() !== tool.version && onEdit(updateTool(stage, index, { version: version.trim() }));

  return (
    <Stack gap="sm" w={300}>
      <Autocomplete
        label="Version"
        description="^1.2.0 follows the live version within 1.x; an exact version pins it"
        data={versionChoices(summary)}
        value={version}
        onChange={setVersion}
        onBlur={commitVersion}
        onOptionSubmit={(value) => onEdit(updateTool(stage, index, { version: value }))}
        onKeyDown={(e) => e.key === "Enter" && commitVersion()}
      />
      <TagsInput
        label="Only when these paths change"
        description="Globs such as src/**/*.sql; empty means always run"
        value={tool.paths}
        onChange={(paths) => onEdit(updateTool(stage, index, { paths }))}
        clearable
      />
      {stages.length > 1 && (
        <Select
          label="Move to stage"
          data={stages.map((s, i) => ({ value: String(i), label: s.name || `stage ${i + 1}`, disabled: i === stage }))}
          value={String(stage)}
          allowDeselect={false}
          onChange={(value) => {
            const target = Number(value);
            if (stages[target]?.tools.some((t) => t.id === tool.id)) {
              onNotice(`${tool.id} is already in ${stages[target]?.name}.`);
              return;
            }
            onEdit(moveTool({ stage, index }, { stage: target, index: stages[target]?.tools.length ?? 0 }));
          }}
        />
      )}
      <Button variant="light" color="red" leftSection={<IconTrash size={16} />} onClick={() => onEdit(removeTool(stage, index))}>
        Remove from {stageName}
      </Button>
    </Stack>
  );
}

interface ToolCardProps extends Omit<ToolSettingsProps, "summary"> {
  library: Library;
  problems: BoardProblems;
}

function ToolCard(props: ToolCardProps) {
  const { tool, stage, index, library, problems } = props;
  const { attributes, listeners, setNodeRef, transform, transition, isDragging } = useSortable({
    id: toolKey(stage, index),
    data: { type: "tool", stage, index } satisfies DragData,
  });
  const errors = problems.tool.get(`${stage}/${index}`) ?? [];
  const warnings = problems.warnings.get(tool.id) ?? [];
  const summary = library.find((t) => t.id === tool.id);

  return (
    <Card
      ref={setNodeRef}
      withBorder
      padding="xs"
      style={{
        transform: CSS.Transform.toString(transform),
        transition,
        opacity: isDragging ? 0.4 : 1,
        borderColor: errors.length > 0 ? "var(--mantine-color-red-6)" : undefined,
      }}
      data-testid={`tool-card-${stage}-${tool.id}`}
    >
      <Group gap={6} wrap="nowrap" align="flex-start">
        <ActionIcon variant="subtle" color="gray" size="sm" aria-label={`Drag ${tool.id}`} {...attributes} {...listeners} style={{ cursor: "grab" }}>
          <IconGripVertical size={14} />
        </ActionIcon>
        <Stack gap={2} style={{ flex: 1, minWidth: 0 }}>
          <Group gap={6} wrap="nowrap">
            <Text size="sm" fw={600} truncate>
              {tool.id || "(no id)"}
            </Text>
            {warnings.length > 0 && (
              <Tooltip label={warnings.join("; ")} multiline w={260}>
                <IconAlertTriangle size={14} color="var(--mantine-color-yellow-6)" aria-label={`Warning: ${warnings.join("; ")}`} />
              </Tooltip>
            )}
          </Group>
          <Group gap={4}>
            <Badge size="xs" variant="default" ff="monospace">
              {tool.version || "no version"}
            </Badge>
            {tool.paths.length > 0 && (
              <Tooltip label={tool.paths.join(", ")}>
                <Badge size="xs" variant="outline" color="gray">
                  {tool.paths.length === 1 ? `when ${tool.paths[0]}` : `when ${tool.paths.length} paths`}
                </Badge>
              </Tooltip>
            )}
          </Group>
          {errors.length > 0 && (
            <List size="xs" c="red">
              {errors.map((e) => (
                <List.Item key={e}>{e}</List.Item>
              ))}
            </List>
          )}
        </Stack>
        <Popover position="bottom-end" withArrow shadow="md" trapFocus>
          <Popover.Target>
            <ActionIcon variant="subtle" color="gray" size="sm" aria-label={`Edit ${tool.id} in ${props.stages[stage]?.name}`}>
              <IconSettings size={14} />
            </ActionIcon>
          </Popover.Target>
          <Popover.Dropdown>
            <ToolSettings {...props} summary={summary} />
          </Popover.Dropdown>
        </Popover>
      </Group>
    </Card>
  );
}

interface StageColumnProps {
  stage: StageView;
  index: number;
  stages: StageView[];
  library: Library;
  problems: BoardProblems;
  onEdit: (edit: Edit) => void;
  onNotice: (message: string) => void;
}

function StageName({ stage, index, onEdit }: { stage: StageView; index: number; onEdit: (edit: Edit) => void }) {
  const [name, setName] = useState(stage.name);
  const commit = () => name.trim() !== stage.name && onEdit(updateStage(index, { name: name.trim() }));
  return (
    <TextInput
      size="xs"
      fw={600}
      aria-label={`Name of stage ${index + 1}`}
      value={name}
      onChange={(e) => setName(e.currentTarget.value)}
      onBlur={commit}
      onKeyDown={(e) => e.key === "Enter" && commit()}
      style={{ flex: 1 }}
    />
  );
}

function StageColumn({ stage, index, stages, library, problems, onEdit, onNotice }: StageColumnProps) {
  const sortable = useSortable({ id: `stage:${index}`, data: { type: "stage", stage: index } satisfies DragData });
  const drop = useDroppable({ id: `column:${index}`, data: { type: "column", stage: index } satisfies DragData });
  const errors = problems.stage.get(index) ?? [];

  return (
    <Paper
      ref={sortable.setNodeRef}
      withBorder
      p="sm"
      w={280}
      miw={280}
      style={{
        transform: CSS.Transform.toString(sortable.transform),
        transition: sortable.transition,
        opacity: sortable.isDragging ? 0.4 : 1,
        borderColor: errors.length > 0 ? "var(--mantine-color-red-6)" : undefined,
      }}
      aria-label={`Stage ${stage.name}`}
      role="group"
    >
      <Stack gap="xs">
        <Group gap={4} wrap="nowrap">
          <ActionIcon
            variant="subtle"
            color="gray"
            size="sm"
            aria-label={`Drag stage ${stage.name}`}
            {...sortable.attributes}
            {...sortable.listeners}
            style={{ cursor: "grab" }}
          >
            <IconGripVertical size={14} />
          </ActionIcon>
          <StageName key={stage.name} stage={stage} index={index} onEdit={onEdit} />
          <Tooltip label={stage.tools.length > 0 ? "Move or remove its tools first" : `Remove stage ${stage.name}`}>
            <ActionIcon
              variant="subtle"
              color="red"
              size="sm"
              aria-label={`Remove stage ${stage.name}`}
              disabled={stage.tools.length > 0 || stages.length === 1}
              onClick={() => onEdit(removeStage(index))}
            >
              <IconTrash size={14} />
            </ActionIcon>
          </Tooltip>
        </Group>
        <Switch
          size="xs"
          label="Run its tools in parallel"
          checked={stage.parallel}
          onChange={(e) => onEdit(updateStage(index, { parallel: e.currentTarget.checked }))}
        />
        {errors.length > 0 && (
          <List size="xs" c="red">
            {errors.map((e) => (
              <List.Item key={e}>{e}</List.Item>
            ))}
          </List>
        )}
        <SortableContext items={stage.tools.map((_, j) => toolKey(index, j))} strategy={verticalListSortingStrategy}>
          <Stack
            ref={drop.setNodeRef}
            gap={6}
            mih={90}
            p={4}
            style={{
              borderRadius: "var(--mantine-radius-sm)",
              outline: drop.isOver ? "2px dashed var(--mantine-color-blue-5)" : "1px dashed var(--mantine-color-default-border)",
            }}
          >
            {stage.tools.map((tool, j) => (
              <ToolCard
                key={toolKey(index, j)}
                tool={tool}
                stage={index}
                index={j}
                stages={stages}
                library={library}
                problems={problems}
                onEdit={onEdit}
                onNotice={onNotice}
              />
            ))}
            {stage.tools.length === 0 && (
              <Text size="xs" c="dimmed" ta="center" py="md">
                Drag tools here
              </Text>
            )}
          </Stack>
        </SortableContext>
      </Stack>
    </Paper>
  );
}

function LibraryItem({ tool, stages, onAdd }: { tool: Schemas["ToolSummary"]; stages: StageView[]; onAdd: (stage: number) => void }) {
  const { attributes, listeners, setNodeRef, isDragging } = useDraggable({
    id: `library:${tool.id}`,
    data: { type: "library", toolId: tool.id } satisfies DragData,
  });
  const live = tool.versions.find((v) => v.status === "live");

  return (
    <Card ref={setNodeRef} withBorder padding="xs" style={{ opacity: isDragging ? 0.4 : 1 }}>
      <Group gap={6} wrap="nowrap">
        <ActionIcon variant="subtle" color="gray" size="sm" aria-label={`Drag ${tool.id} into a stage`} {...attributes} {...listeners} style={{ cursor: "grab" }}>
          <IconGripVertical size={14} />
        </ActionIcon>
        <Stack gap={0} style={{ flex: 1, minWidth: 0 }}>
          <Text size="sm" fw={500} truncate>
            {tool.id}
          </Text>
          <Text size="xs" c="dimmed">
            {live ? `live ${live.version}` : "not published"}
          </Text>
        </Stack>
        <Menu position="bottom-end" withinPortal>
          <Menu.Target>
            <ActionIcon variant="subtle" size="sm" aria-label={`Add ${tool.id} to a stage`}>
              <IconPlus size={14} />
            </ActionIcon>
          </Menu.Target>
          <Menu.Dropdown>
            <Menu.Label>Add to stage</Menu.Label>
            {stages.map((s, i) => (
              <Menu.Item key={`${i}:${s.name}`} onClick={() => onAdd(i)} disabled={s.tools.some((t) => t.id === tool.id)}>
                {s.name || `stage ${i + 1}`}
              </Menu.Item>
            ))}
          </Menu.Dropdown>
        </Menu>
      </Group>
    </Card>
  );
}

function ToolLibrary({ library, stages, onAdd }: { library: Library; stages: StageView[]; onAdd: (toolId: string, stage: number) => void }) {
  const [search, setSearch] = useState("");
  const shown = library.filter((t) => t.id.includes(search.trim().toLowerCase()));
  return (
    <Stack gap="xs">
      <Text fw={600} size="sm">
        Tool library
      </Text>
      <TextInput
        size="xs"
        placeholder="Search tools"
        leftSection={<IconSearch size={14} />}
        value={search}
        onChange={(e) => setSearch(e.currentTarget.value)}
        aria-label="Search tools"
      />
      {shown.map((tool) => (
        <LibraryItem key={tool.id} tool={tool} stages={stages} onAdd={(stage) => onAdd(tool.id, stage)} />
      ))}
      {library.length === 0 && (
        <Text size="xs" c="dimmed">
          No tools in the API yet. Publish them with mcc tools publish.
        </Text>
      )}
    </Stack>
  );
}

export interface PipelineBoardProps {
  stages: StageView[];
  library: Library;
  problems: BoardProblems;
  onEdit: (edit: Edit) => void;
  onNotice: (message: string) => void;
}

/**
 * The pipeline as a board: stages left to right (they run in order), each with its tools. Tools are dragged in from
 * the library, between stages, and within a stage; stages are dragged by their handle. Every drag has a button or
 * keyboard equivalent (the + menu, the settings popover, and dnd-kit's keyboard dragging with space and arrows).
 */
export function PipelineBoard({ stages, library, problems, onEdit, onNotice }: PipelineBoardProps) {
  const [active, setActive] = useState<DragData | null>(null);
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 5 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }),
  );

  const add = (toolId: string, stage: number, index?: number) => {
    if (stages[stage]?.tools.some((t) => t.id === toolId)) {
      onNotice(`${toolId} is already in ${stages[stage]?.name}.`);
      return;
    }
    onEdit(addTool(stage, { id: toolId, version: defaultPin(library.find((t) => t.id === toolId)), paths: [] }, index));
  };

  const onDragStart = (event: DragStartEvent) => setActive((event.active.data.current as DragData | undefined) ?? null);

  const onDragEnd = ({ active: dragged, over }: DragEndEvent) => {
    setActive(null);
    const from = dragged.data.current as DragData | undefined;
    const to = over?.data.current as DragData | undefined;
    if (!from || !to || to.type === "library") return;

    const targetStage = to.stage;
    const targetIndex = to.type === "tool" ? to.index : (stages[targetStage]?.tools.length ?? 0);

    switch (from.type) {
      case "library":
        add(from.toolId, targetStage, targetIndex);
        return;
      case "tool": {
        if (to.type === "stage" && to.stage === from.stage) return;
        const sameStage = from.stage === targetStage;
        const tool = stages[from.stage]?.tools[from.index];
        if (!sameStage && stages[targetStage]?.tools.some((t) => t.id === tool?.id)) {
          onNotice(`${tool?.id} is already in ${stages[targetStage]?.name}.`);
          return;
        }
        // Dropped on its own column's empty space: to the end.
        const index = sameStage && to.type !== "tool" ? (stages[targetStage]?.tools.length ?? 1) - 1 : targetIndex;
        if (sameStage && index === from.index) return;
        onEdit(moveTool({ stage: from.stage, index: from.index }, { stage: targetStage, index }));
        return;
      }
      case "stage":
        if (targetStage !== from.stage) onEdit(moveStage(from.stage, targetStage));
        return;
      default:
        return;
    }
  };

  let overlay: ReactNode = null;
  if (active?.type === "library") overlay = active.toolId;
  if (active?.type === "tool") overlay = stages[active.stage]?.tools[active.index]?.id;
  if (active?.type === "stage") overlay = `stage ${stages[active.stage]?.name}`;

  return (
    <DndContext sensors={sensors} collisionDetection={closestCorners} onDragStart={onDragStart} onDragEnd={onDragEnd} onDragCancel={() => setActive(null)}>
      <Group align="flex-start" wrap="nowrap" gap="md">
        <ScrollArea.Autosize mah="70vh" w={240} miw={240} type="auto" offsetScrollbars>
          <ToolLibrary library={library} stages={stages} onAdd={(toolId, stage) => add(toolId, stage)} />
        </ScrollArea.Autosize>
        <ScrollArea type="auto" offsetScrollbars style={{ flex: 1 }}>
          <SortableContext items={stages.map((_, i) => `stage:${i}`)} strategy={horizontalListSortingStrategy}>
            <Group align="flex-start" wrap="nowrap" gap="xs" pb="sm">
              {stages.map((stage, i) => (
                <Group key={`stage:${i}`} align="flex-start" wrap="nowrap" gap="xs">
                  {i > 0 && <IconArrowRight size={18} style={{ marginTop: 14 }} color="var(--mantine-color-dimmed)" aria-hidden />}
                  <StageColumn
                    stage={stage}
                    index={i}
                    stages={stages}
                    library={library}
                    problems={problems}
                    onEdit={onEdit}
                    onNotice={onNotice}
                  />
                </Group>
              ))}
              <Button
                variant="default"
                leftSection={<IconPlus size={16} />}
                onClick={() => onEdit(addStage(freeStageName(stages, stages.length === 0 ? "review" : "stage")))}
                mt={4}
              >
                Add stage
              </Button>
            </Group>
          </SortableContext>
        </ScrollArea>
      </Group>
      <DragOverlay>
        {overlay ? (
          <Card withBorder padding="xs" shadow="md" w={240}>
            <Text size="sm" fw={600}>
              {overlay}
            </Text>
          </Card>
        ) : null}
      </DragOverlay>
    </DndContext>
  );
}
