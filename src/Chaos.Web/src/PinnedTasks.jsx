// React is imported for the component tests, which run under tsx's classic JSX transform.
import React from "react";
import { Pin, PinOff } from "lucide-react";
import { Button } from "@/components/ui/button";

/** A list pins at most this many tasks (the server refuses a seventh); the page keeps to the first six pins. */
export const MAX_PINNED = 6;

/** The pinned tasks of one list, oldest pin first, as the desktop orders them. */
export function pinnedOf(tasks) {
  return tasks
    .filter((task) => task.pinnedAt)
    .sort((a, b) => a.pinnedAt.localeCompare(b.pinnedAt) || a.id.localeCompare(b.id))
    .slice(0, MAX_PINNED);
}

const dueDate = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", timeZone: "UTC" });

/** The pinned tasks of a list as rectangular cards above its rows. Opening a card opens the task; the pin button unpins it. */
export function PinnedTasks({ tasks, route, canWrite, act }) {
  const pinned = pinnedOf(tasks);
  if (pinned.length === 0) return null;
  return (
    <section className="pinned-tasks" aria-labelledby="pinned-heading">
      <h2 id="pinned-heading">
        <Pin size={15} aria-hidden="true" /> Pinned{" "}
        <span>
          {pinned.length} of {MAX_PINNED}
        </span>
      </h2>
      <ul>
        {pinned.map((task) => (
          <li className={`pinned-card ${task.isTerminal ? "terminal" : ""}`} key={task.id}>
            <a className="pinned-link" href={`#task/${task.id}?from=${encodeURIComponent(route.href)}`}>
              <span className="pinned-title">{task.title}</span>
              {task.dueDate && <small className="due-date">Due {dueDate.format(new Date(task.dueDate + "T00:00:00Z"))}</small>}
            </a>
            <Button
              variant="ghost"
              size="icon"
              className="icon-button pinned-off"
              aria-label={`Unpin ${task.title}`}
              title="Unpin"
              disabled={!canWrite || task.canChange === false}
              onClick={() => act(task, "unpin")}
            >
              <PinOff size={16} />
            </Button>
          </li>
        ))}
      </ul>
    </section>
  );
}
