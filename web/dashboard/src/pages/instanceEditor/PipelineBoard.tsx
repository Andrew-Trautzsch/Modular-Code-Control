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
import { horizontalListSortingStrategy, SortableContext, sortableKeyboardCoordinates, useSortable } from "@dnd-kit/sortable";
import { CSS } from "@dnd-kit/utilities";
import {
  ActionIcon,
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
  TagsInput,
  Text,
  TextInput,
  Tooltip,
} from "@mantine/core";
import {
  IconAlertTriangle,
  IconArrowDown,
  IconArrowRight,
  IconArrowUp,
  IconGripVertical,
  IconPlus,
  IconSearch,
  IconSettings,
  IconTrash,
} from "@tabler/icons-react";
import { type ReactNode, useState } from "react";
import type { Schemas } from "../../api/client";
import { CommitField } from "../../components/CommitField";
import {
  addCar,
  addStep,
  addTool,
  type CarView,
  effectiveRelation,
  freeCarName,
  moveCar,
  moveStep,
  moveTool,
  type Relation,
  removeCar,
  removeTool,
  type Target,
  type ToolEntryView,
  updateCar,
  updateTool,
  defaultTrack,
} from "../../lib/pipelineYaml";
import type { Edit } from "../../lib/yamlEdit";

type Library = Schemas["ToolSummary"][];

/** Problems the server reported, by where they point. */
export interface BoardProblems {
  car: Map<number, string[]>;
  /** key: `${car}/${step}` */
  step: Map<string, string[]>;
  /** key: `${car}/${step}/${index}` */
  tool: Map<string, string[]>;
  /** Warnings about a tool id (e.g. not published), shown on every card of that tool. */
  warnings: Map<string, string[]>;
}

type DragData =
  | { type: "library"; toolId: string }
  | { type: "tool"; car: number; step: number; index: number }
  | { type: "step"; car: number; step: number }
  | { type: "newstep"; car: number; at: number }
  | { type: "car"; car: number };

const toolKey = (car: number, step: number, index: number) => `tool:${car}:${step}:${index}`;

export const relationHelp: Record<Relation, string> = {
  continue: "continues the previous tool's conversation (a copy of it), with its model",
  pipe: "a fresh agent that gets the previous step's answers",
  independent: "a fresh agent; nothing is passed on",
};

const relationColor: Record<Relation, string> = { continue: "violet", pipe: "blue", independent: "gray" };

/** The live version of a tool, or its newest saved one. */
function latest(tool: Schemas["ToolSummary"] | undefined) {
  return tool?.versions.find((v) => v.status === "live") ?? tool?.versions.find((v) => v.status !== "observed") ?? tool?.versions[0];
}

