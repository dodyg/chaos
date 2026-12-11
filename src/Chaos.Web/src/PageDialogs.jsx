import React, { useEffect, useRef, useState } from "react";
import { FolderInput, Plus, Trash2, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { MarkdownField } from "./MarkdownField.jsx";
import { useSubmissionId } from "./PlanningViews.jsx";

function Shell({ id, title, onCancel, children, onSubmit }) {
  const dialog = useRef(null);
  useEffect(() => {
    dialog.current.showModal();
  }, []);
  return (
    <dialog ref={dialog} className="composer page-editor" aria-labelledby={id} onCancel={onCancel}>
      <form onSubmit={onSubmit}>
        <div className="composer-heading">
          <h2 id={id}>{title}</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
            <X />
          </Button>
        </div>
        {children}
      </form>
    </dialog>
  );
}

/** A new page in the Personal space, at the top level or under `parent`. Opens the page once it is saved. */
export function PageCreateDialog({ parent, disabled, onCancel, send }) {
  const [idFor] = useSubmissionId();
  const [title, setTitle] = useState("");
  const [markdown, setMarkdown] = useState("");
  const [error, setError] = useState(null);

  async function submit(event) {
    event.preventDefault();
    const cleaned = title.trim();
    if (disabled) return;
    if (!cleaned || Array.from(cleaned).length > 200) {
      setError("Give the page a title of up to 200 characters.");
      return;
    }
    setError(null);
    // The request ID is the new page's ID, so a retry of the same page cannot create it twice.
    const body = { title: cleaned, markdown, parentId: parent?.id ?? null };
    const requestId = idFor(["/pages", body]);
    if (await send("/pages", { ...body, requestId }, "Page created.")) {
      onCancel();
      if (globalThis.location) globalThis.location.hash = `#pages/${requestId}`;
    } else setError("Could not confirm the save. Your text is still here. Try again when connected.");
  }

  return (
    <Shell id="page-new-heading" title={parent ? "New subpage" : "New page"} onCancel={onCancel} onSubmit={submit}>
      {parent && <p className="reading-meta diary-task">Under {parent.title || "Untitled"}</p>}
      <Label htmlFor="new-page-title">Title</Label>
      <Input id="new-page-title" autoFocus value={title} maxLength={200} onChange={(event) => setTitle(event.target.value)} required />
      <div className="task-conversation">
        <Label htmlFor="new-page-text">Page text</Label>
        <MarkdownField id="new-page-text" label="Page text" rows={12} value={markdown} onChange={setMarkdown} />
      </div>
      {error && (
        <p className="form-error" role="alert">
          {error}
        </p>
      )}
      <Button className="mobile-action" disabled={disabled || !title.trim()}>
        <Plus size={20} />
        Create page
      </Button>
    </Shell>
  );
}

/** The pages `page` can move under: those of its space, except daily pages, itself and the pages beneath it, in tree order. */
export function moveTargets(page, pages) {
  const byParent = new Map();
  for (const item of pages) {
    if (item.spaceId !== page.spaceId || item.dailyDate) continue;
    const key = item.parentId ?? null;
    byParent.set(key, [...(byParent.get(key) ?? []), item]);
  }
  const ids = new Set(pages.map((item) => item.id));
  const placed = new Set([page.id]);
  const out = [];
  const walk = (parentId, depth) => {
    for (const item of (byParent.get(parentId) ?? []).sort((a, b) => a.position - b.position)) {
      if (placed.has(item.id)) continue;
      placed.add(item.id);
      if (item.id === page.id) continue;
      out.push({ page: item, depth });
      walk(item.id, depth + 1);
    }
  };
  walk(null, 0);
  // Pages whose parent is gone are shown at the top level by the page list too.
  for (const item of byParent.values())
    for (const orphan of item) if (orphan.parentId && !ids.has(orphan.parentId)) walk(orphan.parentId, 0);
  return out;
}

/** Moves a page under another page of its space, or to the top level, after its new siblings. */
export function PageMoveDialog({ page, pages, disabled, onCancel, send }) {
  const [idFor] = useSubmissionId();
  const targets = moveTargets(page, pages);
  const [parentId, setParentId] = useState(page.parentId ?? "");
  const [error, setError] = useState(null);

  async function submit(event) {
    event.preventDefault();
    if (disabled) return;
    if ((page.parentId ?? "") === parentId) {
      onCancel();
      return;
    }
    setError(null);
    const path = `/pages/${page.id}/move`;
    const body = { parentId: parentId || null };
    if (await send(path, { ...body, requestId: idFor([path, body]) }, "Page moved.")) onCancel();
    else setError("Could not confirm the move. Try again when connected.");
  }

  return (
    <Shell id="page-move-heading" title="Move page" onCancel={onCancel} onSubmit={submit}>
      <p className="reading-meta diary-task">{page.title || "Untitled"}</p>
      <Label htmlFor="move-parent">Put it under</Label>
      <select id="move-parent" className="page-select" value={parentId} onChange={(event) => setParentId(event.target.value)}>
        <option value="">Top level</option>
        {targets.map(({ page: target, depth }) => (
          <option key={target.id} value={target.id}>
            {"— ".repeat(depth)}
            {target.title || "Untitled"}
          </option>
        ))}
      </select>
      {error && (
        <p className="form-error" role="alert">
          {error}
        </p>
      )}
      <Button className="mobile-action" disabled={disabled}>
        <FolderInput size={20} />
        Move page
      </Button>
    </Shell>
  );
}

/** Asks before deleting a page and the pages under it. The desktop lists them under Deleted pages, so it can be undone there. */
export function PageDeleteDialog({ page, pad = false, subpages, disabled, onCancel, send }) {
  const [idFor] = useSubmissionId();
  const [error, setError] = useState(null);

  async function submit(event) {
    event.preventDefault();
    if (disabled) return;
    setError(null);
    const path = `/${pad ? "pad" : "pages"}/${page.id}/delete`;
    if (await send(path, { requestId: idFor([path]) }, pad ? "Note deleted." : "Page deleted.")) {
      onCancel();
      if (globalThis.location)
        globalThis.location.hash = page.parentId ? `#pages/${page.parentId}` : page.dailyDate ? "#pages/daily" : "#pages";
    } else setError("Could not confirm the delete. Try again when connected.");
  }

  return (
    <Shell id="page-delete-heading" title={pad ? "Delete note" : "Delete page"} onCancel={onCancel} onSubmit={submit}>
      <p>
        {pad ? (
          "Delete this note? You can restore it from Deleted notes on the desktop."
        ) : (
          <>
            Delete <strong>{page.title || "Untitled"}</strong>
            {subpages > 0 && ` and the ${subpages === 1 ? "page" : `${subpages} pages`} under it`}? You can restore{" "}
            {subpages > 0 ? "them" : "it"} from Deleted pages on the desktop.
          </>
        )}
      </p>
      {error && (
        <p className="form-error" role="alert">
          {error}
        </p>
      )}
      <Button variant="destructive" className="mobile-action" disabled={disabled}>
        <Trash2 size={20} />
        {pad ? "Delete note" : "Delete page"}
      </Button>
    </Shell>
  );
}
