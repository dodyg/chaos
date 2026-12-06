import { useAppearanceSync } from "./appearanceSync";
import { TaskViewContext } from "./TaskViewAction";
import { TaskEditor } from "./TaskEditor";
import { ListPage } from "./ListPage";
import React from "react";
import { CommandPalette, type PaletteCommand, type PaletteTask } from "./CommandPalette";
import { handleListKeys } from "./listKeyboard";
import { TodayContext } from "./dates";
import { SyncIndicator } from "./SyncStatus";
import {
  taskRpc,
  boardRpc,
  recurrenceRpc,
  subtaskRpc,
  containerRpc,
  tagRpc,
  queryRpc,
  undoRpc,
  markdownRpc,
  diaryRpc,
  historyRpc,
  padRpc,
  pageRpc,
  captureRpc,
  myDayRpc,
  myWeekRpc,
  reminderRpc,
  waitingRpc,
  summaryRpc,
  shellRpc,
  viewRpc,
  dataRpc,
  calendarsRpc,
  spaceRpc,
  type SpaceResponse,
  type ViewDto,
  type ShellActivationDto,
  type CaptureDraftDto,
  type PadItemResponse,
  type PageSummaryResponse,
  type TaskResponse,
  type TaskOperationResponse,
  type ContainerResponse,
  type SectionResponse,
  type TagResponse,
  type UndoEntryResponse,
} from "#neoastra";
import { type LinkCandidate } from "./MarkdownEditor";
import { type MarkdownLinks } from "./markdown";
import { Templates } from "./Templates";
import { createLatestRequest } from "./latestRequest";
import { useDragReorder } from "./dragReorder";
import {
  loadNavLayout,
  moveNavItem,
  loadHiddenNav,
  saveHiddenNav,
  navSections,
  resolveNavLayout,
  saveNavLayout,
  type NavPlacement,
  type NavSection,
} from "./sidebarLayout";
import { QueryView, builtInViews, type QueryState } from "./QueryView";
import { ViewEditor } from "./ViewEditor";
import { ViewIcon } from "./viewIcons";
import { ViewAlertStack } from "./ViewAlerts";
import { QuickAdd } from "./QuickAdd";
import { NewTagForm, TagSettings, TagTree } from "./tags";
import { TagsPage } from "./TagsPage";
import { sidebarEntries } from "./tagList";
import { ScratchPad, padExcerpt, type PadFocus } from "./ScratchPad";
import { DraftRegistry } from "./padAutosave";
import { Pages, lastOpenPage, type PageFocus, type PageRequest } from "./Pages";
import { MyDay, useDayClock } from "./MyDay";
import { backgroundImage, useDayBackground } from "./MyDayBackground";
import { MyWeek } from "./MyWeek";
import { Calendar } from "./Calendar";
import { Feeds } from "./Feeds";
import { AlertStack, NotificationCenter } from "./Reminders";
import { CollaborationInbox } from "./CollaborationInbox";
import { Summaries, SummaryPrompts } from "./Summaries";
import { DataSettings } from "./DataSettings";
import { Settings } from "./Settings";
import { Help } from "./Help";
import { useTimeZones } from "./ZoneSelect";
import { CategoryDot, FocusSwitch, asCategory, useFocus, type Category } from "./category";
import {
  AlarmClock,
  ArrowLeft,
  Bot,
  ChevronRight,
  FileText,
  NotebookPen,
  Plus,
  Bell,
  Cog,
  Database,
  BookOpen,
  Rss,
  CircleHelp,
  Eye,
  EyeOff,
  Sun,
  Tags,
  CalendarCheck,
  CalendarDays,
  CalendarRange,
  CircleCheckBig,
  FolderKanban,
  Hourglass,
  Handshake,
  Inbox,
  LayoutTemplate,
  ListTodo,
  LogOut,
  PanelLeftClose,
  PanelLeftOpen,
  Search,
  Settings2,
  StickyNote,
  Undo2,
  UserRound,
  X,
} from "lucide-react";
import { cn } from "@/lib/utils";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect, NativeSelectOption } from "@/components/ui/native-select";
import { SyncLogo } from "./SyncLogo";
import {
  InviteDialog,
  JoinSpaceDialog,
  MoveToSpaceDialog,
  NewSpaceDialog,
  ShareListDialog,
  SpaceHome,
  SpaceSidebarSection,
  SpacesProvider,
  accessIn,
  type HomeTab,
} from "./Sharing";
import { useActivity } from "./activity";
import { trackSync } from "./syncActivity";
import { Banner, Count, DeletedItems, PageHeader, isFinished, label, priorities, statuses } from "@/components/common";

const viewIcons: Record<string, React.ReactNode> = {
  Today: <CalendarCheck />,
  Upcoming: <CalendarRange />,
  Overdue: <AlarmClock />,
  Waiting: <Hourglass />,
  RecentlyCompleted: <CircleCheckBig />,
  AssignedToMe: <UserRound />,
  DelegatedByMe: <Handshake />,
  AgentWork: <Bot />,
};

type Api = {
  taskRpc: typeof taskRpc;
  containerRpc: typeof containerRpc;
  recurrenceRpc?: typeof recurrenceRpc;
  tagRpc?: typeof tagRpc;
  queryRpc?: typeof queryRpc;
  undoRpc?: typeof undoRpc;
  markdownRpc?: typeof markdownRpc;
  diaryRpc?: typeof diaryRpc;
  historyRpc?: typeof historyRpc;
  padRpc?: typeof padRpc;
  pageRpc?: typeof pageRpc;
  captureRpc?: typeof captureRpc;
  myDayRpc?: typeof myDayRpc;
  myWeekRpc?: typeof myWeekRpc;
  reminderRpc?: typeof reminderRpc;
  waitingRpc?: typeof waitingRpc;
  summaryRpc?: typeof summaryRpc;
  shellRpc?: typeof shellRpc;
  viewRpc?: typeof viewRpc;
  boardRpc?: typeof boardRpc;
  spaceRpc?: typeof spaceRpc;
};
type View =
  | "tasks"
  | "templates"
  | "query"
  | "pad"
  | "tags"
  | "pages"
  | "daily"
  | "myday"
  | "myweek"
  | "calendar"
  | "notifications"
  | "collaboration"
  | "summaries"
  | "feeds"
  | "data"
  | "settings"
  | "help"
  | "viewedit"
  | "space";

type ViewDraft = { view: ViewDto | null; definitionJson?: string; name?: string };
type NavigationLocation =
  | { view: "tasks"; containerId: string }
  | { view: "space"; spaceId: string; tab: HomeTab }
  | { view: "query"; query: QueryState }
  | { view: "pages" | "daily"; page: PageRequest | null }
  | { view: "pad"; note: Omit<PadFocus, "key"> | null }
  | { view: "summaries"; summaryId: string | null }
  | { view: "settings"; tab: string }
  | { view: "myweek"; tab: string; date: string | null }
  | { view: "viewedit"; draft: ViewDraft | null }
  | { view: Exclude<View, "tasks" | "space" | "query" | "pages" | "daily" | "pad" | "summaries" | "settings" | "myweek" | "viewedit"> };

type NavigationEntry = NavigationLocation & { task: { id: string; viewing: boolean; tab: string } | null };

function pageRequest(focus: PageFocus | null): PageRequest | null {
  if (!focus) return null;
  const { key: _, ...request } = focus;
  return request;
}

/** This computer's date (yyyy-MM-dd), used until the profile's day clock has loaded. */
function localToday(): string {
  const now = new Date();
  return `${now.getFullYear()}-${String(now.getMonth() + 1).padStart(2, "0")}-${String(now.getDate()).padStart(2, "0")}`;
}

/** Focus is in a text field, where Ctrl+Z belongs to the field's own text undo (PLAN §9). */
function isTextEditing(target: EventTarget | null) {
  const element = target as HTMLElement | null;
  return !!element && (element.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(element.tagName));
}

