import React, { useEffect, useRef, useState } from "react";
import { Check, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { setProperty } from "../../Chaos.Desktop/frontend/src/frontMatter";
import { pageContent } from "./pageContent.js";
import { useSubmissionId } from "./PlanningViews.jsx";

/** The page's text with its `background` property set to a scene (or removed for null), as the desktop writes it. */
export const withBackground = (markdown, scene) => setProperty(markdown, "background", scene);

/** Picks one of the standard scenes as the page's background. It is the page's `background` front matter, so the desktop shows it too. */
export function PageBackgroundDialog({ page, scenes, disabled, onCancel, send }) {
  const dialog = useRef(null);
  const [idFor] = useSubmissionId();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const current = pageContent(page.markdown).background?.toLowerCase() ?? null;
  useEffect(() => {
    dialog.current.showModal();
  }, []);

  async function choose(scene) {
    if (disabled || busy) return;
    if (scene === current) return onCancel();
    const markdown = withBackground(page.markdown, scene);
    if (markdown === page.markdown) return setError("This page's properties cannot be read, so its background cannot be changed here.");
    setBusy(true);
    setError(null);
    const path = `/pages/${page.id}/edit`;
    const body = { markdown };
    const sent = await send(path, { ...body, requestId: idFor([path, body]) }, scene ? "Background set." : "Background removed.");
    setBusy(false);
    if (sent) onCancel();
    else setError("Could not confirm the change. Try again when connected.");
  }

  return (
    <dialog
      ref={dialog}
      className="composer"
      aria-labelledby="page-background-heading"
      onCancel={(event) => {
        event.preventDefault();
        if (!busy) onCancel();
      }}
    >
      <div className="composer-heading">
        <h2 id="page-background-heading">Page background</h2>
        <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
          <X />
        </Button>
      </div>
      <div className="background-grid page-background-grid" role="group" aria-label="Choose a background">
        <button type="button" aria-pressed={current === null} disabled={disabled || busy} onClick={() => choose(null)}>
          <span className="background-tile background-tile-text">None</span>
          {current === null && <Check size={16} />}
        </button>
        {scenes.map((scene) => (
          <button
            key={scene.id}
            type="button"
            aria-pressed={current === scene.id}
            disabled={disabled || busy}
            onClick={() => choose(scene.id)}
          >
            <img className="background-tile" src={scene.url} alt="" loading="lazy" />
            <span>{scene.name}</span>
            {current === scene.id && <Check size={16} />}
          </button>
        ))}
      </div>
      {error && (
        <p className="form-error" role="alert">
          {error}
        </p>
      )}
    </dialog>
  );
}
