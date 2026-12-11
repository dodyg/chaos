import React, { useEffect, useRef, useState } from "react";
import { Check, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { MarkdownField } from "./MarkdownField.jsx";
import { useSubmissionId } from "./PlanningViews.jsx";
import { seal } from "../../Chaos.Desktop/frontend/src/lock";

/**
 * Edits a page's title and Markdown (the whole file, front matter included, as on the desktop), or, with `pad`,
 * the text of a pad note, which has no title.
 */
export function PageEditDialog({ page, pad = false, disabled, onCancel, send, lockKey = null, onSaved }) {
  const dialog = useRef(null);
  const [idFor] = useSubmissionId();
  const [title, setTitle] = useState(page.title);
  const [markdown, setMarkdown] = useState(page.markdown);
  const [error, setError] = useState(null);
  const sealed = useRef(null);
  const untitled = pad || Boolean(page.dailyDate);
  useEffect(() => {
    dialog.current.showModal();
  }, []);

  async function submit(event) {
    event.preventDefault();
    if (disabled) return;
    const body = {};
    if (!untitled && title.trim() !== page.title) body.title = title.trim();
    if (markdown !== page.markdown) {
      // Locked text is saved as a new envelope under the same password; a retry of the same text reuses it, so the save is applied once.
      if (!lockKey) body.markdown = markdown;
      else {
        if (sealed.current?.plain !== markdown) sealed.current = { plain: markdown, envelope: await seal(markdown, lockKey) };
        body.markdown = sealed.current.envelope;
      }
    }
    if (!Object.keys(body).length) {
      onCancel();
      return;
    }
    if (body.title !== undefined && (!body.title || Array.from(body.title).length > 200)) {
      setError("Give the page a title of up to 200 characters.");
      return;
    }
    setError(null);
    // The same edit keeps the same request ID, so a retry after a dropped connection is applied once.
    const path = `/${pad ? "pad" : "pages"}/${page.id}/edit`;
    if (await send(path, { ...body, requestId: idFor([path, body]) }, pad ? "Note saved." : "Page saved.")) {
      onSaved?.(markdown);
      onCancel();
    } else setError("Could not confirm the save. Your changes are still here. Try again when connected.");
  }

  return (
    <dialog
      ref={dialog}
      className="composer page-editor"
      aria-labelledby="page-edit-heading"
      onCancel={(event) => {
        event.preventDefault();
        if (!disabled) onCancel();
      }}
    >
      <form onSubmit={submit}>
        <div className="composer-heading">
          <h2 id="page-edit-heading">{pad ? "Edit note" : "Edit page"}</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
            <X />
          </Button>
        </div>
        {!untitled && (
          <>
            <Label htmlFor="page-title">Title</Label>
            <Input id="page-title" value={title} maxLength={200} onChange={(event) => setTitle(event.target.value)} required />
          </>
        )}
        <div className="task-conversation">
          <Label htmlFor="page-text">{pad ? "Note text" : "Page text"}</Label>
          <MarkdownField id="page-text" label={pad ? "Note text" : "Page text"} rows={16} value={markdown} onChange={setMarkdown} />
        </div>
        {error && (
          <p className="form-error" role="alert">
            {error}
          </p>
        )}
        <Button className="mobile-action" disabled={disabled}>
          <Check size={20} />
          {pad ? "Save note" : "Save page"}
        </Button>
      </form>
    </dialog>
  );
}
