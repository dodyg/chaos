import React from "react";
import {
  AlarmClock,
  BookOpen,
  CalendarCheck,
  CalendarDays,
  ChevronLeft,
  ChevronRight,
  CircleCheck,
  Handshake,
  FolderInput,
  Hourglass,
  Pencil,
  Plus,
  Trash2,
  StickyNote,
  User,
  Ellipsis,
  Globe,
  Image as ImageIcon,
  Lock,
  LockOpen,
} from "lucide-react";
import { MarkdownNotes } from "./MarkdownNotes.jsx";
import DrawingView from "./DrawingView.jsx";
import { TaskList } from "./TaskViews.jsx";
import { pageContent } from "./pageContent.js";
import { PageEditDialog } from "./PageEditDialog.jsx";
import { PageCreateDialog, PageDeleteDialog, PageMoveDialog } from "./PageDialogs.jsx";
import { Button } from "@/components/ui/button";
import { isLocked } from "../../Chaos.Desktop/frontend/src/lock";
import { LockDialog, UnlockForm } from "./LockViews.jsx";
import { PublicBanner, ShareDialog } from "./ShareViews.jsx";
import { PageBackgroundDialog } from "./PageBackground.jsx";

const audioFile = /\.(webm|ogg|oga|opus|mp3|m4a|aac|wav|flac)$/i;
export const isAudioFile = (name) => audioFile.test(name ?? "");

/** An audio attachment (a voice note) with the browser's own player; if it will not play, the file opens as a link instead. */
export function AudioAttachment({ file }) {
  const [failed, setFailed] = React.useState(false);
  const url = `/v1/web/attachments/${file.id}`;
  return (
    <div className="audio-attachment">
      <span className="row-title">{file.name}</span>
      {failed ? (
        <a className="list-row" href={url} target="_blank" rel="noopener noreferrer">
          Open the recording
        </a>
      ) : (
        <audio controls preload="metadata" src={url} aria-label={file.name} onError={() => setFailed(true)} />
      )}
    </div>
  );
}

const shortDate = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", timeZone: "UTC" });
const readDate = (date) => shortDate.format(new Date(date + "T00:00:00Z"));
/** How many pages sit under this one, at any depth. */
function descendantCount(id, pages) {
  const seen = new Set([id]);
  for (let grew = true; grew;) {
    grew = false;
    for (const page of pages) if (page.parentId && seen.has(page.parentId) && !seen.has(page.id)) (seen.add(page.id), (grew = true));
  }
  return seen.size - 1;
}
const isSharedSpace = (spaces, id) => spaces.find((space) => space.id === id)?.isShared === true;
const spaceName = (spaces, id) => spaces.find((space) => space.id === id)?.name ?? "Personal";

export const standardViews = {
  today: { title: "Today", icon: CalendarCheck },
  upcoming: { title: "Upcoming", icon: CalendarDays },
  overdue: { title: "Overdue", icon: AlarmClock },
  waiting: { title: "Waiting", icon: Hourglass },
  "recently-completed": { title: "Recently completed", icon: CircleCheck },
  assigned: { title: "Assigned to me", icon: User },
  delegated: { title: "Delegated by me", icon: Handshake },
};

/** The seven standard views as a row of icons; each has its name as a label and tooltip. Inside a view, `current` marks where you are. */
export function StandardViewIcons({ current }) {
  return (
    <nav className="standard-icons" aria-label="Standard views">
      {Object.entries(standardViews).map(([name, { title, icon: Icon }]) => (
        <a key={name} href={`#standard/${name}`} aria-label={title} title={title} aria-current={name === current ? "page" : undefined}>
          <Icon size={20} aria-hidden="true" />
        </a>
      ))}
    </nav>
  );
}

function groupBySpace(items, spaces) {
  const groups = new Map();
  for (const item of items) {
    const id = item.spaceId ?? "";
    if (!groups.has(id)) groups.set(id, []);
    groups.get(id).push(item);
  }
  return [...groups]
    .map(([id, entries]) => [id, spaceName(spaces, id), entries])
    .sort((a, b) => spaces.findIndex((space) => space.id === a[0]) - spaces.findIndex((space) => space.id === b[0]));
}

export function ViewPicker({ views, spaces }) {
  return (
    <>
      <a className="back" href="#lists">
        Lists
      </a>
      <div className="screen-heading">
        <h1>Saved views</h1>
      </div>
      {views.length === 0 && <p className="reading-meta">Saved views from desktop appear here.</p>}
      {groupBySpace(views, spaces).map(([id, name, items]) => (
        <section className="page-section" key={id}>
          <h2>{name}</h2>
          <ul className="rows">
            {items.map((item) => (
              <li key={item.id}>
                <a className="list-row" href={`#view/${item.id}`}>
                  {item.name}
                </a>
              </li>
            ))}
          </ul>
        </section>
      ))}
    </>
  );
}

