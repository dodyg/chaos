import React from "react";
import { Globe, KeyRound, LockKeyhole, LockKeyholeOpen } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Textarea } from "@/components/ui/textarea";
import { LockError, lock, passwordProblem, seal, unlock, type LockKey } from "./lock";

const reasonText = (error: unknown, fallback: string) =>
  error instanceof LockError ? error.message : error instanceof Error ? error.message : fallback;

/**
 * A page or note whose text is locked with a password. Nothing readable is held until the password is entered; the unlocked text
 * lives only in this component, and Save seals it again with the same key (a fresh nonce each time, so editing does not re-run Argon2).
 */
export function LockedBody({
  envelope,
  noun,
  onSave,
  onRemoveLock,
}: {
  envelope: string;
  noun: "page" | "note";
  /** Stores the sealed text; resolves true when it was saved. */
  onSave: (sealed: string) => Promise<boolean>;
  /** Stores the plain text, so the item is no longer locked; resolves true when it was saved. */
  onRemoveLock: (plain: string) => Promise<boolean>;
}) {
  const [password, setPassword] = React.useState("");
  const [open, setOpen] = React.useState<{ text: string; key: LockKey; saved: string } | null>(null);
  const [error, setError] = React.useState<string | null>(null);
  const [working, setWorking] = React.useState(false);
  const field = React.useId();

  async function run(action: () => Promise<void>, failure: string) {
    setWorking(true);
    setError(null);
    try {
      await action();
    } catch (e) {
      setError(reasonText(e, failure));
    } finally {
      setWorking(false);
    }
  }

  if (!open) {
    return (
      <form
        className="grid max-w-md gap-3 rounded-lg border bg-muted/40 p-4"
        onSubmit={(event) => {
          event.preventDefault();
          void run(async () => {
            const result = await unlock(envelope, password);
            setOpen({ text: result.text, key: result.key, saved: result.text });
            setPassword("");
          }, "Could not unlock.");
        }}
      >
        <p className="flex items-center gap-2 text-sm font-medium">
          <LockKeyhole className="size-4" /> This {noun} is locked
        </p>
        <label htmlFor={field} className="text-xs text-muted-foreground">
          Password
        </label>
        <Input
          id={field}
          type="password"
          autoComplete="off"
          value={password}
          onChange={(event) => setPassword(event.target.value)}
          autoFocus
        />
        {error && (
          <p role="alert" className="text-sm text-destructive">
            {error}
          </p>
        )}
        <Button type="submit" size="sm" disabled={working || !password}>
          <KeyRound />
          {working ? "Unlocking…" : "Unlock"}
        </Button>
      </form>
    );
  }

  const dirty = open.text !== open.saved;
  return (
    <div className="grid gap-3">
      <Textarea
        aria-label={`Unlocked ${noun}`}
        value={open.text}
        rows={16}
        onChange={(event) => setOpen({ ...open, text: event.target.value })}
        className="min-h-80"
      />
      {error && (
        <p role="alert" className="text-sm text-destructive">
          {error}
        </p>
      )}
      <div className="flex flex-wrap items-center gap-2">
        <Button
          type="button"
          size="sm"
          disabled={working || !dirty}
          onClick={() =>
            void run(async () => {
              const text = open.text;
              if (!(await onSave(await seal(text, open.key)))) throw new Error(`Could not save the ${noun}.`);
              setOpen((current) => (current ? { ...current, saved: text } : current));
            }, `Could not save the ${noun}.`)
          }
        >
          {dirty ? "Save" : "Saved"}
        </Button>
        <Button type="button" size="sm" variant="outline" disabled={working} onClick={() => setOpen(null)}>
          <LockKeyhole />
          Lock again
        </Button>
        <Button
          type="button"
          size="sm"
          variant="ghost"
          disabled={working}
          title="Store the text unencrypted again"
          onClick={() =>
            void run(async () => {
              if (!(await onRemoveLock(open.text))) throw new Error("Could not remove the lock.");
              setOpen(null);
            }, "Could not remove the lock.")
          }
        >
          <LockKeyholeOpen />
          Remove lock
        </Button>
        {dirty && <span className="text-xs text-muted-foreground">Unsaved changes. Locked text is saved only when you select Save.</span>}
      </div>
    </div>
  );
}

