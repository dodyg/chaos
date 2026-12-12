import React from "react";
import { TaskStaleness } from "./TaskStaleness";
import { DateText, friendlyDate, relativeDays, useToday } from "./dates";
import { ContextMenu } from "radix-ui";
import {
  type captureRpc as CaptureRpc,
  type containerRpc as ContainerRpc,
  type taskRpc as TaskRpc,
  type CaptureDraftDto,
  type ContainerResponse,
  type SectionResponse,
  type TagResponse,
  type TaskOperationResponse,
  type TaskResponse,
} from "#neoastra";
import {
  Archive,
  ArchiveRestore,
  CalendarDays,
  ChevronDown,
  ChevronRight,
  Clock,
  Eye,
  FolderInput,
  ListChecks,
  Pin,
  Search,
  Settings2,
  Share2,
  Trash2,
} from "lucide-react";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Progress } from "@/components/ui/progress";
import { NativeSelect, NativeSelectOption } from "@/components/ui/native-select";
import {
  Count,
  DeletedItems,
  EmptyState,
  Field,
  PageHeader,
  PriorityBadge,
  SegmentedRadio,
  StatusBadge,
  isFinished,
  label,
  statuses,
} from "@/components/common";
import { ContainerManagement } from "./ContainerManagement";
import { QuickAdd } from "./QuickAdd";
import { GitHubTaskMark } from "./GitHubTaskMark";
import { Board, LayoutSwitch, loadLayout, saveLayout, type BoardLayout } from "./Board";
import { useDragReorder } from "./dragReorder";
import { taskDragType } from "./tags";
import { rowClass } from "./taskRow";
import { useSpaceRole } from "./Sharing";
import { QuickDiaryDialog, QuickDiaryMenuItem } from "./QuickDiary";
import { PrioritySubmenu, SectionSubmenu, TaskSubmenu } from "./TaskSubmenu";
import { AssigneeChips, useAssigneeChips } from "./assignees";
import { BulkBar } from "./BulkBar";
import { PinnedTasks, maxPinned, pinnedOf } from "./PinnedTasks";
import { CategoryEdge, CategoryMenuItems, asCategory, categoryIcon, categoryTone, type Category, type Focus } from "./category";

const operationId = () => crypto.randomUUID();

type CompletionFilter = "all" | "open" | "finished";
const completionChoices = [
  ["all", "All"],
  ["open", "Open"],
  ["finished", "Finished"],
] as const;

/**
 * One list, project or the Inbox (PLAN §13): header and settings, quick add, completion
 * filter, sections with drag and keyboard ordering, and deleted tasks. Tasks outside the
 * Work/Personal focus are hidden here and counted so nothing disappears silently.
 */
