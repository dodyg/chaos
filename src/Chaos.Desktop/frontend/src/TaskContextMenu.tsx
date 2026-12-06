import React from "react";
import { ContextMenu } from "radix-ui";
import type { TaskResponse } from "#neoastra";
import { isFinished, label, statuses } from "@/components/common";
import { CategoryMenuItems, type Category } from "./category";
import type { DaySection } from "./daySections";
import { QuickDiaryDialog, QuickDiaryMenuItem } from "./QuickDiary";
import { useSpaceRole } from "./Sharing";
import { PrioritySubmenu, TaskSubmenu } from "./TaskSubmenu";

const itemClass = "cursor-default rounded-sm px-2 py-1.5 outline-none data-[highlighted]:bg-accent data-[disabled]:opacity-50";

export function TaskContextMenu({
  task,
  busy,
  onAddToMyDay,
  onSetStatus,
  onSetCategory,
  onSetPriority,
  sections,
  sectionId = null,
  onSetSection,
  onDiaryAdded,
  children,
}: {
  task: TaskResponse;
  busy: boolean;
  onAddToMyDay?: (task: TaskResponse) => void;
  onSetStatus?: (task: TaskResponse, status: string) => void;
  onSetCategory?: (task: TaskResponse, category: Category) => void;
  onSetPriority?: (task: TaskResponse, priority: string) => void;
  sections?: readonly DaySection[];
  sectionId?: string | null;
  onSetSection?: (taskId: string, sectionId: string | null) => void;
  onDiaryAdded?: () => void;
  children: React.ReactElement;
}) {
  const [diaryOpen, setDiaryOpen] = React.useState(false);
  const { canEdit } = useSpaceRole(task.spaceId);
  const locked = busy || !canEdit;
  const canMove = sections && sections.length > 0 && onSetSection;
  const finished = isFinished(task.status);
  return (
    <>
      {diaryOpen && <QuickDiaryDialog task={task} canChangeTask={canEdit} onClose={() => setDiaryOpen(false)} onAdded={onDiaryAdded} />}
      <ContextMenu.Root>
        <ContextMenu.Trigger asChild>{children}</ContextMenu.Trigger>
        <ContextMenu.Portal>
          <ContextMenu.Content
            aria-label={`Actions for ${task.title}`}
            className="z-50 min-w-44 rounded-md border bg-popover p-1 text-sm text-popover-foreground shadow-lg"
          >
            {!finished && onAddToMyDay && (
              <ContextMenu.Item disabled={busy} className={itemClass} onSelect={() => onAddToMyDay(task)}>
                Add to My Day
              </ContextMenu.Item>
            )}
            <QuickDiaryMenuItem
              busy={busy}
              separator={!!(onSetStatus || onSetCategory || onSetPriority || canMove)}
              onSelect={() => setDiaryOpen(true)}
            />
            {onSetStatus && (
              <TaskSubmenu label="Set status" disabled={locked}>
                {(finished ? ["NotStarted"] : statuses.filter((status) => status !== "Done")).map((status) => (
                  <ContextMenu.Item
                    key={status}
                    disabled={locked || status === task.status}
                    className={itemClass}
                    onSelect={() => onSetStatus(task, status)}
                  >
                    {finished ? "Reopen (previous status)" : label(status)}
                  </ContextMenu.Item>
                ))}
              </TaskSubmenu>
            )}
            {onSetPriority && (
              <PrioritySubmenu priority={task.priority} disabled={locked} onSelect={(priority) => onSetPriority(task, priority)} />
            )}
            {onSetCategory && (
              <TaskSubmenu label="Category" disabled={locked}>
                <CategoryMenuItems category={task.category} busy={locked} onSelect={(category) => onSetCategory(task, category)} />
              </TaskSubmenu>
            )}
            {canMove && (
              <TaskSubmenu label="Move to section" disabled={busy}>
                {[{ id: null, name: "No section" }, ...sections].map((section) => (
                  <ContextMenu.Item
                    key={section.id ?? "none"}
                    disabled={busy || section.id === sectionId}
                    className={itemClass}
                    onSelect={() => onSetSection(task.id, section.id)}
                  >
                    {section.name}
                  </ContextMenu.Item>
                ))}
              </TaskSubmenu>
            )}
          </ContextMenu.Content>
        </ContextMenu.Portal>
      </ContextMenu.Root>
    </>
  );
}
