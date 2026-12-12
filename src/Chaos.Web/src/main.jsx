import { useEffect, useRef, useState } from "react";
import { createRoot } from "react-dom/client";
import {
  BookOpen,
  CalendarDays,
  ChevronLeft,
  ChevronRight,
  Download,
  List,
  LogOut,
  Plus,
  RefreshCw,
  Rss,
  Search,
  StickyNote,
  WifiOff,
} from "lucide-react";
import { forgetOfflineSession, readFeedArticles, useMobileData, writeTask } from "./mobileData.js";
import { PinnedTasks } from "./PinnedTasks.jsx";
import { canChangeIn, ListPicker, namesOf, roleSentence, spaceOf, TaskDetail, TaskList, VIEWER } from "./TaskViews.jsx";
import { usePwa } from "./usePwa.js";
import { TaskEditDialog } from "./TaskEditDialog.jsx";
import { WeekAgenda } from "./PlanningViews.jsx";
import { CalendarAgenda, calendarHref } from "./CalendarAgenda.jsx";
import { SearchScreen } from "./SearchScreen.jsx";
import { FeedViews } from "./FeedViews.jsx";
import { DailyPagePanel, DayDisplayToggles, DayTasks, DiaryPanel, useDayDisplay } from "./MyDayParts.jsx";
import { ReadingView, StandardViewIcons, standardViews, ViewPicker, ViewResults } from "./ReferenceViews.jsx";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Capture } from "./Capture.jsx";
import { pickTheme, ThemePicker, useModeChoice, useThemeChoice } from "./ThemePicker.jsx";
import { applyTheme, defaultTheme, parseTheme } from "../../Chaos.Desktop/frontend/src/appearance";
import { personalBackgroundStyle, sceneBackgroundStyle, sceneOptions } from "./appearance.js";
import { BackgroundPicker } from "./BackgroundPicker.jsx";
import { PublicShare } from "./ShareViews.jsx";
import { readBackgroundChoice, writeBackgroundChoice } from "./backgroundChoice.js";
import { pageContent } from "./pageContent.js";
import "./styles.css";

const guid = /^[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}$/i;
const dateFormat = new Intl.DateTimeFormat(undefined, { weekday: "long", month: "long", day: "numeric", timeZone: "UTC" });
const shortDate = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", timeZone: "UTC" });
const readDate = (date, format = shortDate) => format.format(new Date(date + "T00:00:00Z"));
const timestamp = new Intl.DateTimeFormat(undefined, { dateStyle: "medium", timeStyle: "short" });

function getRoute(hash) {
  const [path, query] = hash.slice(1).split("?");
  const [kind, value] = path.split("/");
  const id = value?.toLowerCase();
  if (kind === "search") return { kind, path: "/today", query: new URLSearchParams(query).get("q") ?? "", tab: "search" };
  if (kind === "feeds") return { kind, manage: value === "manage", id: guid.test(id) ? id : null, path: "/feeds", tab: "feeds" };
  if (kind === "list" && guid.test(id)) return { kind, id, path: `/lists/${id}/tasks`, href: `#list/${id}`, tab: "lists" };
  if (kind === "views") return { kind, path: "/views", tab: "lists" };
  if ((kind === "view" && guid.test(id)) || kind === "assigned" || (kind === "standard" && Object.hasOwn(standardViews, value))) {
    const requested = Number(new URLSearchParams(query).get("offset"));
    const offset = Number.isSafeInteger(requested) && requested > 0 && requested <= 2147483647 ? requested : 0;
    if (kind === "view") return { kind, id, path: `/views/${id}?offset=${offset}`, href: `#view/${id}?offset=${offset}`, tab: "lists" };
    const name = kind === "assigned" ? "assigned" : value;
    return {
      kind: "standard",
      name,
      path: `/standard-views/${name}?offset=${offset}`,
      href: `#standard/${name}?offset=${offset}`,
      tab: "lists",
    };
  }
  if (kind === "week") return { kind, path: "/week", href: "#week", tab: "today" };
  if (kind === "calendar") {
    const params = new URLSearchParams(query);
    const start = params.get("start");
    const space = params.get("space")?.toLowerCase();
    const selectedSpace = guid.test(space) ? space : null;
    const href = calendarHref(/^\d{4}-\d{2}-\d{2}$/.test(start ?? "") ? start : null, selectedSpace);
    return { kind, path: `/${href.slice(1)}`, selectedSpace, tab: "today" };
  }
  if (kind === "task" && guid.test(id)) {
    const from = new URLSearchParams(query).get("from");
    const fromCalendar = /^#calendar(?:\?|$)/.test(from ?? "");
    const back =
      fromCalendar ||
      from === "#week" ||
      from === "#assigned" ||
      /^#standard\/[a-z-]+\?offset=\d+$/.test(from ?? "") ||
      from === "#lists" ||
      /^#view\/[0-9a-f-]{36}\?offset=\d+$/.test(from ?? "") ||
      from?.startsWith("#search?") ||
      from === "#search" ||
      (from?.startsWith("#list/") && guid.test(from.slice(6)))
        ? from
        : "#my-day";
    return { kind, id, path: `/tasks/${id}`, back, tab: fromCalendar || back === "#my-day" || back === "#week" ? "today" : "lists" };
  }
  if (kind === "pad" || kind === "pages") {
    const from = new URLSearchParams(query).get("from");
    return {
      kind,
      id: guid.test(id) ? id : null,
      // Daily pages have a screen of their own, so the Pages list shows only the page tree.
      daily: kind === "pages" && value === "daily",
      path: guid.test(id) ? `/${kind}/${id}` : `/${kind}`,
      tab: kind,
      back: from === "#search" || from?.startsWith("#search?") ? from : null,
    };
  }
  // "#standard-views" was the old picker page; its links now sit on the Lists screen.
  if (kind === "lists" || kind === "standard-views") return { kind: "lists", path: "/lists", href: "#lists", tab: "lists" };
  return { kind: "today", path: "/today", href: "#my-day", tab: "today" };
}