/** Puts a transient value back to its empty state after <paramref name="ms"/>; a new value restarts the wait. */
function useAutoClear<T>(value: T, set: (empty: T) => void, ms: number, empty: T = null as T) {
  React.useEffect(() => {
    if (!value) return;
    const timer = window.setTimeout(() => set(empty), ms);
    return () => window.clearTimeout(timer);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [value]);
}

function ViewAndSpacesProvider({
  viewTask,
  spaces,
  children,
}: {
  viewTask: (task: TaskResponse | string) => void;
  spaces: readonly SpaceResponse[];
  children: React.ReactNode;
}) {
  return (
    <SpacesProvider spaces={spaces}>
      <TaskViewContext.Provider value={viewTask}>{children}</TaskViewContext.Provider>
    </SpacesProvider>
  );
}

/** The main window. A fresh launch opens My Day (PLAN §13); tests may start elsewhere. */
export function App({
  api = { taskRpc, containerRpc },
  templates,
  initialView = "myday",
}: {
  api?: Api;
  templates?: React.ReactNode;
  initialView?: View;
}) {
  const { taskRpc, containerRpc } = api;
  const tagApi = api.tagRpc ?? tagRpc;
  const queryApi = api.queryRpc ?? queryRpc;
  const undoApi = api.undoRpc ?? undoRpc;
  const markdownApi = api.markdownRpc ?? markdownRpc;
  const journalApi = { diaryRpc: api.diaryRpc ?? diaryRpc, historyRpc: api.historyRpc ?? historyRpc };
  const padApi = api.padRpc ?? padRpc;
  const pageApi = api.pageRpc ?? pageRpc;
  const recurrenceApi = api.recurrenceRpc ?? recurrenceRpc;
  const captureApi = api.captureRpc ?? captureRpc;
  const myDayApi = api.myDayRpc ?? myDayRpc;
  const myWeekApi = api.myWeekRpc ?? myWeekRpc;
  const reminderApi = api.reminderRpc ?? reminderRpc;
  const waitingApi = api.waitingRpc ?? waitingRpc;
  const summaryApi = api.summaryRpc ?? summaryRpc;
  const shellApi = api.shellRpc ?? shellRpc;
  const viewApi = api.viewRpc ?? viewRpc;
  const spaceApi = api.spaceRpc ?? spaceRpc;
  useAppearanceSync();
  const dayBackground = useDayBackground();
  const [sidebarHidden, setSidebarHidden] = React.useState(() => {
    try {
      return localStorage.getItem("chaos.sidebar.hidden") === "1";
    } catch {
      return false;
    }
  });
  function toggleSidebar() {
    setSidebarHidden((current) => {
      try {
        localStorage.setItem("chaos.sidebar.hidden", current ? "0" : "1");
      } catch {
        /* The choice still applies for this session. */
      }
      return !current;
    });
  }
  const toggleSidebarRef = React.useRef(toggleSidebar);
  toggleSidebarRef.current = toggleSidebar;
  const dayClock = useDayClock(myDayApi);
  const timeZones = useTimeZones(shellApi, dayClock?.zoneId);
  const quickAddInput = React.useRef<HTMLTextAreaElement>(null);
  const drafts = React.useRef(new DraftRegistry()).current;
  const pageDrafts = React.useRef(new DraftRegistry()).current;
  const [pageFocus, setPageFocus] = React.useState<PageFocus | null>(() => {
    const page = lastOpenPage();
    return page ? { ...page, key: 1 } : null;
  });
  const [dailyFocus, setDailyFocus] = React.useState<PageFocus | null>(null);
  const [pageMatches, setPageMatches] = React.useState<PageSummaryResponse[]>([]);
  const [tagPages, setTagPages] = React.useState<PageSummaryResponse[]>([]);
  const [padFocus, setPadFocus] = React.useState<PadFocus | null>(null);
  const [padMatches, setPadMatches] = React.useState<PadItemResponse[]>([]);
  const [lastUndo, setLastUndo] = React.useState<UndoEntryResponse | null>(null);
  useAutoClear(lastUndo, setLastUndo, 5000);
  const [notice, setNotice] = React.useState<string | null>(null);
  const [tasks, setTasks] = React.useState<TaskResponse[]>([]);
  const [editing, setEditing] = React.useState<TaskResponse | null>(null);
  const [viewingTask, setViewingTask] = React.useState(false);
  const [taskTab, setTaskTab] = React.useState("notes");
  React.useEffect(() => {
    if (!editing) {
      setViewingTask(false);
      setTaskTab("notes");
    }
  }, [editing]);
  const [recurrenceDelete, setRecurrenceDelete] = React.useState<TaskResponse | null>(null);
  const [recurrenceConflict, setRecurrenceConflict] = React.useState<{ taskId: string; message: string } | null>(null);
  const [deleted, setDeleted] = React.useState<TaskResponse[]>([]);
  const [error, setError] = React.useState<string | null>(null);
  const [warning, setWarning] = React.useState<string | null>(null);
  useAutoClear(notice, setNotice, 5000);
  const [busy, setBusy] = React.useState(false);
  const [containers, setContainers] = React.useState<ContainerResponse[]>([]);
  const [deletedContainers, setDeletedContainers] = React.useState<ContainerResponse[]>([]);
  const [containerId, setContainerId] = React.useState("");
  const [spaces, setSpaces] = React.useState<SpaceResponse[]>([]);
  const [spaceLists, setSpaceLists] = React.useState<ReadonlyMap<string, ContainerResponse[]>>(new Map());
  const [spaceId, setSpaceId] = React.useState("");
  const [spaceTab, setSpaceTab] = React.useState<HomeTab>("overview");
  const [sharingDialog, setSharingDialog] = React.useState<
    "new" | "join" | { kind: "move" | "share"; list: ContainerResponse } | { kind: "invite"; space: SpaceResponse } | null
  >(null);
  const [containerName, setContainerName] = React.useState("");
  const [containerKind, setContainerKind] = React.useState("List");
  const [addingContainer, setAddingContainer] = React.useState(false);
  const [addingTag, setAddingTag] = React.useState(false);
  const [sections, setSections] = React.useState<SectionResponse[]>([]);
  const [subtaskRevision, setSubtaskRevision] = React.useState(0);
  const [view, setView] = React.useState<View>(initialView);
  const [settingsTab, setSettingsTab] = React.useState("general");
  const [weekTab, setWeekTab] = React.useState("plan");
  const [weekDate, setWeekDate] = React.useState<string | null>(null);
  const [summaryOpenId, setSummaryOpenId] = React.useState<string | null>(null);
  const [query, setQuery] = React.useState<QueryState>({ view: "Today" });
  const [searchText, setSearchText] = React.useState("");
  const [tags, setTags] = React.useState<TagResponse[]>([]);
  const [deletedTags, setDeletedTags] = React.useState<TagResponse[]>([]);
  const [viewCounts, setViewCounts] = React.useState<ReadonlyMap<string, number>>(new Map());
  const [tagCounts, setTagCounts] = React.useState<ReadonlyMap<string, number>>(new Map());
  const [containerCounts, setContainerCounts] = React.useState<ReadonlyMap<string, number>>(new Map());
  const [savedViews, setSavedViews] = React.useState<ViewDto[]>([]);
  const [viewIconNames, setViewIconNames] = React.useState<string[]>([]);
  const [savedViewCounts, setSavedViewCounts] = React.useState<ReadonlyMap<string, number>>(new Map());
  /** The view editor's target: an existing view, or a new one (optionally starting from a search). */
  const [viewDraft, setViewDraft] = React.useState<ViewDraft | null>(null);
  const [deletedView, setDeletedView] = React.useState<ViewDto | null>(null);
  const [exported, setExported] = React.useState<string | null>(null);
  const [confirmQuit, setConfirmQuit] = React.useState(false);
  const [paletteOpen, setPaletteOpen] = React.useState(false);
  useAutoClear(confirmQuit, setConfirmQuit, 4000, false);
  const [revision, setRevision] = React.useState(0);
  const [showTagSettings, setShowTagSettings] = React.useState(false);
  const [showSettings, setShowSettings] = React.useState(false);
  const [focus, setFocus] = useFocus();
  const focusRef = React.useRef(focus);
  focusRef.current = focus;
  const setPaletteOpenRef = React.useRef(setPaletteOpen);
  const setFocusRef = React.useRef(setFocus);
  setFocusRef.current = setFocus;
  const listRequests = React.useRef(createLatestRequest());
  const selectedContainer = React.useRef("");
  const drag = useDragReorder();
  const [savedNavLayout, setSavedNavLayout] = React.useState<NavPlacement[]>(loadNavLayout);
  const [hiddenNav, setHiddenNav] = React.useState<string[]>(loadHiddenNav);
  const [showHiddenNav, setShowHiddenNav] = React.useState(false);

  function currentLocation(): NavigationLocation {
    switch (view) {
      case "tasks":
        return { view, containerId };
      case "space":
        return { view, spaceId, tab: spaceTab };
      case "query":
        return { view, query };
      case "pages":
        return { view, page: pageRequest(pageFocus) };
      case "daily":
        return { view, page: pageRequest(dailyFocus) ?? { kind: "daily", date: dayClock?.today ?? localToday() } };
      case "pad":
        return { view, note: padFocus ? { itemId: padFocus.itemId, anchor: padFocus.anchor } : null };
      case "summaries":
        return { view, summaryId: summaryOpenId };
      case "settings":
        return { view, tab: settingsTab };
      case "myweek":
        return { view, tab: weekTab, date: weekDate };
      case "viewedit":
        return { view, draft: viewDraft };
      default:
        return { view };
    }
  }

  const location: NavigationEntry = {
    ...currentLocation(),
    task: editing && view !== "templates" ? { id: editing.id, viewing: viewingTask, tab: taskTab } : null,
  };
  const navigation = React.useRef({ location, back: [] as NavigationEntry[] }).current;
  const [canGoBack, setCanGoBack] = React.useState(false);
  const [restoringTask, setRestoringTask] = React.useState(false);

  React.useLayoutEffect(() => {
    const previous = navigation.location;
    if (JSON.stringify(location) === JSON.stringify(previous)) return;
    // A page name resolves to a page or a date. Back should skip the unresolved name.
    if (previous.view !== "pages" || previous.page?.kind !== "name") navigation.back.push(previous);
    else if (JSON.stringify(navigation.back.at(-1)) === JSON.stringify(location)) navigation.back.pop();
    navigation.location = location;
    setCanGoBack(navigation.back.length > 0);
  });

  const changeTaskTab = React.useCallback(
    (tab: string, replace = false) => {
      const current = navigation.location;
      if (replace && current.task && current.task.id === editing?.id) {
        navigation.location = { ...current, task: { ...current.task, tab } };
        if (JSON.stringify(navigation.back.at(-1)) === JSON.stringify(navigation.location)) navigation.back.pop();
        setCanGoBack(navigation.back.length > 0);
      }
      setTaskTab(tab);
    },
    [editing?.id, navigation],
  );

  async function goBack() {
    const previous = navigation.back.at(-1);
    if (!previous || restoringTask) return;
    let task = previous.task?.id === editing?.id ? editing : null;
    if (previous.task && !task) {
      const from = navigation.location;
      setRestoringTask(true);
      try {
        const result = await taskRpc.get({ taskId: previous.task.id });
        if (navigation.location !== from) return;
        task = result.ok ? result.task : null;
        if (!task) setError(result.error?.message ?? "Could not reopen the task.");
      } catch (error) {
        if (navigation.location !== from) return;
        setError(error instanceof Error ? error.message : "Could not reopen the task.");
      } finally {
        setRestoringTask(false);
      }
    }
    navigation.back.pop();
    navigation.location = task ? previous : { ...previous, task: null };
    setCanGoBack(navigation.back.length > 0);
    setShowTagSettings(false);
    switch (previous.view) {
      case "tasks":
        if (previous.containerId !== containerId) selectContainer(previous.containerId);
        break;
      case "space":
        setSpaceId(previous.spaceId);
        setSpaceTab(previous.tab);
        break;
      case "query":
        setQuery(previous.query);
        if (previous.query.view === "Search") setSearchText(previous.query.text ?? "");
        break;
      case "pages":
        setPageFocus((current) => (previous.page ? { ...previous.page, key: (current?.key ?? 0) + 1 } : null));
        break;
      case "daily":
        setDailyFocus((current) => (previous.page ? { ...previous.page, key: (current?.key ?? 0) + 1 } : null));
        break;
      case "pad":
        setPadFocus((current) => (previous.note ? { ...previous.note, key: (current?.key ?? 0) + 1 } : null));
        break;
      case "summaries":
        setSummaryOpenId(previous.summaryId);
        break;
      case "settings":
        setSettingsTab(previous.tab);
        break;
      case "myweek":
        setWeekTab(previous.tab);
        setWeekDate(previous.date);
        break;
      case "viewedit":
        setViewDraft(previous.draft);
        break;
    }
    setEditing(task);
    setViewingTask(task ? (previous.task?.viewing ?? false) : false);
    setTaskTab(task ? (previous.task?.tab ?? "notes") : "notes");
    setView(previous.view);
  }

  async function refresh() {
    if (containerId !== selectedContainer.current) return;
    const isCurrent = listRequests.current.begin();
    try {
      const response = containerId ? await containerRpc.tasks({ containerId }) : await taskRpc.listInbox({});
      if (!response.ok) throw new Error(response.error?.message ?? "Could not load the list.");
      const removed = await taskRpc.listDeleted({ containerId: containerId || null });
      if (!removed.ok) throw new Error(removed.error?.message ?? "Could not load deleted tasks.");
      if (isCurrent()) {
        setTasks([...response.tasks]);
        setDeleted([...removed.tasks]);
      }
    } catch (error) {
      if (isCurrent()) throw error;
    }
  }
  function selectContainer(id: string) {
    listRequests.current.invalidate();
    selectedContainer.current = id;
    setTasks([]);
    setDeleted([]);
    setSections([]);
    setEditing(null);
    setShowSettings(false);
    setContainerId(id);
  }
  async function refreshContainers() {
    const response = await containerRpc.list({});
    if (!response.ok) throw new Error(response.error?.message ?? "Could not load lists.");
    const removed = await containerRpc.listDeleted({});
    if (!removed.ok) throw new Error(removed.error?.message ?? "Could not load deleted lists.");
    setContainers([...response.containers]);
    setDeletedContainers([...removed.containers]);
    await refreshSpaces();
  }
  /** Shared spaces this computer holds and the lists in each. Failing here (no host, not signed in) leaves Personal as it is. */
  async function refreshSpaces() {
    try {
      const response = await spaceApi.list({});
      if (!response.ok) return;
      const shared = response.spaces.filter((space) => space.kind === "Shared");
      const lists = new Map<string, ContainerResponse[]>();
      for (const space of shared) {
        const result = await containerRpc.listForSpace({ spaceId: space.spaceId });
        if (result.ok) lists.set(space.spaceId, [...result.containers.filter((c) => c.kind !== "Inbox")]);
      }
      setSpaces([...response.spaces]);
      setSpaceLists(lists);
    } catch {
      // Sharing is optional: keep what is shown.
    }
  }
  /** Tags, deleted tags and sidebar counts; counts use the same query as each view (PLAN §10). */
  async function refreshMeta() {
    const [list, removed, counts, views, viewTotals] = await Promise.all([
      tagApi.list({}),
      tagApi.listDeleted({}),
      queryApi.counts({ category: focusRef.current }),
      viewApi.list({ includeDeleted: false }).catch(() => null),
      viewApi.counts({ category: focusRef.current }).catch(() => null),
    ]);
    if (views?.ok) {
      setSavedViews([...views.views]);
      setViewIconNames([...views.icons]);
    }
    if (viewTotals?.ok) setSavedViewCounts(new Map(viewTotals.counts.map((entry) => [entry.viewId, entry.count])));
    if (!list.ok) throw new Error(list.error?.message ?? "Could not load tags.");
    setTags([...list.tags]);
    if (removed.ok) setDeletedTags([...removed.tags]);
    if (counts.ok) {
      setViewCounts(new Map(counts.views.map((entry) => [entry.view, entry.count])));
      setTagCounts(new Map(counts.tags.map((entry) => [entry.tagId, entry.count])));
      setContainerCounts(new Map((counts.containers ?? []).map((entry) => [entry.containerId, entry.count])));
    }
  }
  /** After any committed change: reload the open query view, the sidebar counts and the undo offer. */
  function changed() {
    setRevision((current) => current + 1);
    void refreshMeta().catch((e: unknown) => setError(String(e)));
    void undoApi
      .list({ limit: 1 })
      .then((result) => {
        if (result.ok) setLastUndo(result.entries[0] ?? null);
      })
      .catch(() => setLastUndo(null));
  }
  // A new local date (midnight, resume after sleep, zone change) reloads views and counts without a restart.
  const shownDate = React.useRef<string | null>(null);
  React.useEffect(() => {
    if (!dayClock) return;
    if (shownDate.current !== null && shownDate.current !== dayClock.today) changed();
    shownDate.current = dayClock.today;
  }, [dayClock?.today]);
  /** Adds the open task to today's My Day; its planned and due dates stay as they are. */
  async function addToMyDay(task: TaskResponse) {
    if (busy || !dayClock) return;
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      const result = await myDayApi.add({ operationId: operationId(), date: dayClock.today, taskId: task.id });
      if (!result.ok) throw new Error(result.error?.message ?? "Could not add the task to My Day.");
      setNotice(result.changed === 0 ? `“${task.title}” is already on My Day.` : `Added “${task.title}” to My Day.`);
      changed();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not add the task to My Day.");
    } finally {
      setBusy(false);
    }
  }
  /** Operation-level undo of the newest change; on a conflict nothing changes and the reason is shown. */
  async function undoLatest() {
    if (busy) return;
    setBusy(true);
    setError(null);
    setNotice(null);
    try {
      const latest = (await undoApi.list({ limit: 1 })).entries[0];
      if (!latest) {
        setNotice("There is nothing to undo.");
        return;
      }
      const result = await undoApi.undo({ operationId: operationId(), targetOperationId: latest.operationId });
      if (!result.ok) {
        const successor = result.error?.fields.find((field) => field.fieldPath === "recurrenceSuccessorId");
        if (successor) {
          setRecurrenceConflict({ taskId: successor.message, message: result.error?.message ?? "Review the successor before undoing." });
          return;
        }
        throw new Error(result.error?.message ?? "Could not undo that change.");
      }
      setNotice(`Undid ${result.label}.`);
      await Promise.all([refresh(), refreshContainers()]);
      if (editing) {
        const current = await taskRpc.get({ taskId: editing.id });
        setEditing(current.ok && current.task ? current.task : null);
      }
      setSubtaskRevision((value) => value + 1);
      changed();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not undo that change.");
    } finally {
      setBusy(false);
    }
  }
  const undoRef = React.useRef(undoLatest);
  undoRef.current = undoLatest;
  React.useEffect(() => {
    function key(event: KeyboardEvent) {
      if (
        (event.ctrlKey || event.metaKey) &&
        !event.shiftKey &&
        !event.altKey &&
        event.key.toLowerCase() === "z" &&
        !isTextEditing(event.target)
      ) {
        event.preventDefault();
        void undoRef.current();
      }
      // The Personal-pad shortcut (PLAN §2 capture surface): a new note from anywhere in the app.
      if ((event.ctrlKey || event.metaKey) && event.shiftKey && !event.altKey && event.key.toLowerCase() === "p") {
        event.preventDefault();
        openPadRef.current({ itemId: null });
      }
      // Work/Personal focus from anywhere: Ctrl+1 all, Ctrl+2 work, Ctrl+3 personal.
      if ((event.ctrlKey || event.metaKey) && !event.shiftKey && !event.altKey && ["1", "2", "3"].includes(event.key)) {
        event.preventDefault();
        setFocusRef.current(event.key === "2" ? "Work" : event.key === "3" ? "Personal" : null);
      }
      // Command palette; inside a text field Ctrl+K stays the editor's link shortcut.
      if (
        (event.ctrlKey || event.metaKey) &&
        !event.shiftKey &&
        !event.altKey &&
        event.key.toLowerCase() === "k" &&
        !isTextEditing(event.target)
      ) {
        event.preventDefault();
        setPaletteOpenRef.current(true);
      }
      // Hide or show the side panel; inside a text field Ctrl+B stays the editor's bold shortcut.
      if (
        (event.ctrlKey || event.metaKey) &&
        !event.shiftKey &&
        !event.altKey &&
        event.key.toLowerCase() === "b" &&
        !isTextEditing(event.target)
      ) {
        event.preventDefault();
        toggleSidebarRef.current();
      }
      // Help from anywhere.
      if (event.key === "F1" && !event.ctrlKey && !event.metaKey && !event.altKey && !event.shiftKey) {
        event.preventDefault();
        openHelpRef.current();
      }
      // Quick add from anywhere in the app (PLAN §13 Ctrl+N).
      if ((event.ctrlKey || event.metaKey) && !event.shiftKey && !event.altKey && event.key.toLowerCase() === "n") {
        event.preventDefault();
        focusQuickAddRef.current();
      }
    }
    window.addEventListener("keydown", key);
    return () => window.removeEventListener("keydown", key);
  }, []);
  /** Shows the pad: a note (optionally at a backlink's anchor) or a new note. */
  function openPad(request: Omit<PadFocus, "key">) {
    setShowTagSettings(false);
    setView("pad");
    setPadFocus((current) => ({ ...request, key: (current?.key ?? 0) + 1 }));
  }
  const openPadRef = React.useRef(openPad);
  openPadRef.current = openPad;
  /**
   * Shows a page (optionally at a Make task anchor) or the page a `[[Name]]` link names in Pages,
   * or a day's page in the separate Daily page view. With no request, Pages keeps its open page.
   */
  function openPages(request: PageRequest | null) {
    navigatePage(request ?? lastOpenPage());
  }

  function navigatePage(request: PageRequest | null) {
    setShowTagSettings(false);
    if (request?.kind === "daily") {
      setView("daily");
      setDailyFocus((current) => ({ ...request, key: (current?.key ?? 0) + 1 }));
      return;
    }
    setView("pages");
    if (request) setPageFocus((current) => ({ ...request, key: (current?.key ?? 0) + 1 }));
    else setPageFocus(null);
  }
  const openPagesRef = React.useRef(openPages);
  openPagesRef.current = openPages;
  const dailyPageDates = React.useCallback(
    async (from: string, to: string) => {
      const result = await pageApi.listDaily({ from, to });
      return result.ok ? result.pages.map((page) => page.dailyDate!).filter(Boolean) : [];
    },
    [pageApi],
  );
  function focusQuickAdd() {
    setShowTagSettings(false);
    if (view !== "tasks") {
      setEditing(null);
      setView("tasks");
    }
    setTimeout(() => quickAddInput.current?.focus(), 0);
  }
  const focusQuickAddRef = React.useRef(focusQuickAdd);
  focusQuickAddRef.current = focusQuickAdd;
  const openHelpRef = React.useRef(() => {});
  openHelpRef.current = () => {
    setEditing(null);
    setShowTagSettings(false);
    setView("help");
  };
  /** Saves confirmed quick-add drafts as one operation; the list and counts reload after commit. */
  /**
   * The category a captured task takes: an explicit choice wins, then the destination list's
   * default (applied by the server), then the current focus; otherwise the server's Personal.
   */
  function withCategory(draft: CaptureDraftDto): CaptureDraftDto {
    if (draft.category) return draft;
    const destination =
      containers.find((c) => c.id === (draft.containerId ?? containerId)) ??
      (draft.containerId ? undefined : containers.find((c) => c.kind === "Inbox"));
    return destination?.defaultCategory || !focus ? draft : { ...draft, category: focus };
  }
  async function saveCaptured(captured: CaptureDraftDto[], operation: string): Promise<string | null> {
    const result = await captureApi.create({ operationId: operation, drafts: captured.map(withCategory) });
    if (!result.ok)
      return result.error?.fields.map((field) => field.message).join("; ") || result.error?.message || "The tasks could not be saved.";
    setNotice(result.tasks.length === 1 ? null : `Added ${result.tasks.length} tasks.`);
    await refresh();
    changed();
    return null;
  }
  // Leaving the pad saves its notes at once; a failure keeps the text and says where it is.
  const previousView = React.useRef(view);
  React.useEffect(() => {
    if (previousView.current === "pad" && view !== "pad") {
      void drafts.flushAll().then((ok) => {
        if (!ok) setError("A pad note could not be saved. Its text is kept: open the Personal pad to retry or copy it.");
      });
    }
    if ((previousView.current === "pages" || previousView.current === "daily") && view !== previousView.current) {
      void pageDrafts.flushAll().then((ok) => {
        if (!ok) setError("A page could not be saved. Its text is kept: open Pages to retry or copy it.");
      });
    }
    previousView.current = view;
  }, [view]);
  // Closing or hiding the window saves unsaved pad text now instead of after the idle delay.
  React.useEffect(() => {
    function hidden() {
      if (document.visibilityState === "hidden") {
        if (drafts.dirty) void drafts.flushAll();
        if (pageDrafts.dirty) void pageDrafts.flushAll();
      }
    }
    function closing(event: BeforeUnloadEvent) {
      if (!drafts.dirty && !pageDrafts.dirty) return;
      void drafts.flushAll();
      void pageDrafts.flushAll();
      event.preventDefault();
      event.returnValue = "";
    }
    document.addEventListener("visibilitychange", hidden);
    window.addEventListener("beforeunload", closing);
    return () => {
      document.removeEventListener("visibilitychange", hidden);
      window.removeEventListener("beforeunload", closing);
    };
  }, [drafts, pageDrafts]);
  // Search also covers typed pad text (PLAN §9).
  React.useEffect(() => {
    let current = true;
    setPadMatches([]);
    if (view === "query" && query.view === "Search" && query.text?.trim()) {
      void padApi
        .search({ text: query.text, limit: 20 })
        .then((result) => {
          if (current && result.ok) setPadMatches([...result.items]);
        })
        .catch(() => {
          if (current) setPadMatches([]);
        });
    }
    return () => {
      current = false;
    };
  }, [view, query.view, query.text, revision, padApi]);
  // Search covers page titles and text; a tag view lists the pages tagged in their front matter.
  React.useEffect(() => {
    let current = true;
    setPageMatches([]);
    setTagPages([]);
    if (view === "query" && query.view === "Search" && query.text?.trim()) {
      void pageApi
        .search({ text: query.text, limit: 20 })
        .then((result) => {
          if (current && result.ok) setPageMatches([...result.pages]);
        })
        .catch(() => {
          if (current) setPageMatches([]);
        });
    }
    if (view === "query" && query.view === "Tag" && query.tagId) {
      void pageApi
        .byTag({ tagId: query.tagId })
        .then((result) => {
          if (current && result.ok) setTagPages([...result.pages]);
        })
        .catch(() => {
          if (current) setTagPages([]);
        });
    }
    return () => {
      current = false;
    };
  }, [view, query.view, query.text, query.tagId, revision, pageApi]);
  async function openTaskById(taskId: string) {
    try {
      const result = await taskRpc.get({ taskId });
      if (result.ok && result.task) {
        setViewingTask(false);
        setEditing(result.task);
      } else setError(result.error?.message ?? "Could not open the task.");
    } catch (e) {
      setError(String(e));
    }
  }

  /** What the desktop shell asked for: a global shortcut, the tray, another launch or a notification button (PLAN §13). */
  function applyActivations(items: readonly ShellActivationDto[]) {
    for (const item of items) {
      if (item.kind === "Capture") focusQuickAdd();
      else if (item.kind === "Pad") openPad({ itemId: null });
      else if (item.kind === "OpenTask" && item.taskId) {
        setShowTagSettings(false);
        void openTaskById(item.taskId);
      }
      if (item.message) setWarning(item.message);
      if (item.kind === "Notice") changed();
    }
  }
  const activationsRef = React.useRef(applyActivations);
  activationsRef.current = applyActivations;
  // The shell queues activations; take them when shown, when focused and once a second.
  // Outside the desktop host (no shell service) taking fails and polling stops.
  React.useEffect(() => {
    let stopped = false;
    let taking = false;
    async function take() {
      if (stopped || taking) return;
      taking = true;
      try {
        const result = await shellApi.take({});
        if (!stopped && result.ok && result.activations.length > 0) activationsRef.current(result.activations);
      } catch {
        stop();
      } finally {
        taking = false;
      }
    }
    const timer = window.setInterval(() => void take(), 1000);
    const wake = () => void take();
    function stop() {
      stopped = true;
      window.clearInterval(timer);
      window.removeEventListener("focus", wake);
      document.removeEventListener("visibilitychange", wake);
    }
    window.addEventListener("focus", wake);
    document.addEventListener("visibilitychange", wake);
    void take();
    return stop;
  }, [shellApi]);

  // Window focus refreshes calendars that are due (Google every 5 minutes, feeds every 15); the host skips the rest.
  const changedRef = React.useRef(changed);
  changedRef.current = changed;
  // Changes the host makes on its own (reminder engine, calendar and GitHub passes, undo of another window) arrive as activity
  // (PLAN2 §6.4); the open view, the lists and the counts reload from them without a focus change. This window's own edits already
  // call changed(), so entries it wrote itself (Source "user") are skipped. A lost position (reset) reloads everything.
  const reloadFromActivityRef = React.useRef(() => {});
  reloadFromActivityRef.current = () => {
    changed();
    void refresh().catch((e: unknown) => setError(String(e)));
    void refreshContainers().catch((e: unknown) => setError(String(e)));
  };
  useActivity("*", (entries, reason) => {
    if (reason === "focus") return;
    if (reason === "entries" && entries.every((entry) => entry.source === "user")) return;
    reloadFromActivityRef.current();
  });
  React.useEffect(() => {
    let running = false;
    async function refreshDue() {
      if (running || document.visibilityState === "hidden") return;
      running = true;
      try {
        const result = await trackSync("calendar", calendarsRpc.refresh({ sourceId: null, onlyDue: true }));
        if (result.ok && result.results.some((item) => item.changed)) changedRef.current();
      } catch {
        /* outside the desktop host, or offline: the host's own timer keeps trying */
      } finally {
        running = false;
      }
    }
    window.addEventListener("focus", refreshDue);
    return () => window.removeEventListener("focus", refreshDue);
  }, []);

  async function openLinkedTask(taskId: string) {
    const result = await taskRpc.get({ taskId });
    if (result.ok && result.task) setEditing(result.task);
    else setError(result.error?.message ?? "That task is not available.");
  }
  const links: MarkdownLinks = React.useMemo(
    () => ({
      resolve: async (taskIds: string[]) => {
        const result = await markdownApi.resolveLinks({ taskIds });
        return result.ok ? [...result.targets] : [];
      },
      onOpenTask: (taskId: string) => void openLinkedTask(taskId),
      onOpenExternal: (url: string) =>
        void markdownApi.openExternal({ url }).then((result) => {
          if (!result.ok) setError(result.error?.message ?? "Could not open that link.");
        }),
      resolvePads: async (itemIds: string[]) => {
        const result = await padApi.resolveLinks({ itemIds });
        return result.ok ? [...result.targets] : [];
      },
      onOpenPad: (itemId: string) => openPadRef.current({ itemId }),
      resolvePages: async (pageIds: string[]) => {
        const result = await pageApi.resolveLinks({ pageIds });
        return result.ok ? [...result.targets] : [];
      },
      onOpenPage: (pageId: string) => openPagesRef.current({ kind: "page", pageId }),
      resolvePageNames: async (names: string[]) => {
        const result = await pageApi.resolveNames({ names });
        return result.ok ? [...result.targets] : [];
      },
      onOpenPageName: (name: string) => openPagesRef.current({ kind: "name", name }),
      lists: new Map(containers.map((c) => [c.id.toLowerCase(), { name: c.kind === "Inbox" ? "Inbox" : c.name, deleted: false }])),
      onOpenList: (containerId: string) => openContainerRef.current(containerId),
    }),
    [markdownApi, padApi, pageApi, containers],
  );
  const searchLinks = React.useCallback(
    async (text: string): Promise<LinkCandidate[]> => {
      if (!text.trim()) return [];
      const [result, notes, pages] = await Promise.all([
        queryApi.run({
          view: "Search",
          text,
          containerId: null,
          tagId: null,
          statuses: null,
          priorities: null,
          plannedFrom: null,
          plannedTo: null,
          dueFrom: null,
          dueTo: null,
          completedFrom: null,
          completedTo: null,
          includeCompleted: true,
          includeArchived: false,
          upcomingDays: null,
          limit: 8,
          cursor: null,
          day: null,
          category: null,
        }),
        padApi.search({ text, limit: 4 }).catch(() => null),
        pageApi.search({ text, limit: 5 }).catch(() => null),
      ]);
      const tasks: LinkCandidate[] = result.ok ? result.rows.map((row) => ({ id: row.task.id, title: row.task.title })) : [];
      const pads: LinkCandidate[] = notes?.ok
        ? notes.items.map((item) => ({ id: item.id, title: padExcerpt(item.markdown, item.kind), kind: "pad" as const }))
        : [];
      const pageRows: LinkCandidate[] = pages?.ok
        ? pages.pages.map((page) => ({ id: page.id, title: page.title, kind: "page" as const, icon: page.icon }))
        : [];
      const key = text.trim().toLowerCase();
      const listRows: LinkCandidate[] = containers
        .filter((c) => c.kind !== "Inbox" && c.name.toLowerCase().includes(key))
        .slice(0, 3)
        .map((c) => ({ id: c.id, title: c.name, kind: "list" as const, detail: c.kind === "Project" ? "project" : undefined }));
      const exact =
        !!pages?.ok &&
        pages.pages.some((page) => page.title.toLowerCase() === key || page.aliases.some((alias) => alias.toLowerCase() === key));
      const create: LinkCandidate[] = exact ? [] : [{ id: `new:${text.trim()}`, title: text.trim(), kind: "newPage" }];
      return [...pageRows, ...tasks.slice(0, 5), ...listRows, ...pads, ...create];
    },
    [queryApi, padApi, pageApi, containers],
  );
  React.useEffect(() => {
    void refreshContainers().catch((e: unknown) => setError(String(e)));
  }, []);
  React.useEffect(() => {
    void refreshMeta().catch((e: unknown) => setError(String(e)));
  }, [focus]);
  React.useEffect(() => {
    void refresh().catch((e: unknown) => setError(String(e)));
  }, [containerId]);
  React.useEffect(() => {
    let active = true;
    if (!containerId) {
      setSections([]);
      return;
    }
    void containerRpc
      .sections({ containerId })
      .then((result) => {
        if (active && result.ok) setSections([...result.sections]);
        else if (active) setError(result.error?.message ?? "Could not load sections.");
      })
      .catch((e: unknown) => {
        if (active) setError(String(e));
      });
    return () => {
      active = false;
    };
  }, [containerId]);
  async function refreshSubtasks(taskId: string) {
    const response = await subtaskRpc.list({ taskId });
    if (!response.ok) throw new Error(response.error?.message ?? "Could not load subtasks.");
    return [...response.subtasks];
  }

  async function run(action: () => Promise<TaskOperationResponse>, after?: (task: TaskResponse) => void) {
    if (busy) return;
    setBusy(true);
    setError(null);
    setWarning(null);
    try {
      const result = await action();
      if (!result.ok || !result.task)
        throw new Error(result.error?.fields.map((f) => f.message).join("; ") || result.error?.message || "The change could not be saved.");
      setWarning(result.warning);
      after?.(result.task);
      await refresh();
      changed();
    } catch (e) {
      setError(e instanceof Error ? e.message : "The change could not be saved.");
    } finally {
      setBusy(false);
    }
  }
  const operationId = () => crypto.randomUUID();
  async function requestTaskDeletion(task: TaskResponse) {
    try {
      const result = await recurrenceApi.get({ taskId: task.id });
      if (!result.ok) throw new Error(result.error?.message ?? "Could not inspect recurrence.");
      if (result.rule && !result.ended && result.occurrences.some((item) => item.taskId === task.id && item.state === "Active")) {
        setRecurrenceDelete(task);
        return;
      }
      await run(
        () => taskRpc.delete({ operationId: operationId(), taskId: task.id, expectedVersion: task.version }),
        () => {
          if (editing?.id === task.id) setEditing(null);
        },
      );
    } catch (error) {
      setError(error instanceof Error ? error.message : String(error));
    }
  }
  async function runContainer(action: () => Promise<{ ok: boolean; error: { message: string } | null }>, failure: string) {
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      const result = await action();
      if (!result.ok) throw new Error(result.error?.message ?? failure);
      await refreshContainers();
      changed();
    } catch (e) {
      setError(e instanceof Error ? e.message : failure);
    } finally {
      setBusy(false);
    }
  }
  const openContainerRef = React.useRef((id: string) => openContainer(id));
  openContainerRef.current = (id: string) => openContainer(id);
  function openContainer(id: string) {
    if (view === "query") setEditing(null);
    setView("tasks");
    if (id !== containerId) selectContainer(id);
  }
  function openSpace(id: string) {
    setEditing(null);
    setShowTagSettings(false);
    if (view !== "space" || spaceId !== id) setSpaceTab("overview");
    setSpaceId(id);
    setView("space");
  }
  function openQuery(next: QueryState) {
    setEditing(null);
    setShowTagSettings(false);
    setQuery(next);
    setView("query");
  }
  function search(event: React.FormEvent) {
    event.preventDefault();
    if (searchText.trim()) openQuery({ view: "Search", text: searchText.trim() });
  }
  async function createTag(path: string) {
    if (busy) return false;
    setBusy(true);
    setError(null);
    try {
      const result = await tagApi.create({ operationId: operationId(), path, parentId: null, color: null });
      if (!result.ok)
        throw new Error(result.error?.fields.map((f) => f.message).join("; ") || result.error?.message || "Could not create the tag.");
      await refreshMeta();
      return true;
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not create the tag.");
      return false;
    } finally {
      setBusy(false);
    }
  }
  /** Drag-to-tag (PLAN §6): adds the tag without moving the task. */
  async function tagTask(taskId: string, tag: TagResponse) {
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      const result = await tagApi.link({ operationId: operationId(), targetKind: "Task", targetId: taskId, tagId: tag.id, path: null });
      if (!result.ok) throw new Error(result.error?.message ?? "Could not tag the task.");
      changed();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not tag the task.");
    } finally {
      setBusy(false);
    }
  }
  async function restoreTag(tag: TagResponse) {
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      const result = await tagApi.restore({ operationId: operationId(), tagId: tag.id, expectedVersion: tag.version });
      if (!result.ok) throw new Error(result.error?.message ?? "Could not restore the tag.");
      changed();
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not restore the tag.");
    } finally {
      setBusy(false);
    }
  }
  function createContainer(event: React.FormEvent) {
    event.preventDefault();
    void (async () => {
      setBusy(true);
      setError(null);
      try {
        const result = await containerRpc.create({ operationId: operationId(), name: containerName, kind: containerKind });
        if (!result.ok || !result.container) throw new Error(result.error?.message ?? "Could not create list.");
        await refreshContainers();
        setView("tasks");
        selectContainer(result.container.id);
        setContainerName("");
        setAddingContainer(false);
      } catch (err) {
        setError(String(err));
      } finally {
        setBusy(false);
      }
    })();
  }
  function setTaskCategoryOrPriority(task: TaskResponse, field: "category" | "priority", value: string) {
    if (task[field] === value) return;
    void run(
      () =>
        taskRpc.edit({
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
          priority: task.priority,
          estimateMinutes: task.estimateMinutes,
          category: task.category,
          [field]: value,
        }),
      (saved) =>
        setEditing((current) => (current?.id === saved.id ? { ...current, [field]: saved[field], version: saved.version } : current)),
    );
  }
  function setTaskCategory(task: TaskResponse, category: Category) {
    setTaskCategoryOrPriority(task, "category", category);
  }
  function setTaskPriority(task: TaskResponse, priority: string) {
    setTaskCategoryOrPriority(task, "priority", priority);
  }
  function setTaskStatus(task: TaskResponse, status: string) {
    void run(
      async () => {
        const open = status === "Done" && (await refreshSubtasks(task.id)).some((subtask) => !isFinished(subtask.status));
        const choice = open
          ? window.confirm("Complete open subtasks too? Choose Cancel to keep them open.")
            ? "CompleteAll"
            : "KeepOpen"
          : null;
        return taskRpc.setStatus({
          operationId: operationId(),
          taskId: task.id,
          expectedVersion: task.version,
          status,
          subtaskChoice: choice,
        });
      },
      (saved) => {
        setEditing((current) => (current?.id === saved.id ? { ...current, status: saved.status, version: saved.version } : current));
        if (editing?.id === saved.id) setSubtaskRevision((value) => value + 1);
      },
    );
  }
  const sharedListSpace = new Map<string, string>();
  for (const [id, lists] of spaceLists) for (const list of lists) sharedListSpace.set(list.id, id);
  const selected = containers.find((c) => c.id === containerId) ?? [...spaceLists.values()].flat().find((c) => c.id === containerId);
  const selectedAccess = accessIn(spaces, sharedListSpace.get(containerId));
  const currentSpace = spaces.find((space) => space.spaceId === spaceId);
  const listName = selected?.name ?? "Inbox";
  const userContainers = containers.filter((c) => c.kind !== "Inbox");
  const navItem =
    "h-8 min-w-0 flex-1 justify-start gap-2.5 px-2 font-normal text-sidebar-foreground hover:bg-sidebar-accent disabled:opacity-100 [&_svg]:text-muted-foreground aria-[current=page]:bg-brand-soft aria-[current=page]:font-semibold aria-[current=page]:text-primary aria-[current=page]:[&_svg]:text-primary";
  const navDefs: { id: string; section: NavSection; node: React.ReactNode }[] = [
    {
      id: "myday",
      section: "main",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={cn(navItem, "aria-[current=page]:text-sidebar-foreground aria-[current=page]:[&_svg]:text-sidebar-foreground")}
          aria-current={view === "myday" ? "page" : undefined}
          title="My Day · Tasks you chose for the day"
          onClick={() => {
            setEditing(null);
            setShowTagSettings(false);
            setView("myday");
          }}
        >
          <Sun />
          My Day
          {(viewCounts.get("MyDay") ?? 0) > 0 && (
            <span className="ml-auto text-xs text-muted-foreground tabular-nums">{viewCounts.get("MyDay")}</span>
          )}
        </Button>
      ),
    },
    {
      id: "myweek",
      section: "main",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "myweek" ? "page" : undefined}
          onClick={() => {
            setEditing(null);
            setShowTagSettings(false);
            setView("myweek");
          }}
        >
          <CalendarDays />
          My Week
        </Button>
      ),
    },
    {
      id: "calendar",
      section: "main",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "calendar" ? "page" : undefined}
          onClick={() => {
            setEditing(null);
            setShowTagSettings(false);
            setView("calendar");
          }}
        >
          <CalendarRange />
          Calendar
        </Button>
      ),
    },
    {
      id: "inbox",
      section: "main",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "tasks" && !containerId ? "page" : undefined}
          onClick={() => openContainer("")}
        >
          <Inbox />
          Inbox
          {(containerCounts.get(containers.find((c) => c.kind === "Inbox")?.id ?? "") ?? 0) > 0 && (
            <span className="ml-auto text-xs text-muted-foreground tabular-nums">
              {containerCounts.get(containers.find((c) => c.kind === "Inbox")!.id)}
            </span>
          )}
        </Button>
      ),
    },
    {
      id: "collaboration",
      section: "main",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "collaboration" ? "page" : undefined}
          onClick={() => {
            setEditing(null);
            setShowTagSettings(false);
            setView("collaboration");
          }}
        >
          <Inbox /> Collaboration inbox
        </Button>
      ),
    },
    ...builtInViews.map((item) => ({
      id: `view:${item.view}`,
      section: "views" as NavSection,
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "query" && query.view === item.view ? "page" : undefined}
          title={item.hint}
          onClick={() => openQuery({ view: item.view })}
        >
          {viewIcons[item.view]}
          <span className="truncate">{item.view === "Today" ? "Today · Due or planned" : item.title}</span>
          {(viewCounts.get(item.view) ?? 0) > 0 && (
            <span className="ml-auto text-xs text-muted-foreground tabular-nums">{viewCounts.get(item.view)}</span>
          )}
        </Button>
      ),
    })),
    ...savedViews
      .filter((item) => item.pinned)
      .map((item) => ({
        id: `saved:${item.id}`,
        section: "views" as NavSection,
        node: (
          <Button
            type="button"
            variant="ghost"
            className={navItem}
            aria-current={view === "query" && query.view === "Custom" && query.viewId === item.id ? "page" : undefined}
            onClick={() => openSavedView(item)}
          >
            <ViewIcon name={item.icon} color={item.color} />
            <span className="truncate">{item.name}</span>
            {(savedViewCounts.get(item.id) ?? 0) > 0 && (
              <span className="ml-auto text-xs text-muted-foreground tabular-nums">{savedViewCounts.get(item.id)}</span>
            )}
          </Button>
        ),
      })),
    {
      id: "pad",
      section: "notes",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "pad" ? "page" : undefined}
          title="Personal pad (Ctrl+Shift+P for a new note)"
          onClick={() => {
            setShowTagSettings(false);
            setView("pad");
          }}
        >
          <StickyNote />
          Personal pad
        </Button>
      ),
    },
    {
      id: "pages",
      section: "notes",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "pages" ? "page" : undefined}
          onClick={() => {
            setEditing(null);
            openPages(null);
          }}
        >
          <FileText />
          Pages
        </Button>
      ),
    },
    {
      id: "daily",
      section: "notes",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "daily" ? "page" : undefined}
          title="Open today's daily page"
          onClick={() => {
            setEditing(null);
            openPages({ kind: "daily", date: dayClock?.today ?? localToday() });
          }}
        >
          <NotebookPen />
          Daily page
        </Button>
      ),
    },
    {
      id: "summaries",
      section: "notes",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "summaries" ? "page" : undefined}
          onClick={() => {
            setShowTagSettings(false);
            setView("summaries");
          }}
        >
          <BookOpen />
          Summaries
        </Button>
      ),
    },
    {
      id: "feeds",
      section: "notes",
      node: (
        <Button
          type="button"
          variant="ghost"
          className={navItem}
          aria-current={view === "feeds" ? "page" : undefined}
          onClick={() => {
            setShowTagSettings(false);
            setView("feeds");
          }}
        >
          <Rss />
          Feeds
        </Button>
      ),
    },
  ];
  const navLayout = resolveNavLayout(
    navDefs.map(({ id, section }) => ({ id, section })),
    savedNavLayout,
  );
  function placeNavItem(id: string, section: NavSection, index: number) {
    const next = moveNavItem(navLayout, id, section, index);
    setSavedNavLayout(next);
    saveNavLayout(next);
  }
  /** Keyboard move: one step within the section, crossing into the neighbouring section at an edge. */
  function stepNavItem(id: string, section: NavSection, offset: number) {
    const order = navLayout[section];
    const target = order.indexOf(id) + offset;
    if (target >= 0 && target < order.length) return placeNavItem(id, section, target);
    const neighbour = navSections[navSections.indexOf(section) + offset];
    if (neighbour) placeNavItem(id, neighbour, offset < 0 ? navLayout[neighbour].length : 0);
  }
  function navDrop(section: NavSection, targetId: string | null) {
    return drag.anyTarget(targetId, "nav", (sourceId, after) => {
      const rest = navLayout[section].filter((item) => item !== sourceId);
      const at = targetId === null ? rest.length : rest.indexOf(targetId) + (after ? 1 : 0);
      placeNavItem(sourceId, section, at);
    });
  }
  function toggleNavHidden(id: string) {
    const next = hiddenNav.includes(id) ? hiddenNav.filter((item) => item !== id) : [...hiddenNav, id];
    setHiddenNav(next);
    saveHiddenNav(next);
  }
  const hiddenNavCount = navDefs.filter((def) => hiddenNav.includes(def.id)).length;
  function navRows(section: NavSection) {
    return navLayout[section]
      .filter((id) => showHiddenNav || !hiddenNav.includes(id))
      .map((id) => {
        const def = navDefs.find((item) => item.id === id)!;
        const hidden = hiddenNav.includes(id);
        return (
          <div key={id} className={`group/row flex items-center rounded-md ${hidden ? "opacity-50" : ""}`} {...navDrop(section, id)}>
            {drag.handle(
              id,
              "nav",
              false,
              "w-0 overflow-hidden p-0 group-focus-within/row:w-auto group-focus-within/row:px-0.5 group-hover/row:w-auto group-hover/row:px-0.5",
              { label: "Move menu item (arrow keys)", onMove: (offset) => stepNavItem(id, section, offset) },
            )}
            {def.node}
            <button
              type="button"
              className="w-0 shrink-0 overflow-hidden rounded p-0 text-muted-foreground hover:text-sidebar-foreground group-focus-within/row:w-auto group-focus-within/row:px-0.5 group-hover/row:w-auto group-hover/row:px-0.5 [&_svg]:size-3.5"
              aria-label={hidden ? "Show this menu item" : "Hide this menu item"}
              title={hidden ? "Show this menu item" : "Hide this menu item"}
              onClick={() => toggleNavHidden(id)}
            >
              {hidden ? <Eye /> : <EyeOff />}
            </button>
          </div>
        );
      });
  }
  const showDetail = editing !== null && view !== "templates";
  const activeTag = view === "query" && query.view === "Tag" ? (tags.find((tag) => tag.id === query.tagId) ?? null) : null;
  const shownTags = sidebarEntries(tags, tagCounts, activeTag?.id ?? null);
  /** Everything the command palette can jump to or run, built from the current lists, tags and focus. */
  const [paletteTreePages, setPaletteTreePages] = React.useState<PageSummaryResponse[]>([]);
  React.useEffect(() => {
    if (!paletteOpen) return;
    let current = true;
    void pageApi
      .list({})
      .then((result) => {
        if (current && result.ok) setPaletteTreePages([...result.pages]);
      })
      .catch(() => undefined);
    return () => {
      current = false;
    };
  }, [paletteOpen, pageApi]);
  function paletteCommands(): PaletteCommand[] {
    const go = (next: View) => () => {
      setEditing(null);
      setShowTagSettings(false);
      setView(next);
    };
    return [
      { id: "view:myday", group: "Go to", label: "My Day", icon: <Sun />, run: go("myday"), keywords: "today plan" },
      { id: "view:myweek", group: "Go to", label: "My Week", icon: <CalendarDays />, run: go("myweek"), keywords: "plan week" },
      {
        id: "view:calendar",
        group: "Go to",
        label: "Calendar",
        icon: <CalendarRange />,
        run: go("calendar"),
        keywords: "schedule month agenda planner",
      },
      { id: "view:inbox", group: "Go to", label: "Inbox", icon: <Inbox />, run: () => openContainer("") },
      ...builtInViews.map((item) => ({
        id: `query:${item.view}`,
        group: "Go to",
        label: item.title,
        icon: viewIcons[item.view],
        run: () => openQuery({ view: item.view }),
      })),
      {
        id: "view:pages",
        group: "Go to",
        label: "Pages",
        icon: <FileText />,
        run: () => openPages(null),
        keywords: "notes writing wiki documents",
      },
      {
        id: "view:today-page",
        group: "Go to",
        label: "Today's page",
        icon: <NotebookPen />,
        run: () => openPages({ kind: "daily", date: dayClock?.today ?? localToday() }),
        keywords: "daily journal diary day page",
      },
      ...paletteTreePages.map((page) => ({
        id: `page:${page.id}`,
        group: "Pages",
        label: page.title,
        icon: page.icon ? <span aria-hidden="true">{page.icon}</span> : <FileText />,
        run: () => openPages({ kind: "page", pageId: page.id }),
        keywords: page.aliases.join(" "),
      })),
      {
        id: "view:pad",
        group: "Go to",
        label: "Personal pad",
        icon: <StickyNote />,
        run: () => {
          setShowTagSettings(false);
          setView("pad");
        },
        keywords: "notes",
      },
      {
        id: "view:summaries",
        group: "Go to",
        label: "Summaries",
        icon: <BookOpen />,
        run: go("summaries"),
        keywords: "summary review evening morning plan journal",
      },
      {
        id: "view:feeds",
        group: "Go to",
        label: "Feeds",
        icon: <Rss />,
        run: go("feeds"),
        keywords: "rss atom news reader podcast opml",
      },
      {
        id: "view:notifications",
        group: "Go to",
        label: "Notifications",
        icon: <Bell />,
        run: go("notifications"),
        keywords: "alerts reminders",
      },
      { id: "view:templates", group: "Go to", label: "Templates", icon: <LayoutTemplate />, run: go("templates") },
      { id: "view:data", group: "Go to", label: "Data & backups", icon: <Database />, run: go("data"), keywords: "export import backup" },
      { id: "view:settings", group: "Go to", label: "Settings", icon: <Cog />, run: go("settings"), keywords: "preferences github" },
      {
        id: "view:help",
        group: "Go to",
        label: "Help",
        icon: <CircleHelp />,
        hint: "F1",
        run: go("help"),
        keywords: "guide how shortcuts keyboard tips",
      },
      ...containers
        .filter((c) => c.kind !== "Inbox")
        .map((c) => ({
          id: `list:${c.id}`,
          group: c.kind === "Project" ? "Projects" : "Lists",
          label: c.name,
          icon: c.kind === "Project" ? <FolderKanban /> : <ListTodo />,
          hint: c.archived ? "archived" : undefined,
          run: () => openContainer(c.id),
          keywords: c.kind,
        })),
      ...tags.map((tag) => ({
        id: `tag:${tag.id}`,
        group: "Tags",
        label: `#${tag.path}`,
        run: () => openQuery({ view: "Tag", tagId: tag.id }),
      })),
      {
        id: "do:new-task",
        group: "Actions",
        label: "New task",
        icon: <Plus />,
        hint: "Ctrl+N",
        run: () => focusQuickAdd(),
        keywords: "add create capture",
      },
      {
        id: "do:new-note",
        group: "Actions",
        label: "New pad note",
        icon: <StickyNote />,
        hint: "Ctrl+Shift+P",
        run: () => openPad({ itemId: null }),
        keywords: "add create",
      },
      { id: "do:undo", group: "Actions", label: "Undo the last change", icon: <Undo2 />, hint: "Ctrl+Z", run: () => void undoLatest() },
      { id: "do:focus-all", group: "Focus", label: "Show all tasks", hint: "Ctrl+1", run: () => setFocus(null), keywords: "focus all" },
      {
        id: "do:focus-work",
        group: "Focus",
        label: "Focus on work",
        hint: "Ctrl+2",
        run: () => setFocus("Work"),
        keywords: "focus work category",
      },
      {
        id: "do:focus-personal",
        group: "Focus",
        label: "Focus on personal",
        hint: "Ctrl+3",
        run: () => setFocus("Personal"),
        keywords: "focus personal home category",
      },
    ];
  }
  const paletteSearch = React.useCallback(
    async (text: string): Promise<PaletteTask[]> => {
      const result = await queryApi.run({
        view: "Search",
        text,
        containerId: null,
        tagId: null,
        statuses: null,
        priorities: null,
        plannedFrom: null,
        plannedTo: null,
        dueFrom: null,
        dueTo: null,
        completedFrom: null,
        completedTo: null,
        includeCompleted: true,
        includeArchived: false,
        upcomingDays: null,
        limit: 8,
        cursor: null,
        day: null,
        category: null,
      });
      return result.ok ? result.rows.map((row) => ({ id: row.task.id, title: row.task.title, detail: row.containerName })) : [];
    },
    [queryApi],
  );

  /** Opens the view editor for an existing view, or a new one (from the sidebar or from a search). */
  function editView(draft: { view: ViewDto | null; definitionJson?: string; name?: string }) {
    setEditing(null);
    setShowTagSettings(false);
    setViewDraft(draft);
    setView("viewedit");
  }
  function openSavedView(saved: ViewDto) {
    setDeletedView(null);
    setExported(null);
    openQuery({ view: "Custom", viewId: saved.id });
  }
  async function saveAsView() {
    try {
      const result = await queryApi.run({
        view: "Search",
        text: query.text ?? "",
        containerId: null,
        tagId: null,
        statuses: null,
        priorities: null,
        plannedFrom: null,
        plannedTo: null,
        dueFrom: null,
        dueTo: null,
        completedFrom: null,
        completedTo: null,
        includeCompleted: false,
        includeArchived: false,
        upcomingDays: null,
        limit: 1,
        cursor: null,
        day: null,
        category: focus,
      });
      if (!result.ok) throw new Error(result.error?.message ?? "Could not read the search.");
      const converted = await viewApi.fromSearch({
        search: {
          view: "Search",
          text: query.text ?? "",
          containerId: null,
          tagId: null,
          statuses: null,
          priorities: null,
          plannedFrom: null,
          plannedTo: null,
          dueFrom: null,
          dueTo: null,
          completedFrom: null,
          completedTo: null,
          includeCompleted: false,
          includeArchived: false,
          upcomingDays: null,
          limit: null,
          cursor: null,
          day: null,
          category: focus,
        },
      });
      if (!converted.ok || !converted.definitionJson) throw new Error(converted.error?.message ?? "Could not turn the search into a view.");
      editView({ view: null, definitionJson: converted.definitionJson, name: query.text ?? "" });
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  }
  async function viewAction(
    action: () => Promise<{ ok: boolean; error: { message: string } | null }>,
    failure: string,
    after?: () => void,
  ) {
    if (busy) return;
    setBusy(true);
    setError(null);
    try {
      const result = await action();
      if (!result.ok) throw new Error(result.error?.message ?? failure);
      after?.();
      await refreshMeta();
      setRevision((current) => current + 1);
    } catch (e) {
      setError(e instanceof Error ? e.message : failure);
    } finally {
      setBusy(false);
    }
  }
  async function shellOpenExports() {
    try {
      const result = await dataRpc.openFolder({ which: "exports", path: null });
      if (!result.ok) setError(result.error?.message ?? "The folder could not be opened.");
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    }
  }
  const openedView = query.view === "Custom" ? (savedViews.find((item) => item.id === query.viewId) ?? null) : null;
  /** Quick add inside a view: its top-level "all" conditions fill the fields they fix (PLAN2 §11.2). */
  async function saveCapturedInView(drafts: CaptureDraftDto[], operation: string): Promise<string | null> {
    const defaults = openedView ? await viewApi.contextDefaults({ viewId: openedView.id }).catch(() => null) : null;
    const filled = defaults?.ok
      ? drafts.map((draft) => ({
          ...draft,
          containerId: draft.containerId ?? defaults.containerId,
          category: draft.category ?? defaults.category,
          priority: draft.priority === "Normal" && defaults.priority ? defaults.priority : draft.priority,
          plannedDate: draft.plannedDate ?? defaults.plannedDate,
          dueDate: draft.dueDate ?? defaults.dueDate,
          tagIds: [...new Set([...draft.tagIds, ...defaults.tagIds])],
        }))
      : drafts;
    const result = await captureApi.create({ operationId: operation, drafts: filled.map(withCategory) });
    if (!result.ok)
      return result.error?.fields.map((field) => field.message).join("; ") || result.error?.message || "The tasks could not be saved.";
    if (defaults?.ok && defaults.status && defaults.status !== "NotStarted") {
      for (const created of result.tasks) {
        const moved = await taskRpc.setStatus({
          operationId: operationId(),
          taskId: created.id,
          expectedVersion: created.version,
          status: defaults.status,
          subtaskChoice: null,
        });
        if (!moved.ok) return moved.error?.message ?? "The task was added, but its status could not be set.";
      }
    }
    setNotice(result.tasks.length === 1 ? null : `Added ${result.tasks.length} tasks.`);
    await refresh();
    changed();
    return null;
  }

  const builtIn = builtInViews.find((item) => item.view === query.view);
  const queryHeader =
    query.view === "Search" ? (
      <>
        <PageHeader
          eyebrow="Search"
          title={`“${query.text ?? ""}”`}
          subtitle="Matches words in titles, notes, subtasks, diary entries, pages and pad notes. Completed tasks and archived lists need a filter."
          actions={
            <Button type="button" variant="outline" onClick={() => void saveAsView()}>
              Save as view
            </Button>
          }
        />
        {pageMatches.length > 0 && (
          <PageList
            label="Matching pages"
            pages={pageMatches}
            onOpen={(page) => openPages(page.dailyDate ? { kind: "daily", date: page.dailyDate } : { kind: "page", pageId: page.id })}
          />
        )}
        {padMatches.length > 0 && (
          <section aria-label="Matching pad notes" className="grid gap-1.5">
            <h3 className="flex items-center border-b px-1 pb-1.5 text-xs font-semibold tracking-wider text-muted-foreground uppercase">
              Pad notes<Count>{padMatches.length}</Count>
            </h3>
            <ul className="grid gap-1">
              {padMatches.map((item) => (
                <li key={item.id}>
                  <button
                    type="button"
                    className="flex w-full items-center gap-2 rounded-lg border bg-card px-3 py-2 text-left text-sm hover:border-input"
                    onClick={() => openPad({ itemId: item.id })}
                  >
                    <StickyNote className="size-4 shrink-0 text-muted-foreground" />
                    <span className="truncate">{padExcerpt(item.markdown, item.kind)}</span>
                    {item.archived && <span className="ml-auto text-xs text-muted-foreground">archived</span>}
                  </button>
                </li>
              ))}
            </ul>
          </section>
        )}
      </>
    ) : query.view === "Tag" ? (
      <>
        <PageHeader
          eyebrow="Tag"
          title={activeTag ? `#${activeTag.path}` : "Tag"}
          subtitle="Open tasks with this tag or a tag nested inside it, including tagged subtasks."
          actions={
            activeTag && (
              <Button
                type="button"
                variant={showTagSettings ? "secondary" : "outline"}
                aria-expanded={showTagSettings}
                onClick={() => setShowTagSettings((v) => !v)}
              >
                <Settings2 />
                {showTagSettings ? "Hide settings" : "Settings"}
              </Button>
            )
          }
        />
        {activeTag && showTagSettings && (
          <div className="rounded-xl border bg-muted/50 p-4">
            <TagSettings
              tag={activeTag}
              tags={tags}
              api={tagApi}
              onChanged={async () => {
                await refreshMeta();
                setRevision((current) => current + 1);
              }}
              onDeleted={async () => {
                await refreshMeta();
                openQuery({ view: "Today" });
              }}
            />
          </div>
        )}
        {tagPages.length > 0 && (
          <PageList
            label="Pages with this tag"
            pages={tagPages}
            onOpen={(page) => openPages(page.dailyDate ? { kind: "daily", date: page.dailyDate } : { kind: "page", pageId: page.id })}
          />
        )}
      </>
    ) : query.view === "Custom" ? (
      <>
        <PageHeader
          eyebrow="View"
          title={openedView?.name ?? "View"}
          subtitle={openedView ? "Counts and rows come from the same conditions." : "This view is no longer available."}
          actions={
            openedView && (
              <div className="flex flex-wrap gap-2">
                <Button type="button" variant="outline" onClick={() => editView({ view: openedView })}>
                  Edit
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  disabled={busy}
                  onClick={() =>
                    void viewAction(
                      () => viewApi.duplicate({ operationId: operationId(), viewId: openedView.id }),
                      "Could not duplicate the view.",
                    )
                  }
                >
                  Duplicate
                </Button>
                {(!openedView.spaceId || spaces.some((space) => space.spaceId === openedView.spaceId && space.kind === "Personal")) &&
                  spaces.some((space) => space.kind === "Shared" && (space.role === 1 || space.role === 2)) && (
                    <NativeSelect
                      aria-label="Share with space"
                      value=""
                      disabled={busy}
                      onChange={(event) => {
                        const target = event.target.value;
                        if (target)
                          void viewAction(
                            () => viewApi.share({ operationId: operationId(), viewId: openedView.id, spaceId: target }),
                            "Could not share the view.",
                          );
                      }}
                    >
                      <NativeSelectOption value="">Share with space…</NativeSelectOption>
                      {spaces
                        .filter((space) => space.kind === "Shared" && (space.role === 1 || space.role === 2))
                        .map((space) => (
                          <NativeSelectOption key={space.spaceId} value={space.spaceId}>
                            {space.name}
                          </NativeSelectOption>
                        ))}
                    </NativeSelect>
                  )}
                <Button
                  type="button"
                  variant="outline"
                  disabled={busy}
                  onClick={() =>
                    void viewAction(async () => {
                      const result = await viewApi.export({ viewId: openedView.id, category: focus });
                      if (result.ok) setExported(result.fileName);
                      return result;
                    }, "Could not export the view.")
                  }
                >
                  Export as spreadsheet
                </Button>
                <Button
                  type="button"
                  variant="outline"
                  disabled={busy}
                  onClick={() =>
                    void viewAction(
                      async () => {
                        const result = await viewApi.delete({
                          operationId: operationId(),
                          viewId: openedView.id,
                          expectedVersion: openedView.version,
                        });
                        if (result.ok && result.view) setDeletedView(result.view);
                        return result;
                      },
                      "Could not delete the view.",
                      () => openQuery({ view: "Today" }),
                    )
                  }
                >
                  Delete
                </Button>
              </div>
            )
          }
        />
        {exported && (
          <Banner tone="warning" onDismiss={() => setExported(null)}>
            Saved “{exported}” to your exports folder.{" "}
            <button type="button" className="underline" onClick={() => void shellOpenExports()}>
              Show in folder
            </button>
          </Banner>
        )}
        {openedView && (
          <QuickAdd
            api={captureApi}
            containers={containers}
            defaultContainerId=""
            label={`Add a task to ${openedView.name}`}
            allowBatch={false}
            onSubmit={saveCapturedInView}
          />
        )}
      </>
    ) : (
      <PageHeader eyebrow="View" title={builtIn?.title ?? query.view} subtitle={builtIn?.hint ?? ""} />
    );

  function viewTask(task: TaskResponse | string) {
    if (typeof task !== "string") {
      setViewingTask(true);
      setEditing(task);
      return;
    }
    void taskRpc
      .get({ taskId: task })
      .then((result) => {
        if (result.ok && result.task) {
          setViewingTask(true);
          setEditing(result.task);
        } else setError(result.error?.message ?? "Could not open the task.");
      })
      .catch((error: unknown) => setError(String(error)));
  }

  return (
    <TodayContext.Provider value={dayClock?.today ?? null}>
      <ViewAndSpacesProvider viewTask={viewTask} spaces={spaces}>
        <div
          className={cn(
            "grid min-h-screen overflow-x-clip pt-[40px]",
            sidebarHidden ? "grid-cols-[minmax(0,1fr)]" : "grid-cols-[15.5rem_minmax(0,1fr)]",
            showDetail &&
              (sidebarHidden
                ? "xl:grid-cols-[minmax(0,1fr)_minmax(21rem,26rem)]"
                : "xl:grid-cols-[15.5rem_minmax(0,1fr)_minmax(21rem,26rem)]"),
          )}
          aria-busy={busy}
        >
          <div className="window-titlebar fixed inset-x-0 top-0 z-40 flex h-[40px] items-center gap-2 bg-[#1c1917] px-4 text-sm text-white select-none">
            <Button
              type="button"
              variant="ghost"
              size="icon-sm"
              className="window-titlebar-action hover:bg-white/15 hover:text-white"
              aria-label="Go back"
              title="Go back"
              disabled={!canGoBack || restoringTask}
              onClick={() => void goBack()}
            >
              <ArrowLeft aria-hidden="true" />
            </Button>
            Chaos
          </div>
          <a
            href="#main-content"
            className="sr-only rounded-md bg-primary px-3 py-2 text-primary-foreground focus:not-sr-only focus:fixed focus:top-2 focus:left-2 focus:z-50"
          >
            Skip to content
          </a>
          {sidebarHidden && (
            <Button
              type="button"
              variant="outline"
              size="icon-sm"
              className="fixed top-[48px] left-2 z-30 bg-background"
              aria-label="Show side panel"
              title="Show side panel (Ctrl+B)"
              onClick={toggleSidebar}
            >
              <PanelLeftOpen />
            </Button>
          )}
          <aside
            hidden={sidebarHidden}
            className="sticky top-[40px] flex h-[calc(100vh-40px)] flex-col gap-1 overflow-y-auto border-r border-sidebar-border bg-sidebar px-3 py-4 text-sidebar-foreground [&[hidden]]:hidden"
          >
            <div className="flex items-center gap-2 px-2 pb-3">
              <h1 className="flex items-center gap-2 text-lg font-bold tracking-tight">
                <SyncLogo />
                Chaos
              </h1>
              <div className="ml-auto flex min-w-0 items-center gap-1">
                <Button
                  type="button"
                  variant="ghost"
                  size="icon-xs"
                  className="text-muted-foreground"
                  aria-label="Hide side panel"
                  title="Hide side panel (Ctrl+B)"
                  onClick={toggleSidebar}
                >
                  <PanelLeftClose />
                </Button>
                <SyncIndicator
                  compact
                  onOpen={() => {
                    setEditing(null);
                    setShowTagSettings(false);
                    setSettingsTab("account");
                    setView("settings");
                  }}
                />
              </div>
            </div>
            <form
              role="search"
              className="mb-2 flex items-center gap-1.5 rounded-md border border-input bg-background px-2 focus-within:border-ring focus-within:ring-[3px] focus-within:ring-ring/30"
              onSubmit={search}
            >
              <Search className="size-4 shrink-0 text-muted-foreground" />
              <label htmlFor="search" className="sr-only">
                Search tasks
              </label>
              <input
                id="search"
                type="search"
                dir="auto"
                className="h-8 min-w-0 flex-1 bg-transparent text-sm outline-none placeholder:text-muted-foreground"
                value={searchText}
                onChange={(e) => setSearchText(e.target.value)}
                placeholder="Search tasks"
                autoComplete="off"
              />
              <button
                type="button"
                className="shrink-0 rounded border border-sidebar-border px-1 py-0.5 text-[0.65rem] text-muted-foreground hover:text-sidebar-foreground"
                aria-label="Open the command palette"
                title="Jump anywhere or run a command (Ctrl+K)"
                onClick={() => setPaletteOpen(true)}
              >
                Ctrl K
              </button>
              <button
                type="button"
                className="-mr-1 shrink-0 rounded p-0.5 text-muted-foreground hover:text-sidebar-foreground aria-[current=page]:text-primary [&_svg]:size-4"
                aria-label="Help (F1)"
                title="Help and keyboard shortcuts (F1)"
                aria-current={view === "help" ? "page" : undefined}
                onClick={() => openHelpRef.current()}
              >
                <CircleHelp />
              </button>
            </form>
            <FocusSwitch focus={focus} onChange={setFocus} />
            <nav aria-label="Views" className="grid gap-px">
              <div className="grid gap-px" {...navDrop("main", null)}>
                {navRows("main")}
              </div>
              <SidebarSection id="views" title="Views" dropProps={navDrop("views", null)}>
                {navRows("views")}
                <Button type="button" variant="ghost" className={navItem} onClick={() => editView({ view: null })}>
                  <Plus />
                  New view
                </Button>
              </SidebarSection>
              <SidebarSection id="notes" title="Notes" dropProps={navDrop("notes", null)}>
                {navRows("notes")}
              </SidebarSection>
              {hiddenNavCount > 0 && (
                <Button
                  type="button"
                  variant="ghost"
                  className="mt-1 h-7 justify-start gap-2.5 px-2 text-xs font-normal text-muted-foreground hover:bg-sidebar-accent"
                  aria-pressed={showHiddenNav}
                  onClick={() => setShowHiddenNav((value) => !value)}
                >
                  {showHiddenNav ? <EyeOff /> : <Eye />}
                  {showHiddenNav ? "Hide hidden items" : `Show hidden items (${hiddenNavCount})`}
                </Button>
              )}
            </nav>
            <SidebarSection
              id="lists"
              title="Lists & projects"
              addLabel="New list or project"
              adding={addingContainer || userContainers.length === 0}
              onAdd={() => setAddingContainer((v) => !v)}
              form={
                <form className="mt-1 grid gap-2 rounded-lg border border-dashed border-input p-2" onSubmit={createContainer}>
                  <label className="sr-only" htmlFor="new-container">
                    New list or project
                  </label>
                  <Input
                    id="new-container"
                    autoFocus={addingContainer}
                    placeholder="New list or project"
                    className="bg-background"
                    value={containerName}
                    onChange={(e) => setContainerName(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === "Escape") setAddingContainer(false);
                    }}
                    autoComplete="off"
                  />
                  <div className="flex gap-2">
                    <label className="sr-only" htmlFor="new-container-kind">
                      Type
                    </label>
                    <div className="flex-1 [&_[data-slot=native-select-wrapper]]:w-full">
                      <NativeSelect
                        id="new-container-kind"
                        className="bg-background"
                        value={containerKind}
                        onChange={(e) => setContainerKind(e.target.value)}
                      >
                        <NativeSelectOption>List</NativeSelectOption>
                        <NativeSelectOption>Project</NativeSelectOption>
                      </NativeSelect>
                    </div>
                    <Button disabled={busy || !containerName.trim()}>Create</Button>
                  </div>
                </form>
              }
            >
              {userContainers.length > 0 ? (
                <nav aria-label="Lists and projects">
                  <ol className="grid gap-px">
                    {containers.map((c, index) =>
                      c.kind === "Inbox" ? null : (
                        <li
                          key={c.id}
                          className="group/row flex items-center rounded-md"
                          {...drag.target(
                            containers.map((row) => row.id),
                            index,
                            "containers",
                            busy,
                            (id, insertionIndex) => {
                              const moving = containers.find((row) => row.id === id)!;
                              void runContainer(
                                () =>
                                  containerRpc.reorder({
                                    operationId: operationId(),
                                    containerId: moving.id,
                                    expectedVersion: moving.version,
                                    insertionIndex,
                                  }),
                                "Could not reorder lists.",
                              );
                            },
                          )}
                        >
                          {drag.handle(
                            c.id,
                            "containers",
                            busy,
                            "w-0 overflow-hidden p-0 group-focus-within/row:w-auto group-focus-within/row:px-0.5 group-hover/row:w-auto group-hover/row:px-0.5",
                          )}
                          <Button
                            type="button"
                            variant="ghost"
                            className={cn(
                              navItem,
                              c.archived && "text-muted-foreground",
                              focus &&
                                asCategory(c.defaultCategory) &&
                                asCategory(c.defaultCategory) !== focus &&
                                "opacity-50 hover:opacity-100 aria-[current=page]:opacity-100",
                            )}
                            disabled={busy}
                            aria-current={view === "tasks" && c.id === containerId ? "page" : undefined}
                            onClick={() => openContainer(c.id)}
                          >
                            {c.kind === "Project" ? <FolderKanban /> : <ListTodo />}
                            <span className="truncate">{c.name}</span>
                            <span className="ml-auto flex items-center gap-1.5">
                              {(containerCounts.get(c.id) ?? 0) > 0 && (
                                <span className="text-xs text-muted-foreground tabular-nums">{containerCounts.get(c.id)}</span>
                              )}
                              {asCategory(c.defaultCategory) && <CategoryDot category={asCategory(c.defaultCategory)!} className="mr-1" />}
                            </span>
                          </Button>
                          {c.archived && <span className="pr-2 text-[0.7rem] text-muted-foreground">archived</span>}
                        </li>
                      ),
                    )}
                  </ol>
                </nav>
              ) : (
                <p className="px-2 py-1 text-muted-foreground">No lists yet. Create one below.</p>
              )}
            </SidebarSection>
            <section aria-label="Shared spaces" className="grid gap-px">
              {spaces
                .filter((space) => space.kind === "Shared")
                .map((space) => (
                  <SpaceSidebarSection
                    key={space.spaceId}
                    space={space}
                    lists={spaceLists.get(space.spaceId) ?? []}
                    activeListId={view === "tasks" ? containerId : null}
                    homeActive={view === "space" && spaceId === space.spaceId}
                    onOpenHome={() => openSpace(space.spaceId)}
                    onOpenList={openContainer}
                    navItem={navItem}
                  />
                ))}
              <div className="flex flex-wrap gap-1 px-1 pt-2">
                <Button type="button" variant="ghost" size="sm" onClick={() => setSharingDialog("new")}>
                  New shared space…
                </Button>
                <Button type="button" variant="ghost" size="sm" onClick={() => setSharingDialog("join")}>
                  Join with a link…
                </Button>
              </div>
            </section>
            <SidebarSection
              id="tags"
              title="Tags"
              addLabel="New tag"
              adding={addingTag}
              onAdd={() => setAddingTag((v) => !v)}
              form={
                <NewTagForm
                  busy={busy}
                  autoFocus
                  onCreate={async (path) => {
                    const created = await createTag(path);
                    if (created) setAddingTag(false);
                    return created;
                  }}
                />
              }
            >
              {shownTags.length > 0 || tags.length === 0 ? (
                <TagTree
                  entries={shownTags}
                  counts={tagCounts}
                  activeTag={activeTag}
                  busy={busy}
                  onOpen={(tag) => openQuery({ view: "Tag", tagId: tag.id })}
                  onTagTask={(taskId, tag) => void tagTask(taskId, tag)}
                />
              ) : (
                <p className="px-2 py-1 text-muted-foreground">No pinned or busy tags. Pin some from All tags.</p>
              )}
              {tags.length > 0 && (
                <Button
                  type="button"
                  variant="ghost"
                  className={navItem}
                  aria-current={view === "tags" ? "page" : undefined}
                  title="Filter, pin, archive and manage every tag"
                  onClick={() => {
                    setEditing(null);
                    setShowTagSettings(false);
                    setView("tags");
                  }}
                >
                  <Tags />
                  All tags ({tags.filter((tag) => !tag.archived).length})…
                </Button>
              )}
              <DeletedItems
                className="pt-2"
                noun="tags"
                items={deletedTags}
                name={(tag) => tag.name}
                busy={busy}
                onRestore={(tag) => void restoreTag(tag)}
              />
            </SidebarSection>
            <DeletedItems
              className="pt-4"
              noun="lists"
              items={deletedContainers}
              name={(item) => item.name}
              busy={busy}
              onRestore={(item) =>
                void runContainer(
                  () =>
                    containerRpc.restore({
                      operationId: operationId(),
                      containerId: item.id,
                      expectedVersion: item.version,
                      name: item.name,
                    }),
                  "Could not restore list.",
                )
              }
            />
            <div className="sticky -bottom-4 mt-auto -mx-3 -mb-4 bg-sidebar">
              <nav aria-label="App" className="flex items-stretch gap-0.5 border-t border-sidebar-border bg-sidebar px-2 py-1.5">
                {(
                  [
                    ["notifications", "Notifications", "Alerts", <Bell />],
                    ["templates", "Templates", "Templates", <LayoutTemplate />],
                    ["data", "Data & backups", "Data", <Database />],
                    ["settings", "Settings", "Settings", <Cog />],
                  ] as const
                ).map(([target, name, short, icon]) => (
                  <button
                    key={target}
                    type="button"
                    aria-label={name}
                    title={name}
                    className="flex min-w-0 flex-1 flex-col items-center gap-0.5 rounded-md px-1 py-1 text-[0.65rem] text-muted-foreground outline-none hover:bg-sidebar-accent hover:text-sidebar-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50 aria-[current=page]:bg-brand-soft aria-[current=page]:text-primary [&_svg]:size-4"
                    aria-current={view === target ? "page" : undefined}
                    onClick={() => {
                      if (target !== "notifications") setEditing(null);
                      setShowTagSettings(false);
                      if (target === "settings") setSettingsTab("general");
                      setView(target);
                    }}
                  >
                    {icon}
                    <span className="truncate">{short}</span>
                  </button>
                ))}
                <span aria-hidden="true" className="my-1 w-px bg-sidebar-border" />
                {/* Quitting ends background reminders too, so it asks once before it acts. */}
                <button
                  type="button"
                  aria-label={confirmQuit ? "Confirm quit" : "Quit Chaos"}
                  title={confirmQuit ? "Click again to quit Chaos" : "Quit Chaos"}
                  className={cn(
                    "flex min-w-0 flex-1 flex-col items-center gap-0.5 rounded-md px-1 py-1 text-[0.65rem] text-muted-foreground outline-none hover:bg-sidebar-accent hover:text-sidebar-foreground focus-visible:ring-[3px] focus-visible:ring-ring/50 [&_svg]:size-4",
                    confirmQuit && "bg-destructive/10 text-destructive hover:text-destructive",
                  )}
                  onClick={() => {
                    if (confirmQuit) {
                      setConfirmQuit(false);
                      void shellApi.quit({});
                    } else setConfirmQuit(true);
                  }}
                >
                  <LogOut />
                  <span className="truncate">{confirmQuit ? "Sure?" : "Quit"}</span>
                </button>
              </nav>
            </div>
          </aside>

          <div
            className="min-w-0"
            style={
              (view === "myday" || view === "feeds") && dayBackground.background.kind !== "default"
                ? {
                    backgroundColor: dayBackground.background.kind === "color" ? dayBackground.background.value : undefined,
                    backgroundImage: backgroundImage(dayBackground.background)
                      ? `url("${backgroundImage(dayBackground.background)}")`
                      : undefined,
                    backgroundSize: "cover",
                    backgroundPosition: "center",
                    backgroundAttachment: "fixed",
                  }
                : undefined
            }
          >
            <div
              id="main-content"
              tabIndex={-1}
              onKeyDown={(event) =>
                handleListKeys(
                  event,
                  (taskId) =>
                    void taskRpc.get({ taskId }).then((result) => {
                      if (result.ok && result.task) void addToMyDay(result.task);
                    }),
                )
              }
              className={cn(
                "mx-auto grid w-full min-w-0 content-start gap-5",
                view === "pages" || view === "daily"
                  ? ""
                  : view === "calendar"
                    ? "max-w-7xl px-[clamp(1rem,3vw,2rem)] pt-6 pb-10"
                    : "max-w-4xl px-[clamp(1rem,4vw,3rem)] pt-8 pb-16 has-[[data-board-wide]]:max-w-none",
                "outline-none",
                (view === "myday" || view === "feeds") &&
                  dayBackground.background.kind !== "default" &&
                  "min-h-[calc(100vh-40px)] bg-background/90",
              )}
            >
              {error && (
                <Banner tone="error" onDismiss={() => setError(null)}>
                  {error}
                </Banner>
              )}
              {warning && (
                <Banner tone="warning" onDismiss={() => setWarning(null)}>
                  {warning}
                </Banner>
              )}
              {notice && (
                <Banner tone="warning" onDismiss={() => setNotice(null)}>
                  {notice}
                </Banner>
              )}
              {deletedView && (
                <Banner tone="warning" onDismiss={() => setDeletedView(null)}>
                  Deleted the view “{deletedView.name}”.{" "}
                  <button
                    type="button"
                    className="underline"
                    onClick={() =>
                      void viewAction(
                        () => viewApi.restore({ operationId: operationId(), viewId: deletedView.id, expectedVersion: deletedView.version }),
                        "Could not restore the view.",
                        () => setDeletedView(null),
                      )
                    }
                  >
                    Undo
                  </button>
                </Banner>
              )}
              <SummaryPrompts
                api={summaryApi}
                onOpen={(id) => {
                  setSummaryOpenId(id);
                  setShowTagSettings(false);
                  setView("summaries");
                }}
              />

              {view === "tags" ? (
                <TagsPage
                  tags={tags}
                  counts={tagCounts}
                  api={tagApi}
                  onOpen={(tag) => openQuery({ view: "Tag", tagId: tag.id })}
                  onManage={(tag) => {
                    openQuery({ view: "Tag", tagId: tag.id });
                    setShowTagSettings(true);
                  }}
                  onChanged={refreshMeta}
                />
              ) : view === "pad" ? (
                <ScratchPad
                  api={padApi}
                  tagApi={tagApi}
                  captureApi={captureApi}
                  registry={drafts}
                  containers={containers}
                  tags={tags}
                  revision={revision}
                  focus={padFocus}
                  links={links}
                  searchLinks={searchLinks}
                  onChanged={changed}
                  onOpenTask={(taskId) => void openLinkedTask(taskId)}
                  onError={setError}
                  pageApi={pageApi}
                  today={dayClock?.today ?? null}
                  onOpenPage={openPages}
                />
              ) : view === "pages" || view === "daily" ? (
                <Pages
                  key={view}
                  mode={view}
                  onRoute={openPages}
                  onNavigate={navigatePage}
                  api={pageApi}
                  summaryApi={summaryApi}
                  captureApi={captureApi}
                  registry={pageDrafts}
                  containers={containers}
                  tags={tags}
                  revision={revision}
                  today={dayClock?.today ?? localToday()}
                  focus={view === "daily" ? dailyFocus : pageFocus}
                  links={links}
                  searchLinks={searchLinks}
                  onChanged={changed}
                  onOpenTask={(taskId) => void openLinkedTask(taskId)}
                  onOpenSummary={(id) => {
                    setSummaryOpenId(id);
                    setView("summaries");
                  }}
                  onCreateTag={async (path) => {
                    const created = await createTag(path);
                    if (created) changed();
                    return created;
                  }}
                  onError={setError}
                />
              ) : view === "myweek" ? (
                <MyWeek
                  clock={dayClock}
                  revision={revision}
                  busy={busy}
                  containers={containers}
                  api={myWeekApi}
                  onOpen={(task) => {
                    setViewingTask(false);
                    setEditing(task);
                  }}
                  onChanged={changed}
                  focus={focus}
                  dailyPages={dailyPageDates}
                  onOpenDailyPage={(date) => openPages({ kind: "daily", date })}
                  activeTab={weekTab}
                  onTabChange={setWeekTab}
                  selectedDate={weekDate}
                  onDateChange={setWeekDate}
                />
              ) : view === "calendar" ? (
                <Calendar
                  tags={tags}
                  containers={containers.filter((c) => !c.archived)}
                  focus={focus}
                  busy={busy}
                  revision={revision}
                  today={dayClock?.today}
                  onOpen={(task) => {
                    setViewingTask(false);
                    setEditing(task);
                  }}
                  onChanged={changed}
                />
              ) : view === "myday" ? (
                <MyDay
                  clock={dayClock}
                  revision={revision}
                  selectedTaskId={editing?.id ?? null}
                  busy={busy}
                  api={myDayApi}
                  queryApi={queryApi}
                  pageApi={pageApi}
                  links={links}
                  waitingApi={waitingApi}
                  onOpen={(task) => {
                    setViewingTask(false);
                    setEditing(task);
                  }}
                  onView={(task) => {
                    setViewingTask(true);
                    setEditing(task);
                  }}
                  onChanged={changed}
                  onSetStatus={setTaskStatus}
                  background={dayBackground.background}
                  onBackgroundChange={dayBackground.save}
                  focus={focus}
                  onSetCategory={setTaskCategory}
                  onSetPriority={setTaskPriority}
                  onOpenDailyPage={(date) => openPages({ kind: "daily", date })}
                  onOpenTask={(id) => void openTaskById(id)}
                />
              ) : view === "summaries" ? (
                <Summaries
                  api={summaryApi}
                  revision={revision}
                  today={dayClock?.today ?? ""}
                  openId={summaryOpenId}
                  onOpenTask={(id) => void openTaskById(id)}
                  onChanged={changed}
                  onOpenDailyPage={(date) => openPages({ kind: "daily", date })}
                />
              ) : view === "feeds" ? (
                <Feeds
                  background={dayBackground.background}
                  onBackgroundChange={dayBackground.save}
                  openExternal={(url) =>
                    void markdownApi.openExternal({ url }).then((result) => {
                      if (!result.ok) setError(result.error?.message ?? "Could not open that link.");
                    })
                  }
                />
              ) : view === "data" ? (
                <DataSettings
                  containers={containers}
                  onImported={() => {
                    void refreshMeta().catch((e: unknown) => setError(String(e)));
                    changed();
                  }}
                  onReplaced={() => {
                    setEditing(null);
                    void refreshMeta().catch((e: unknown) => setError(String(e)));
                    changed();
                  }}
                />
              ) : view === "settings" ? (
                <Settings
                  api={shellApi}
                  activeTab={settingsTab}
                  onTabChange={setSettingsTab}
                  onSaved={() => changed()}
                  onCalendarsChanged={() => changed()}
                  onGitHubSynced={() => {
                    changed();
                    void refreshContainers().catch((e: unknown) => setError(String(e)));
                  }}
                  onAgentsChanged={() => changed()}
                  onNavigate={(next) => {
                    setEditing(null);
                    setView(next);
                  }}
                />
              ) : view === "space" ? (
                currentSpace ? (
                  <SpaceHome
                    api={spaceApi}
                    space={currentSpace}
                    lists={spaceLists.get(currentSpace.spaceId) ?? []}
                    revision={revision}
                    activeTab={spaceTab}
                    onTabChange={setSpaceTab}
                    onOpenList={openContainer}
                    onChanged={() => void refreshContainers().catch((e: unknown) => setError(String(e)))}
                    onLeft={() => {
                      setSpaceId("");
                      setView("myday");
                      void refreshContainers().catch((e: unknown) => setError(String(e)));
                    }}
                  />
                ) : (
                  <p role="status" className="text-sm text-muted-foreground">
                    That space is no longer on this computer.
                  </p>
                )
              ) : view === "help" ? (
                <Help
                  onNavigate={(next) => {
                    setEditing(null);
                    setShowTagSettings(false);
                    if (next === "tasks") openContainer("");
                    else if (next === "pages") openPages(null);
                    else setView(next);
                  }}
                />
              ) : view === "notifications" ? (
                <NotificationCenter revision={revision} api={reminderApi} onOpen={(id) => void openTaskById(id)} />
              ) : view === "collaboration" ? (
                <CollaborationInbox
                  onOpen={(notice) => {
                    if (notice.taskId) void openTaskById(notice.taskId);
                    else if (notice.entityKind === "page") openPages({ kind: "page", pageId: notice.entityId });
                    else if (notice.entityKind === "pad") openPad({ itemId: notice.entityId });
                  }}
                />
              ) : view === "viewedit" && viewDraft ? (
                <ViewEditor
                  key={viewDraft.view?.id ?? "new"}
                  view={viewDraft.view}
                  initialDefinitionJson={viewDraft.definitionJson}
                  initialName={viewDraft.name}
                  icons={viewIconNames}
                  tags={tags}
                  containers={containers.filter((c) => !c.archived)}
                  focus={focus}
                  api={viewApi}
                  onSaved={(saved) => {
                    setViewDraft(null);
                    void refreshMeta().catch((e: unknown) => setError(String(e)));
                    openSavedView(saved);
                  }}
                  onCancel={() => {
                    const back = viewDraft.view;
                    setViewDraft(null);
                    if (back) openSavedView(back);
                    else openQuery({ view: "Today" });
                  }}
                />
              ) : view === "query" ? (
                <QueryView
                  query={query}
                  tags={tags}
                  revision={revision}
                  selectedTaskId={editing?.id ?? null}
                  busy={busy}
                  api={queryApi}
                  recurrenceApi={recurrenceApi}
                  viewApi={viewApi}
                  boardApi={api.boardRpc}
                  tagApi={tagApi}
                  onChanged={changed}
                  onTaskUpdated={() => changed()}
                  onOpen={(task) => {
                    setViewingTask(false);
                    setEditing(task);
                  }}
                  header={queryHeader}
                  focus={focus}
                  onAddToMyDay={dayClock ? addToMyDay : undefined}
                  onSetStatus={setTaskStatus}
                  onSetCategory={setTaskCategory}
                  onSetPriority={setTaskPriority}
                  containers={containers.filter((c) => !c.archived)}
                />
              ) : view === "templates" ? (
                (templates ?? <Templates timeZones={timeZones} containerId={containerId} containerName={listName} onCreated={refresh} />)
              ) : (
                <>
                  <ListPage
                    tasks={tasks}
                    deleted={deleted}
                    sections={sections}
                    setSections={setSections}
                    containers={containers}
                    containerId={containerId}
                    selected={selected}
                    busy={busy}
                    setBusy={setBusy}
                    setError={setError}
                    run={run}
                    runContainer={runContainer}
                    refresh={refresh}
                    changed={changed}
                    refreshContainers={refreshContainers}
                    onDeleted={async () => {
                      if (selectedContainer.current === containerId) selectContainer("");
                      await refreshContainers();
                    }}
                    isStillSelected={(id) => selectedContainer.current === id}
                    editingId={editing?.id ?? null}
                    setEditing={setEditing}
                    readOnly={!selectedAccess.canEdit}
                    onMoveToSpace={
                      selected && selected.kind !== "Inbox" && !sharedListSpace.has(selected.id)
                        ? () => setSharingDialog({ kind: "move", list: selected })
                        : undefined
                    }
                    onShareList={
                      selected && selected.kind !== "Inbox" && !sharedListSpace.has(selected.id)
                        ? () => setSharingDialog({ kind: "share", list: selected })
                        : undefined
                    }
                    onOpen={(task, viewing) => {
                      setViewingTask(viewing || !selectedAccess.canEdit);
                      setEditing(task);
                    }}
                    onAddToMyDay={dayClock ? addToMyDay : undefined}
                    onDelete={(task) => void requestTaskDeletion(task)}
                    onSetStatus={setTaskStatus}
                    onSetCategory={setTaskCategory}
                    onSetPriority={setTaskPriority}
                    revision={revision}
                    subtaskRevision={subtaskRevision}
                    focus={focus}
                    setFocus={setFocus}
                    showSettings={showSettings}
                    setShowSettings={setShowSettings}
                    captureApi={captureApi}
                    onCapture={saveCaptured}
                    quickAddInput={quickAddInput}
                    containerApi={containerRpc}
                    taskApi={taskRpc}
                    tags={tags}
                  />
                </>
              )}
            </div>
          </div>

          {editing && view !== "templates" && (
            <TaskEditor
              editing={editing}
              setEditing={setEditing}
              viewingTask={viewingTask}
              setViewingTask={setViewingTask}
              activeTab={taskTab}
              onTabChange={changeTaskTab}
              busy={busy}
              setBusy={setBusy}
              setError={setError}
              setNotice={setNotice}
              setWarning={setWarning}
              run={run}
              changed={changed}
              refresh={refresh}
              revision={revision}
              subtaskRevision={subtaskRevision}
              setSubtaskRevision={setSubtaskRevision}
              canAddToMyDay={!!dayClock}
              onAddToMyDay={(task) => void addToMyDay(task)}
              links={links}
              searchLinks={searchLinks}
              timeZones={timeZones}
              containers={containers}
              containerId={containerId}
              sections={sections}
              tags={tags}
              openPad={openPad}
              openPage={openPages}
              api={{ taskRpc, containerRpc, tagApi, markdownApi, padApi, pageApi, journalApi, reminderApi, waitingApi, recurrenceApi }}
            />
          )}

          {recurrenceConflict && (
            <div className="fixed inset-0 z-40 grid place-items-center bg-black/40 p-4">
              <div
                role="dialog"
                aria-modal="true"
                aria-labelledby="recurrence-conflict-title"
                className="grid max-w-md gap-3 rounded-xl border bg-card p-5 shadow-lg"
              >
                <h2 id="recurrence-conflict-title" className="font-semibold">
                  Review the later occurrence
                </h2>
                <p className="text-sm">{recurrenceConflict.message}</p>
                <p className="text-sm">
                  The completion and the later work are unchanged. Open the later task to review its edits and diary before deciding how to
                  reconcile them.
                </p>
                <div className="flex gap-2">
                  <Button
                    type="button"
                    onClick={() => {
                      const id = recurrenceConflict.taskId;
                      setRecurrenceConflict(null);
                      void taskRpc
                        .get({ taskId: id })
                        .then((result) => {
                          if (result.ok && result.task) setEditing(result.task);
                          else setError(result.error?.message ?? "Could not open the task.");
                        })
                        .catch((error: unknown) => setError(String(error)));
                    }}
                  >
                    Open later task
                  </Button>
                  <Button type="button" variant="outline" onClick={() => setRecurrenceConflict(null)}>
                    Keep current state
                  </Button>
                </div>
              </div>
            </div>
          )}
          {recurrenceDelete && (
            <div className="fixed inset-0 z-40 grid place-items-center bg-black/40 p-4">
              <div
                role="dialog"
                aria-modal="true"
                aria-labelledby="recurrence-delete-title"
                className="grid max-w-md gap-3 rounded-xl border bg-card p-5 shadow-lg"
              >
                <h2 id="recurrence-delete-title" className="font-semibold">
                  Delete repeating task?
                </h2>
                <p className="text-sm">
                  Skip this occurrence and continue the series, or end the series and delete this task. Earlier history stays available.
                </p>
                <div className="flex flex-wrap gap-2">
                  <Button
                    type="button"
                    disabled={busy}
                    onClick={() => {
                      const task = recurrenceDelete;
                      setRecurrenceDelete(null);
                      void run(
                        () => recurrenceApi.skip({ operationId: operationId(), taskId: task.id, expectedVersion: task.version }),
                        () => {
                          if (editing?.id === task.id) setEditing(null);
                        },
                      );
                    }}
                  >
                    Skip this occurrence
                  </Button>
                  <Button
                    type="button"
                    variant="outline"
                    disabled={busy}
                    onClick={() => {
                      const task = recurrenceDelete;
                      setRecurrenceDelete(null);
                      void run(
                        () => recurrenceApi.endAndDelete({ operationId: operationId(), taskId: task.id, expectedVersion: task.version }),
                        () => {
                          if (editing?.id === task.id) setEditing(null);
                        },
                      );
                    }}
                  >
                    End and delete
                  </Button>
                  <Button type="button" variant="ghost" onClick={() => setRecurrenceDelete(null)}>
                    Cancel
                  </Button>
                </div>
              </div>
            </div>
          )}
          {sharingDialog === "new" && (
            <NewSpaceDialog
              api={spaceApi}
              onClose={() => setSharingDialog(null)}
              onCreated={(space) => {
                setSharingDialog(null);
                void refreshSpaces().then(() => openSpace(space.spaceId));
              }}
            />
          )}
          {sharingDialog === "join" && (
            <JoinSpaceDialog
              api={spaceApi}
              onClose={() => setSharingDialog(null)}
              onJoined={(space) => {
                setSharingDialog(null);
                void refreshSpaces().then(() => openSpace(space.spaceId));
              }}
            />
          )}
          {sharingDialog && typeof sharingDialog === "object" && sharingDialog.kind === "move" && (
            <MoveToSpaceDialog
              api={spaceApi}
              list={sharingDialog.list}
              spaces={spaces}
              onClose={() => setSharingDialog(null)}
              onMoved={(id) => {
                setSharingDialog(null);
                void refreshContainers()
                  .then(() => {
                    changed();
                    openSpace(id);
                  })
                  .catch((e: unknown) => setError(String(e)));
              }}
            />
          )}
          {sharingDialog && typeof sharingDialog === "object" && sharingDialog.kind === "share" && (
            <ShareListDialog
              api={spaceApi}
              list={sharingDialog.list}
              onClose={() => setSharingDialog(null)}
              onShared={(id, name) => {
                void refreshContainers()
                  .then(() => {
                    changed();
                    openSpace(id);
                    setSharingDialog({ kind: "invite", space: { spaceId: id, name, kind: "Shared", role: 1, memberCount: 1 } });
                  })
                  .catch((e: unknown) => setError(String(e)));
              }}
            />
          )}
          {sharingDialog && typeof sharingDialog === "object" && sharingDialog.kind === "invite" && (
            <InviteDialog api={spaceApi} space={sharingDialog.space} onClose={() => setSharingDialog(null)} />
          )}
          <ViewAlertStack
            api={viewApi}
            onOpen={(viewId) => {
              const target = savedViews.find((item) => item.id === viewId);
              if (target) openSavedView(target);
              else openQuery({ view: "Custom", viewId });
            }}
          />
          <AlertStack api={reminderApi} onOpen={(id) => void openTaskById(id)} onChanged={changed} />
          <CollaborationInbox
            alerts
            onOpen={(notice) => {
              if (notice.taskId) void openTaskById(notice.taskId);
              else if (notice.entityKind === "page") openPages({ kind: "page", pageId: notice.entityId });
              else if (notice.entityKind === "pad") openPad({ itemId: notice.entityId });
            }}
          />
          {paletteOpen && (
            <CommandPalette
              commands={paletteCommands()}
              searchTasks={paletteSearch}
              onOpenTask={(taskId) => void openTaskById(taskId)}
              onClose={() => setPaletteOpen(false)}
            />
          )}
          {lastUndo && (
            <div
              role="status"
              aria-label="Undo"
              className="fixed bottom-4 left-1/2 z-30 flex max-w-[min(32rem,calc(100vw-2rem))] -translate-x-1/2 items-center gap-3 rounded-xl border bg-popover py-1.5 pr-1.5 pl-4 text-sm shadow-lg"
            >
              <span className="truncate">{lastUndo.label}</span>
              <Button
                type="button"
                size="sm"
                variant="outline"
                disabled={busy}
                title="Undo (Ctrl+Z outside text fields)"
                onClick={() => void undoLatest()}
              >
                <Undo2 />
                Undo
              </Button>
              <Button type="button" variant="ghost" size="icon-sm" aria-label="Dismiss undo" onClick={() => setLastUndo(null)}>
                <X />
              </Button>
            </div>
          )}
        </div>
      </ViewAndSpacesProvider>
    </TodayContext.Provider>
  );
}

