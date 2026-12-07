import React from "react";
import { addDays, DateText } from "./dates";
import { GitHubTaskMark } from "./GitHubTaskMark";
import { TaskStaleness } from "./TaskStaleness";
import { TaskContextMenu } from "./TaskContextMenu";
import {
  myDayRpc,
  queryRpc,
  type CalendarMeetingDto,
  type waitingRpc,
  type DayClockResponse,
  type DayDiaryUpdateDto,
  type DaySuggestionResponse,
  type DaySummaryResponse,
  type pageRpc,
  type QueryRowResponse,
  type TaskQueryRequest,
  type TaskResponse,
} from "#neoastra";
import {
  AlertTriangle,
  ArrowDown,
  ArrowUp,
  BookOpen,
  CalendarArrowUp,
  CalendarDays,
  Check,
  Copy,
  ImagePlus,
  ListPlus,
  Minus,
  NotebookPen,
  Pencil,
  Trash2,
  ChevronDown,
  ChevronLeft,
  ChevronRight,
  Clock,
  Eye,
  FileText,
  FolderKanban,
  Lightbulb,
  Plus,
} from "lucide-react";
import { cn } from "@/lib/utils";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { IconTooltip, TooltipProvider } from "@/components/ui/tooltip";
import { Count, EmptyState, InlineError, PageHeader, PriorityBadge, StatusBadge, isFinished, label } from "@/components/common";
import { createLatestRequest } from "./latestRequest";
import { useDragReorder } from "./dragReorder";
import { taskDragType } from "./tags";
import { FollowUps } from "./Reminders";
import { MeetingsToday, meetingLink, meetingTime, sortMeetings } from "./meetings";
import { DayBackgroundSettings, type DayBackground } from "./MyDayBackground";
import { splitPage } from "./frontMatter";
import { MarkdownPreview, type MarkdownLinks } from "./markdown";
import {
  addSection,
  groupBySection,
  maxSectionName,
  moveSection,
  removeSection,
  renameSection,
  type DaySection,
  type SectionGroup,
} from "./daySections";
import { CategoryEdge, asCategory, categories, categoryIcon, categoryTone, laneTotals, type Category, type Focus } from "./category";

const operationId = () => crypto.randomUUID();

export { addDays } from "./dates";

/** Delay before checking the local date again: just after the next local midnight, and at least once a minute (resume, sleep, zone changes). */
export function nextCheckDelay(clock: DayClockResponse, now = Date.now()) {
  const untilMidnight = Date.parse(clock.nextDayStartsAtUtc) - now + 1000;
  return Math.max(1000, Math.min(untilMidnight, 60_000));
}

/**
 * The profile's local today, kept current without a restart (PLAN §10): it is read again
 * just after local midnight, every minute, and whenever the window regains focus or becomes
 * visible after sleep. The returned clock only changes identity when the date or zone does.
 */
export function useDayClock(api: Pick<typeof myDayRpc, "clock"> = myDayRpc) {
  const [clock, setClock] = React.useState<DayClockResponse | null>(null);
  React.useEffect(() => {
    let alive = true;
    let timer: ReturnType<typeof setTimeout> | undefined;
    async function check() {
      clearTimeout(timer);
      try {
        const result = await api.clock({});
        if (!alive) return;
        if (result.ok && result.clock) {
          const next = result.clock;
          setClock((current) => (current && current.today === next.today && current.zoneId === next.zoneId ? current : next));
          timer = setTimeout(() => void check(), nextCheckDelay(next));
          return;
        }
      } catch {
        /* retried below */
      }
      if (alive) timer = setTimeout(() => void check(), 60_000);
    }
    function wake() {
      if (document.visibilityState === "visible") void check();
    }
    void check();
    window.addEventListener("focus", wake);
    document.addEventListener("visibilitychange", wake);
    return () => {
      alive = false;
      clearTimeout(timer);
      window.removeEventListener("focus", wake);
      document.removeEventListener("visibilitychange", wake);
    };
  }, [api]);
  return clock;
}

const reasonText: Record<string, string> = {
  Overdue: "Overdue",
  DueToday: "Due today",
  PlannedToday: "Planned today",
  DueSoon: "Due soon",
  RecurrenceToday: "Repeats today",
  UnfinishedYesterday: "Unfinished yesterday",
  WaitingForReview: "Waiting for your review",
};

function dayRequest(day: string, finished: boolean, focus: Focus): TaskQueryRequest {
  return {
    view: "MyDay",
    containerId: null,
    tagId: null,
    text: null,
    statuses: finished ? ["Done", "Cancelled"] : [],
    priorities: [],
    plannedFrom: null,
    plannedTo: null,
    dueFrom: null,
    dueTo: null,
    completedFrom: null,
    completedTo: null,
    includeCompleted: false,
    includeArchived: true,
    upcomingDays: null,
    limit: 100,
    cursor: null,
    day,
    category: focus,
  };
}

function minutes(total: number) {
  const hours = Math.floor(total / 60);
  return hours > 0 ? (total % 60 ? `${hours} h ${total % 60} min` : `${hours} h`) : `${total} min`;
}

const longDateFormat = new Intl.DateTimeFormat(undefined, {
  weekday: "long",
  day: "numeric",
  month: "long",
  year: "numeric",
  timeZone: "UTC",
});
/** "Friday, 13 November 2026" for a yyyy-MM-dd local date. */
const longDate = (date: string) => longDateFormat.format(new Date(`${date}T00:00:00Z`));

const categoryOf = (task: TaskResponse): Category => asCategory(task.category) ?? "Personal";

/** "1 h 30 min of 6 h" against a limit from My Week; over the limit is flagged, never acted on. */
function Against({ used, limit, label }: { used: number; limit: number | null; label: string }) {
  if (limit === null) return null;
  const over = used > limit;
  return (
    <span
      className={cn("inline-flex items-center gap-1 tabular-nums", over && "font-medium text-destructive")}
      title={`${label} from My Week`}
    >
      of {minutes(limit)}
      {over && (
        <>
          <AlertTriangle className="size-3.5" />
          <span>{label === "Work time" ? "More work than planned" : "More than this day holds"}</span>
        </>
      )}
    </span>
  );
}

/**
 * Maps an insertion index inside one lane to the day's single manual order: the moved task
 * lands just before the lane neighbour it was dropped above, or just after the lane's last task.
 */
