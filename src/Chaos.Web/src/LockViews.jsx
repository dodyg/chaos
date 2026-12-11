import React, { useEffect, useRef, useState } from "react";
import { Check, KeyRound, LockOpen, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { lock, LockError, passwordProblem, unlock } from "../../Chaos.Desktop/frontend/src/lock";
import { useSubmissionId } from "./PlanningViews.jsx";

/** Asks for the password of a locked page or note and decrypts it on this device; the server never sees the password or the text. */
export function UnlockForm({ envelope, onOpen }) {
  const [password, setPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);

  async function submit(event) {
    event.preventDefault();
    if (!password || busy) return;
    setBusy(true);
    setError(null);
    try {
      const opened = await unlock(envelope, password);
      setPassword("");
      onOpen(opened);
    } catch (failure) {
      setError(failure instanceof LockError ? failure.message : "Could not unlock this.");
      setBusy(false);
    }
  }

  return (
    <form className="lock-panel" onSubmit={submit}>
      <p className="lock-title">
        <KeyRound size={18} aria-hidden="true" /> This is locked
      </p>
      <p className="reading-meta">Enter its password to read it. It is opened on this device and closes again when you leave.</p>
      <Label htmlFor="unlock-password">Password</Label>
      <Input
        id="unlock-password"
        type="password"
        autoComplete="off"
        value={password}
        onChange={(event) => setPassword(event.target.value)}
        aria-invalid={error ? true : undefined}
      />
      {error && (
        <p className="form-error" role="alert">
          {error}
        </p>
      )}
      <Button className="mobile-action" disabled={!password || busy}>
        <LockOpen size={18} />
        {busy ? "Opening…" : "Unlock"}
      </Button>
    </form>
  );
}

/**
 * Locks a page or note with a new password (`removing` false), or takes the lock off one that is open (`removing` true) by saving
 * its text as it is. Either way the change is an ordinary edit of the text; the server only ever stores what it is sent.
 */
export function LockDialog({ page, text, pad = false, removing = false, disabled, onCancel, send, onDone }) {
  const dialog = useRef(null);
  const [idFor] = useSubmissionId();
  const [password, setPassword] = useState("");
  const [again, setAgain] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState(null);
  const sealed = useRef(null);
  useEffect(() => {
    dialog.current.showModal();
  }, []);

  async function submit(event) {
    event.preventDefault();
    if (disabled || busy) return;
    if (!removing) {
      const problem = passwordProblem(password);
      if (problem) return setError(problem);
      if (password !== again) return setError("The two passwords are not the same.");
    }
    setBusy(true);
    setError(null);
    try {
      // A retry after a dropped connection reuses the same envelope, so the save is applied once.
      if (!removing && !sealed.current) sealed.current = await lock(text, password);
      const markdown = removing ? text : sealed.current.envelope;
      const path = `/${pad ? "pad" : "pages"}/${page.id}/edit`;
      const body = { markdown };
      if (await send(path, { ...body, requestId: idFor([path, body]) }, removing ? "Lock removed." : "Locked.")) {
        onDone(removing ? null : sealed.current.key);
        onCancel();
      } else setError("Could not confirm the save. Try again when connected.");
    } catch (failure) {
      setError(failure instanceof LockError ? failure.message : "Could not lock this.");
    }
    setBusy(false);
  }

  const noun = pad ? "note" : "page";
  return (
    <dialog
      ref={dialog}
      className="composer"
      aria-labelledby="lock-heading"
      onCancel={(event) => {
        event.preventDefault();
        if (!busy) onCancel();
      }}
    >
      <form onSubmit={submit}>
        <div className="composer-heading">
          <h2 id="lock-heading">{removing ? `Remove the lock from this ${noun}` : `Lock this ${noun}`}</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
            <X />
          </Button>
        </div>
        {removing ? (
          <p className="reading-meta">
            The text is saved unlocked again, so it can be read without a password and found by search on every device.
          </p>
        ) : (
          <>
            <p className="reading-meta">
              The text is encrypted on this device with the password. There is no way to recover it, so a forgotten password means the text
              is gone. A locked {noun} is left out of search, and its title and attachments stay visible.
            </p>
            <Label htmlFor="lock-password">Password</Label>
            <Input
              id="lock-password"
              type="password"
              autoComplete="new-password"
              value={password}
              onChange={(event) => setPassword(event.target.value)}
              required
            />
            <Label htmlFor="lock-again">Password again</Label>
            <Input
              id="lock-again"
              type="password"
              autoComplete="new-password"
              value={again}
              onChange={(event) => setAgain(event.target.value)}
              required
            />
          </>
        )}
        {error && (
          <p className="form-error" role="alert">
            {error}
          </p>
        )}
        <Button className="mobile-action" disabled={disabled || busy}>
          <Check size={20} />
          {busy ? "Working…" : removing ? "Remove lock" : "Lock"}
        </Button>
      </form>
    </dialog>
  );
}
