import React, { useEffect, useRef, useState } from "react";
import { BookOpen, ChevronLeft, ListTodo, Plus, StickyNote, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { NativeSelect, NativeSelectOption } from "@/components/ui/native-select";
import { useSubmissionId } from "./PlanningViews.jsx";
import { spaceOf } from "./TaskViews.jsx";
import { MarkdownField } from "./MarkdownField.jsx";

const kinds = {
  task: { label: "Task", heading: "New task", Icon: ListTodo },
  pad: { label: "Pad note", heading: "Personal pad", Icon: StickyNote },
  daily: { label: "Daily page", heading: "Daily page entry", Icon: BookOpen },
};

export function Capture({ lists, spaces, listId, hasWritableList, disabled, onCancel, onSubmit }) {
  const dialog = useRef(null);
  const [idFor] = useSubmissionId();
  // null shows the chooser; picking a kind opens its form.
  const [kind, setKind] = useState(null);
  const [markdown, setMarkdown] = useState("");
  const [error, setError] = useState(null);
  const [title, setTitle] = useState("");
  const [list, setList] = useState(lists.find((item) => item.id === listId)?.id ?? lists.find((item) => item.isInbox)?.id ?? "");
  const [planned, setPlanned] = useState("");
  useEffect(() => {
    dialog.current.showModal();
  }, []);

  async function submit(event) {
    event.preventDefault();
    const cleaned = title.trim();
    if (disabled) return;
    if (kind === "task" && (!cleaned || Array.from(cleaned).length > 500)) {
      setError("Enter a task title of up to 500 characters.");
      return;
    }
    setError(null);
    const input = kind === "task" ? { title: cleaned, listId: list || null, plannedDate: planned || null } : { markdown };
    const saved = await onSubmit(kind, { ...input, requestId: idFor([kind, input]) });
    if (!saved) setError("Could not confirm the save. Try again when connected.");
  }

  return (
    <dialog ref={dialog} className="composer" aria-labelledby="capture-heading" onCancel={onCancel}>
      <form onSubmit={submit}>
        <div className="composer-heading">
          {kind && (
            <Button
              type="button"
              variant="ghost"
              size="icon"
              className="icon-button"
              aria-label="Back to capture choices"
              onClick={() => {
                setKind(null);
                setError(null);
              }}
            >
              <ChevronLeft />
            </Button>
          )}
          <h2 id="capture-heading">{kind ? kinds[kind].heading : "Capture"}</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
            <X />
          </Button>
        </div>
        {!kind ? (
          <div className="capture-choices">
            {Object.entries(kinds).map(([key, { label, Icon }]) => (
              <button key={key} type="button" disabled={key === "task" && !hasWritableList} onClick={() => setKind(key)}>
                <Icon size={30} />
                {label}
              </button>
            ))}
          </div>
        ) : kind === "task" ? (
          <>
            <Label htmlFor="title">Title</Label>
            <Input
              id="title"
              autoFocus
              required
              value={title}
              onChange={(event) => setTitle(event.target.value)}
              placeholder="What needs doing?"
            />
            <div className="form-fields">
              <div>
                <Label htmlFor="list">List</Label>
                <NativeSelect id="list" value={list} onChange={(event) => setList(event.target.value)}>
                  <NativeSelectOption value="" disabled>
                    Choose a list
                  </NativeSelectOption>
                  {lists.map((item) => {
                    // A list in a shared space is named with its space, so two lists called "Planning" stay apart.
                    const space = spaceOf(spaces, item.spaceId);
                    return (
                      <NativeSelectOption key={item.id} value={item.id}>
                        {space?.isShared ? `${space.name} · ${item.name}` : item.name}
                      </NativeSelectOption>
                    );
                  })}
                </NativeSelect>
              </div>
              <div>
                <Label htmlFor="planned">Planned date</Label>
                <Input
                  id="planned"
                  type="date"
                  min="0001-01-01"
                  max="9999-12-31"
                  value={planned}
                  onChange={(event) => setPlanned(event.target.value)}
                />
              </div>
            </div>
          </>
        ) : (
          <div className="task-conversation">
            <Label htmlFor="capture-text">{kind === "pad" ? "Note" : "Daily page entry"}</Label>
            <MarkdownField
              id="capture-text"
              label={kind === "pad" ? "Note" : "Daily page entry"}
              rows={9}
              value={markdown}
              onChange={setMarkdown}
              required
            />
          </div>
        )}
        {kind && error && (
          <p className="form-error" role="alert">
            {error}
          </p>
        )}
        {kind && (
          <Button className="mobile-action" disabled={disabled || (kind === "task" ? !title.trim() || !list : !markdown.trim())}>
            <Plus size={20} />
            {kind === "task" ? "Add task" : kind === "pad" ? "Save note" : "Append entry"}
          </Button>
        )}
      </form>
    </dialog>
  );
}