/** Asks for a new password twice and locks the text with it. There is no way to recover a forgotten password. */
export function LockSetup({
  noun,
  plain,
  onLock,
  onCancel,
}: {
  noun: "page" | "note";
  plain: string;
  onLock: (sealed: string) => Promise<boolean>;
  onCancel: () => void;
}) {
  const [password, setPassword] = React.useState("");
  const [again, setAgain] = React.useState("");
  const [error, setError] = React.useState<string | null>(null);
  const [working, setWorking] = React.useState(false);
  const first = React.useId();
  const second = React.useId();
  return (
    <form
      className="grid max-w-md gap-3 rounded-lg border bg-muted/40 p-4"
      onSubmit={(event) => {
        event.preventDefault();
        const problem = passwordProblem(password) ?? (password !== again ? "The two passwords are not the same." : null);
        if (problem) return setError(problem);
        setWorking(true);
        setError(null);
        void (async () => {
          try {
            const { envelope } = await lock(plain, password);
            if (!(await onLock(envelope))) throw new Error(`Could not lock the ${noun}.`);
          } catch (e) {
            setError(reasonText(e, `Could not lock the ${noun}.`));
            setWorking(false);
          }
        })();
      }}
    >
      <p className="text-sm font-medium">Lock this {noun} with a password</p>
      <p className="text-xs text-muted-foreground">
        The text is encrypted on this device. It is left out of search and history, and nobody can recover it if the password is forgotten.
      </p>
      <label htmlFor={first} className="text-xs text-muted-foreground">
        Password (at least 10 characters)
      </label>
      <Input
        id={first}
        type="password"
        autoComplete="new-password"
        value={password}
        onChange={(event) => setPassword(event.target.value)}
        autoFocus
      />
      <label htmlFor={second} className="mt-1 text-xs text-muted-foreground">
        Password again
      </label>
      <Input id={second} type="password" autoComplete="new-password" value={again} onChange={(event) => setAgain(event.target.value)} />
      {error && (
        <p role="alert" className="text-sm text-destructive">
          {error}
        </p>
      )}
      <div className="flex gap-2">
        <Button type="submit" size="sm" disabled={working}>
          <LockKeyhole />
          {working ? "Locking…" : "Lock"}
        </Button>
        <Button type="button" size="sm" variant="ghost" disabled={working} onClick={onCancel}>
          Cancel
        </Button>
      </div>
    </form>
  );
}

/** The mark on a page or note anyone with the link can read: says so plainly, with the link to copy and a way to stop. */
export function PublicBanner({
  noun,
  link,
  busy,
  onStop,
  onCopied,
}: {
  noun: "page" | "note";
  link: string | null;
  busy: boolean;
  onStop: () => void;
  onCopied: (message: string) => void;
}) {
  return (
    <aside
      aria-label="Public"
      className="flex flex-wrap items-center gap-2 rounded-lg border border-primary/40 bg-primary/10 px-3 py-2 text-sm"
    >
      <Globe className="size-4" />
      <span className="font-medium">Public: anyone with the link can read this {noun}.</span>
      {link === null && <span className="text-xs text-muted-foreground">Join an account to get its link.</span>}
      {link !== null && (
        <Button
          type="button"
          size="xs"
          variant="outline"
          onClick={() => {
            void navigator.clipboard?.writeText(link).then(
              () => onCopied("Copied the public link."),
              () => onCopied(link),
            );
          }}
        >
          Copy link
        </Button>
      )}
      <Button type="button" size="xs" variant="ghost" disabled={busy} onClick={onStop}>
        Stop sharing
      </Button>
    </aside>
  );
}