function useRoute() {
  const [hash, setHash] = useState(() => location.hash);
  useEffect(() => {
    const changed = () => {
      setHash(location.hash);
      window.scrollTo(0, 0);
    };
    addEventListener("hashchange", changed);
    return () => removeEventListener("hashchange", changed);
  }, []);
  return getRoute(hash);
}

function App() {
  const route = useRoute();
  const view = useMobileData(route.path);
  const pwa = usePwa();
  const [themeChoice, setThemeChoice] = useThemeChoice();
  const [modeChoice, setModeChoice] = useModeChoice();
  useEffect(() => {
    let account = defaultTheme;
    try {
      if (view.appearance?.theme) account = parseTheme(JSON.parse(view.appearance.theme));
    } catch {
      account = defaultTheme;
    }
    applyTheme(pickTheme(themeChoice, account, modeChoice));
  }, [view.appearance?.theme, themeChoice, modeChoice]);
  const [composer, setComposer] = useState(false);
  const [editing, setEditing] = useState(null);
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState(null);
  const inFlight = useRef(false);
  const canWrite = view.mode === "ready" && view.connected;
  const hasWritableList = view.lists.some((list) => !list.isArchived && canChangeIn(view.spaces, list.spaceId));

  useEffect(() => {
    if (!feedback) return;
    const timeout = window.setTimeout(() => setFeedback((current) => (current === feedback ? null : current)), 5000);
    return () => window.clearTimeout(timeout);
  }, [feedback]);

  async function save(path, body, message) {
    if (!canWrite || inFlight.current) return false;
    inFlight.current = true;
    setBusy(true);
    setFeedback(null);
    try {
      const result = await writeTask(view.session, path, body);
      if (path === "/signout") {
        await forgetOfflineSession();
        location.replace("/app/");
      } else {
        setFeedback({ text: typeof message === "function" ? message(result) : message });
        view.refresh();
      }
      return true;
    } catch (error) {
      setFeedback({ text: error.message, error: true });
      view.refresh();
      return false;
    } finally {
      inFlight.current = false;
      setBusy(false);
    }
  }

  function act(task, action) {
    const message = {
      complete: (updated) => {
        if (updated.nextOccurrence) {
          const { date, assignees } = updated.nextOccurrence;
          const hosts = namesOf(assignees);
          return `Next occurrence ${readDate(date)}${hosts ? ` · ${hosts}` : ""}.`;
        }
        if (updated.eachMustComplete && !updated.isTerminal) {
          const waiting = namesOf(updated.assignees.filter((assignee) => !assignee.completedAt));
          if (waiting) return `Your completion was recorded. Waiting for ${waiting}.`;
        }
        return "Task completed.";
      },
      reopen: "Task reopened.",
      "add-to-my-day": "Task added to My Day.",
      "remove-from-my-day": "Task removed from My Day.",
      pin: "Task pinned to the top of its list.",
      unpin: "Task unpinned.",
    }[action];
    // Pinning is one endpoint that says which way it goes; the other actions are one endpoint each.
    return action === "pin" || action === "unpin"
      ? save(`/tasks/${task.id}/pin`, { enabled: action === "pin" }, message)
      : save(`/tasks/${task.id}/${action}`, null, message);
  }

  // Kept on this device only; the account's My Day background set on the desktop is not changed.
  const [backgroundChoice, setBackgroundChoice] = useState(() => readBackgroundChoice(globalThis.localStorage));
  function chooseBackground(choice) {
    writeBackgroundChoice(globalThis.localStorage, choice);
    setBackgroundChoice(choice);
  }

  const hasNavigation = view.mode !== "signed-out";
  const busyLabel = busy ? "Saving…" : feedback?.text;
  const page = view.connected && route.kind === "pages" && route.id ? view.data : null;
  const pageBackground = page ? sceneBackgroundStyle(pageContent(page.markdown).background) : undefined;
  const personalBackground =
    route.kind === "today" || route.kind === "feeds" ? personalBackgroundStyle(backgroundChoice, view.appearance?.background) : undefined;
  const feedBackground = route.kind === "feeds" ? personalBackground : undefined;
  const contentBackground = route.kind === "today" ? personalBackground : pageBackground;
  return (
    <>
      {feedBackground && <div className="feed-backdrop" aria-hidden="true" style={feedBackground} />}
      {route.kind === "today" && personalBackground && (
        <div className="feed-backdrop day-backdrop" aria-hidden="true" style={personalBackground} />
      )}
      {pageBackground && <div className="feed-backdrop day-backdrop" aria-hidden="true" style={pageBackground} />}
      <a
        className="skip"
        href="#content"
        onClick={(event) => {
          event.preventDefault();
          document.getElementById("content").focus();
        }}
      >
        Skip to content
      </a>
      <header className="topbar">
        <div className="topbar-inner">
          <a className="brand" href="#my-day">
            <img src="/app/icons/icon-192.png" alt="" />
            Chaos
          </a>
          <div className="header-actions">
            {pwa.offerInstall && (
              <Button
                variant="ghost"
                size="icon"
                className="icon-button"
                onClick={pwa.offerInstall}
                aria-label="Install Chaos"
                title="Install Chaos"
              >
                <Download />
              </Button>
            )}
            <ThemePicker choice={themeChoice} onChoose={setThemeChoice} mode={modeChoice} onMode={setModeChoice} />
            {hasNavigation && (
              <Button asChild variant="ghost" size="icon" className="icon-button">
                <a href="#search" aria-label="Search" title="Search">
                  <Search />
                </a>
              </Button>
            )}
            {hasNavigation && (
              <Button
                variant="ghost"
                size="icon"
                className="icon-button"
                onClick={view.refresh}
                aria-label="Refresh"
                title="Refresh"
                disabled={busy}
              >
                <RefreshCw />
              </Button>
            )}
            {view.session && (
              <Button
                variant="ghost"
                size="icon"
                className="icon-button"
                onClick={() => void save("/signout")}
                aria-label="Sign out"
                title="Sign out"
                disabled={!canWrite || busy}
              >
                <LogOut />
              </Button>
            )}
          </div>
        </div>
      </header>

      <main
        id="content"
        className={`content ${feedBackground ? "feed-content" : contentBackground ? (page ? "page-content" : "day-content") : ""}`}
        style={contentBackground}
        tabIndex={-1}
      >
        {pwa.reloadForUpdate && (
          <div className="notice update">
            <span>A new version of Chaos is ready.</span>
            <Button variant="link" className="text-button" onClick={pwa.reloadForUpdate} disabled={busy}>
              Reload for the new version
            </Button>
          </div>
        )}
        {view.mode === "offline" && (
          <div className="notice offline" role="status">
            <WifiOff size={18} />
            <div>
              <strong>Offline · Read only</strong>
              {view.updatedAt && <small>Last updated {timestamp.format(new Date(view.updatedAt))}</small>}
            </div>
          </div>
        )}
        <div className={busyLabel ? `feedback ${feedback?.error ? "error" : ""}` : "sr-only"} role="status">
          {busyLabel}
        </div>
        {view.mode === "signed-out" ? (
          <section className="sign-in">
            <img src="/app/icons/icon-192.png" alt="" />
            <h1>Your tasks, on the go</h1>
            <p>Sign in with the account you use on Chaos desktop.</p>
            <Button asChild className="mobile-action">
              <a href="/signin?ReturnUrl=%2Fapp">
                Sign in <ChevronRight size={18} />
              </a>
            </Button>
          </section>
        ) : (
          <Screen
            route={route}
            backgroundPicker={<BackgroundPicker scenes={sceneOptions} choice={backgroundChoice} onChoose={chooseBackground} />}
            view={view}
            canWrite={canWrite && !busy}
            act={act}
            save={save}
            edit={(task) => setEditing({ task, deviceId: view.session.deviceId })}
          />
        )}
      </main>

      {editing &&
        route.id === editing.task.id &&
        ((view.mode === "offline" && view.deviceId === editing.deviceId) ||
          (view.session?.deviceId === editing.deviceId && view.data?.canChange)) && (
          <TaskEditDialog
            task={editing.task}
            disabled={!canWrite || busy}
            busy={busy}
            onCancel={() => setEditing(null)}
            onSubmit={(body) => save(`/tasks/${editing.task.id}/edit`, body, "Task updated.")}
          />
        )}

      {hasNavigation && (
        <footer className="dock">
          <div className="dock-inner">
            <nav aria-label="Main navigation">
              <a href="#my-day" aria-current={route.tab === "today" ? "page" : undefined}>
                <CalendarDays />
                My Day
              </a>
              <a href="#lists" aria-current={route.tab === "lists" ? "page" : undefined}>
                <List />
                Lists
              </a>
              <a href="#pad" aria-current={route.tab === "pad" ? "page" : undefined}>
                <StickyNote />
                Pad
              </a>
              <a href="#pages" aria-current={route.tab === "pages" ? "page" : undefined}>
                <BookOpen />
                Pages
              </a>
              <a href="#feeds" aria-current={route.tab === "feeds" ? "page" : undefined}>
                <Rss />
                Feeds
              </a>
            </nav>
            <Button
              className="mobile-action"
              aria-label="Capture"
              disabled={!canWrite || busy}
              onClick={() => setComposer(view.session.deviceId)}
            >
              <Plus size={21} />
              <span className="dock-capture-label">Capture</span>
            </Button>
          </div>
        </footer>
      )}

      {composer &&
        view.mode !== "signed-out" &&
        (view.session?.deviceId === composer || (view.mode === "offline" && view.deviceId === composer)) && (
          <Capture
            lists={view.lists.filter((list) => !list.isArchived && canChangeIn(view.spaces, list.spaceId))}
            spaces={view.spaces}
            hasWritableList={hasWritableList}
            listId={route.kind === "list" ? route.id : undefined}
            disabled={!canWrite || busy}
            onCancel={() => setComposer(false)}
            onSubmit={async (kind, body) => {
              if (kind === "voice" || kind === "photo") {
                // The file is the request body; the rest goes in the query.
                const { blob, requestId, name, title, width, height } = body;
                const query = new URLSearchParams({ requestId, name, type: blob.type || "application/octet-stream" });
                if (title) query.set("title", title);
                if (width && height) {
                  query.set("width", width);
                  query.set("height", height);
                }
                const stored = await save(`/pad/media?${query}`, blob, kind === "voice" ? "Voice note saved." : "Photo saved.");
                if (stored) setComposer(false);
                return stored;
              }
              const [path, message] = {
                task: ["/tasks", "Task added."],
                pad: ["/pad", "Pad note saved."],
                site: ["/pad", "Site saved."],
                daily: ["/pages/daily/append", "Daily page updated."],
              }[kind];
              const saved = await save(path, body, message);
              if (saved) setComposer(false);
              return saved;
            }}
          />
        )}
    </>
  );
}

