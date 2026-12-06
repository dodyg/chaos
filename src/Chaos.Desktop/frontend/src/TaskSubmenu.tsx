import React from "react";
import { ChevronRight } from "lucide-react";
import { ContextMenu } from "radix-ui";
import { label, priorities } from "@/components/common";

export function TaskSubmenu({ label, disabled, children }: { label: string; disabled: boolean; children: React.ReactNode }) {
  return (
    <ContextMenu.Sub>
      <ContextMenu.SubTrigger
        disabled={disabled}
        className="flex cursor-default items-center justify-between gap-2 rounded-sm px-2 py-1.5 outline-none data-[disabled]:opacity-50 data-[highlighted]:bg-accent data-[state=open]:bg-accent"
      >
        {label}
        <ChevronRight aria-hidden="true" className="size-3.5" />
      </ContextMenu.SubTrigger>
      <ContextMenu.Portal>
        <ContextMenu.SubContent className="z-50 max-h-[var(--radix-context-menu-content-available-height)] min-w-44 overflow-y-auto rounded-md border bg-popover p-1 text-sm text-popover-foreground shadow-lg">
          {children}
        </ContextMenu.SubContent>
      </ContextMenu.Portal>
    </ContextMenu.Sub>
  );
}

export function PrioritySubmenu({
  priority,
  disabled,
  onSelect,
}: {
  priority: string;
  disabled: boolean;
  onSelect: (priority: string) => void;
}) {
  return (
    <TaskSubmenu label="Set Priority" disabled={disabled}>
      {priorities.map((value) => (
        <ContextMenu.Item
          key={value}
          disabled={disabled || value === priority}
          className="cursor-default rounded-sm px-2 py-1.5 outline-none data-[highlighted]:bg-accent data-[disabled]:opacity-50"
          onSelect={() => onSelect(value)}
        >
          {label(value)}
        </ContextMenu.Item>
      ))}
    </TaskSubmenu>
  );
}

export function SectionSubmenu({
  sections,
  sectionId,
  disabled,
  onSelect,
}: {
  sections: readonly { id: string; name: string }[];
  sectionId: string | null;
  disabled: boolean;
  onSelect: (sectionId: string | null) => void;
}) {
  return (
    <TaskSubmenu label="Move to section" disabled={disabled}>
      {[{ id: null, name: "No section" }, ...sections].map((section) => (
        <ContextMenu.Item
          key={section.id ?? "none"}
          disabled={disabled || section.id === sectionId}
          className="cursor-default rounded-sm px-2 py-1.5 outline-none data-[highlighted]:bg-accent data-[disabled]:opacity-50"
          onSelect={() => onSelect(section.id)}
        >
          {section.name}
        </ContextMenu.Item>
      ))}
    </TaskSubmenu>
  );
}