export function laneToDayIndex(day: readonly string[], lane: readonly string[], taskId: string, laneIndex: number) {
  const dayWithout = day.filter((id) => id !== taskId);
  const laneWithout = lane.filter((id) => id !== taskId);
  if (laneWithout.length === 0) return day.indexOf(taskId);
  return laneIndex < laneWithout.length
    ? dayWithout.indexOf(laneWithout[laneIndex])
    : dayWithout.indexOf(laneWithout[laneWithout.length - 1]) + 1;
}

/** The day's meetings, notes and tasks as Markdown, ready to paste into notes or a message. */
export function dayMarkdown(
  heading: string,
  meetings: readonly CalendarMeetingDto[],
  open: readonly QueryRowResponse[],
  finished: readonly QueryRowResponse[],
  sections: readonly SectionGroup<QueryRowResponse>[] = [],
  dailyBody = "",
) {
  const text = (value: string) => value.replace(/\s+/g, " ").trim();
  const lines = [`# ${heading}`];
  if (meetings.length > 0) {
    lines.push("", "## Meetings", "");
    for (const meeting of sortMeetings(meetings)) {
      const link = meetingLink(meeting);
      lines.push(
        `- ${meetingTime(meeting)} ${link ? `[${text(meeting.title)}](${link})` : text(meeting.title)}${meeting.busy ? "" : " (free)"}`,
      );
    }
  }
  if (dailyBody.trim()) lines.push("", "## Daily page", "", dailyBody.trimEnd());
  const item = (row: QueryRowResponse, mark: string) => {
    const task = row.task;
    const details = [
      row.containerName,
      task.priority !== "Normal" ? label(task.priority) : "",
      task.dueDate ? `due ${task.dueDate}${task.dueTime ? ` ${task.dueTime}` : ""}` : "",
      task.plannedDate ? `planned ${task.plannedDate}${task.plannedTime ? ` ${task.plannedTime}` : ""}` : "",
      task.estimateMinutes !== null ? minutes(task.estimateMinutes) : "",
    ].filter(Boolean);
    return `- [${mark}] ${text(task.title)}${details.length ? ` (${details.join(", ")})` : ""}`;
  };
  if (open.length > 0 && sections.some((group) => group.section)) {
    for (const group of sections) {
      if (group.rows.length === 0) continue;
      lines.push("", `## ${group.section ? text(group.section.name) : "No section"}`, "", ...group.rows.map((row) => item(row, " ")));
    }
  } else if (open.length > 0) lines.push("", "## Tasks", "", ...open.map((row) => item(row, " ")));
  if (finished.length > 0) lines.push("", "## Finished", "", ...finished.map((row) => item(row, "x")));
  if (lines.length === 1) lines.push("", "Nothing chosen.");
  return lines.join("\n") + "\n";
}

/**
 * My Day (PLAN §10): the tasks chosen for one local date in manual order, a collapsible
 * finished section, explicit suggestions that are never added by themselves, and carry-over
 * to the next day. Earlier days are read-only and stay reviewable. Choosing a task here never
 * changes its planned or due date.
 */
