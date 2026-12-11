import React, { useEffect, useRef, useState } from "react";
import { Check, Circle, Pencil, Plus, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { MarkdownField } from "./MarkdownField.jsx";
import { MarkdownNotes } from "./MarkdownNotes.jsx";
import { useSubmissionId } from "./PlanningViews.jsx";

const doneStatus = 4;
const cancelledStatus = 5;
const maxTitle = 500;

/** A subtask is closed when it is done or cancelled; the circle then reopens it. */
export const isClosed = (subtask) => subtask.status === doneStatus || subtask.status === cancelledStatus;

/**
 * The task's subtasks: tick one off, edit its title and notes, or add another at the end. Without write access (a viewer, offline)
 * the list is read-only.
 */
export function SubtaskSection({ task, canWrite, readOnly, send }) {
  const subtasks = task.subtasks ?? [];
  const [idFor, resetId] = useSubmissionId();
  const [editing, setEditing] = useState(null);
  const [title, setTitle] = useState("");
  const [error, setError] = useState(null);
  const changeable = Boolean(send) && !readOnly;
  const closed = subtasks.filter(isClosed).length;
  if (subtasks.length === 0 && !changeable) return null;

  async function add(event) {
    event.preventDefault();
    const text = title.trim();
    if (!canWrite || !text) return;
    if (Array.from(text).length > maxTitle) return setError(`Enter a subtask title of up to ${maxTitle} characters.`);
    setError(null);
    // The same text keeps the same request ID, so a retry after a dropped connection cannot add it twice.
    const path = `/tasks/${task.id}/subtasks`;
    const body = { title: text };
    if (await send(path, { ...body, requestId: idFor([path, body]) }, "Subtask added.")) {
      resetId([path, body]);
      setTitle("");
    } else setError("Could not confirm the save. Try again when connected.");
  }

  return (
    <section className="task-subtasks" aria-labelledby="subtasks-heading">
      <h2 id="subtasks-heading">
        Subtasks{" "}
        <span>
          {closed}/{subtasks.length}
        </span>
      </h2>
      {subtasks.length > 0 && (
        <ul className="subtask-list">
          {subtasks.map((subtask) => (
            <li key={subtask.id} className={isClosed(subtask) ? "closed" : undefined}>
              {changeable ? (
                <button
                  type="button"
                  className="subtask-check"
                  disabled={!canWrite}
                  aria-label={`${isClosed(subtask) ? "Reopen" : "Complete"} subtask ${subtask.title}`}
                  onClick={() =>
                    send(
                      `/subtasks/${subtask.id}/${isClosed(subtask) ? "reopen" : "complete"}`,
                      null,
                      isClosed(subtask) ? "Subtask reopened." : "Subtask completed.",
                    )
                  }
                >
                  {isClosed(subtask) ? <Check size={16} /> : <Circle size={16} />}
                </button>
              ) : (
                <span className="subtask-check" aria-hidden="true">
                  {isClosed(subtask) ? <Check size={16} /> : <Circle size={16} />}
                </span>
              )}
              <div className="subtask-body">
                <p className="subtask-title">
                  {subtask.title}
                  {subtask.status === cancelledStatus && <span className="reading-meta"> · Cancelled</span>}
                </p>
                {subtask.notes?.trim() && <MarkdownNotes>{subtask.notes}</MarkdownNotes>}
              </div>
              {changeable && (
                <Button
                  type="button"
                  variant="ghost"
                  size="icon"
                  className="icon-button"
                  disabled={!canWrite}
                  aria-label={`Edit subtask ${subtask.title}`}
                  onClick={() => setEditing(subtask)}
                >
                  <Pencil size={16} />
                </Button>
              )}
            </li>
          ))}
        </ul>
      )}
      {changeable && (
        <form className="subtask-add" onSubmit={add}>
          <Label htmlFor="subtask-title" className="sr-only">
            New subtask
          </Label>
          <Input id="subtask-title" value={title} placeholder="Add a subtask" onChange={(event) => setTitle(event.target.value)} />
          <Button type="submit" variant="outline" disabled={!canWrite || !title.trim()}>
            <Plus size={17} />
            Add
          </Button>
        </form>
      )}
      {error && (
        <p className="form-error" role="alert">
          {error}
        </p>
      )}
      {editing && <SubtaskEditDialog subtask={editing} disabled={!canWrite} onCancel={() => setEditing(null)} send={send} />}
    </section>
  );
}

/** Changes one subtask's title and notes. */
export function SubtaskEditDialog({ subtask, disabled, onCancel, send }) {
  const dialog = useRef(null);
  const [title, setTitle] = useState(subtask.title);
  const [notes, setNotes] = useState(subtask.notes ?? "");
  const [error, setError] = useState(null);
  useEffect(() => {
    dialog.current.showModal();
  }, []);

  async function submit(event) {
    event.preventDefault();
    const text = title.trim();
    if (disabled) return;
    if (!text || Array.from(text).length > maxTitle) return setError(`Enter a subtask title of up to ${maxTitle} characters.`);
    setError(null);
    if (await send(`/subtasks/${subtask.id}/edit`, { title: text, notes }, "Subtask updated.")) onCancel();
    else setError("Could not confirm the save. Your changes are still here. Try again when connected.");
  }

  return (
    <dialog ref={dialog} className="composer" aria-labelledby="subtask-edit-heading" onCancel={onCancel}>
      <form onSubmit={submit}>
        <div className="composer-heading">
          <h2 id="subtask-edit-heading">Edit subtask</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
            <X />
          </Button>
        </div>
        <Label htmlFor="subtask-edit-title">Title</Label>
        <Input id="subtask-edit-title" autoFocus required value={title} onChange={(event) => setTitle(event.target.value)} />
        <div className="task-conversation">
          <Label htmlFor="subtask-edit-notes">Notes</Label>
          <MarkdownField id="subtask-edit-notes" label="Notes" rows={6} value={notes} onChange={setNotes} />
        </div>
        {error && (
          <p className="form-error" role="alert">
            {error}
          </p>
        )}
        <Button className="mobile-action" disabled={disabled || !title.trim()}>
          Save subtask
        </Button>
      </form>
    </dialog>
  );
}