export function ViewResults({ data, route, canWrite, act }) {
  const standard = route.kind === "standard";
  const title = standard ? standardViews[route.name].title : data.view.name;
  const back = standard ? { href: "#lists", text: "Lists" } : { href: "#views", text: "Saved views" };
  const href = standard ? `#standard/${route.name}` : `#view/${data.view.id}`;
  const { tasks, offset, total } = data;
  return (
    <>
      <a className="back" href={back.href}>
        {back.text}
      </a>
      <div className="screen-heading">
        <h1>{title}</h1>
      </div>
      {standard && <StandardViewIcons current={route.name} />}
      {tasks.length ? (
        <TaskList tasks={tasks} route={route} canWrite={canWrite} act={act} />
      ) : (
        <p className="reading-meta">{total ? "There are no results on this page." : "No tasks match this view."}</p>
      )}
      {(offset > 0 || offset + tasks.length < total) && (
        <nav className="list-shortcuts" aria-label="Result pages">
          {offset > 0 && (
            <a className="back" href={`${href}?offset=${Math.max(0, offset - 100)}`}>
              Previous
            </a>
          )}
          {offset + tasks.length < total && tasks.length > 0 && (
            <a className="back" href={`${href}?offset=${offset + tasks.length}`}>
              Next
            </a>
          )}
        </nav>
      )}
    </>
  );
}

function pageHierarchy(pages) {
  const byId = new Map(pages.map((page) => [page.id, page]));
  const parents = new Map();
  const children = new Map();
  const directParent = (page) => {
    const parent = byId.get(page.parentId);
    return !page.dailyDate && parent && !parent.dailyDate && parent.spaceId === page.spaceId ? parent : undefined;
  };
  for (const page of pages) {
    const parent = directParent(page);
    if (!parent) continue;
    const visited = new Set();
    let ancestor = parent;
    while (ancestor && ancestor.id !== page.id && !visited.has(ancestor.id)) {
      visited.add(ancestor.id);
      ancestor = directParent(ancestor);
    }
    // Keep pages in a broken loop reachable from the index.
    if (ancestor?.id === page.id) continue;
    parents.set(page.id, parent);
    if (!children.has(parent.id)) children.set(parent.id, []);
    children.get(parent.id).push(page);
  }
  return { parents, children };
}