export function MyDay({
  clock,
  revision,
  selectedTaskId,
  busy,
  api = myDayRpc,
  queryApi = queryRpc,
  pageApi,
  links,
  waitingApi,
  onOpen,
  onView,
  onChanged,
  onSetStatus,
  background,
  onBackgroundChange,
  focus = null,
  onSetCategory,
  onSetPriority,
  onOpenDailyPage,
  onOpenTask,
}: {
  clock: DayClockResponse | null;
  revision: number;
  selectedTaskId: string | null;
  busy: boolean;
  api?: typeof myDayRpc;
  queryApi?: typeof queryRpc;
  pageApi?: Pick<typeof pageRpc, "getDaily">;
  links?: MarkdownLinks;
  waitingApi?: typeof waitingRpc;
  onOpen: (task: TaskResponse) => void;
  onView?: (task: TaskResponse) => void;
  onChanged: () => void;
  onSetStatus?: (task: TaskResponse, status: string) => void;
  background?: DayBackground;
  onBackgroundChange?: (background: DayBackground) => boolean;
  /** Work/Personal focus; null shows both, split into Work and Personal lanes. */
  focus?: Focus;
  onSetCategory?: (task: TaskResponse, category: Category) => void;
  onSetPriority?: (task: TaskResponse, priority: string) => void;
  /** Opens the daily page of the shown day. */
  onOpenDailyPage?: (date: string) => void;
  onOpenTask?: (id: string) => void;
}) {
  const today = clock?.today ?? null;
  const zone = clock?.zoneId;
  const [day, setDay] = React.useState<string | null>(today);
  const [dailyPage, setDailyPage] = React.useState<{ date: string; body: string; error?: string } | null>(null);
  const [summary, setSummary] = React.useState<DaySummaryResponse | null>(null);
  const [diary, setDiary] = React.useState<{ date: string; zone: string; entries: readonly DayDiaryUpdateDto[] } | null>(null);
  const [open, setOpen] = React.useState<QueryRowResponse[]>([]);
  const [finished, setFinished] = React.useState<QueryRowResponse[]>([]);
  const [suggestionRequest, setSuggestionRequest] = React.useState<
    | { date: string; status: "loading" }
    | { date: string; status: "ready"; items: readonly DaySuggestionResponse[] }
    | { date: string; status: "error"; message: string }
    | null
  >(null);
  const [error, setError] = React.useState<string | null>(null);
  const [working, setWorking] = React.useState(false);
  const [local, setLocal] = React.useState(0);
  const [laneDrop, setLaneDrop] = React.useState<Category | null>(null);
  const [showBackground, setShowBackground] = React.useState(false);
  const [showDiary, setShowDiary] = React.useState(false);
  const [showMeetings, setShowMeetings] = React.useState(true);
  const [showDailyPage, setShowDailyPage] = React.useState(true);
  const [copied, setCopied] = React.useState(false);
  const [sectionDrop, setSectionDrop] = React.useState<string | null>(null);
  const [collapsedSections, setCollapsedSections] = React.useState(() => new Set<string>());
  const sectionBodyId = React.useId();
  const [newSection, setNewSection] = React.useState<string | null>(null);
  const [renaming, setRenaming] = React.useState<{ id: string; name: string } | null>(null);
  const requests = React.useRef(createLatestRequest());
  const shownToday = React.useRef(today);
  const drag = useDragReorder();

  // When the local date rolls over, a person looking at "today" moves to the new today;
  // someone reviewing another date stays there. Yesterday's plan is never deleted.
  React.useEffect(() => {
    if (today === null) return;
    setDay((current) => (current === null || current === shownToday.current ? today : current));
    shownToday.current = today;
  }, [today]);

  React.useEffect(() => {
    if (!day || !pageApi) return;
    const request = new AbortController();
    async function load(date: string, pages: Pick<typeof pageRpc, "getDaily">) {
      try {
        const result = await pages.getDaily({ date }, { signal: request.signal });
        if (!result.ok) throw new Error(result.error?.message ?? "Could not load the daily page.");
        const body = result.page && !result.page.deleted ? splitPage(result.page.markdown).body : "";
        if (!request.signal.aborted) setDailyPage({ date, body });
      } catch (e) {
        if (!request.signal.aborted)
          setDailyPage({ date, body: "", error: e instanceof Error ? e.message : "Could not load the daily page." });
      }
    }
    void load(day, pageApi);
    return () => request.abort();
  }, [day, pageApi, revision]);

  React.useEffect(() => {
    if (day === null || today === null) return;
    const isCurrent = requests.current.begin();
    setError(null);
    void (async () => {
      const opened = await api.open({ date: day });
      if (!isCurrent()) return;
      if (!opened.ok || !opened.day) {
        setError(opened.error?.message ?? "Could not open this day.");
        return;
      }
      const [rows, done] = await Promise.all([queryApi.run(dayRequest(day, false, focus)), queryApi.run(dayRequest(day, true, focus))]);
      if (!isCurrent()) return;
      setSummary(opened.day);
      setDiary({ date: opened.day.date, zone: opened.day.clock.zoneId, entries: opened.diaryUpdates ?? [] });
      if (!rows.ok) setError(rows.error?.message ?? "Could not load this day.");
      setOpen(rows.ok ? [...rows.rows] : []);
      setFinished(done.ok ? [...done.rows] : []);
    })().catch((e: unknown) => {
      if (isCurrent()) setError(String(e));
    });
  }, [api, queryApi, day, today, zone, revision, local, focus]);

  async function change(action: () => ReturnType<typeof api.add>, failure: string, notify = true) {
    if (working || busy) return;
    setWorking(true);
    setError(null);
    try {
      const result = await action();
      if (!result.ok) throw new Error(result.error?.message ?? failure);
      if (result.day) setSummary(result.day);
      setLocal((value) => value + 1);
      if (notify) onChanged();
      return true;
    } catch (e) {
      setError(e instanceof Error ? e.message : failure);
    } finally {
      setWorking(false);
    }
  }

  if (day === null || today === null)
    return (
      <p className="text-sm text-muted-foreground" role="status">
        Loading My Day…
      </p>
    );
  const editable = day >= today;
  const currentDailyPage = dailyPage?.date === day ? dailyPage : null;
  const dailyBody = currentDailyPage?.body ?? "";
  const hasDailyPage = dailyBody.trim().length > 0;
  const meetingSummary = summary?.date === day && summary.meetings?.length ? summary : null;
  const diaryUpdates =
    showDiary && diary?.date === day && diary.zone === zone
      ? diary.entries.filter((entry) => !focus || (asCategory(entry.category) ?? "Personal") === focus)
      : null;
  const tomorrow = addDays(day, 1);
  const canCarry = tomorrow >= today && open.length > 0;
  const disabled = busy || working;
  const sections: DaySection[] = (summary?.sections ?? []).map((section) => ({ id: section.id, name: section.name }));
  const sectioned = sections.length > 0;
  const taskSections = Object.fromEntries((summary?.taskSections ?? []).map((pair) => [pair.taskId, pair.sectionId]));
  const sectionGroups = groupBySection(sections, taskSections, open, (row) => row.task.id);
  const saveSections = (next: DaySection[]) =>
    change(() => api.sections({ operationId: operationId(), date: day, sections: next }), "Could not save the sections.", false);
  const assignSection = (taskId: string, sectionId: string | null) =>
    change(
      () => api.assignSection({ operationId: operationId(), date: day, taskId, sectionId }),
      "Could not move the task to that section.",
      false,
    );
  function submitNewSection(event: React.FormEvent) {
    event.preventDefault();
    if (newSection?.trim()) void saveSections(addSection(sections, newSection));
    setNewSection(null);
  }
  function submitRename(event: React.FormEvent) {
    event.preventDefault();
    if (renaming) void saveSections(renameSection(sections, renaming.id, renaming.name));
    setRenaming(null);
  }
  /** A section accepts a task row dragged onto it; "No section" (id null) takes it back out. */
  function sectionDropTarget(sectionId: string | null) {
    const key = sectionId ?? "";
    const accepts = (event: React.DragEvent<HTMLElement>) =>
      editable && !disabled && Array.from(event.dataTransfer.types ?? []).includes(taskDragType);
    return {
      onDragOver: (event: React.DragEvent<HTMLElement>) => {
        if (!accepts(event)) return;
        event.preventDefault();
        event.dataTransfer.dropEffect = "copy";
        setSectionDrop(key);
      },
      onDragLeave: (event: React.DragEvent<HTMLElement>) => {
        if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setSectionDrop(null);
      },
      onDrop: (event: React.DragEvent<HTMLElement>) => {
        setSectionDrop(null);
        if (event.defaultPrevented || !accepts(event)) return;
        const taskId = event.dataTransfer.getData(taskDragType);
        if (!open.some((row) => row.task.id === taskId)) return;
        event.preventDefault();
        void assignSection(taskId, sectionId);
      },
    };
  }
  async function copyDay() {
    try {
      await navigator.clipboard.writeText(
        dayMarkdown(`My Day: ${longDate(day!)}`, summary?.meetings ?? [], open, finished, sectionGroups, dailyBody),
      );
      setCopied(true);
      setError(null);
      setTimeout(() => setCopied(false), 2500);
    } catch {
      setError("Could not copy the day. Select the text and copy it by hand.");
    }
  }
  const title = day === today ? "My Day" : day === addDays(today, -1) ? "Yesterday" : day === addDays(today, 1) ? "Tomorrow" : day;
  async function add(date: string, taskId: string) {
    const added = await change(() => api.add({ operationId: operationId(), date, taskId }), "Could not add the task to My Day.");
    if (added) {
      setSuggestionRequest((current) =>
        current?.date === date && current.status === "ready"
          ? { ...current, items: current.items.filter((item) => item.task.id !== taskId) }
          : current,
      );
    }
  }
  const order = open.map((row) => row.task.id);
  const move = (taskId: string, index: number) => {
    if (!editable || disabled || index < 0 || index >= order.length || order[index] === taskId) return;
    void change(() => api.move({ operationId: operationId(), date: day, taskId, index }), "Could not reorder My Day.", false);
  };
  const currentSuggestions = suggestionRequest?.date === day ? suggestionRequest : null;
  const suggestions = currentSuggestions?.status === "ready" ? currentSuggestions.items : [];
  const chosenTaskIds = new Set([...open, ...finished].map((row) => row.task.id));
  const shownSuggestions = suggestions.filter((item) => !chosenTaskIds.has(item.task.id) && (!focus || categoryOf(item.task) === focus));

  async function getSuggestions(date: string) {
    const pending = { date, status: "loading" } as const;
    setSuggestionRequest(pending);
    try {
      const result = await api.suggestions({});
      if (!result.ok) throw new Error(result.error?.message ?? "Could not load suggestions.");
      setSuggestionRequest((current) => (current === pending ? { date, status: "ready", items: result.suggestions } : current));
    } catch (error) {
      const message = error instanceof Error ? error.message : "Could not load suggestions.";
      setSuggestionRequest((current) => (current === pending ? { date, status: "error", message } : current));
    }
  }
  const totals = laneTotals(open.map((row) => row.task));
  // Lanes appear when the day mixes Work and Personal; a single-category day stays one list.
  const mixed = new Set(open.map((row) => categoryOf(row.task))).size > 1;
  const lanes =
    focus || !mixed ? null : categories.map((category) => ({ category, rows: open.filter((row) => categoryOf(row.task) === category) }));
  const canRecategorize = !!onSetCategory && editable && !disabled;
  /** A lane accepts a task row dragged from the other lane and switches its category. */
  function laneDropTarget(category: Category) {
    const accepts = (event: React.DragEvent<HTMLElement>) =>
      canRecategorize && Array.from(event.dataTransfer.types ?? []).includes(taskDragType);
    return {
      onDragOver: (event: React.DragEvent<HTMLElement>) => {
        if (!accepts(event)) return;
        event.preventDefault();
        event.dataTransfer.dropEffect = "copy";
        setLaneDrop(category);
      },
      onDragLeave: (event: React.DragEvent<HTMLElement>) => {
        if (!event.currentTarget.contains(event.relatedTarget as Node | null)) setLaneDrop(null);
      },
      onDrop: (event: React.DragEvent<HTMLElement>) => {
        setLaneDrop(null);
        if (event.defaultPrevented || !accepts(event)) return;
        const row = open.find((item) => item.task.id === event.dataTransfer.getData(taskDragType));
        if (!row || categoryOf(row.task) === category) return;
        event.preventDefault();
        onSetCategory?.(row.task, category);
      },
    };
  }
  const rowList = (rows: QueryRowResponse[], name: string, group: string) => {
    const laneOrder = rows.map((row) => row.task.id);
    const toDay = (taskId: string, laneIndex: number) =>
      lanes || sectioned ? laneToDayIndex(order, laneOrder, taskId, laneIndex) : laneIndex;
    return (
      <ol className="grid gap-1" aria-label={name}>
        {rows.map((row, index) => (
          <DayRow
            revision={revision + local}
            key={row.task.id}
            row={row}
            selected={selectedTaskId === row.task.id}
            busy={disabled}
            onOpen={onOpen}
            onView={onView}
            onDiaryAdded={onChanged}
            onSetStatus={editable ? onSetStatus : undefined}
            onSetCategory={onSetCategory}
            onSetPriority={editable ? onSetPriority : undefined}
            sections={editable && sectioned ? sections : undefined}
            sectionId={taskSections[row.task.id] ?? null}
            onSetSection={(taskId, sectionId) => void assignSection(taskId, sectionId)}
            reorderTarget={drag.target(laneOrder, index, group, disabled || !editable, (id, laneIndex) => move(id, toDay(id, laneIndex)))}
            dragHandle={
              editable &&
              drag.handle(row.task.id, group, disabled, undefined, {
                label: `Reorder ${row.task.title}`,
                onMove: (offset) => {
                  const target = index + offset;
                  if (target >= 0 && target < rows.length) move(row.task.id, toDay(row.task.id, target));
                },
              })
            }
          >
            {editable && (
              <IconTooltip label="Remove from My Day">
                <Button
                  type="button"
                  variant="ghost"
                  size="icon-sm"
                  className="text-muted-foreground"
                  disabled={disabled}
                  aria-label={`Remove ${row.task.title} from My Day`}
                  onClick={() =>
                    void change(
                      () => api.remove({ operationId: operationId(), date: day, taskId: row.task.id }),
                      "Could not remove the task.",
                    )
                  }
                >
                  <Minus aria-hidden="true" />
                </Button>
              </IconTooltip>
            )}
          </DayRow>
        ))}
      </ol>
    );
  };

  return (
    <TooltipProvider delayDuration={350}>
      <PageHeader
        eyebrow={day === today ? "Today" : "My Day"}
        title={title}
        subtitle={
          day === today
            ? `Your chosen tasks for ${longDate(day)}. Adding a task here never changes its planned or due date.`
            : editable
              ? `Planned ahead for ${longDate(day)}.`
              : `A look back at ${longDate(day)}. Earlier days are kept as they were.`
        }
        actions={
          <div className="flex min-w-0 flex-wrap items-center gap-x-3 gap-y-2">
            <nav aria-label="Day navigation" className="inline-flex items-center gap-1 rounded-lg border bg-card/70 p-0.5">
              <Button
                type="button"
                variant="ghost"
                size="icon-sm"
                aria-label="Previous day"
                disabled={working}
                onClick={() => setDay(addDays(day, -1))}
              >
                <ChevronLeft />
              </Button>
              <Button
                type="button"
                variant={day === today ? "secondary" : "outline"}
                size="sm"
                disabled={working || day === today}
                onClick={() => setDay(today)}
              >
                Today
              </Button>
              <Button
                type="button"
                variant="ghost"
                size="icon-sm"
                aria-label="Next day"
                disabled={working}
                onClick={() => setDay(addDays(day, 1))}
              >
                <ChevronRight />
              </Button>
            </nav>
            <div role="group" aria-label="Day actions" className="flex flex-wrap items-center gap-1">
              {onOpenDailyPage && !hasDailyPage && (
                <Button type="button" variant="ghost" size="sm" onClick={() => onOpenDailyPage(day)}>
                  <NotebookPen aria-hidden="true" />
                  Open daily page
                </Button>
              )}
              <Button
                type="button"
                variant="ghost"
                size="sm"
                title="Add a section to organize the tasks on My Day"
                disabled={!editable || disabled}
                onClick={() => setNewSection("")}
              >
                <ListPlus />
                Section
              </Button>
              <Button
                type="button"
                variant="ghost"
                size="sm"
                title="Copy this day's meetings, notes and tasks as Markdown"
                disabled={summary?.date !== day || (!!pageApi && !currentDailyPage)}
                onClick={() => void copyDay()}
              >
                {copied ? <Check /> : <Copy />}
                {copied ? "Copied" : "Copy"}
              </Button>
            </div>
            <div role="group" aria-label="My Day display" className="flex items-center gap-1 border-l pl-2">
              {background && onBackgroundChange && (
                <IconTooltip label="Change My Day background">
                  <Button
                    type="button"
                    variant={showBackground ? "secondary" : "ghost"}
                    size="icon-sm"
                    className="text-muted-foreground"
                    aria-label="My Day background"
                    aria-expanded={showBackground}
                    aria-controls="day-background-settings"
                    onClick={() => setShowBackground((value) => !value)}
                  >
                    <ImagePlus aria-hidden="true" />
                  </Button>
                </IconTooltip>
              )}
              <IconTooltip label="Diary updates">
                <Button
                  type="button"
                  variant={showDiary ? "secondary" : "ghost"}
                  size="icon-sm"
                  className="text-muted-foreground"
                  aria-label="Diary updates"
                  aria-expanded={showDiary}
                  aria-controls="day-diary-updates"
                  onClick={() => setShowDiary((value) => !value)}
                >
                  <BookOpen aria-hidden="true" />
                </Button>
              </IconTooltip>
              {hasDailyPage && (
                <IconTooltip label={showDailyPage ? "Hide daily page" : "Show daily page"}>
                  <Button
                    type="button"
                    variant={showDailyPage ? "secondary" : "ghost"}
                    size="icon-sm"
                    className="text-muted-foreground"
                    aria-label="Daily page preview"
                    aria-expanded={showDailyPage}
                    aria-controls="day-daily-page"
                    onClick={() => setShowDailyPage((value) => !value)}
                  >
                    <FileText aria-hidden="true" />
                  </Button>
                </IconTooltip>
              )}
              {meetingSummary && (
                <IconTooltip label={showMeetings ? "Hide meetings" : "Show meetings"}>
                  <Button
                    type="button"
                    variant={showMeetings ? "secondary" : "ghost"}
                    size="icon-sm"
                    className="text-muted-foreground"
                    aria-label="Meetings"
                    aria-expanded={showMeetings}
                    aria-controls="day-meetings"
                    onClick={() => setShowMeetings((value) => !value)}
                  >
                    <CalendarDays aria-hidden="true" />
                  </Button>
                </IconTooltip>
              )}
            </div>
          </div>
        }
      />

      {background && onBackgroundChange && showBackground && (
        <DayBackgroundSettings background={background} onSave={onBackgroundChange} onClose={() => setShowBackground(false)} />
      )}

      {error && <InlineError>{error}</InlineError>}
      {summary && !lanes && (
        <p className="flex flex-wrap items-center gap-x-4 gap-y-1 text-sm text-muted-foreground" role="status" aria-live="polite">
          {focus && (
            <span className={cn("inline-flex items-center gap-1 font-medium [&_svg]:size-3.5", categoryTone[focus].text)}>
              {categoryIcon[focus]}
              {focus} only
            </span>
          )}
          <span>
            {totals.open} open · {finished.length} finished
          </span>
          <span className="inline-flex items-center gap-1">
            <Clock className="size-3.5" />
            {minutes(totals.minutes)} estimated
            {focus === "Work" ? (
              <Against used={totals.minutes} limit={summary.workAllowanceMinutes} label="Work time" />
            ) : (
              focus === null && <Against used={totals.minutes} limit={summary.availableMinutes} label="Available time" />
            )}
            {totals.unknown > 0 && ` · ${totals.unknown} without an estimate`}
          </span>
        </p>
      )}
      {summary && lanes && (
        <div className="grid grid-cols-2 gap-2" role="status" aria-live="polite" aria-label="Today by category">
          {lanes.map((lane) => {
            const lt = laneTotals(lane.rows.map((row) => row.task));
            return (
              <div
                key={lane.category}
                className={cn(
                  "grid gap-0.5 rounded-lg border border-l-4 bg-card/80 px-3 py-2 shadow-xs",
                  categoryTone[lane.category].border,
                )}
              >
                <span
                  className={cn(
                    "inline-flex items-center gap-1.5 text-xs font-semibold tracking-wider uppercase [&_svg]:size-3.5",
                    categoryTone[lane.category].text,
                  )}
                >
                  {categoryIcon[lane.category]}
                  {lane.category}
                </span>
                <span className="flex flex-wrap items-center gap-x-1 text-sm font-medium tabular-nums">
                  {lt.open} open · {minutes(lt.minutes)}
                  {lane.category === "Work" && <Against used={lt.minutes} limit={summary.workAllowanceMinutes} label="Work time" />}
                </span>
                {lt.unknown > 0 && <span className="text-xs text-muted-foreground">{lt.unknown} without an estimate</span>}
              </div>
            );
          })}
          <p className="col-span-2 flex flex-wrap items-center gap-x-1 text-xs text-muted-foreground">
            {finished.length} finished · {minutes(totals.minutes)} planned
            <Against used={totals.minutes} limit={summary.availableMinutes} label="Available time" />
          </p>
        </div>
      )}

      {diaryUpdates && (
        <section id="day-diary-updates" aria-label="Diary updates" className="grid gap-2 rounded-lg border bg-card p-3">
          <h2 className="flex items-center gap-2 font-semibold">
            Diary updates <Count>{diaryUpdates.length}</Count>
          </h2>
          {diaryUpdates.length === 0 ? (
            <p className="text-sm text-muted-foreground">No diary updates for this day.</p>
          ) : (
            <ol className="divide-y">
              {diaryUpdates.map((entry) => (
                <li key={entry.id} className="grid min-w-0 gap-1 py-2 first:pt-0 last:pb-0">
                  <div className="flex flex-wrap items-baseline gap-x-3">
                    <time dateTime={entry.entryAtUtc} className="text-xs tabular-nums text-muted-foreground">
                      {entry.localTime.slice(0, 5)}
                    </time>
                    {onOpenTask ? (
                      <button
                        type="button"
                        className="break-words text-left text-sm font-medium hover:underline"
                        onClick={() => onOpenTask(entry.taskId)}
                      >
                        {entry.taskTitle}
                      </button>
                    ) : (
                      <span className="break-words text-sm font-medium">{entry.taskTitle}</span>
                    )}
                  </div>
                  <MarkdownPreview source={entry.markdown} links={links} compact className="text-sm" />
                </li>
              ))}
            </ol>
          )}
        </section>
      )}

      {meetingSummary && (
        <div id="day-meetings" hidden={!showMeetings}>
          <MeetingsToday
            meetings={meetingSummary.meetings ?? []}
            busyMinutes={meetingSummary.busyMinutes}
            freeMinutes={meetingSummary.freeMinutes}
            doNotFit={meetingSummary.meetingsDontFit}
            remainingMinutes={meetingSummary.remainingMinutes}
          />
        </div>
      )}
      {currentDailyPage?.error && <p className="text-sm text-muted-foreground">Daily page unavailable. {currentDailyPage.error}</p>}
      {hasDailyPage && (
        <DailyPagePreview
          key={day}
          body={dailyBody}
          links={links}
          visible={showDailyPage}
          onOpen={onOpenDailyPage ? () => onOpenDailyPage(day) : undefined}
        />
      )}

      {newSection !== null && (
        <form onSubmit={submitNewSection} className="flex items-center gap-2" aria-label="New section">
          <input
            autoFocus
            value={newSection}
            maxLength={maxSectionName}
            aria-label="Section name"
            placeholder="Section name, for example Morning"
            className="h-8 min-w-0 flex-1 rounded-md border bg-background px-2 text-sm outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50"
            onChange={(event) => setNewSection(event.target.value)}
            onKeyDown={(event) => event.key === "Escape" && setNewSection(null)}
          />
          <Button type="submit" size="sm" disabled={!newSection.trim()}>
            Add section
          </Button>
          <Button type="button" variant="ghost" size="sm" onClick={() => setNewSection(null)}>
            Cancel
          </Button>
        </form>
      )}

      {open.length === 0 && !sectioned ? (
        <EmptyState title={editable ? "Nothing chosen yet." : "Nothing was left open on this day."}>
          {day === today
            ? "Add a task from its editor."
            : editable
              ? "Carry tasks over or add them from a task's editor."
              : "Finished tasks are listed below."}
        </EmptyState>
      ) : sectioned ? (
        <div className="grid gap-4">
          {sectionGroups.map(({ section, rows }, position) => {
            const sectionId = section?.id ?? null;
            const name = section?.name ?? "No section";
            const collapseKey = `${day}|${sectionId ?? ""}`;
            const expanded = !collapsedSections.has(collapseKey);
            const bodyId = `${sectionBodyId}-${position}`;
            return (
              <section
                key={section?.id ?? "none"}
                aria-label={section ? `${name} section` : "Tasks without a section"}
                {...sectionDropTarget(sectionId)}
                className={cn(
                  "grid gap-1.5 rounded-lg py-1 transition-colors",
                  sectionDrop === (sectionId ?? "") && "bg-accent/40 ring-1 ring-primary",
                )}
              >
                {(section || rows.length > 0) && (
                  <div className="flex items-center gap-1 border-b pb-1">
                    {section && renaming?.id === section.id ? (
                      <form onSubmit={submitRename} className="flex min-w-0 flex-1 items-center gap-2" aria-label={`Rename ${name}`}>
                        <input
                          autoFocus
                          value={renaming.name}
                          maxLength={maxSectionName}
                          aria-label="Section name"
                          className="h-7 min-w-0 flex-1 rounded-md border bg-background px-2 text-sm outline-none focus-visible:ring-[3px] focus-visible:ring-ring/50"
                          onChange={(event) => setRenaming({ id: section.id, name: event.target.value })}
                          onKeyDown={(event) => event.key === "Escape" && setRenaming(null)}
                        />
                        <Button type="submit" size="sm" disabled={!renaming.name.trim()}>
                          Save
                        </Button>
                        <Button type="button" variant="ghost" size="sm" onClick={() => setRenaming(null)}>
                          Cancel
                        </Button>
                      </form>
                    ) : (
                      <>
                        <h3 className="min-w-0 flex-1 text-xs font-semibold tracking-wider text-muted-foreground uppercase">
                          <button
                            type="button"
                            className="flex w-full items-center gap-1 rounded-sm text-left outline-none hover:text-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50"
                            aria-expanded={expanded}
                            aria-controls={bodyId}
                            onClick={() =>
                              setCollapsedSections((current) => {
                                const next = new Set(current);
                                if (next.has(collapseKey)) next.delete(collapseKey);
                                else next.add(collapseKey);
                                return next;
                              })
                            }
                          >
                            {expanded ? (
                              <ChevronDown aria-hidden="true" className="size-4 shrink-0" />
                            ) : (
                              <ChevronRight aria-hidden="true" className="size-4 shrink-0" />
                            )}
                            <span className="[overflow-wrap:anywhere]">{name}</span>
                            <Count>{rows.length}</Count>
                          </button>
                        </h3>
                        {section && editable && (
                          <SectionActions
                            section={section}
                            first={position === 1}
                            last={position === sectionGroups.length - 1}
                            onMove={(offset) => void saveSections(moveSection(sections, section.id, offset))}
                            onRename={() => setRenaming({ id: section.id, name })}
                            onDelete={() => void saveSections(removeSection(sections, section.id))}
                          />
                        )}
                      </>
                    )}
                  </div>
                )}
                <div id={bodyId} hidden={!expanded} className="empty:hidden [&[hidden]]:hidden">
                  {rows.length === 0
                    ? section && (
                        <p className="rounded-lg border border-dashed px-3 py-2 text-sm text-muted-foreground">
                          Nothing here yet.{editable && " Drag a task here or use its right-click menu."}
                        </p>
                      )
                    : rowList(rows, section ? `${name} tasks` : "Tasks without a section", `${day}|section|${sectionId ?? "none"}`)}
                </div>
              </section>
            );
          })}
        </div>
      ) : lanes ? (
        <div className="grid gap-4">
          {lanes.map((lane) => (
            <section
              key={lane.category}
              aria-label={`${lane.category} tasks`}
              {...laneDropTarget(lane.category)}
              className={cn(
                "grid gap-1.5 rounded-lg border-l-4 py-1 pl-3 transition-colors",
                categoryTone[lane.category].border,
                laneDrop === lane.category && cn(categoryTone[lane.category].soft, "ring-1 ring-primary"),
              )}
            >
              <h3
                className={cn(
                  "flex items-center gap-1.5 text-xs font-semibold tracking-wider uppercase [&_svg]:size-3.5",
                  categoryTone[lane.category].text,
                )}
              >
                {categoryIcon[lane.category]}
                {lane.category}
                <Count>{lane.rows.length}</Count>
              </h3>
              {lane.rows.length === 0 ? (
                <p className="rounded-lg border border-dashed px-3 py-2 text-sm text-muted-foreground">
                  No {lane.category.toLowerCase()} tasks chosen.{canRecategorize && ` Drag a task here to make it ${lane.category}.`}
                </p>
              ) : (
                rowList(lane.rows, `${lane.category} chosen tasks`, `${day}|${lane.category}`)
              )}
            </section>
          ))}
        </div>
      ) : (
        rowList(open, "Chosen tasks", day)
      )}

      {editable && waitingApi && (
        <FollowUps day={day} revision={revision + local} busy={disabled} api={waitingApi} onOpen={onOpen} onChanged={onChanged} />
      )}

      {canCarry && (
        <div>
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={disabled}
            onClick={() =>
              void change(
                () => api.carryOver({ operationId: operationId(), fromDate: day, taskIds: null }),
                "Could not carry the tasks over.",
              )
            }
          >
            <CalendarArrowUp />
            Carry unfinished to {tomorrow === today ? "today" : tomorrow === addDays(today, 1) ? "tomorrow" : tomorrow}
          </Button>
        </div>
      )}

      {finished.length > 0 && (
        <details className="group/done grid gap-1">
          <summary className="flex cursor-pointer list-none items-center border-b px-1 pt-3 pb-1.5 text-xs font-semibold tracking-wider text-muted-foreground uppercase select-none [&::-webkit-details-marker]:hidden">
            <ChevronRight className="mr-1 size-3.5 transition-transform group-open/done:rotate-90" />
            Finished<Count>{finished.length}</Count>
          </summary>
          <ol className="grid gap-1 pt-1" aria-label="Finished tasks">
            {finished.map((row) => (
              <DayRow
                revision={revision + local}
                key={row.task.id}
                row={row}
                selected={selectedTaskId === row.task.id}
                busy={disabled}
                onOpen={onOpen}
                onView={onView}
                onDiaryAdded={onChanged}
                onSetStatus={editable ? onSetStatus : undefined}
                onSetCategory={onSetCategory}
                onSetPriority={editable ? onSetPriority : undefined}
              />
            ))}
          </ol>
        </details>
      )}

      {day === today && (
        <div>
          <Button
            type="button"
            variant="outline"
            size="sm"
            disabled={disabled || currentSuggestions?.status === "loading"}
            onClick={() => void getSuggestions(day)}
          >
            <Lightbulb />
            {currentSuggestions?.status === "loading" ? "Getting suggestions…" : "Get suggestions"}
          </Button>
        </div>
      )}
      {day === today && currentSuggestions?.status === "error" && (
        <p className="px-1 text-sm text-destructive" role="alert">
          {currentSuggestions.message}
        </p>
      )}
      {day === today && currentSuggestions?.status === "ready" && shownSuggestions.length === 0 && (
        <p className="inline-flex items-center gap-1.5 px-1 text-xs text-muted-foreground" role="status">
          <Lightbulb className="size-3.5" />
          {focus && suggestions.length > 0 ? `No ${focus.toLowerCase()} suggestions right now.` : "No suggestions right now."}
        </p>
      )}
      {day === today && shownSuggestions.length > 0 && (
        <section aria-labelledby="suggestions-heading" className="grid gap-1.5 rounded-xl border bg-muted/40 p-3">
          <h3 id="suggestions-heading" className="flex items-center gap-1.5 font-semibold">
            <Lightbulb className="size-4 text-primary" />
            Suggestions<Count>{shownSuggestions.length}</Count>
          </h3>
          <p className="text-xs text-muted-foreground">Nothing is added by itself. Choose what fits today.</p>
          <ol className="grid gap-1" aria-label="Suggested tasks">
            {shownSuggestions.map((item) => (
              <DayRow
                revision={revision + local}
                key={item.task.id}
                row={{ task: item.task, containerName: item.containerName }}
                selected={selectedTaskId === item.task.id}
                busy={disabled}
                onOpen={onOpen}
                onView={onView}
                onDiaryAdded={onChanged}
                onSetPriority={onSetPriority}
                badge={<Badge variant="outline">{reasonText[item.reason] ?? item.reason}</Badge>}
              >
                <Button
                  type="button"
                  variant="outline"
                  size="sm"
                  disabled={disabled}
                  aria-label={`Add ${item.task.title} to My Day`}
                  onClick={() => void add(day, item.task.id)}
                >
                  <Plus />
                  Add
                </Button>
              </DayRow>
            ))}
          </ol>
        </section>
      )}
    </TooltipProvider>
  );
}

