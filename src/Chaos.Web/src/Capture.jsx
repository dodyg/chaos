import React, { useEffect, useRef, useState } from "react";
import { Plus, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { NativeSelect, NativeSelectOption } from "@/components/ui/native-select";
import { useSubmissionId } from "./PlanningViews.jsx";
import { spaceOf } from "./TaskViews.jsx";
import { MarkdownField } from "./MarkdownField.jsx";

export function Capture({ lists, spaces, listId, hasWritableList, disabled, onCancel, onSubmit }) {
  const dialog = useRef(null);
  const [idFor] = useSubmissionId();
  const [kind, setKind] = useState(hasWritableList ? "task" : "pad");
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
          <h2 id="capture-heading">Capture</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
            <X />
          </Button>
        </div>
        <Label htmlFor="capture-kind">Save to</Label>
        <select id="capture-kind" className="capture-kind" value={kind} onChange={(event) => setKind(event.target.value)}>
          <option value="task" disabled={!hasWritableList}>
            Task list
          </option>
          <option value="pad">Personal pad</option>
          <option value="daily">Today's daily page</option>
        </select>
        {kind === "task" ? (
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
              rows={5}
              value={markdown}
              onChange={setMarkdown}
              required
            />
          </div>
        )}
        {error && (
          <p className="form-error" role="alert">
            {error}
          </p>
        )}
        <Button className="mobile-action" disabled={disabled || (kind === "task" ? !title.trim() || !list : !markdown.trim())}>
          <Plus size={20} />
          {kind === "task" ? "Add task" : kind === "pad" ? "Save note" : "Append entry"}
        </Button>
      </form>
    </dialog>
  );
}
