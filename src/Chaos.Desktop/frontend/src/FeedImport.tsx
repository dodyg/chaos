import React from "react";
import { type OpmlCandidateDto } from "#neoastra";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Field, InlineError } from "@/components/common";
import { Modal } from "./Sharing";
import type { FeedsApi } from "./feedsApi";

/** Choose which feeds of an OPML file to follow. Nothing is subscribed until the person confirms. */
export function ImportDialog({ api, onClose, onImported }: { api: FeedsApi; onClose: () => void; onImported: (message: string) => void }) {
  const [candidates, setCandidates] = React.useState<OpmlCandidateDto[] | null>(null);
  const [chosen, setChosen] = React.useState<Set<string>>(new Set());
  const [error, setError] = React.useState<string | null>(null);
  const [busy, setBusy] = React.useState(false);

  async function pick(event: React.ChangeEvent<HTMLInputElement>) {
    const file = event.target.files?.[0];
    if (!file) return;
    setError(null);
    setBusy(true);
    try {
      const result = await api.previewOpml({ xml: await file.text() });
      if (!result.ok) {
        setError(result.error?.message ?? "Could not read that file.");
        return;
      }
      setCandidates([...result.feeds]);
      setChosen(new Set(result.feeds.filter((feed) => !feed.alreadySubscribed).map((feed) => feed.feedUrl)));
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not read that file.");
    } finally {
      setBusy(false);
    }
  }

  function toggle(url: string) {
    setChosen((current) => {
      const next = new Set(current);
      if (!next.delete(url)) next.add(url);
      return next;
    });
  }

  async function submit() {
    if (!candidates) return;
    setBusy(true);
    setError(null);
    try {
      const feeds = candidates.filter((feed) => chosen.has(feed.feedUrl)).map((feed) => ({ feedUrl: feed.feedUrl, title: feed.title }));
      const result = await api.importOpml({ feeds });
      if (!result.ok) {
        setError(result.error?.message ?? "Could not import those feeds.");
        return;
      }
      onImported(
        `Subscribed to ${result.added} feed${result.added === 1 ? "" : "s"}${result.skipped ? `, ${result.skipped} already followed` : ""}.`,
      );
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not import those feeds.");
    } finally {
      setBusy(false);
    }
  }

  const selectable = candidates?.filter((feed) => !feed.alreadySubscribed) ?? [];
  const groups = new Map<string, OpmlCandidateDto[]>();
  for (const feed of candidates ?? []) groups.set(feed.category ?? "", [...(groups.get(feed.category ?? "") ?? []), feed]);

  return (
    <Modal title="Import feeds from OPML" onClose={onClose}>
      {!candidates ? (
        <Field label="OPML file">
          <Input
            type="file"
            accept=".opml,.xml,text/xml,application/xml,text/x-opml"
            onChange={(event) => void pick(event)}
            disabled={busy}
          />
        </Field>
      ) : (
        <div className="grid gap-3">
          <div className="flex items-center justify-between gap-2 text-sm">
            <span>
              {chosen.size} of {selectable.length} selected
            </span>
            <span className="flex gap-2">
              <Button type="button" size="sm" variant="ghost" onClick={() => setChosen(new Set(selectable.map((feed) => feed.feedUrl)))}>
                Select all
              </Button>
              <Button type="button" size="sm" variant="ghost" onClick={() => setChosen(new Set())}>
                Select none
              </Button>
            </span>
          </div>
          <div className="grid max-h-80 gap-3 overflow-y-auto rounded-lg border p-3">
            {candidates.length === 0 && <p className="text-sm text-muted-foreground">That file lists no feeds.</p>}
            {[...groups].map(([category, feeds]) => (
              <fieldset key={category} className="grid gap-1">
                {category && (
                  <legend className="text-[0.7rem] font-semibold tracking-wider text-muted-foreground uppercase">{category}</legend>
                )}
                {feeds.map((feed) => (
                  <label key={feed.feedUrl} className="flex items-start gap-2 text-sm">
                    <input
                      type="checkbox"
                      className="mt-1"
                      checked={chosen.has(feed.feedUrl)}
                      disabled={feed.alreadySubscribed}
                      onChange={() => toggle(feed.feedUrl)}
                    />
                    <span className="grid min-w-0">
                      <span className="truncate">{feed.title}</span>
                      <span className="truncate text-xs text-muted-foreground">
                        {feed.alreadySubscribed ? "Already followed" : feed.feedUrl}
                      </span>
                    </span>
                  </label>
                ))}
              </fieldset>
            ))}
          </div>
        </div>
      )}
      {error && <InlineError>{error}</InlineError>}
      <div className="flex justify-end gap-2">
        <Button type="button" variant="outline" onClick={onClose}>
          Cancel
        </Button>
        {candidates && (
          <Button type="button" disabled={busy || chosen.size === 0} onClick={() => void submit()}>
            Subscribe to {chosen.size} feed{chosen.size === 1 ? "" : "s"}
          </Button>
        )}
      </div>
    </Modal>
  );
}
