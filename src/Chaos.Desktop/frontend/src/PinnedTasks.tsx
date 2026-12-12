import { CalendarDays, Pin, PinOff } from "lucide-react";
import type { TaskResponse } from "#neoastra";
import { Button } from "@/components/ui/button";
import { Count, PriorityBadge, StatusBadge, isFinished } from "@/components/common";
import { cn } from "@/lib/utils";
import { DateText } from "./dates";

/** A list or project pins at most this many tasks; the host refuses a seventh, and the page never shows more. */
export const maxPinned = 6;

/**
 * The pinned tasks of one list, oldest pin first. Two devices can pin at the same moment and pass the limit, so the page
 * keeps to the first six; the rest stay ordinary rows until one of the six is unpinned.
 */
export function pinnedOf(tasks: readonly TaskResponse[]): TaskResponse[] {
  return tasks
    .filter((task) => task.pinnedAtUtc)
    .sort((a, b) => (a.pinnedAtUtc ?? "").localeCompare(b.pinnedAtUtc ?? "") || a.id.localeCompare(b.id))
    .slice(0, maxPinned);
}

/** The pinned tasks as rectangular cards across the top of a list or project page. */
export function PinnedTasks({
  tasks,
  busy,
  locked,
  selectedId,
  onOpen,
  onUnpin,
}: {
  tasks: TaskResponse[];
  busy: boolean;
  locked: boolean;
  selectedId: string | null;
  onOpen: (task: TaskResponse) => void;
  onUnpin: (task: TaskResponse) => void;
}) {
  if (tasks.length === 0) return null;
  return (
    <section aria-label="Pinned tasks" className="grid gap-2">
      <h3 className="flex items-center gap-1.5 px-1 text-xs font-semibold tracking-wider text-muted-foreground uppercase">
        <Pin aria-hidden="true" className="size-3.5" />
        <span>Pinned</span>
        <Count>
          {tasks.length} of {maxPinned}
        </Count>
      </h3>
      <ul className="grid gap-2 sm:grid-cols-2 xl:grid-cols-3">
        {tasks.map((task) => (
          <li
            key={task.id}
            data-pinned-task={task.id}
            className={cn(
              "group/pin relative flex min-h-24 flex-col gap-2 rounded-lg border bg-card p-3 pr-10 shadow-xs transition-colors hover:border-input",
              selectedId === task.id && "border-primary ring-1 ring-primary hover:border-primary",
            )}
          >
            <button
              type="button"
              className={cn(
                "w-fit max-w-full rounded-sm text-left font-medium [overflow-wrap:anywhere] outline-none hover:text-primary focus-visible:ring-[3px] focus-visible:ring-ring/50",
                isFinished(task.status) && "text-muted-foreground line-through",
              )}
              disabled={busy}
              onClick={() => onOpen(task)}
            >
              <span className="line-clamp-3">{task.title}</span>
            </button>
            <div className="mt-auto flex flex-wrap items-center gap-x-3 gap-y-1 text-xs text-muted-foreground">
              <StatusBadge status={task.status} />
              {task.dueDate ? (
                <DateText kind="due" date={task.dueDate} time={task.dueTime}>
                  <CalendarDays className="size-3.5" />
                </DateText>
              ) : task.plannedDate ? (
                <DateText kind="planned" date={task.plannedDate} time={task.plannedTime}>
                  <CalendarDays className="size-3.5" />
                </DateText>
              ) : null}
              <PriorityBadge priority={task.priority} />
            </div>
            <Button
              type="button"
              variant="ghost"
              size="icon-sm"
              className="absolute top-1.5 right-1.5 text-muted-foreground"
              disabled={locked}
              aria-label={`Unpin ${task.title}`}
              title="Unpin"
              onClick={() => onUnpin(task)}
            >
              <PinOff />
            </Button>
          </li>
        ))}
      </ul>
    </section>
  );
}