/** The version range a tool gets when it's added: follow its live version's major (`^1.2.0`). */
export function defaultPin(tool: Schemas["ToolSummary"] | undefined): string {
  const version = latest(tool);
  return version ? `^${version.version}` : "*";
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

const models = ["haiku", "sonnet", "opus"];

/** Badges for what a tool can do that goes beyond reading: changing files, running commands, using the web. */
function AbilityBadges({ about }: { about: Schemas["ToolAbout"] | null | undefined }) {
  if (!about) return null;
  const notable = about.abilities.filter((a) => a !== "read");
  return (
    <>
      {about.abilities.length === 0 && (
        <Badge size="xs" variant="outline" color="gray" tt="none">
          no tools
        </Badge>
      )}
      {notable.map((a) => (
        <Tooltip key={a} label={a === "edit" ? "can change files" : a === "run" ? (about.commands ? `can run: ${about.commands.join(", ")}` : "can run any shell command") : "can use the web"}>
          <Badge size="xs" variant="light" color="orange" tt="none">
            {a}
          </Badge>
        </Tooltip>
      ))}
      <Badge size="xs" variant="outline" color="gray" tt="none">
        {about.output_format}
      </Badge>
    </>
  );
}

interface Place {
  car: number;
  step: number;
  index: number;
}

/** Every step a tool could go to, plus a new step at the end of each car, for the "Move to" menu. */
function targets(cars: CarView[], from: Place, toolId: string) {
  const options: { value: string; label: string; disabled?: boolean }[] = [];
  cars.forEach((car, c) => {
    car.steps.forEach((step, s) => {
      const here = c === from.car && s === from.step;
      options.push({
        value: `${c}:${s}`,
        label: `${car.name || `car ${c + 1}`} · with step ${s + 1}`,
        disabled: here || step.tools.some((t) => t.id === toolId),
      });
    });
    options.push({ value: `${c}:new`, label: `${car.name || `car ${c + 1}`} · as a new step at the end` });
  });
  return options;
}

function parseTarget(value: string, cars: CarView[]): Target {
  const [car, step] = value.split(":");
  return step === "new" ? { car: Number(car), newStepAt: cars[Number(car)]?.steps.length ?? 0 } : { car: Number(car), step: Number(step), index: 999 };
}

interface ToolSettingsProps {
  tool: ToolEntryView;
  place: Place;
  cars: CarView[];
  summary: Schemas["ToolSummary"] | undefined;
  onEdit: (edit: Edit) => void;
}

function ToolSettings({ tool, place, cars, summary, onEdit }: ToolSettingsProps) {
  const { car, step, index } = place;
  const relation = effectiveRelation(cars, car, step, index);
  const continues = relation === "continue";
  const about = latest(summary)?.about;
  return (
    <Stack gap="sm" w={320}>
      <CommitField
        label="Version"
        description="^1.2.0 follows the live version within 1.x; an exact version pins it"
        data={versionChoices(summary)}
        value={tool.version}
        onCommit={(version) => onEdit(updateTool(car, step, index, { version: version || "*" }))}
      />
      {step === 0 ? (
        <Text size="xs" c="dimmed">
          The first step of a car takes the car's relation ({relation}): set it in the car's settings.
        </Text>
      ) : (
        <Select
          label="Gets work from the step before"
          description={relationHelp[relation]}
          data={[
            { value: "", label: `Default (${cars[car]?.steps[step - 1]?.parallel ? "pipe" : "continue"})` },
            { value: "continue", label: "continue: same conversation" },
            { value: "pipe", label: "pipe: previous answers as input" },
            { value: "independent", label: "independent: nothing passed on" },
          ]}
          value={tool.after ?? ""}
          allowDeselect={false}
          onChange={(value) => onEdit(updateTool(car, step, index, { after: (value || null) as Relation | null }))}
        />
      )}
      <CommitField
        key={`model:${tool.model ?? ""}:${continues}`}
        label="Model"
        description={
          continues
            ? "A tool that continues a conversation keeps its model"
            : `Empty: the tool's own${about?.model ? ` (${about.model})` : ""}, else the pipeline's`
        }
        data={models}
        value={tool.model ?? ""}
        disabled={continues && !tool.model}
        onCommit={(model) => onEdit(updateTool(car, step, index, { model: model || null }))}
      />
      <TagsInput
        label="Only when these paths change"
        description="Globs such as src/**/*.sql; empty means always run"
        value={tool.paths}
        onChange={(paths) => onEdit(updateTool(car, step, index, { paths }))}
        clearable
      />
      <Select
        label="Move to"
        placeholder="Pick a step"
        data={targets(cars, place, tool.id)}
        value={null}
        onChange={(value) => value && onEdit(moveTool(place, parseTarget(value, cars)))}
      />
      <Button variant="light" color="red" leftSection={<IconTrash size={16} />} onClick={() => onEdit(removeTool(car, step, index))}>
        Remove
      </Button>
    </Stack>
  );
}

interface ToolCardProps {
  tool: ToolEntryView;
  place: Place;
  cars: CarView[];
  library: Library;
  problems: BoardProblems;
  onEdit: (edit: Edit) => void;
}

function ToolCard({ tool, place, cars, library, problems, onEdit }: ToolCardProps) {
  const { car, step, index } = place;
  const { attributes, listeners, setNodeRef, transform, isDragging } = useDraggable({
    id: toolKey(car, step, index),
    data: { type: "tool", car, step, index } satisfies DragData,
  });
  const errors = problems.tool.get(`${car}/${step}/${index}`) ?? [];
  const warnings = problems.warnings.get(tool.id) ?? [];
  const summary = library.find((t) => t.id === tool.id);
  const about = latest(summary)?.about;
  const relation = effectiveRelation(cars, car, step, index);
  const model = relation === "continue" ? null : (tool.model ?? about?.model ?? null);
  const carName = cars[car]?.name ?? "";

  return (
    <Card
      ref={setNodeRef}
      withBorder
      padding="xs"
      w={230}
      style={{
        transform: CSS.Translate.toString(transform),
        opacity: isDragging ? 0.4 : 1,
        borderColor: errors.length > 0 ? "var(--mantine-color-red-6)" : undefined,
      }}
      data-testid={`tool-card-${car}-${step}-${tool.id}`}
    >
      <Group gap={6} wrap="nowrap" align="flex-start">
        <ActionIcon variant="subtle" color="gray" size="sm" aria-label={`Drag ${tool.id}`} {...attributes} {...listeners} style={{ cursor: "grab" }}>
          <IconGripVertical size={14} />
        </ActionIcon>
        <Stack gap={2} style={{ flex: 1, minWidth: 0 }}>
          <Group gap={6} wrap="nowrap">
            <Text size="sm" fw={600} truncate>
              {tool.id || "(no tool)"}
            </Text>
            {warnings.length > 0 && (
              <Tooltip label={warnings.join("; ")} multiline w={260}>
                <IconAlertTriangle size={14} color="var(--mantine-color-yellow-6)" aria-label={`Warning: ${warnings.join("; ")}`} />
              </Tooltip>
            )}
          </Group>
          <Group gap={4}>
            <Badge size="xs" variant="default" ff="monospace" tt="none">
              {tool.version}
            </Badge>
            <Tooltip label={relationHelp[relation]} multiline w={240}>
              <Badge size="xs" variant="light" color={relationColor[relation]} tt="none">
                {relation}
              </Badge>
            </Tooltip>
            {model && (
              <Badge size="xs" variant="outline" color="grape" tt="none">
                {model}
              </Badge>
            )}
            <AbilityBadges about={about} />
            {tool.paths.length > 0 && (
              <Tooltip label={tool.paths.join(", ")}>
                <Badge size="xs" variant="outline" color="gray" tt="none">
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
            <ActionIcon variant="subtle" color="gray" size="sm" aria-label={`Edit ${tool.id} in ${carName} step ${step + 1}`}>
              <IconSettings size={14} />
            </ActionIcon>
          </Popover.Target>
          <Popover.Dropdown>
            <ToolSettings tool={tool} place={place} cars={cars} summary={summary} onEdit={onEdit} />
          </Popover.Dropdown>
        </Popover>
      </Group>
    </Card>
  );
}

interface StepRowProps {
  car: number;
  step: number;
  cars: CarView[];
  library: Library;
  problems: BoardProblems;
  onEdit: (edit: Edit) => void;
}

function StepRow({ car, step, cars, library, problems, onEdit }: StepRowProps) {
  const view = cars[car]!.steps[step]!;
  const drop = useDroppable({ id: `step:${car}:${step}`, data: { type: "step", car, step } satisfies DragData });
  const errors = problems.step.get(`${car}/${step}`) ?? [];
  const carName = cars[car]!.name;
  const count = cars[car]!.steps.length;

  return (
    <Paper
      ref={drop.setNodeRef}
      withBorder
      p={6}
      role="group"
      aria-label={`Step ${step + 1} of ${carName}`}
      style={{
        outline: drop.isOver ? "2px dashed var(--mantine-color-blue-5)" : undefined,
        borderColor: errors.length > 0 ? "var(--mantine-color-red-6)" : undefined,
      }}
    >
      <Group justify="space-between" gap={4} mb={4}>
        <Text size="xs" c="dimmed" fw={600}>
          Step {step + 1}
          {view.tools.length > 1 ? ` · ${view.tools.length} tools at once` : ""}
        </Text>
        <Group gap={0}>
          <ActionIcon
            variant="subtle"
            color="gray"
            size="xs"
            aria-label={`Move step ${step + 1} of ${carName} up`}
            disabled={step === 0}
            onClick={() => onEdit(moveStep(car, step, step - 1))}
          >
            <IconArrowUp size={12} />
          </ActionIcon>
          <ActionIcon
            variant="subtle"
            color="gray"
            size="xs"
            aria-label={`Move step ${step + 1} of ${carName} down`}
            disabled={step === count - 1}
            onClick={() => onEdit(moveStep(car, step, step + 1))}
          >
            <IconArrowDown size={12} />
          </ActionIcon>
        </Group>
      </Group>
      <Group gap={6} align="flex-start">
        {view.tools.map((tool, index) => (
          <ToolCard
            key={toolKey(car, step, index)}
            tool={tool}
            place={{ car, step, index }}
            cars={cars}
            library={library}
            problems={problems}
            onEdit={onEdit}
          />
        ))}
      </Group>
      {errors.length > 0 && (
        <List size="xs" c="red" mt={4}>
          {errors.map((e) => (
            <List.Item key={e}>{e}</List.Item>
          ))}
        </List>
      )}
    </Paper>
  );
}

/** Where a dragged tool can be dropped to become a new step. */
function NewStepZone({ car, at, label }: { car: number; at: number; label?: string }) {
  const drop = useDroppable({ id: `newstep:${car}:${at}`, data: { type: "newstep", car, at } satisfies DragData });
  return (
    <div
      ref={drop.setNodeRef}
      style={{
        minHeight: label ? 44 : 10,
        borderRadius: "var(--mantine-radius-sm)",
        outline: drop.isOver ? "2px dashed var(--mantine-color-blue-5)" : label ? "1px dashed var(--mantine-color-default-border)" : undefined,
        display: "flex",
        alignItems: "center",
        justifyContent: "center",
      }}
    >
      {label && (
        <Text size="xs" c="dimmed">
          {label}
        </Text>
      )}
    </div>
  );
}

function CarName({ car, index, onEdit }: { car: CarView; index: number; onEdit: (edit: Edit) => void }) {
  const [name, setName] = useState(car.name);
  const commit = () => name.trim() !== car.name && onEdit(updateCar(index, { name: name.trim() }));
  return (
    <TextInput
      size="xs"
      fw={600}
      aria-label={`Name of car ${index + 1}`}
      value={name}
      onChange={(e) => setName(e.currentTarget.value)}
      onBlur={commit}
      onKeyDown={(e) => e.key === "Enter" && commit()}
      style={{ flex: 1 }}
    />
  );
}

function CarSettings({ car, index, library, onEdit }: { car: CarView; index: number; library: Library; onEdit: (edit: Edit) => void }) {
  const relation: Relation = index === 0 ? "independent" : (car.after ?? "independent");
  return (
    <Stack gap="sm" w={320}>
      <Select
        label="Gets work from the car before"
        description={index === 0 ? "The first car has nothing before it" : relationHelp[relation]}
        disabled={index === 0}
        data={[
          { value: "independent", label: "independent: starts fresh (default)" },
          { value: "pipe", label: "pipe: the previous car's last answers" },
          { value: "continue", label: "continue: the previous car's conversation" },
        ]}
        value={relation}
        allowDeselect={false}
        onChange={(value) => onEdit(updateCar(index, { after: value as Relation }))}
      />
      <CommitField
        key={`track:${car.track ?? ""}`}
        label="Car track"
        description="A tool whose instructions go into every agent in this car, on top of the pipeline's track. Empty: none."
        placeholder="e.g. careful-review@^1"
        data={library.map((t) => `${t.id}@${defaultPin(t)}`.replace("@*", ""))}
        value={car.track ?? ""}
        onCommit={(track) => onEdit(updateCar(index, { track: track || null }))}
      />
    </Stack>
  );
}

interface CarColumnProps {
  index: number;
  cars: CarView[];
  library: Library;
  problems: BoardProblems;
  onEdit: (edit: Edit) => void;
  dragging: boolean;
}

function CarColumn({ index, cars, library, problems, onEdit, dragging }: CarColumnProps) {
  const car = cars[index]!;
  const sortable = useSortable({ id: `car:${index}`, data: { type: "car", car: index } satisfies DragData });
  const errors = problems.car.get(index) ?? [];
  const toolCount = car.steps.reduce((n, s) => n + s.tools.length, 0);

  return (
    <Paper
      ref={sortable.setNodeRef}
      withBorder
      p="sm"
      miw={280}
      style={{
        transform: CSS.Transform.toString(sortable.transform),
        transition: sortable.transition,
        opacity: sortable.isDragging ? 0.4 : 1,
        borderColor: errors.length > 0 ? "var(--mantine-color-red-6)" : undefined,
      }}
      aria-label={`Car ${car.name}`}
      role="group"
    >
      <Stack gap="xs">
        <Group gap={4} wrap="nowrap">
          <ActionIcon
            variant="subtle"
            color="gray"
            size="sm"
            aria-label={`Drag car ${car.name}`}
            {...sortable.attributes}
            {...sortable.listeners}
            style={{ cursor: "grab" }}
          >
            <IconGripVertical size={14} />
          </ActionIcon>
          <CarName key={car.name} car={car} index={index} onEdit={onEdit} />
          <Popover position="bottom-end" withArrow shadow="md" trapFocus>
            <Popover.Target>
              <ActionIcon variant="subtle" color="gray" size="sm" aria-label={`Settings of car ${car.name}`}>
                <IconSettings size={14} />
              </ActionIcon>
            </Popover.Target>
            <Popover.Dropdown>
              <CarSettings car={car} index={index} library={library} onEdit={onEdit} />
            </Popover.Dropdown>
          </Popover>
          <Tooltip label={toolCount > 0 ? "Move or remove its tools first" : `Remove car ${car.name}`}>
            <ActionIcon
              variant="subtle"
              color="red"
              size="sm"
              aria-label={`Remove car ${car.name}`}
              disabled={toolCount > 0 || cars.length === 1}
              onClick={() => onEdit(removeCar(index))}
            >
              <IconTrash size={14} />
            </ActionIcon>
          </Tooltip>
        </Group>
        {car.track && (
          <Badge size="sm" variant="light" color="teal" tt="none" w="fit-content">
            track: {car.track}
          </Badge>
        )}
        {errors.length > 0 && (
          <List size="xs" c="red">
            {errors.map((e) => (
              <List.Item key={e}>{e}</List.Item>
            ))}
          </List>
        )}
        <Stack gap={4}>
          {car.steps.map((_, step) => (
            <Stack key={`step:${index}:${step}`} gap={4}>
              {dragging && <NewStepZone car={index} at={step} />}
              <StepRow car={index} step={step} cars={cars} library={library} problems={problems} onEdit={onEdit} />
            </Stack>
          ))}
          <NewStepZone car={index} at={car.steps.length} label={car.steps.length === 0 ? "Drag tools here" : "Drag here for a new step"} />
        </Stack>
      </Stack>
    </Paper>
  );
}

function LibraryItem({ tool, cars, onAdd }: { tool: Schemas["ToolSummary"]; cars: CarView[]; onAdd: (car: number, step: number | null) => void }) {
  const { attributes, listeners, setNodeRef, isDragging } = useDraggable({
    id: `library:${tool.id}`,
    data: { type: "library", toolId: tool.id } satisfies DragData,
  });
  const version = latest(tool);
  const live = tool.versions.find((v) => v.status === "live");

  return (
    <Card ref={setNodeRef} withBorder padding="xs" style={{ opacity: isDragging ? 0.4 : 1 }}>
      <Group gap={6} wrap="nowrap" align="flex-start">
        <ActionIcon variant="subtle" color="gray" size="sm" aria-label={`Drag ${tool.id} into a car`} {...attributes} {...listeners} style={{ cursor: "grab" }}>
          <IconGripVertical size={14} />
        </ActionIcon>
        <Stack gap={2} style={{ flex: 1, minWidth: 0 }}>
          <Text size="sm" fw={500} truncate>
            {tool.id}
          </Text>
          <Text size="xs" c="dimmed">
            {live ? `live ${live.version}` : "not published"}
          </Text>
          {version?.about && (
            <>
              <Text size="xs" lineClamp={2}>
                {version.about.description}
              </Text>
              <Group gap={4}>
                <AbilityBadges about={version.about} />
              </Group>
            </>
          )}
        </Stack>
        <Menu position="bottom-end" withinPortal>
          <Menu.Target>
            <ActionIcon variant="subtle" size="sm" aria-label={`Add ${tool.id}`}>
              <IconPlus size={14} />
            </ActionIcon>
          </Menu.Target>
          <Menu.Dropdown>
            {cars.map((car, c) => (
              <div key={`${c}:${car.name}`}>
                <Menu.Label>{car.name || `car ${c + 1}`}</Menu.Label>
                <Menu.Item onClick={() => onAdd(c, null)}>New step in {car.name}</Menu.Item>
                {car.steps.map((step, s) => (
                  <Menu.Item key={s} onClick={() => onAdd(c, s)} disabled={step.tools.some((t) => t.id === tool.id)}>
                    With step {s + 1} of {car.name}
                  </Menu.Item>
                ))}
              </div>
            ))}
          </Menu.Dropdown>
        </Menu>
      </Group>
    </Card>
  );
}

function ToolLibrary({ library, cars, onAdd }: { library: Library; cars: CarView[]; onAdd: (toolId: string, car: number, step: number | null) => void }) {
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
        <LibraryItem key={tool.id} tool={tool} cars={cars} onAdd={(car, step) => onAdd(tool.id, car, step)} />
      ))}
      {library.length === 0 && (
        <Text size="xs" c="dimmed">
          No tools in the API yet. Publish them with mcc tools publish, or create one under Tools.
        </Text>
      )}
    </Stack>
  );
}