export function ListPage({
  tasks,
  deleted,
  sections,
  setSections,
  containers,
  containerId,
  selected,
  busy,
  setBusy,
  setError,
  run,
  runContainer,
  refresh,
  changed,
  refreshContainers,
  onDeleted,
  isStillSelected,
  editingId,
  setEditing,
  onOpen,
  onAddToMyDay,
  onDelete,
  onSetStatus,
  onSetCategory,
  onSetPriority,
  revision,
  subtaskRevision,
  focus,
  setFocus,
  showSettings,
  setShowSettings,
  captureApi,
  onCapture,
  quickAddInput,
  containerApi,
  taskApi,
  tags,
  readOnly = false,
  onMoveToSpace,
  onShareList,
}: {
  tasks: TaskResponse[];
  deleted: TaskResponse[];
  sections: SectionResponse[];
  setSections: (sections: SectionResponse[]) => void;
  containers: ContainerResponse[];
  containerId: string;
  selected: ContainerResponse | undefined;
  busy: boolean;
  setBusy: (busy: boolean) => void;
  setError: (error: string | null) => void;
  run: (action: () => Promise<TaskOperationResponse>, after?: (task: TaskResponse) => void) => Promise<void>;
  runContainer: (action: () => Promise<{ ok: boolean; error: { message: string } | null }>, failure: string) => Promise<void>;
  refresh: () => Promise<void>;
  changed: () => void;
  refreshContainers: () => Promise<void>;
  onDeleted: () => Promise<void>;
  isStillSelected: (containerId: string) => boolean;
  editingId: string | null;
  setEditing: React.Dispatch<React.SetStateAction<TaskResponse | null>>;
  onOpen: (task: TaskResponse, viewing: boolean) => void;
  onAddToMyDay?: (task: TaskResponse) => void;
  onDelete: (task: TaskResponse) => void;
  onSetStatus: (task: TaskResponse, status: string) => void;
  onSetCategory: (task: TaskResponse, category: Category) => void;
  onSetPriority: (task: TaskResponse, priority: string) => void;
  revision: number;
  subtaskRevision: number;
  focus: Focus;
  setFocus: (focus: Focus) => void;
  showSettings: boolean;
  setShowSettings: React.Dispatch<React.SetStateAction<boolean>>;
  captureApi: typeof CaptureRpc;
  onCapture: (drafts: CaptureDraftDto[], operation: string) => Promise<string | null>;
  quickAddInput: React.RefObject<HTMLTextAreaElement | null>;
  containerApi: typeof ContainerRpc;
  taskApi: typeof TaskRpc;
  tags: TagResponse[];
  /** A viewer of a shared space (PLAN3 §9.1): every control that writes is disabled; opening a task to view it still works. */
  readOnly?: boolean;
  /** Present for a Personal list or project: opens the Move to space… dialog (§9.2). */
  onMoveToSpace?: () => void;
  /** Present for a Personal list or project: opens the Share list… dialog (E7). */
  onShareList?: () => void;
}) {
  const locked = busy || readOnly;
  const shared = useSpaceRole(tasks[0]?.spaceId).shared;
  const assignmentInfo = useAssigneeChips(shared ? tasks : [], revision, taskApi);
  const [completionFilter, setCompletionFilter] = React.useState<CompletionFilter>("all");
  // A device-local choice per container: switching never changes tasks (PLAN2 §11.1). Kept
  // with its container so a newly selected container never shows the previous one's layout.
  const [chosenLayout, setChosenLayout] = React.useState<{ containerId: string; layout: BoardLayout }>(() => ({
    containerId,
    layout: loadLayout(containerId),
  }));
  const layout = chosenLayout.containerId === containerId ? chosenLayout.layout : loadLayout(containerId);
  const boardable = selected?.kind === "List" || selected?.kind === "Project";
  const boardShown = boardable && layout === "board";
  function changeLayout(next: BoardLayout) {
    setChosenLayout({ containerId, layout: next });
    saveLayout(containerId, next);
  }
  const [search, setSearch] = React.useState("");
  React.useEffect(() => {
    setSearch("");
  }, [containerId]);
  const [selecting, setSelecting] = React.useState(false);
  const [picked, setPicked] = React.useState<ReadonlySet<string>>(new Set());
  const [bulkNotice, setBulkNotice] = React.useState<string | null>(null);
  const [sectionDrop, setSectionDrop] = React.useState<string | null>(null);
  const [collapsedSections, setCollapsedSections] = React.useState(() => new Set<string>());
  const sectionBodyId = React.useId();
  const [sectionTitle, setSectionTitle] = React.useState("");
  const drag = useDragReorder();
  const today = useToday();
  const [progress, setProgress] = React.useState<{ done: number; total: number } | null>(null);
  const isProject = selected?.kind === "Project";
  const taskVersions = tasks.map((task) => `${task.id}:${task.version}`).join("|");
  React.useEffect(() => {
    let active = true;
    setProgress(null);
    if (isProject)
      void containerApi
        .progress({ containerId })
        .then((result) => {
          if (active && result.ok) setProgress({ done: result.doneCount, total: result.totalCount });
        })
        .catch(() => undefined);
    return () => {
      active = false;
    };
  }, [containerApi, containerId, isProject, taskVersions]);
  const listName = selected?.name ?? "Inbox";
  const openCount = tasks.filter((t) => !isFinished(t.status)).length;
  const listDefault = asCategory(selected?.defaultCategory);
  const newTaskCategory: Category | null = listDefault ?? focus;
  const focusedTasks = focus ? tasks.filter((task) => (asCategory(task.category) ?? "Personal") === focus) : tasks;
  const hiddenByFocus = tasks.length - focusedTasks.length;
  const needle = search.trim().toLowerCase();
  const visibleTasks = focusedTasks
    .filter((task) => completionFilter === "all" || (completionFilter === "finished" ? isFinished(task.status) : !isFinished(task.status)))
    .filter((task) => !needle || task.title.toLowerCase().includes(needle) || (task.notes ?? "").toLowerCase().includes(needle));
  // "All" keeps finished tasks out of the sections, in one folded Finished group at the end.
  const sectionedTasks = completionFilter === "all" ? visibleTasks.filter((task) => !isFinished(task.status)) : visibleTasks;
  const finishedTasks = completionFilter === "all" ? visibleTasks.filter((task) => isFinished(task.status)) : [];
  const unsectioned = sectionedTasks.filter((task) => task.sectionId === null);
  const sectionChoices = sections.map((section) => ({ id: section.id, name: section.title }));
  const knownSectionIds = new Set(sections.map((section) => section.id));
  const unknownSections = [
    ...new Set(sectionedTasks.map((task) => task.sectionId).filter((id): id is string => id !== null && !knownSectionIds.has(id))),
  ];
  const sectionKey = (id: string | null) => `${containerId}|${id ?? ""}`;
  const isSectionCollapsed = (id: string | null) => (id !== null || sections.length > 0) && collapsedSections.has(sectionKey(id));
  const shownTasks = visibleTasks.filter(
    (task) => (completionFilter === "all" && isFinished(task.status)) || !isSectionCollapsed(task.sectionId),
  );
  // Select mode ends when another list opens, and only tasks that are shown count.
  React.useEffect(() => {
    setSelecting(false);
    setPicked(new Set());
    setBulkNotice(null);
  }, [containerId]);
  const chosen = shownTasks.filter((task) => picked.has(task.id));
  function togglePicked(id: string) {
    setBulkNotice(null);
    setPicked((current) => {
      const next = new Set(current);
      if (!next.delete(id)) next.add(id);
      return next;
    });
  }
  /** Applies one change to every ticked task, one after another; the rest still go through if one is refused. */
  async function bulk(describe: string, apply: (task: TaskResponse) => Promise<TaskOperationResponse> | null) {
    if (busy || chosen.length === 0) return;
    setBusy(true);
    setError(null);
    setBulkNotice(null);
    let changedCount = 0,
      failed = 0,
      firstProblem = "";
    try {
      for (const task of chosen) {
        const pending = apply(task);
        if (!pending) continue;
        const result = await pending;
        if (result.ok && result.task) {
          changedCount++;
          const saved = result.task;
          setEditing((current) => (current?.id === saved.id ? { ...current, ...saved } : current));
        } else {
          failed++;
          firstProblem ||= result.error?.fields?.map((f) => f.message).join("; ") || result.error?.message || "refused";
        }
      }
      await refresh();
      changed();
      setBulkNotice(
        changedCount === 0 && failed === 0
          ? "Nothing needed changing."
          : `${describe}: ${changedCount} ${changedCount === 1 ? "task" : "tasks"} updated.`,
      );
      if (failed > 0) setError(`${failed} ${failed === 1 ? "task" : "tasks"} could not be changed (${firstProblem}).`);
    } catch (e) {
      setError(e instanceof Error ? e.message : "The bulk change could not be saved.");
    } finally {
      setBusy(false);
    }
  }
  const editWith = (task: TaskResponse, patch: { category?: Category; priority?: string }) =>
    taskApi.edit({
      operationId: operationId(),
      taskId: task.id,
      expectedVersion: task.version,
      title: task.title,
      notes: task.notes,
      plannedDate: task.plannedDate || null,
      plannedTime: task.plannedTime || null,
      plannedZoneId: task.plannedZoneId || null,
      dueDate: task.dueDate || null,
      dueTime: task.dueTime || null,
      dueZoneId: task.dueZoneId || null,
      priority: patch.priority ?? task.priority,
      estimateMinutes: task.estimateMinutes,
      category: patch.category ?? task.category,
    });
  const pinned = pinnedOf(tasks);
  const pinnedIds = new Set(pinned.map((task) => task.id));
  function setPinned(task: TaskResponse, pin: boolean) {
    if (locked) return;
    void run(
      () => taskApi.setPinned({ operationId: operationId(), taskId: task.id, expectedVersion: task.version, pinned: pin }),
      (saved) =>
        setEditing((current) =>
          current?.id === saved.id ? { ...current, pinnedAtUtc: saved.pinnedAtUtc, version: saved.version } : current,
        ),
    );
  }
  function reorderTask(task: TaskResponse, insertionIndex: number) {
    void run(() => taskApi.reorder({ operationId: operationId(), taskId: task.id, expectedVersion: task.version, insertionIndex }));
  }
  function moveTaskToSection(task: TaskResponse, sectionId: string | null) {
    if (locked || !containerId || task.containerId !== containerId || task.sectionId === sectionId) return false;
    void run(
      () => containerApi.moveTask({ operationId: operationId(), taskId: task.id, expectedVersion: task.version, containerId, sectionId }),
      (saved) =>
        setEditing((current) => (current?.id === saved.id ? { ...current, sectionId: saved.sectionId, version: saved.version } : current)),
    );
    return true;
  }
  function sectionDropTarget(sectionId: string | null) {
    const key = sectionId ?? "";
    return {
      onDragOver: (event: React.DragEvent<HTMLElement>) => {
        if (locked || !containerId || !Array.from(event.dataTransfer.types ?? []).includes(taskDragType)) return;
        event.preventDefault();
        event.dataTransfer.dropEffect = "move";
        setSectionDrop(key);
      },
      onDragLeave: (event: React.DragEvent<HTMLElement>) => {
        if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setSectionDrop(null);
      },
      onDragEnd: () => setSectionDrop(null),
      onDrop: (event: React.DragEvent<HTMLElement>) => {
        setSectionDrop(null);
        if (event.defaultPrevented || locked || !containerId || !Array.from(event.dataTransfer.types ?? []).includes(taskDragType)) return;
        const task = tasks.find((item) => item.id === event.dataTransfer.getData(taskDragType));
        if (task && moveTaskToSection(task, sectionId)) event.preventDefault();
      },
    };
  }
  function createSection(event: React.FormEvent) {
    event.preventDefault();
    void (async () => {
      setBusy(true);
      try {
        const result = await containerApi.createSection({ operationId: operationId(), containerId, title: sectionTitle });
        if (!result.ok) throw new Error(result.error?.message ?? "Could not create section.");
        const list = await containerApi.sections({ containerId });
        if (!list.ok) throw new Error(list.error?.message ?? "Could not load sections.");
        setSections([...list.sections]);
        setSectionTitle("");
      } catch (err) {
        setError(String(err));
      } finally {
        setBusy(false);
      }
    })();
  }
  function taskMeta(task: TaskResponse) {
    const parts: React.ReactNode[] = [];
    if (pinnedIds.has(task.id))
      parts.push(
        <span key="pinned" className="inline-flex items-center gap-1" title="Pinned to the top of this page">
          <Pin className="size-3.5" aria-hidden="true" />
          Pinned
        </span>,
      );
    if (assignmentInfo.chips[task.id]?.length) parts.push(<AssigneeChips key="assignees" people={assignmentInfo.chips[task.id]} />);
    else if (assignmentInfo.error) parts.push(<span key="assignees-error">Assignees unavailable</span>);
    if (task.status !== "NotStarted") parts.push(<StatusBadge key="status" status={task.status} />);
    if (task.status === "InProgress") parts.push(<TaskStaleness key="staleness" task={task} revision={revision} />);
    if (task.dueDate)
      parts.push(
        <DateText key="due" kind="due" date={task.dueDate} time={task.dueTime}>
          <CalendarDays className="size-3.5" />
        </DateText>,
      );
    else if (task.plannedDate)
      parts.push(
        <DateText key="planned" kind="planned" date={task.plannedDate} time={task.plannedTime}>
          <CalendarDays className="size-3.5" />
        </DateText>,
      );
    if (task.estimateMinutes)
      parts.push(
        <span key="estimate" className="inline-flex items-center gap-1">
          <Clock className="size-3.5" />
          {task.estimateMinutes} min
        </span>,
      );
    if (task.priority === "High" || task.priority === "Urgent") parts.push(<PriorityBadge key="priority" priority={task.priority} />);
    return parts;
  }
  function taskList(rows: TaskResponse[], name: string) {
    const order = rows.map((row) => row.id);
    const byId = (id: string) => rows.find((row) => row.id === id)!;
    function move(task: TaskResponse, to: number) {
      const target = rows[to];
      if (!target) return;
      const siblings = tasks.filter((row) => row.containerId === task.containerId && row.sectionId === task.sectionId);
      reorderTask(
        task,
        siblings.findIndex((row) => row.id === target.id),
      );
    }
    return (
      <ol className="grid gap-1" aria-label={name}>
        {rows.map((task, index) => (
          <li key={task.id} data-task-row={task.id}>
            <ContextMenu.Root>
              <ContextMenu.Trigger asChild>
                <div
                  className={rowClass(editingId === task.id, task.status)}
                  onDragStart={(event) => event.dataTransfer?.setData?.(taskDragType, task.id)}
                  {...drag.target(order, index, `${task.containerId}|${task.sectionId ?? ""}`, locked, (id, insertionIndex) =>
                    move(byId(id), insertionIndex),
                  )}
                >
                  <CategoryEdge category={task.category} />
                  {selecting && (
                    <input
                      type="checkbox"
                      className="size-4 shrink-0 accent-primary"
                      aria-label={`Select ${task.title}`}
                      checked={picked.has(task.id)}
                      disabled={busy}
                      onChange={() => togglePicked(task.id)}
                    />
                  )}
                  {drag.handle(task.id, `${task.containerId}|${task.sectionId ?? ""}`, locked)}
                  <input
                    type="checkbox"
                    className="size-4 shrink-0 accent-primary"
                    aria-label={`Mark ${task.title} as done`}
                    checked={task.status === "Done"}
                    disabled={locked}
                    title={readOnly ? "Viewers cannot change tasks" : undefined}
                    onChange={(e) => onSetStatus(task, e.target.checked ? "Done" : "NotStarted")}
                  />
                  <div className="grid min-w-0 flex-1 gap-0.5">
                    <div className="flex items-center gap-1">
                      <button
                        data-slot="row-title"
                        className="w-fit min-w-0 rounded-sm px-1 py-0.5 text-left font-medium [overflow-wrap:anywhere] outline-none hover:text-primary focus-visible:ring-[3px] focus-visible:ring-ring/50"
                        disabled={busy}
                        onClick={() => onOpen(task, false)}
                      >
                        {task.title}
                      </button>
                      <GitHubTaskMark taskId={task.id} version={task.version} revision={revision} />
                    </div>
                    {taskMeta(task).length > 0 && (
                      <div className="flex flex-wrap items-center gap-x-3 gap-y-1 px-1 text-xs text-muted-foreground">{taskMeta(task)}</div>
                    )}
                  </div>
                  <div className="flex gap-0.5 opacity-0 transition-opacity group-focus-within/row:opacity-100 group-hover/row:opacity-100 [@media(hover:none)]:opacity-100">
                    <Button
                      variant="ghost"
                      size="icon-sm"
                      className="text-muted-foreground"
                      disabled={busy}
                      aria-label={`View ${task.title}`}
                      title="View"
                      onClick={() => onOpen(task, true)}
                    >
                      <Eye />
                    </Button>
                    <Button
                      variant="ghost"
                      size="icon-sm"
                      className="text-muted-foreground hover:bg-destructive/10 hover:text-destructive"
                      disabled={locked}
                      aria-label={`Delete ${task.title}`}
                      title="Delete"
                      onClick={() => onDelete(task)}
                    >
                      <Trash2 />
                    </Button>
                  </div>
                </div>
              </ContextMenu.Trigger>
              <ContextMenu.Portal>
                <ContextMenu.Content
                  aria-label={`Actions for ${task.title}`}
                  className="z-50 min-w-44 rounded-md border bg-popover p-1 text-sm text-popover-foreground shadow-lg"
                >
                  {!isFinished(task.status) && (
                    <ContextMenu.Item
                      disabled={busy || !onAddToMyDay}
                      className="cursor-default rounded-sm px-2 py-1.5 outline-none data-[highlighted]:bg-accent data-[disabled]:opacity-50"
                      onSelect={() => onAddToMyDay?.(task)}
                    >
                      Add to My Day
                    </ContextMenu.Item>
                  )}
                  <QuickDiaryMenuItem busy={locked} onSelect={() => setDiaryTask(task)} />
                  {pinnedIds.has(task.id) ? (
                    <ContextMenu.Item
                      disabled={locked}
                      className="cursor-default rounded-sm px-2 py-1.5 outline-none data-[highlighted]:bg-accent data-[disabled]:opacity-50"
                      onSelect={() => setPinned(task, false)}
                    >
                      Unpin from top
                    </ContextMenu.Item>
                  ) : (
                    <ContextMenu.Item
                      disabled={locked || pinned.length >= maxPinned}
                      className="cursor-default rounded-sm px-2 py-1.5 outline-none data-[highlighted]:bg-accent data-[disabled]:opacity-50"
                      onSelect={() => setPinned(task, true)}
                    >
                      {pinned.length >= maxPinned ? `Pin to top (${maxPinned} of ${maxPinned} used)` : "Pin to top"}
                    </ContextMenu.Item>
                  )}
                  <TaskSubmenu label="Set status" disabled={locked}>
                    {(isFinished(task.status) ? ["NotStarted"] : statuses.filter((status) => status !== "Done")).map((status) => (
                      <ContextMenu.Item
                        key={status}
                        disabled={locked || status === task.status}
                        className="cursor-default rounded-sm px-2 py-1.5 outline-none data-[highlighted]:bg-accent data-[disabled]:opacity-50"
                        onSelect={() =>
                          void run(
                            () =>
                              taskApi.setStatus({
                                operationId: operationId(),
                                taskId: task.id,
                                expectedVersion: task.version,
                                status,
                                subtaskChoice: null,
                              }),
                            (saved) =>
                              setEditing((current) =>
                                current?.id === saved.id ? { ...current, status: saved.status, version: saved.version } : current,
                              ),
                          )
                        }
                      >
                        {isFinished(task.status) ? "Reopen (previous status)" : label(status)}
                      </ContextMenu.Item>
                    ))}
                  </TaskSubmenu>
                  <PrioritySubmenu priority={task.priority} disabled={locked} onSelect={(priority) => onSetPriority(task, priority)} />
                  <TaskSubmenu label="Category" disabled={locked}>
                    <CategoryMenuItems category={task.category} busy={locked} onSelect={(category) => onSetCategory(task, category)} />
                  </TaskSubmenu>
                  {boardable && sectionChoices.length > 0 && (
                    <SectionSubmenu
                      sections={sectionChoices}
                      sectionId={task.sectionId}
                      disabled={locked}
                      onSelect={(sectionId) => moveTaskToSection(task, sectionId)}
                    />
                  )}
                </ContextMenu.Content>
              </ContextMenu.Portal>
            </ContextMenu.Root>
          </li>
        ))}
      </ol>
    );
  }
  function collapsibleSection(id: string | null, title: string | null, count: number, children: React.ReactNode) {
    if (title === null) return children;
    const expanded = !isSectionCollapsed(id);
    const bodyId = `${sectionBodyId}-${encodeURIComponent(id ?? "")}`;
    return (
      <>
        <h3 className="border-b px-1 pt-3 pb-1.5 text-xs font-semibold tracking-wider text-muted-foreground uppercase">
          <button
            type="button"
            className="flex w-full items-center gap-1 rounded-sm text-left outline-none hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50"
            aria-expanded={expanded}
            aria-controls={bodyId}
            onClick={() =>
              setCollapsedSections((current) => {
                const next = new Set(current);
                const key = sectionKey(id);
                if (!next.delete(key)) next.add(key);
                return next;
              })
            }
          >
            {expanded ? (
              <ChevronDown aria-hidden="true" className="size-4 shrink-0" />
            ) : (
              <ChevronRight aria-hidden="true" className="size-4 shrink-0" />
            )}
            <span className="[overflow-wrap:anywhere]">{title}</span>
            <Count>{count}</Count>
          </button>
        </h3>
        <div id={bodyId} hidden={!expanded} className="[&[hidden]]:hidden">
          {children}
        </div>
      </>
    );
  }

  const [diaryTask, setDiaryTask] = React.useState<TaskResponse | null>(null);
  return (
    <>
      {diaryTask && (
        <QuickDiaryDialog
          task={diaryTask}
          onClose={() => setDiaryTask(null)}
          onAdded={() => {
            refresh().catch((e: unknown) => setError(String(e)));
            changed();
          }}
        />
      )}
      <PageHeader
        eyebrow={`${selected ? selected.kind : "Inbox"}${selected?.archived ? " · archived" : ""}${selected?.deadlineDate ? ` · due ${friendlyDate(selected.deadlineDate, today)} (${relativeDays(selected.deadlineDate, today)})` : ""}`}
        title={listName}
        subtitle={tasks.length === 0 ? "Nothing here yet" : `${openCount} open · ${tasks.length - openCount} finished`}
        actions={
          selected && (
            <>
              {onShareList && (
                <Button type="button" variant="outline" disabled={busy} onClick={onShareList}>
                  <Share2 />
                  Share list…
                </Button>
              )}
              {onMoveToSpace && (
                <Button type="button" variant="outline" disabled={busy} onClick={onMoveToSpace}>
                  <FolderInput />
                  Move to space…
                </Button>
              )}
              <Button
                type="button"
                variant="outline"
                disabled={locked}
                title={readOnly ? "Viewers cannot archive lists" : undefined}
                onClick={() => {
                  const request = {
                    operationId: operationId(),
                    containerId: selected.id,
                    expectedVersion: selected.version,
                    name: selected.name,
                  };
                  void runContainer(
                    () => (selected.archived ? containerApi.unarchive(request) : containerApi.archive(request)),
                    "Could not update archive state.",
                  );
                }}
              >
                {selected.archived ? <ArchiveRestore /> : <Archive />}
                {selected.archived ? "Unarchive" : "Archive"}
              </Button>
              <Button
                type="button"
                variant={showSettings ? "secondary" : "outline"}
                aria-expanded={showSettings}
                aria-controls="list-settings"
                disabled={readOnly}
                title={readOnly ? "Viewers cannot change list settings" : undefined}
                onClick={() => setShowSettings((v) => !v)}
              >
                <Settings2 />
                {showSettings ? "Hide settings" : "Settings"}
              </Button>
            </>
          )
        }
      />

      {progress && progress.total > 0 && (
        <div className="-mt-2 flex items-center gap-3 text-xs text-muted-foreground" aria-label="Project progress">
          <Progress
            value={Math.round((progress.done / progress.total) * 100)}
            className="h-1.5 max-w-64"
            aria-label={`${progress.done} of ${progress.total} tasks done`}
          />
          <span className="tabular-nums">
            {progress.done} of {progress.total} done
          </span>
        </div>
      )}

      <PinnedTasks
        tasks={pinned}
        busy={busy}
        locked={locked}
        selectedId={editingId}
        onOpen={(task) => onOpen(task, false)}
        onUnpin={(task) => setPinned(task, false)}
      />

      {selected && showSettings && !readOnly && (
        <div id="list-settings" className="rounded-xl border bg-muted/50 p-4">
          <ContainerManagement
            container={selected}
            containers={containers}
            sections={sections}
            taskRevision={`${subtaskRevision}|${tasks.map((t) => `${t.id}:${t.version}`).join("|")}`}
            onDeleted={onDeleted}
            onChanged={async () => {
              await refreshContainers();
              const result = await containerApi.sections({ containerId });
              if (!isStillSelected(containerId)) return;
              if (!result.ok) throw new Error(result.error?.message ?? "Could not load sections.");
              setSections([...result.sections]);
              await refresh();
            }}
          />
        </div>
      )}

      {readOnly && (
        <p role="note" className="rounded-lg border border-dashed px-3 py-2 text-sm text-muted-foreground">
          You are a viewer of this space. You can read everything here; ask an owner for editor access to change tasks.
        </p>
      )}
      {!readOnly && (
        <QuickAdd
          key={`quick-add:${containerId}`}
          api={captureApi}
          containers={containers}
          defaultContainerId={containerId}
          label="Add a task"
          inputRef={quickAddInput}
          placeholder="Add a task — try “Call Sam tomorrow 3pm #home ~personal”"
          onSubmit={onCapture}
        />
      )}
      {newTaskCategory && !readOnly && (
        <p className={cn("-mt-3 inline-flex items-center gap-1 px-1 text-xs [&_svg]:size-3.5", categoryTone[newTaskCategory].text)}>
          {categoryIcon[newTaskCategory]}New tasks here are {newTaskCategory}
          {listDefault ? " (list default)" : " (focus)"}
        </p>
      )}

      <div className="flex flex-wrap items-center gap-3">
        {boardable && <LayoutSwitch layout={layout} onLayout={changeLayout} disabled={busy} />}
        {!boardShown && (
          <Button
            type="button"
            variant={selecting ? "secondary" : "outline"}
            size="sm"
            aria-pressed={selecting}
            disabled={locked}
            onClick={() => {
              setSelecting((value) => !value);
              setPicked(new Set());
              setBulkNotice(null);
            }}
          >
            <ListChecks />
            Select
          </Button>
        )}
        {!boardShown && (
          <SegmentedRadio label="Completion" value={completionFilter} options={completionChoices} onChange={setCompletionFilter} />
        )}
        {!boardShown && (
          <div className="relative w-52">
            <Search className="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-muted-foreground" />
            <Input
              type="search"
              aria-label="Search tasks"
              className="h-8 pl-8 text-sm"
              placeholder="Search tasks"
              autoComplete="off"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              onKeyDown={(e) => {
                if (e.key === "Escape" && search) {
                  e.stopPropagation();
                  setSearch("");
                }
              }}
            />
          </div>
        )}
        <p role="status" className="text-xs text-muted-foreground">
          Showing {boardShown ? focusedTasks.length : shownTasks.length} of {tasks.length} tasks
          {hiddenByFocus > 0 && ` · ${hiddenByFocus} ${focus === "Work" ? "personal" : "work"} hidden by focus`}
        </p>
        {hiddenByFocus > 0 && (
          <Button type="button" variant="ghost" size="sm" onClick={() => setFocus(null)}>
            Show all
          </Button>
        )}
      </div>
      {selecting && !boardShown && (
        <BulkBar
          count={chosen.length}
          shown={shownTasks.length}
          busy={busy}
          notice={bulkNotice}
          onCategory={(category) =>
            void bulk(`Made ${category}`, (task) => (task.category === category ? null : editWith(task, { category })))
          }
          onPriority={(priority) =>
            void bulk(`Priority ${label(priority)}`, (task) => (task.priority === priority ? null : editWith(task, { priority })))
          }
          onDone={() =>
            void bulk("Marked done", (task) =>
              task.status === "Done"
                ? null
                : taskApi.setStatus({
                    operationId: operationId(),
                    taskId: task.id,
                    expectedVersion: task.version,
                    status: "Done",
                    subtaskChoice: null,
                  }),
            )
          }
          onSelectAll={() => {
            setBulkNotice(null);
            setPicked(new Set(shownTasks.map((task) => task.id)));
          }}
          onClear={() => {
            setBulkNotice(null);
            setPicked(new Set());
          }}
          onExit={() => {
            setSelecting(false);
            setPicked(new Set());
            setBulkNotice(null);
          }}
        />
      )}
      {tasks.length === 0 && (
        <EmptyState title="No tasks in this list.">Type above and press Enter to capture one. Ctrl+N jumps here from anywhere.</EmptyState>
      )}
      {tasks.length > 0 && focusedTasks.length === 0 && (
        <EmptyState title={`No ${focus?.toLowerCase()} tasks in this list.`}>
          Switch the focus to All to see its {hiddenByFocus} other {hiddenByFocus === 1 ? "task" : "tasks"}.
        </EmptyState>
      )}
      {!boardShown &&
        focusedTasks.length > 0 &&
        visibleTasks.length === 0 &&
        (needle ? (
          <EmptyState title={`No tasks match “${search.trim()}”.`}>Clear the search to see everything in this list.</EmptyState>
        ) : (
          <EmptyState title={`No ${completionFilter} tasks.`}>Choose All to see everything in this list.</EmptyState>
        ))}
      {boardShown && (
        <Board
          key={`board:${containerId}`}
          containerId={containerId}
          tags={tags}
          focus={focus}
          busy={locked}
          revision={revision}
          onOpen={onOpen}
          onChanged={() => {
            refresh().catch((e: unknown) => setError(String(e)));
            changed();
          }}
        />
      )}
      {!boardShown && (
        <>
          {(unsectioned.length > 0 || sections.length > 0) && (
            <section
              className={cn("grid gap-1.5 rounded-lg", sectionDrop === "" && "bg-accent ring-1 ring-primary")}
              aria-label="Unsectioned tasks"
              {...sectionDropTarget(null)}
            >
              {collapsibleSection(
                null,
                sections.length > 0 ? "Unsectioned" : null,
                unsectioned.length,
                unsectioned.length > 0 ? (
                  taskList(unsectioned, "Unsectioned tasks")
                ) : (
                  <p className="px-2 py-1 text-muted-foreground italic">No unsectioned tasks.</p>
                ),
              )}
            </section>
          )}
          {sections.map((section) => {
            const rows = sectionedTasks.filter((task) => task.sectionId === section.id);
            return (
              <section
                key={section.id}
                className={cn("grid gap-1.5 rounded-lg", sectionDrop === section.id && "bg-accent ring-1 ring-primary")}
                aria-label={`${section.title} tasks`}
                {...sectionDropTarget(section.id)}
              >
                {collapsibleSection(
                  section.id,
                  section.title,
                  rows.length,
                  rows.length === 0 ? (
                    <p className="px-2 py-1 text-muted-foreground italic">
                      {completionFilter === "all" ? "No tasks in this section." : `No ${completionFilter} tasks in this section.`}
                    </p>
                  ) : (
                    taskList(rows, `${section.title} tasks`)
                  ),
                )}
              </section>
            );
          })}
          {unknownSections.map((id) => {
            const rows = sectionedTasks.filter((task) => task.sectionId === id);
            return (
              <section key={id} className="grid gap-1.5" aria-label="Other section tasks">
                {collapsibleSection(id, "Other section", rows.length, taskList(rows, "Other section tasks"))}
              </section>
            );
          })}
          {finishedTasks.length > 0 && (
            <details className="group/done grid gap-1">
              <summary className="flex cursor-pointer list-none items-center border-b px-1 pt-3 pb-1.5 text-xs font-semibold tracking-wider text-muted-foreground uppercase select-none [&::-webkit-details-marker]:hidden">
                <ChevronRight className="mr-1 size-3.5 transition-transform group-open/done:rotate-90" />
                Finished<Count>{finishedTasks.length}</Count>
              </summary>
              <div className="pt-1">{taskList(finishedTasks, "Finished tasks")}</div>
            </details>
          )}

          {containerId && !readOnly && (
            <form className="flex gap-2" onSubmit={createSection}>
              <label htmlFor="new-section" className="sr-only">
                New section
              </label>
              <Input
                id="new-section"
                className="border-dashed bg-transparent focus-visible:border-solid"
                value={sectionTitle}
                onChange={(e) => setSectionTitle(e.target.value)}
                placeholder="New section"
                autoComplete="off"
              />
              <Button variant="outline" disabled={busy || !sectionTitle.trim()}>
                Add section
              </Button>
            </form>
          )}
        </>
      )}

      <DeletedItems
        noun="tasks"
        items={deleted}
        name={(task) => task.title}
        busy={busy}
        onRestore={(task) =>
          void run(() => taskApi.restore({ operationId: operationId(), taskId: task.id, expectedVersion: task.version }))
        }
      />
    </>
  );
}
