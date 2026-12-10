import React, { useEffect, useRef, useState } from "react";
import { Plus, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Label } from "@/components/ui/label";
import { MarkdownField } from "./MarkdownField.jsx";
import { useSubmissionId } from "./PlanningViews.jsx";

/** "Add Diary" for one task, as on the desktop: a dated Markdown entry on the task's diary, written now. */
export function DiaryDialog({ task, disabled, onCancel, send }) {
  const dialog = useRef(null);
  const [idFor] = useSubmissionId();
  const [markdown, setMarkdown] = useState("");
  const [error, setError] = useState(null);
  useEffect(() => {
    dialog.current.showModal();
  }, []);

  async function submit(event) {
    event.preventDefault();
    const text = markdown.trim();
    if (disabled || !text) return;
    if (Array.from(text).length > 4000) {
      setError("Enter a diary entry of up to 4,000 characters.");
      return;
    }
    setError(null);
    // The same text keeps the same request ID, so a retry after a dropped connection cannot add the entry twice.
    const path = `/tasks/${task.id}/reply`;
    const body = { markdown: text };
    if (await send(path, { ...body, requestId: idFor([path, body]) }, "Diary entry added.")) onCancel();
    else setError("Could not confirm the save. Your text is still here. Try again when connected.");
  }

  return (
    <dialog ref={dialog} className="composer" aria-labelledby="diary-heading" onCancel={onCancel}>
      <form onSubmit={submit}>
        <div className="composer-heading">
          <h2 id="diary-heading">Add diary entry</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
            <X />
          </Button>
        </div>
        <p className="reading-meta diary-task">{task.title}</p>
        <div className="task-conversation">
          <Label htmlFor="diary-text">New diary entry</Label>
          <MarkdownField id="diary-text" label="New diary entry" rows={9} value={markdown} onChange={setMarkdown} required />
        </div>
        {error && (
          <p className="form-error" role="alert">
            {error}
          </p>
        )}
        <Button className="mobile-action" disabled={disabled || !markdown.trim()}>
          <Plus size={20} />
          Add entry
        </Button>
      </form>
    </dialog>
  );
}
