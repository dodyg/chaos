import { Fragment, useEffect, useState } from "react";
import { BookOpen, FileText, Rows3 } from "lucide-react";
import { Button } from "@/components/ui/button";
import { MarkdownNotes } from "./MarkdownNotes.jsx";

const storageKey = "chaos.myDay.display";
// As on the desktop: the diary starts hidden, the rest shown.
const defaultDisplay = { sections: true, dailyPage: true, diary: false };
const collapsedPageLength = 280;

/** The saved show/hide choices, with anything missing or unreadable falling back to the defaults. */
export function readDisplay(storage) {
  try {
    const saved = JSON.parse(storage?.getItem(storageKey) ?? "null");
    return Object.fromEntries(
      Object.entries(defaultDisplay).map(([key, value]) => [key, typeof saved?.[key] === "boolean" ? saved[key] : value]),
    );
  } catch {
    return { ...defaultDisplay };
  }
}

/** Which parts of My Day to show. Kept on this device, so it survives a reload. */
export function useDayDisplay() {
  const [display, setDisplay] = useState(() => readDisplay(globalThis.localStorage));
  useEffect(() => {
    try {
      globalThis.localStorage?.setItem(storageKey, JSON.stringify(display));
    } catch {
      // Storage can be full or blocked; the choice then lasts until the page is closed.
    }
  }, [display]);
  return [display, (key) => setDisplay((current) => ({ ...current, [key]: !current[key] }))];
}

/**
 * Splits open tasks (already in day order) into the unsectioned ones first, then one group per section in its own order.
 * A task naming a section the day does not have counts as unsectioned.
 */
export function groupBySection(sections, tasks) {
  const known = new Set(sections.map((section) => section.id));
  const groups = [{ section: null, tasks: [] }, ...sections.map((section) => ({ section, tasks: [] }))];
  const byId = new Map(groups.map((group) => [group.section?.id ?? "", group]));
  for (const task of tasks) byId.get(known.has(task.daySectionId) ? task.daySectionId : "").tasks.push(task);
  return groups;
}

/** Buttons that hide or show the sections, the daily page and the diary; only the parts this day has are offered. */
export function DayDisplayToggles({ display, toggle, sections, dailyPage, diary }) {
  const parts = [
    sections.length > 0 && ["sections", "Sections", Rows3, sections.length],
    dailyPage && ["dailyPage", "Daily page", FileText],
    diary.length > 0 && ["diary", "Diary", BookOpen, diary.length],
  ].filter(Boolean);
  if (parts.length === 0) return null;
  return (
    <div className="day-display" role="group" aria-label="My Day display">
      {parts.map(([key, label, Icon, count]) => (
        <Button
          key={key}
          type="button"
          size="sm"
          variant={display[key] ? "secondary" : "outline"}
          aria-pressed={display[key]}
          aria-label={label}
          title={(display[key] ? "Hide " : "Show ") + label.toLowerCase()}
          onClick={() => toggle(key)}
        >
          <Icon size={17} aria-hidden="true" />
          {count !== undefined && <span className="day-display-count">{count}</span>}
        </Button>
      ))}
    </div>
  );
}

/** The open tasks, under their section headings when sections are shown, otherwise as one list. `renderList` draws a group of tasks. */
export function DayTasks({ tasks, sections, showSections, renderList }) {
  if (!showSections || sections.length === 0) return renderList(tasks);
  return groupBySection(sections, tasks).map((group) =>
    group.section ? (
      <section className="day-section" key={group.section.id} aria-label={group.section.name}>
        <h2>
          {group.section.name} <span>{group.tasks.length}</span>
        </h2>
        {group.tasks.length > 0 ? renderList(group.tasks) : <p className="reading-meta">No open tasks.</p>}
      </section>
    ) : (
      group.tasks.length > 0 && <Fragment key="unsectioned">{renderList(group.tasks)}</Fragment>
    ),
  );
}

/** The day's daily page. A long page is cut short until the person asks for the rest. */
export function DailyPagePanel({ page }) {
  const long = page.markdown.length > collapsedPageLength;
  const [expanded, setExpanded] = useState(false);
  return (
    <section className="day-panel daily-page" aria-label="Daily page">
      <div className="day-panel-heading">
        <h2>Daily page</h2>
        <a href={`#pages/${page.id}`}>Open daily page</a>
      </div>
      <div className={long && !expanded ? "daily-page-body clipped" : "daily-page-body"}>
        <MarkdownNotes>{page.markdown}</MarkdownNotes>
      </div>
      {long && (
        <Button type="button" variant="ghost" size="sm" aria-expanded={expanded} onClick={() => setExpanded((value) => !value)}>
          {expanded ? "Show less" : "Show more"}
        </Button>
      )}
    </section>
  );
}

/** What the person wrote in task diaries during the day, oldest first, each under its local time and task. */
export function DiaryPanel({ entries, from }) {
  return (
    <section className="day-panel day-diary" aria-label="Diary updates">
      <h2>
        Diary updates <span>{entries.length}</span>
      </h2>
      <ol>
        {entries.map((entry) => (
          <li key={entry.id}>
            <div className="day-diary-meta">
              <time dateTime={entry.at}>{entry.localTime}</time>
              <a href={`#task/${entry.taskId}?from=${encodeURIComponent(from)}`}>{entry.taskTitle}</a>
            </div>
            <MarkdownNotes>{entry.markdown}</MarkdownNotes>
          </li>
        ))}
      </ol>
    </section>
  );
}