/**
 * A titled sidebar group that folds away (remembered per viewer) with an optional add button
 * revealing a create form, so the sidebar shows only what is in use.
 */
function SidebarSection({
  id,
  title,
  children,
  addLabel,
  adding = false,
  onAdd,
  form,
  dropProps,
}: {
  id: string;
  title: string;
  children: React.ReactNode;
  addLabel?: string;
  adding?: boolean;
  onAdd?: () => void;
  form?: React.ReactNode;
  dropProps?: React.HTMLAttributes<HTMLElement>;
}) {
  const key = `chaos.sidebar.${id}.collapsed`;
  const [collapsed, setCollapsed] = React.useState(() => {
    try {
      return localStorage.getItem(key) === "1";
    } catch {
      return false;
    }
  });
  function toggle() {
    setCollapsed((current) => {
      const next = !current;
      try {
        localStorage.setItem(key, next ? "1" : "0");
      } catch {
        /* storage unavailable */
      }
      return next;
    });
  }
  const bodyId = `sidebar-section-${id}`;
  return (
    <section aria-label={title} className="mt-3 grid gap-px" {...dropProps}>
      <div className="flex items-center">
        <button
          type="button"
          className="flex min-w-0 flex-1 items-center gap-1 rounded-md px-2 py-1 text-[0.7rem] font-semibold tracking-wider text-muted-foreground uppercase hover:text-sidebar-foreground"
          aria-expanded={!collapsed}
          aria-controls={bodyId}
          onClick={toggle}
        >
          <ChevronRight className={cn("size-3 shrink-0 transition-transform", !collapsed && "rotate-90")} aria-hidden="true" />
          {title}
        </button>
        {onAdd && (
          <Button
            type="button"
            variant="ghost"
            size="icon-xs"
            className="text-muted-foreground hover:bg-sidebar-accent"
            aria-label={addLabel}
            title={addLabel}
            aria-expanded={adding}
            onClick={() => {
              if (collapsed) toggle();
              onAdd();
            }}
          >
            <Plus />
          </Button>
        )}
      </div>
      <div id={bodyId} hidden={collapsed} className="grid gap-px">
        {children}
        {adding && form}
      </div>
    </section>
  );
}

/** Pages found by search or by tag, shown above the matching tasks. */
function PageList({ label, pages, onOpen }: { label: string; pages: PageSummaryResponse[]; onOpen: (page: PageSummaryResponse) => void }) {
  return (
    <section aria-label={label} className="grid gap-1.5">
      <h3 className="flex items-center border-b px-1 pb-1.5 text-xs font-semibold tracking-wider text-muted-foreground uppercase">
        Pages<Count>{pages.length}</Count>
      </h3>
      <ul className="grid gap-1">
        {pages.map((page) => (
          <li key={page.id}>
            <button
              type="button"
              className="flex w-full items-center gap-2 rounded-lg border bg-card px-3 py-2 text-left text-sm hover:border-input"
              onClick={() => onOpen(page)}
            >
              {page.icon ? <span aria-hidden="true">{page.icon}</span> : <FileText className="size-4 shrink-0 text-muted-foreground" />}
              <span className="truncate">{page.dailyDate ? `Daily page · ${page.dailyDate}` : page.title}</span>
            </button>
          </li>
        ))}
      </ul>
    </section>
  );
}