function DailyPagePreview({
  body,
  links,
  visible,
  onOpen,
}: {
  body: string;
  links?: MarkdownLinks;
  visible: boolean;
  onOpen?: () => void;
}) {
  const preview = React.useRef<HTMLDivElement>(null);
  const content = React.useRef<HTMLDivElement>(null);
  const previewId = React.useId();
  const [expanded, setExpanded] = React.useState(false);
  const [overflows, setOverflows] = React.useState(false);

  React.useLayoutEffect(() => {
    const box = preview.current;
    const markdown = content.current;
    if (!visible || !box || !markdown || expanded) return;
    const measure = () => setOverflows(box.scrollHeight > box.clientHeight + 1);
    measure();
    if (typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(measure);
    observer.observe(markdown);
    return () => observer.disconnect();
  }, [body, expanded, visible]);

  return (
    <section
      id="day-daily-page"
      aria-label="Daily page"
      hidden={!visible}
      className="grid gap-2 rounded-lg border bg-card p-3 [&[hidden]]:hidden"
    >
      <div className="flex flex-wrap items-center justify-between gap-2">
        <h2 className="font-semibold">Daily page</h2>
        {onOpen && (
          <Button type="button" variant="outline" size="xs" onClick={onOpen}>
            <NotebookPen aria-hidden="true" />
            Open daily page
          </Button>
        )}
      </div>
      <div id={previewId} ref={preview} data-slot="daily-page-preview" className={cn(!expanded && "max-h-16 overflow-hidden")}>
        <div ref={content} inert={!expanded && overflows}>
          <MarkdownPreview source={body} links={links} compact />
        </div>
      </div>
      {(expanded || overflows) && (
        <Button
          type="button"
          variant="ghost"
          size="xs"
          className="justify-self-start"
          aria-expanded={expanded}
          aria-controls={previewId}
          onClick={() => setExpanded((value) => !value)}
        >
          {expanded ? "Show less" : "Show more"}
        </Button>
      )}
    </section>
  );
}

function SectionActions({
  section,
  first,
  last,
  onMove,
  onRename,
  onDelete,
}: {
  section: DaySection;
  first: boolean;
  last: boolean;
  onMove: (offset: -1 | 1) => void;
  onRename: () => void;
  onDelete: () => void;
}) {
  const action = (name: string, icon: React.ReactNode, onClick: () => void, disabled = false) => (
    <Button
      type="button"
      variant="ghost"
      size="icon-sm"
      className="text-muted-foreground"
      disabled={disabled}
      aria-label={`${name} ${section.name}`}
      title={name}
      onClick={onClick}
    >
      {icon}
    </Button>
  );
  return (
    <div className="flex gap-0.5">
      {action("Move up", <ArrowUp />, () => onMove(-1), first)}
      {action("Move down", <ArrowDown />, () => onMove(1), last)}
      {action("Rename", <Pencil />, onRename)}
      {action("Delete section", <Trash2 />, onDelete)}
    </div>
  );
}

function DayRow({
  revision,
  row,
  selected,
  busy,
  onOpen,
  onView,
  onDiaryAdded,
  onSetStatus,
  onSetCategory,
  onSetPriority,
  sections,
  sectionId = null,
  onSetSection,
  badge,
  children,
  dragHandle,
  reorderTarget,
}: {
  revision: number;
  row: { task: TaskResponse; containerName: string; lastActivityAtUtc?: string | null };
  selected: boolean;
  busy: boolean;
  onOpen: (task: TaskResponse) => void;
  onView?: (task: TaskResponse) => void;
  onSetStatus?: (task: TaskResponse, status: string) => void;
  onSetCategory?: (task: TaskResponse, category: Category) => void;
  onSetPriority?: (task: TaskResponse, priority: string) => void;
  onDiaryAdded: () => void;
  /** My Day sections to offer in the context menu; omitted when there are none or the day is read-only. */
  sections?: readonly DaySection[];
  sectionId?: string | null;
  onSetSection?: (taskId: string, sectionId: string | null) => void;
  badge?: React.ReactNode;
  children?: React.ReactNode;
  dragHandle?: React.ReactNode;
  reorderTarget?: ReturnType<ReturnType<typeof useDragReorder>["target"]>;
}) {
  const task = row.task;
  const done = task.status === "Done" || task.status === "Cancelled";
  return (
    <li data-task-row={task.id}>
      <TaskContextMenu
        task={task}
        busy={busy}
        onSetStatus={onSetStatus}
        onSetCategory={onSetCategory}
        onSetPriority={onSetPriority}
        onDiaryAdded={onDiaryAdded}
        sections={sections}
        sectionId={sectionId}
        onSetSection={onSetSection}
      >
        <div
          {...reorderTarget}
          draggable={!busy}
          onDragStart={(event) => {
            event.dataTransfer.effectAllowed = "copy";
            event.dataTransfer.setData(taskDragType, task.id);
            event.dataTransfer.setData("text/plain", task.title);
          }}
          className={cn(
            "flex min-h-11 items-center gap-2 rounded-lg border bg-card py-1.5 pr-2 pl-1.5 shadow-xs hover:border-input",
            selected && "border-primary ring-1 ring-primary",
            done && "[&_[data-slot=row-title]]:text-muted-foreground [&_[data-slot=row-title]]:line-through",
          )}
        >
          <CategoryEdge category={task.category} />
          {onSetStatus && (
            <input
              type="checkbox"
              className="size-4 shrink-0 accent-primary"
              aria-label={`Mark ${task.title} as done`}
              checked={task.status === "Done"}
              disabled={busy}
              onChange={(e) => onSetStatus(task, e.target.checked ? "Done" : "NotStarted")}
            />
          )}
          {dragHandle}
          <div className="grid min-w-0 flex-1 gap-1">
            <div className="flex min-w-0 items-center gap-1">
              <button
                type="button"
                data-slot="row-title"
                className="w-fit rounded-sm px-1 py-0.5 text-left font-medium [overflow-wrap:anywhere] outline-none hover:text-primary focus-visible:ring-[3px] focus-visible:ring-ring/50"
                disabled={busy}
                onClick={() => onOpen(task)}
              >
                {task.title}
              </button>
              <GitHubTaskMark taskId={task.id} version={task.version} revision={revision} />
            </div>
            <div className="flex flex-wrap items-center gap-x-3 gap-y-1 px-1 text-xs text-muted-foreground">
              {badge}
              <span className="inline-flex items-center gap-1">
                <FolderKanban className="size-3.5" />
                {row.containerName}
              </span>
              {task.dueDate && <DateText kind="due" date={task.dueDate} time={task.dueTime} />}
              {task.plannedDate && <DateText kind="planned" date={task.plannedDate} time={task.plannedTime} />}
              {task.estimateMinutes !== null && (
                <span className="inline-flex items-center gap-1">
                  <Clock className="size-3.5" />
                  {task.estimateMinutes} min
                </span>
              )}
              <StatusBadge status={task.status} />
              <TaskStaleness task={task} lastActivityAtUtc={row.lastActivityAtUtc} revision={revision} />
              <PriorityBadge priority={task.priority} />
            </div>
          </div>
          {onView && (
            <IconTooltip label="View task">
              <Button
                type="button"
                variant="ghost"
                size="icon-sm"
                className="text-muted-foreground"
                disabled={busy}
                aria-label={`View ${task.title}`}
                onClick={() => onView(task)}
              >
                <Eye aria-hidden="true" />
              </Button>
            </IconTooltip>
          )}
          {children}
        </div>
      </TaskContextMenu>
    </li>
  );
}
