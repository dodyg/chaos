import React, { useEffect, useRef, useState } from "react";
import { X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { statuses } from "./TaskViews.jsx";
import { MarkdownField } from "./MarkdownField.jsx";

export function TaskEditDialog({ task, disabled, busy, onCancel, onSubmit }) {
  const dialog = useRef(null);
  const [title, setTitle] = useState(task.title);
  const [notes, setNotes] = useState(task.notes ?? "");
  const [status, setStatus] = useState(task.status);
  const [plannedDate, setPlannedDate] = useState(task.plannedDate ?? "");
  const [dueDate, setDueDate] = useState(task.dueDate ?? "");
  const [planOffset, setPlanOffset] = useState(null);
  const [error, setError] = useState("");
  useEffect(() => {
    dialog.current.showModal();
  }, []);

  async function submit(event) {
    event.preventDefault();
    if (disabled) return;
    const cleanTitle = title.trim();
    if (!cleanTitle || Array.from(cleanTitle).length > 500) {
      setError("Enter a task title of up to 500 characters.");
      return;
    }
    const body = {};
    if (cleanTitle !== task.title) body.title = cleanTitle;
    if (notes !== (task.notes ?? "")) body.notes = notes;
    if (status !== task.status) body.status = status;
    if (planOffset !== null) body.planOffset = planOffset;
    else if (plannedDate !== (task.plannedDate ?? "")) {
      body.setPlannedDate = true;
      body.plannedDate = plannedDate || null;
    }
    if (dueDate !== (task.dueDate ?? "")) {
      body.setDueDate = true;
      body.dueDate = dueDate || null;
    }
    setError("");
    if (!Object.keys(body).length || (await onSubmit(body))) onCancel();
    else setError("Could not confirm the save. Your changes are still here. Try saving again when connected.");
  }

  function changePlanned(date) {
    setPlanOffset(null);
    setPlannedDate(date);
  }

  return (
    <dialog
      ref={dialog}
      className="composer task-editor"
      aria-labelledby="edit-heading"
      onCancel={(event) => {
        event.preventDefault();
        if (!busy) onCancel();
      }}
    >
      <form onSubmit={submit}>
        <div className="composer-heading">
          <h2 id="edit-heading">Edit task</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" disabled={busy} onClick={onCancel}>
            <X />
          </Button>
        </div>
        <fieldset disabled={busy}>
          <Label htmlFor="edit-title">Title</Label>
          <Input id="edit-title" value={title} onChange={(event) => setTitle(event.target.value)} required />
          <Label htmlFor="edit-notes">Notes</Label>
          <MarkdownField id="edit-notes" label="Notes" rows={4} value={notes} onChange={setNotes} disabled={busy} />
          <Label htmlFor="edit-status">Status</Label>
          <select id="edit-status" value={status} onChange={(event) => setStatus(Number(event.target.value))}>
            {statuses.map((label, value) => (
              <option
                key={label}
                value={value}
                disabled={
                  value !== task.status && ((task.isRecurring && (task.isTerminal || value >= 4)) || (task.eachMustComplete && value === 4))
                }
              >
                {label}
              </option>
            ))}
          </select>
          <div className="form-fields">
            <div>
              <Label htmlFor="edit-planned">Planned date</Label>
              <Input
                id="edit-planned"
                type="date"
                min="0001-01-01"
                max="9999-12-31"
                value={planOffset === null ? plannedDate : ""}
                onChange={(event) => changePlanned(event.target.value)}
              />
            </div>
            <div>
              <Label htmlFor="edit-due">Due date</Label>
              <Input
                id="edit-due"
                type="date"
                min="0001-01-01"
                max="9999-12-31"
                value={dueDate}
                onChange={(event) => setDueDate(event.target.value)}
              />
            </div>
          </div>
          <div className="editor-shortcuts">
            <Button
              type="button"
              variant={planOffset === 0 ? "default" : "outline"}
              aria-pressed={planOffset === 0}
              onClick={() => setPlanOffset(0)}
            >
              Plan today
            </Button>
            <Button
              type="button"
              variant={planOffset === 1 ? "default" : "outline"}
              aria-pressed={planOffset === 1}
              onClick={() => setPlanOffset(1)}
            >
              Plan tomorrow
            </Button>
            <Button type="button" variant="outline" onClick={() => changePlanned("")}>
              Clear planned date
            </Button>
          </div>
        </fieldset>
        {error && (
          <p className="form-error" role="alert">
            {error}
          </p>
        )}
        <Button type="submit" className="mobile-action" disabled={disabled}>
          {busy ? "Saving…" : "Save changes"}
        </Button>
      </form>
    </dialog>
  );
}
