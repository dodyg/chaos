import React from "react";
import { BookOpen, CalendarDays, ChevronLeft, ChevronRight, StickyNote } from "lucide-react";
import { MarkdownNotes } from "./MarkdownNotes.jsx";
import DrawingView from "./DrawingView.jsx";
import { TaskList } from "./TaskViews.jsx";
import { pageContent } from "./pageContent.js";

const shortDate = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", timeZone: "UTC" });
const readDate = (date) => shortDate.format(new Date(date + "T00:00:00Z"));
const spaceName = (spaces, id) => spaces.find((space) => space.id === id)?.name ?? "Personal";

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
  const { view, tasks, offset, total } = data;
  return (
    <>
      <a className="back" href="#views">
        Saved views
      </a>
      <div className="screen-heading">
        <h1>{view.name}</h1>
      </div>
      {tasks.length ? (
        <TaskList tasks={tasks} route={route} canWrite={canWrite} act={act} />
      ) : (
        <p className="reading-meta">{total ? "There are no results on this page." : "No tasks match this view."}</p>
      )}
      {(offset > 0 || offset + tasks.length < total) && (
        <nav className="reference-pagination" aria-label="Saved view results">
          {offset > 0 && (
            <a className="back" href={`#view/${view.id}?offset=${Math.max(0, offset - 100)}`}>
              Previous
            </a>
          )}
          {offset + tasks.length < total && tasks.length > 0 && (
            <a className="back" href={`#view/${view.id}?offset=${offset + tasks.length}`}>
              Next
            </a>
          )}
        </nav>
      )}
    </>
  );
}

export function ReadingView({ route, data, spaces }) {
  const isPad = route.kind === "pad";
  const label = isPad ? "Pad" : "Pages";
  const selected = route.id ? data : null;
  const items = route.id ? [] : data;
  const markdown = selected ? (isPad ? selected.markdown : pageContent(selected.markdown).body) : "";
  const title = (item) =>
    isPad
      ? item.kind === 1
        ? "Drawing"
        : item.markdown
            .split("\n")
            .map((line) => line.replace(/!?\[([^\]]*)\]\(chaos:attachment\/[0-9a-fA-F-]+\)/g, "$1").replace(/^\s*#+\s*/, ""))
            .find((line) => line.trim())
            ?.slice(0, 100) || "Empty note"
      : item.title || "Untitled";
  if (route.id)
    return (
      <>
        <a className="back" href={route.back ?? `#${route.kind}`}>
          <ChevronLeft size={18} />
          {route.back ? "Search" : label}
        </a>
        {selected ? (
          <>
            <div className="screen-heading task-heading">
              <h1>{title(selected)}</h1>
            </div>
            {selected.spaceId && <p className="reading-meta">{spaceName(spaces, selected.spaceId)}</p>}
            {isPad && selected.isArchived && <p className="reading-meta">Archived</p>}
            {isPad && selected.kind === 1 ? (
              selected.strokes ? (
                <DrawingView strokes={selected.strokes} width={selected.drawingWidth} height={selected.drawingHeight} />
              ) : (
                <p className="reading-meta">This drawing has not synced yet.</p>
              )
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
                      <a className="list-row" href={`/v1/web/attachments/${file.id}`} target="_blank" rel="noopener noreferrer">
                        {file.name}
                      </a>
                    </li>
                  ))}
                </ul>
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
  const byId = new Map(items.map((item) => [item.id, item]));
  const location = (item) => {
    if (item.dailyDate) return `Daily page - ${readDate(item.dailyDate)}`;
    const parents = [],
      seen = new Set([item.id]);
    let parent = byId.get(item.parentId);
    while (parent && !seen.has(parent.id)) {
      seen.add(parent.id);
      parents.unshift(parent.title || "Untitled");
      parent = byId.get(parent.parentId);
    }
    return parents.join(" / ");
  };
  const rows = (entries) =>
    entries.length > 0 && (
      <ul className="rows">
        {entries.map((item) => (
          <li key={item.id}>
            <a className="list-row" href={`#${route.kind}/${item.id}`}>
              <span className="list-icon">{isPad ? <StickyNote /> : item.dailyDate ? <CalendarDays /> : <BookOpen />}</span>
              <span className="row-title">
                {title(item)}
                {(isPad ? item.isArchived : location(item)) && <small>{isPad ? "Archived" : location(item)}</small>}
              </span>
              <ChevronRight className="row-arrow" size={18} />
            </a>
          </li>
        ))}
      </ul>
    );
  const groups = groupBySpace(items, spaces);
  return (
    <>
      <div className="screen-heading">
        <h1>{label}</h1>
      </div>
      {items.length === 0 && <p className="reading-meta">No synced {isPad ? "notes" : "pages"} yet.</p>}
      {groups.map(([id, name, entries]) => (
        <section className="page-section" key={id}>
          <h2>{name}</h2>
          {isPad ? (
            rows(entries)
          ) : (
            <>
              {rows(entries.filter((item) => !item.dailyDate))}
              {entries.some((item) => item.dailyDate) && (
                <>
                  <h3>Daily pages</h3>
                  {rows(entries.filter((item) => item.dailyDate).sort((a, b) => b.dailyDate.localeCompare(a.dailyDate)))}
                </>
              )}
            </>
          )}
        </section>
      ))}
    </>
  );
}