export interface PipelineBoardProps {
  cars: CarView[];
  /** The pipeline's `track:` as written: null for the default track, `none`, or a tool reference. */
  track: string | null;
  library: Library;
  problems: BoardProblems;
  onEdit: (edit: Edit) => void;
  onNotice: (message: string) => void;
}

/**
 * The pipeline as a train: cars left to right (they run in order), each a stack of steps (top to bottom, in order). A
 * step with several tools runs them at once. Tools are dragged in from the library, into a step (to run alongside it)
 * or into the space between steps (as a new step); cars are dragged by their handle. Every drag has a button
 * equivalent (the + menu, a card's Move to, the step arrows) and dnd-kit's keyboard dragging (space and arrows).
 */
export function PipelineBoard({ cars, track, library, problems, onEdit, onNotice }: PipelineBoardProps) {
  const [active, setActive] = useState<DragData | null>(null);
  const sensors = useSensors(
    useSensor(PointerSensor, { activationConstraint: { distance: 5 } }),
    useSensor(KeyboardSensor, { coordinateGetter: sortableKeyboardCoordinates }),
  );

  const inStep = (car: number, step: number, toolId: string) => cars[car]?.steps[step]?.tools.some((t) => t.id === toolId) ?? false;

  const add = (toolId: string, car: number, step: number | null, at?: number) => {
    const tool = { id: toolId, version: defaultPin(library.find((t) => t.id === toolId)) };
    if (step === null) {
      onEdit(addStep(car, tool, at));
    } else if (inStep(car, step, toolId)) {
      onNotice(`${toolId} is already in step ${step + 1} of ${cars[car]?.name}.`);
    } else {
      onEdit(addTool(car, step, tool));
    }
  };

  const onDragStart = (event: DragStartEvent) => setActive((event.active.data.current as DragData | undefined) ?? null);

  const onDragEnd = ({ active: dragged, over }: DragEndEvent) => {
    setActive(null);
    const from = dragged.data.current as DragData | undefined;
    const to = over?.data.current as DragData | undefined;
    if (!from || !to || to.type === "library") return;

    if (from.type === "car") {
      if (to.type === "car" && to.car !== from.car) onEdit(moveCar(from.car, to.car));
      return;
    }

    // Where in the train a tool was dropped: a step (dropping on a card means its step), or a new step.
    const target: Target | null =
      to.type === "newstep"
        ? { car: to.car, newStepAt: to.at }
        : to.type === "step" || to.type === "tool"
          ? { car: to.car, step: to.step, index: 999 }
          : null;
    if (!target) return;

    if (from.type === "library") {
      if ("newStepAt" in target) add(from.toolId, target.car, null, target.newStepAt);
      else add(from.toolId, target.car, target.step);
      return;
    }

    if (from.type === "tool") {
      const tool = cars[from.car]?.steps[from.step]?.tools[from.index];
      if (!tool) return;
      if ("step" in target) {
        if (target.car === from.car && target.step === from.step) return;
        if (inStep(target.car, target.step, tool.id)) {
          onNotice(`${tool.id} is already in step ${target.step + 1} of ${cars[target.car]?.name}.`);
          return;
        }
      }
      onEdit(moveTool(from, target));
    }
  };

  let overlay: ReactNode = null;
  if (active?.type === "library") overlay = active.toolId;
  if (active?.type === "tool") overlay = cars[active.car]?.steps[active.step]?.tools[active.index]?.id;
  if (active?.type === "car") overlay = `car ${cars[active.car]?.name}`;
  const draggingTool = active?.type === "library" || active?.type === "tool";

  return (
    <DndContext sensors={sensors} collisionDetection={closestCorners} onDragStart={onDragStart} onDragEnd={onDragEnd} onDragCancel={() => setActive(null)}>
      <Group align="flex-start" wrap="nowrap" gap="md">
        <ScrollArea.Autosize mah="70vh" w={260} miw={260} type="auto" offsetScrollbars>
          <ToolLibrary library={library} cars={cars} onAdd={add} />
        </ScrollArea.Autosize>
        <ScrollArea type="auto" offsetScrollbars style={{ flex: 1 }}>
          <Group gap={6} mb="xs">
            <Text size="xs" c="dimmed">
              Pipeline track:
            </Text>
            <Badge size="sm" variant="light" color={track === "none" ? "gray" : "teal"} tt="none">
              {track === null ? `${defaultTrack} (default)` : track}
            </Badge>
            <Text size="xs" c="dimmed">
              its instructions go into every agent; change it under Settings
            </Text>
          </Group>
          <SortableContext items={cars.map((_, i) => `car:${i}`)} strategy={horizontalListSortingStrategy}>
            <Group align="flex-start" wrap="nowrap" gap="xs" pb="sm">
              {cars.map((car, i) => (
                <Group key={`car:${i}`} align="flex-start" wrap="nowrap" gap="xs">
                  {i > 0 && (
                    <Stack gap={0} align="center" mt={10}>
                      <IconArrowRight size={18} color="var(--mantine-color-dimmed)" aria-hidden />
                      <Text size="xs" c="dimmed">
                        {car.after ?? "independent"}
                      </Text>
                    </Stack>
                  )}
                  <CarColumn index={i} cars={cars} library={library} problems={problems} onEdit={onEdit} dragging={draggingTool} />
                </Group>
              ))}
              <Button
                variant="default"
                leftSection={<IconPlus size={16} />}
                onClick={() => onEdit(addCar(freeCarName(cars, cars.length === 0 ? "review" : "car")))}
                mt={4}
              >
                Add car
              </Button>
            </Group>
          </SortableContext>
        </ScrollArea>
      </Group>
      <DragOverlay>
        {overlay ? (
          <Card withBorder padding="xs" shadow="md" w={230}>
            <Text size="sm" fw={600}>
              {overlay}
            </Text>
          </Card>
        ) : null}
      </DragOverlay>
    </DndContext>
  );
}