export function ReadingView({ route, data, spaces, pages, canWrite = false, save, scenes = [] }) {
  const [editing, setEditing] = React.useState(false);
  const [dialog, setDialog] = React.useState(null);
  // The commands stay hidden so the page has the room; each page starts with them hidden.
  const [actionsOpen, setActionsOpen] = React.useState(false);
  React.useEffect(() => setActionsOpen(false), [route.id]);
  // The text of a locked page or note once its password has been entered. It lives only in this component, so leaving closes it again.
  const [opened, setOpened] = React.useState(null);
  React.useEffect(() => setOpened(null), [route.id]);
  const isPad = route.kind === "pad";
  const label = isPad ? "Pad" : "Pages";
  const selected = route.id ? data : null;
  const isDailyPage = Boolean(selected?.dailyDate);
  const daily = Boolean(route.daily);
  const items = route.id ? [] : data;
  const { parents, children } = pageHierarchy(isPad ? [] : route.id ? (pages ?? []) : items);
  const parent = selected && parents.get(selected.id);
  const subpages = (selected && children.get(selected.id)) ?? [];
  const isDrawing = isPad && selected?.kind === 1;
  const locked = Boolean(selected) && !isDrawing && isLocked(selected.markdown);
  const unlocked = locked && opened?.id === selected.id ? opened : null;
  const plain = locked ? (unlocked ? unlocked.text : "") : (selected?.markdown ?? "");
  const markdown = selected ? (isPad ? plain : pageContent(plain).body) : "";
  const title = (item) =>
    isPad
      ? item.kind === 1
        ? "Drawing"
        : isLocked(item.markdown)
          ? "Locked note"
          : item.markdown
              .split("\n")
              .map((line) => line.replace(/!?\[([^\]]*)\]\(chaos:attachment\/[0-9a-fA-F-]+\)/g, "$1").replace(/^\s*#+\s*/, ""))
              .find((line) => line.trim())
              ?.slice(0, 100) || "Empty note"
      : item.title || "Untitled";
  const rows = (entries) =>
    entries.length > 0 && (
      <ul className="rows">
        {entries.map((item) => {
          const count = children.get(item.id)?.length;
          const marks = [
            isPad
              ? item.isArchived && "Archived"
              : item.dailyDate
                ? readDate(item.dailyDate)
                : isLocked(item.markdown)
                  ? "Locked"
                  : count && (count === 1 ? "1 subpage" : `${count} subpages`),
            item.publicPath && "Public",
          ].filter(Boolean);
          const subtitle = marks.join(" · ");
          return (
            <li key={item.id}>
              <a className="list-row" href={`#${route.kind}/${item.id}`}>
                <span className="list-icon">{isPad ? <StickyNote /> : item.dailyDate ? <CalendarDays /> : <BookOpen />}</span>
                <span className="row-title">
                  {title(item)}
                  {subtitle && <small>{subtitle}</small>}
                </span>
                <ChevronRight className="row-arrow" size={18} />
              </a>
            </li>
          );
        })}
      </ul>
    );
  if (route.id)
    return (
      <>
        <a className="back" href={route.back ?? (parent ? `#pages/${parent.id}` : isDailyPage ? "#pages/daily" : `#${route.kind}`)}>
          <ChevronLeft size={18} />
          {route.back ? "Search" : parent ? title(parent) : isDailyPage ? "Daily pages" : label}
        </a>
        {selected ? (
          <>
            <div className="screen-heading task-heading">
              <h1>{title(unlocked && isPad ? { ...selected, markdown: unlocked.text } : selected)}</h1>
            </div>
            {selected.spaceId && <p className="reading-meta">{spaceName(spaces, selected.spaceId)}</p>}
            {route.back && parent && (
              <p className="reading-meta">
                In <a href={`#pages/${parent.id}`}>{title(parent)}</a>
              </p>
            )}
            {isPad && selected.isArchived && <p className="reading-meta">Archived</p>}
            {selected.publicPath && (
              <PublicBanner
                path={selected.publicPath}
                noun={isPad ? "note" : "page"}
                locked={locked}
                canChange={Boolean(selected.canChange && save)}
                onStop={() => setDialog("unshare")}
              />
            )}
            {selected.canChange && save && (
              <button
                type="button"
                className="page-actions-toggle"
                aria-expanded={actionsOpen}
                aria-controls="page-actions"
                onClick={() => setActionsOpen((open) => !open)}
              >
                <Ellipsis size={17} aria-hidden="true" />
                {actionsOpen ? "Hide actions" : "Actions"}
              </button>
            )}
            {selected.canChange && save && actionsOpen && (
              <div className="page-actions" id="page-actions">
                {/* A drawing is not text, so it can be deleted but not edited here. */}
                {!isDrawing && (!locked || unlocked) && (
                  <Button variant="outline" className="mobile-action" disabled={!canWrite} onClick={() => setEditing(true)}>
                    <Pencil size={17} />
                    {isPad ? "Edit note" : "Edit page"}
                  </Button>
                )}
                {!isDrawing && !locked && (
                  <Button variant="outline" className="mobile-action" disabled={!canWrite} onClick={() => setDialog("lock")}>
                    <Lock size={17} />
                    Lock
                  </Button>
                )}
                {!isPad && !locked && scenes.length > 0 && (
                  <Button variant="outline" className="mobile-action" disabled={!canWrite} onClick={() => setDialog("background")}>
                    <ImageIcon size={17} />
                    Background
                  </Button>
                )}
                {!isDrawing && !selected.publicPath && (
                  <Button variant="outline" className="mobile-action" disabled={!canWrite} onClick={() => setDialog("share")}>
                    <Globe size={17} />
                    Share publicly
                  </Button>
                )}
                {unlocked && (
                  <Button variant="outline" className="mobile-action" disabled={!canWrite} onClick={() => setDialog("unlock")}>
                    <LockOpen size={17} />
                    Remove lock
                  </Button>
                )}
                {!isPad && !selected.dailyDate && (
                  <Button variant="outline" className="mobile-action" disabled={!canWrite} onClick={() => setDialog("move")}>
                    <FolderInput size={17} />
                    Move
                  </Button>
                )}
                <Button variant="outline" className="mobile-action" disabled={!canWrite} onClick={() => setDialog("delete")}>
                  <Trash2 size={17} />
                  Delete
                </Button>
                {!isPad && !selected.dailyDate && !isSharedSpace(spaces, selected.spaceId) && (
                  <Button variant="outline" className="mobile-action" disabled={!canWrite} onClick={() => setDialog("subpage")}>
                    <Plus size={17} />
                    Subpage
                  </Button>
                )}
              </div>
            )}
            {dialog === "delete" && (
              <PageDeleteDialog
                page={selected}
                pad={isPad}
                subpages={isPad ? 0 : descendantCount(selected.id, pages ?? [])}
                disabled={!canWrite}
                onCancel={() => setDialog(null)}
                send={save}
              />
            )}
            {dialog === "background" && (
              <PageBackgroundDialog page={selected} scenes={scenes} disabled={!canWrite} onCancel={() => setDialog(null)} send={save} />
            )}
            {(dialog === "share" || dialog === "unshare") && (
              <ShareDialog
                page={selected}
                pad={isPad}
                stopping={dialog === "unshare"}
                locked={locked}
                disabled={!canWrite}
                onCancel={() => setDialog(null)}
                send={save}
              />
            )}
            {(dialog === "lock" || dialog === "unlock") && (
              <LockDialog
                page={selected}
                text={dialog === "lock" ? selected.markdown : unlocked.text}
                pad={isPad}
                removing={dialog === "unlock"}
                disabled={!canWrite}
                onCancel={() => setDialog(null)}
                send={save}
                onDone={(key) => setOpened(key ? { id: selected.id, text: selected.markdown, key } : null)}
              />
            )}
            {dialog === "move" && (
              <PageMoveDialog page={selected} pages={pages ?? []} disabled={!canWrite} onCancel={() => setDialog(null)} send={save} />
            )}
            {dialog === "subpage" && (
              <PageCreateDialog parent={selected} disabled={!canWrite} onCancel={() => setDialog(null)} send={save} />
            )}
            {editing && (
              <PageEditDialog
                key={selected.id}
                page={unlocked ? { ...selected, markdown: unlocked.text } : selected}
                pad={isPad}
                disabled={!canWrite}
                onCancel={() => setEditing(false)}
                send={save}
                lockKey={unlocked?.key ?? null}
                onSaved={(text) => unlocked && setOpened({ ...unlocked, text })}
              />
            )}
            {isPad && selected.kind === 1 ? (
              selected.strokes ? (
                <DrawingView strokes={selected.strokes} width={selected.drawingWidth} height={selected.drawingHeight} />
              ) : (
                <p className="reading-meta">This drawing has not synced yet.</p>
              )
            ) : locked && !unlocked ? (
              <UnlockForm key={selected.id} envelope={selected.markdown} onOpen={(result) => setOpened({ id: selected.id, ...result })} />
            ) : markdown.trim() ? (
              <MarkdownNotes>{markdown}</MarkdownNotes>
            ) : (
              <p className="reading-meta">No content.</p>
            )}
            {selected.attachments?.length > 0 && (
              <section className="page-section">
                <h2>Attachments</h2>
                <ul className="rows">
                  {selected.attachments.map((file) => (
                    <li key={file.id}>
                      {isAudioFile(file.name) ? (
                        <AudioAttachment file={file} />
                      ) : (
                        <a className="list-row" href={`/v1/web/attachments/${file.id}`} target="_blank" rel="noopener noreferrer">
                          {file.name}
                        </a>
                      )}
                    </li>
                  ))}
                </ul>
              </section>
            )}
            {subpages.length > 0 && (
              <section className="page-section" aria-label="Subpages">
                <h2>Subpages</h2>
                {rows(subpages)}
              </section>
            )}
          </>
        ) : (
          <div className="empty">
            <h1>Item unavailable</h1>
            <p>It may have been deleted or is no longer synced.</p>
          </div>
        )}
      </>
    );
  // Pages and daily pages are separate screens, so each list holds only its own kind.
  const shown = isPad ? items : items.filter((item) => Boolean(item.dailyDate) === daily);
  const groups = groupBySpace(shown, spaces);
  return (
    <>
      <div className="screen-heading">
        <h1>{label}</h1>
        {!isPad && !daily && save && (
          <Button variant="outline" size="sm" disabled={!canWrite} onClick={() => setDialog("new")}>
            <Plus size={16} />
            New page
          </Button>
        )}
      </div>
      {!isPad && (
        <nav className="page-tabs" aria-label="Pages">
          <a href="#pages" aria-current={daily ? undefined : "page"}>
            <BookOpen size={16} />
            Pages
          </a>
          <a href="#pages/daily" aria-current={daily ? "page" : undefined}>
            <CalendarDays size={16} />
            Daily pages
          </a>
        </nav>
      )}
      {dialog === "new" && <PageCreateDialog parent={null} disabled={!canWrite} onCancel={() => setDialog(null)} send={save} />}
      {shown.length === 0 && (
        <p className="reading-meta">{isPad ? "No synced notes yet." : daily ? "No daily pages yet." : "No synced pages yet."}</p>
      )}
      {groups.map(([id, name, entries]) => (
        <section className="page-section" key={id}>
          <h2>{name}</h2>
          {isPad
            ? rows(entries)
            : daily
              ? rows([...entries].sort((a, b) => b.dailyDate.localeCompare(a.dailyDate)))
              : rows(entries.filter((item) => !parents.has(item.id)))}
        </section>
      ))}
    </>
  );
}