function Screen({ route, view, canWrite, act, save, edit, backgroundPicker }) {
  const { mode, lists, spaces } = view;
  const [display, toggleDisplay] = useDayDisplay();
  const onlineReference = ["pad", "pages", "view", "views", "standard", "feeds", "calendar"].includes(route.kind);
  const data = onlineReference && !view.connected ? null : view.data;
  if (route.kind === "search" && mode !== "loading" && mode !== "error")
    return (
      <SearchScreen
        initialQuery={route.query}
        session={view.session}
        revision={view.revision}
        offline={mode === "offline" || !view.connected}
        canWrite={canWrite}
        dayTaskIds={data?.tasks.map((task) => task.id)}
        addToDay={(task) => act(task, "add-to-my-day")}
      />
    );
  if (mode === "loading")
    return (
      <p className="placeholder" role="status">
        Loading…
      </p>
    );
  if (mode === "error")
    return (
      <div className="empty">
        <h1>Could not open this view</h1>
        <p>{view.error}</p>
        <Button variant="outline" className="mobile-action" onClick={view.refresh}>
          Try again
        </Button>
        {route.kind === "calendar" && route.path !== "/calendar" && (
          <Button asChild variant="link" className="text-button">
            <a href="#calendar">Open today’s calendar</a>
          </Button>
        )}
      </div>
    );
  if (!data)
    return (
      <div className="empty">
        <h1>
          {{
            today: "My Day",
            week: "My Week",
            calendar: "Calendar",
            assigned: "Assigned to me",
            task: "Task",
            pad: "Personal pad",
            pages: "Pages",
            feeds: "Feeds",
          }[route.kind] ?? "Lists"}
        </h1>
        <p>
          {route.kind === "calendar"
            ? "Reconnect to view your calendar."
            : "This view has not been saved on this device. Reconnect to open it."}
        </p>
        <Button asChild variant="link" className="text-button">
          <a href="#my-day">Back to My Day</a>
        </Button>
      </div>
    );
  if (route.kind === "task") {
    return (
      <TaskDetail
        task={data}
        list={lists.find((list) => list.id === data.listId)}
        space={spaceOf(spaces, data.spaceId)}
        back={route.back}
        canWrite={canWrite}
        offline={mode === "offline"}
        act={act}
        edit={edit}
        send={save}
      />
    );
  }
  if (route.kind === "week") return <WeekAgenda week={data} />;
  if (route.kind === "calendar") return <CalendarAgenda agenda={data} spaces={spaces} selectedSpace={route.selectedSpace} />;
  if (route.kind === "feeds")
    return (
      <FeedViews
        feeds={data}
        id={route.id}
        manage={route.manage}
        session={view.session}
        loadArticles={readFeedArticles}
        canWrite={canWrite}
        save={save}
        backgroundPicker={backgroundPicker}
      />
    );
  if (route.kind === "lists")
    return (
      <>
        <nav className="list-shortcuts" aria-label="List shortcuts">
          <a className="back" href="#views">
            Saved views
          </a>
        </nav>
        <ListPicker spaces={data.spaces}>
          <StandardViewIcons />
        </ListPicker>
      </>
    );
  if (route.kind === "views") return <ViewPicker views={data} spaces={spaces} />;
  if (route.kind === "view" || route.kind === "standard") return <ViewResults data={data} route={route} canWrite={canWrite} act={act} />;
  if (route.kind === "pad" || route.kind === "pages")
    return (
      <ReadingView route={route} data={data} spaces={spaces} pages={view.pages} canWrite={canWrite} save={save} scenes={sceneOptions} />
    );

  const today = route.kind === "today";
  // A shared list carries its space and the caller's role there; a viewer reads it, as on the desktop.
  const space = today ? null : spaceOf(spaces, data.list.spaceId);
  const viewer = space?.isShared === true && space.role === VIEWER;
  const tasks = data.tasks;
  const open = tasks.filter((task) => !task.isTerminal);
  const closed = tasks.filter((task) => task.isTerminal);
  return (
    <>
      {today ? (
        <p className="date-label">
          <CalendarDays size={17} />
          {readDate(data.date, dateFormat)}
        </p>
      ) : (
        <a className="back" href="#lists">
          <ChevronLeft size={18} />
          Lists
        </a>
      )}
      <div className="screen-heading">
        <h1>{today ? "My Day" : data.list.name}</h1>
        <Badge variant="secondary" className="count">
          {open.length} open
        </Badge>
        {today && backgroundPicker}
      </div>
      {today && (
        <nav className="list-shortcuts" aria-label="Planning shortcuts">
          <a className="back" href="#week">
            My Week
          </a>
          <a className="back" href="#calendar">
            Calendar
          </a>
        </nav>
      )}
      {space?.isShared && (
        <p className={viewer ? "notice" : "reading-meta"} role={viewer ? "status" : undefined}>
          {space.name} · {roleSentence(space.role)}
        </p>
      )}
      {today && (
        <DayDisplayToggles
          display={display}
          toggle={toggleDisplay}
          sections={data.sections ?? []}
          dailyPage={Boolean(data.dailyPage)}
          diary={data.diary ?? []}
        />
      )}
      {today && data.meetings?.length > 0 && (
        <section className="meetings" aria-label="Meetings today">
          <h2>Meetings today</h2>
          <ol>
            {data.meetings.map((meeting) => {
              const url = [meeting.videoUrl, meeting.webUrl].find((value) => value?.startsWith("https://"));
              const time = meeting.allDay ? "All day" : `${meeting.start}–${meeting.end}`;
              return (
                <li key={meeting.id} style={{ borderLeftColor: meeting.color || undefined, opacity: meeting.busy ? 1 : 0.7 }}>
                  <span className="meeting-time">{time}</span>
                  <span className="meeting-title">{meeting.title}</span>
                  {url && (
                    <a href={url} target="_blank" rel="noopener noreferrer">
                      {meeting.videoUrl === url ? "Join" : "Open"}
                    </a>
                  )}
                </li>
              );
            })}
          </ol>
        </section>
      )}
      {!tasks.length && (
        <div className="empty">
          <div className="empty-icon">{today ? <CalendarDays /> : <List />}</div>
          <h2>{today ? "My Day is empty" : "This list is empty"}</h2>
          <p>
            {!lists.length && mode !== "offline"
              ? "Connect Chaos on your desktop and sync your Inbox to get started."
              : today
                ? "Open a task from Lists to add it to My Day."
                : viewer
                  ? "Tasks in this list will appear here."
                  : "Tasks you add to this list will appear here."}
          </p>
        </div>
      )}
      {!today && <PinnedTasks tasks={tasks} route={route} canWrite={canWrite} act={act} />}
      {today && display.dailyPage && data.dailyPage && <DailyPagePanel page={data.dailyPage} />}
      {today && display.diary && data.diary?.length > 0 && <DiaryPanel entries={data.diary} from={route.href} />}
      {today && mode === "ready" && <CarryDay key={data.date} date={data.date} canWrite={canWrite} save={save} />}
      {open.length > 0 && (
        <DayTasks
          tasks={open}
          sections={today ? (data.sections ?? []) : []}
          showSections={display.sections}
          renderList={(group) => (
            <TaskList
              tasks={group}
              route={route}
              canWrite={canWrite}
              act={act}
              move={
                today
                  ? (taskId, relativeTo, before) =>
                      save("/today/move", { date: data.date, taskId, relativeTo, before }, "My Day order updated.")
                  : undefined
              }
            />
          )}
        />
      )}
      {closed.length > 0 && (
        <section className="closed-tasks">
          <h2>
            {today ? "Finished" : "Closed"} <span>{closed.length}</span>
          </h2>
          <TaskList tasks={closed} route={route} canWrite={canWrite} act={act} />
        </section>
      )}
    </>
  );
}

