import React, { useEffect, useRef, useState } from "react";
import { Check, ChevronDown, ChevronUp, Copy, Globe, KeyRound, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { isLocked } from "../../Chaos.Desktop/frontend/src/lock";
import { MarkdownNotes } from "./MarkdownNotes.jsx";
import { pageContent } from "./pageContent.js";
import { UnlockForm } from "./LockViews.jsx";
import { useSubmissionId } from "./PlanningViews.jsx";

/**
 * The public link of a shared item. The server answers it with the page's title and description for a chat app to show, then sends
 * a browser on to this app's public view, which asks the server for the text without a session.
 */
export const publicLink = (path, here = globalThis.location) => `${here ? here.origin : ""}/share/${path}`;

/** Marks a page or note that anyone with the link can read, and, for someone who can change it, gives the link and a way to stop. */
export function PublicBanner({ path, noun, locked, canChange, onStop }) {
  const [copied, setCopied] = useState(false);
  // The details can be folded away to leave room to read; the "Public" mark stays.
  const [open, setOpen] = useState(true);
  const link = publicLink(path);
  async function copy() {
    try {
      await navigator.clipboard.writeText(link);
      setCopied(true);
      setTimeout(() => setCopied(false), 2000);
    } catch {
      // Clipboard access can be refused; the link is in the field to copy by hand.
    }
  }
  return (
    <section className="public-banner" aria-label="Public">
      <div className="public-head">
        <p className="public-title">
          <Globe size={18} aria-hidden="true" />
          <strong>Public</strong>
        </p>
        <button
          type="button"
          className="public-toggle"
          aria-expanded={open}
          aria-controls="public-details"
          aria-label={open ? "Hide public details" : "Show public details"}
          title={open ? "Hide" : "Show"}
          onClick={() => setOpen((value) => !value)}
        >
          {open ? <ChevronUp size={20} aria-hidden="true" /> : <ChevronDown size={20} aria-hidden="true" />}
        </button>
      </div>
      {open && (
        <div className="public-details" id="public-details">
          <p>
            Anyone with the link can read this {noun}, without signing in.
            {locked && " It is locked, so they also need its password."}
          </p>
          {canChange && (
            <>
              <Input readOnly value={link} aria-label="Public link" onFocus={(event) => event.target.select()} />
              <div className="public-actions">
                <Button type="button" variant="outline" size="sm" onClick={copy}>
                  {copied ? <Check size={16} /> : <Copy size={16} />}
                  {copied ? "Copied" : "Copy link"}
                </Button>
                <Button type="button" variant="outline" size="sm" onClick={onStop}>
                  Stop sharing
                </Button>
              </div>
            </>
          )}
        </div>
      )}
    </section>
  );
}

/** Confirms sharing a page or note publicly, or stopping. The link itself comes back with the refreshed item. */
export function ShareDialog({ page, pad = false, stopping = false, locked = false, disabled, onCancel, send }) {
  const dialog = useRef(null);
  const [idFor] = useSubmissionId();
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  useEffect(() => {
    dialog.current.showModal();
  }, []);
  const noun = pad ? "note" : "page";

  async function submit(event) {
    event.preventDefault();
    if (disabled || busy) return;
    setBusy(true);
    setError(null);
    const path = `/${pad ? "pad" : "pages"}/${page.id}/share`;
    const body = { enabled: !stopping };
    const sent = await send(path, { ...body, requestId: idFor([path, body]) }, stopping ? "Sharing stopped." : "Shared publicly.");
    setBusy(false);
    if (sent) onCancel();
    else setError("Could not confirm the change. Try again when connected.");
  }

  return (
    <dialog
      ref={dialog}
      className="composer"
      aria-labelledby="share-heading"
      onCancel={(event) => {
        event.preventDefault();
        if (!busy) onCancel();
      }}
    >
      <form onSubmit={submit}>
        <div className="composer-heading">
          <h2 id="share-heading">{stopping ? `Stop sharing this ${noun}` : `Share this ${noun} publicly`}</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
            <X />
          </Button>
        </div>
        {stopping ? (
          <p className="reading-meta">The link stops working at once. Anyone who already read it keeps what they saw.</p>
        ) : (
          <>
            <p className="reading-meta">
              Anyone who has the link can read this {noun}, without signing in. They cannot change it.{" "}
              {!pad && "The title and text are shown. "}
              Attachments are not shared. You can stop sharing at any time.
            </p>
            {locked && (
              <p className="reading-meta">
                <KeyRound size={14} aria-hidden="true" /> It is locked, so they get only the encrypted text and need its password to read
                it. Give them the password separately.
              </p>
            )}
          </>
        )}
        {error && (
          <p className="form-error" role="alert">
            {error}
          </p>
        )}
        <Button className="mobile-action" disabled={disabled || busy}>
          <Globe size={20} />
          {busy ? "Working…" : stopping ? "Stop sharing" : "Share publicly"}
        </Button>
      </form>
    </dialog>
  );
}

const linkPattern = /^(page|pad)\/[0-9a-f-]{36}\/[0-9a-f-]{36}\/[\w-]{1,64}$/i;

/** What a visitor with a public link sees: no sign-in, the page or note read-only, and a password box when the text is locked. */
export function PublicShare({ path, load = defaultLoad, sceneStyle = () => undefined }) {
  const [state, setState] = useState({ status: "loading" });
  const [opened, setOpened] = useState(null);
  useEffect(() => {
    setOpened(null);
    if (!linkPattern.test(path)) return setState({ status: "missing" });
    setState({ status: "loading" });
    const controller = new AbortController();
    load(path, controller.signal).then(
      (item) => setState(item ? { status: "ready", item } : { status: "missing" }),
      () => !controller.signal.aborted && setState({ status: "error" }),
    );
    return () => controller.abort();
  }, [path, load]);

  const { item } = state;
  const locked = state.status === "ready" && isLocked(item.markdown);
  const text = locked ? opened?.text : item?.markdown;
  const body = text == null ? "" : item.kind === "page" ? pageContent(text).body : text;
  // The page's own background (a scene named in its properties) shows behind it, as it does for the owner.
  const background =
    state.status === "ready" && item.kind === "page" && text != null ? sceneStyle(pageContent(text).background) : undefined;
  return (
    <main className="public-share" id="content">
      {background && <div className="feed-backdrop day-backdrop" aria-hidden="true" style={background} />}
      <div className="public-card">
        {state.status === "loading" && <p className="reading-meta">Loading…</p>}
        {state.status === "error" && <p className="form-error">Could not load this. Check your connection and reload.</p>}
        {state.status === "missing" && (
          <div className="empty">
            <h1>Not available</h1>
            <p>This link is wrong, or the owner has stopped sharing it.</p>
          </div>
        )}
        {state.status === "ready" && (
          <>
            {item.title && <h1>{item.title}</h1>}
            {locked && !opened ? (
              <UnlockForm envelope={item.markdown} onOpen={setOpened} />
            ) : body.trim() ? (
              <MarkdownNotes>{body}</MarkdownNotes>
            ) : (
              <p className="reading-meta">No content.</p>
            )}
          </>
        )}
      </div>
    </main>
  );
}

async function defaultLoad(path, signal) {
  const response = await fetch(`/v1/public/${path}`, { signal, cache: "no-store", credentials: "omit" });
  if (response.status === 404) return null;
  if (!response.ok) throw new Error(`HTTP ${response.status}`);
  return response.json();
}