function CarryDay({ date, canWrite, save }) {
  const previous = new Date(date + "T00:00:00Z");
  previous.setUTCDate(previous.getUTCDate() - 1);
  const yesterday = previous.toISOString().slice(0, 10);
  const [fromDate, setFromDate] = useState(yesterday);
  return (
    <details className="carry-day">
      <summary>Carry unfinished tasks</summary>
      <form
        onSubmit={(event) => {
          event.preventDefault();
          void save("/today/carry", { date, fromDate }, "Carry-forward complete.");
        }}
      >
        <Label htmlFor="carry-date">From date</Label>
        <Input
          id="carry-date"
          type="date"
          value={fromDate}
          onChange={(event) => setFromDate(event.target.value)}
          max={yesterday}
          required
        />
        <Button type="submit" variant="outline" className="mobile-action" disabled={!canWrite || !fromDate}>
          Carry to today
        </Button>
      </form>
    </details>
  );
}

applyTheme(defaultTheme);
/** A public link opens the read-only shared view with no sign-in; everything else is the app. */
function Root() {
  const [hash, setHash] = useState(() => location.hash);
  useEffect(() => {
    const changed = () => setHash(location.hash);
    addEventListener("hashchange", changed);
    return () => removeEventListener("hashchange", changed);
  }, []);
  return hash.startsWith("#share/") ? <PublicShare path={hash.slice("#share/".length)} sceneStyle={sceneBackgroundStyle} /> : <App />;
}

createRoot(document.getElementById("root")).render(<Root />);
