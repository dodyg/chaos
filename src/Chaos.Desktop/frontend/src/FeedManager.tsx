import React from "react";
import { type FeedDto } from "#neoastra";
import { ArrowLeft, ExternalLink, FileUp, RefreshCw, Rss, Trash2 } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect, NativeSelectOption } from "@/components/ui/native-select";
import { EmptyState, Field, InlineError, PageHeader } from "@/components/common";
import { ImportDialog } from "./FeedImport";
import {
  expireChoices,
  expireText,
  intervalChoices,
  intervalText,
  keepChoices,
  keepText,
  type FeedSettings,
  type FeedsApi,
} from "./feedsApi";
import { safeWebUrl } from "./feedHtml";

const rowsPerPage = 50;

type Status = "all" | "failing" | "waiting";

const statusOf = (feed: FeedDto): Exclude<Status, "all"> | "ok" => (feed.lastError ? "failing" : feed.lastSuccessUtc ? "ok" : "waiting");

function when(iso: string | null) {
  return iso ? new Date(iso).toLocaleString(undefined, { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" }) : "Never";
}

/**
 * A page of its own for the feeds you follow, built for hundreds of them: search, a status filter, paging, selecting many and
 * unfollowing them together, plus adding feeds, importing OPML and the check interval.
 */
export function FeedManager({ api, onBack, openExternal }: { api: FeedsApi; onBack: () => void; openExternal: (url: string) => void }) {
  const [feeds, setFeeds] = React.useState<FeedDto[]>([]);
  const [settings, setSettings] = React.useState<FeedSettings>({ refreshMinutes: 10, maxItemsPerFeed: 500, expireDays: 0 });
  const [loaded, setLoaded] = React.useState(false);
  const [busy, setBusy] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  const [notice, setNotice] = React.useState<string | null>(null);
  const [address, setAddress] = React.useState("");
  const [importing, setImporting] = React.useState(false);
  const [query, setQuery] = React.useState("");
  const [status, setStatus] = React.useState<Status>("all");
  const [pageIndex, setPageIndex] = React.useState(0);
  const [selected, setSelected] = React.useState<Set<string>>(new Set());
  const [confirming, setConfirming] = React.useState(false);

  const load = React.useCallback(async () => {
    try {
      const list = await api.list({});
      if (!list.ok) setError(list.error?.message ?? "Could not load your feeds.");
      else {
        setFeeds([...list.feeds]);
        setSettings({ ...list.settings });
        setSelected((current) => new Set([...current].filter((id) => list.feeds.some((feed) => feed.id === id))));
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load your feeds.");
    } finally {
      setLoaded(true);
    }
  }, [api]);

  React.useEffect(() => {
    void load();
  }, [load]);

  async function act<T extends { ok: boolean; error: { message: string } | null }>(work: () => Promise<T>): Promise<T | null> {
    setBusy(true);
    setError(null);
    try {
      const result = await work();
      if (!result.ok) {
        setError(result.error?.message ?? "That did not work.");
        return null;
      }
      return result;
    } catch (e) {
      setError(e instanceof Error ? e.message : "That did not work.");
      return null;
    } finally {
      setBusy(false);
    }
  }

  async function follow(event: React.FormEvent) {
    event.preventDefault();
    if (!address.trim()) return;
    const result = await act(() => api.subscribe({ url: address }));
    if (!result) return;
    setAddress("");
    setNotice(
      result.refreshError ? `Added, but the first fetch failed: ${result.refreshError}` : `Following ${result.feed?.title ?? "the feed"}.`,
    );
    await load();
  }

  async function changeSettings(patch: Partial<FeedSettings>) {
    const next = { ...settings, ...patch };
    setSettings(next);
    const result = await act(() => api.setSettings(next));
    if (result) await load(); // lowering a limit deletes articles at once, so the counts may have changed
  }

  async function refreshFeed(feed: FeedDto) {
    const result = await act(() => api.refresh({ feedId: feed.id, onlyDue: false }));
    if (!result) return;
    setNotice(
      result.failed
        ? `${feed.title} could not be fetched.`
        : `${feed.title}: ${result.newItems} new article${result.newItems === 1 ? "" : "s"}.`,
    );
    await load();
  }

  async function unfollow(ids: string[]) {
    const result = await act(() => api.unsubscribeMany({ feedIds: ids }));
    setConfirming(false);
    if (!result) return;
    setSelected((current) => new Set([...current].filter((id) => !ids.includes(id))));
    setNotice(`Unfollowed ${result.removed} feed${result.removed === 1 ? "" : "s"}.`);
    await load();
  }

  const needle = query.trim().toLowerCase();
  const matching = feeds.filter(
    (feed) =>
      (status === "all" || statusOf(feed) === status) &&
      (!needle || feed.title.toLowerCase().includes(needle) || feed.url.toLowerCase().includes(needle)),
  );
  const pageCount = Math.max(1, Math.ceil(matching.length / rowsPerPage));
  const current = Math.min(pageIndex, pageCount - 1);
  const rows = matching.slice(current * rowsPerPage, (current + 1) * rowsPerPage);
  const allMatchingSelected = matching.length > 0 && matching.every((feed) => selected.has(feed.id));
  const failing = feeds.filter((feed) => statusOf(feed) === "failing").length;

  function toggle(id: string) {
    setConfirming(false);
    setSelected((currentSet) => {
      const next = new Set(currentSet);
      if (!next.delete(id)) next.add(id);
      return next;
    });
  }

  function toggleAllMatching() {
    setConfirming(false);
    setSelected((currentSet) => {
      const next = new Set(currentSet);
      for (const feed of matching) {
        if (allMatchingSelected) next.delete(feed.id);
        else next.add(feed.id);
      }
      return next;
    });
  }

  return (
    <section aria-labelledby="manage-feeds-title" className="grid gap-6">
      <PageHeader
        eyebrow="Reading"
        title="Manage feeds"
        titleId="manage-feeds-title"
        subtitle={`${feeds.length} feed${feeds.length === 1 ? "" : "s"} followed${failing ? `, ${failing} failing` : ""}.`}
        actions={
          <Button type="button" variant="outline" onClick={onBack}>
            <ArrowLeft /> Back to feeds
          </Button>
        }
      />

      {error && <InlineError>{error}</InlineError>}
      {notice && (
        <p role="status" className="text-sm text-muted-foreground">
          {notice}
        </p>
      )}

      <div className="grid gap-4 rounded-xl border p-4 md:grid-cols-[1fr_auto]">
        <form className="flex flex-wrap items-end gap-2" onSubmit={(event) => void follow(event)}>
          <Field label="Feed address" className="min-w-64 flex-1">
            <Input value={address} onChange={(event) => setAddress(event.target.value)} placeholder="https://example.com/feed.xml" />
          </Field>
          <Button type="submit" disabled={busy || !address.trim()}>
            <Rss /> Follow
          </Button>
          <Button type="button" variant="outline" onClick={() => setImporting(true)}>
            <FileUp /> Import OPML
          </Button>
        </form>
        <div className="grid gap-3 sm:grid-cols-3 md:col-span-2">
          <Field label="Check feeds every">
            <NativeSelect
              value={settings.refreshMinutes}
              onChange={(event) => void changeSettings({ refreshMinutes: Number(event.target.value) })}
            >
              {[...new Set([...intervalChoices, settings.refreshMinutes])]
                .sort((x, y) => x - y)
                .map((value) => (
                  <NativeSelectOption key={value} value={value}>
                    {intervalText(value)}
                  </NativeSelectOption>
                ))}
            </NativeSelect>
          </Field>
          <Field label="Keep at most, per feed">
            <NativeSelect
              value={settings.maxItemsPerFeed}
              onChange={(event) => void changeSettings({ maxItemsPerFeed: Number(event.target.value) })}
            >
              {[...new Set([...keepChoices, settings.maxItemsPerFeed])]
                .sort((x, y) => x - y)
                .map((value) => (
                  <NativeSelectOption key={value} value={value}>
                    {keepText(value)}
                  </NativeSelectOption>
                ))}
            </NativeSelect>
          </Field>
          <Field label="Delete articles older than">
            <NativeSelect value={settings.expireDays} onChange={(event) => void changeSettings({ expireDays: Number(event.target.value) })}>
              {[...new Set([...expireChoices, settings.expireDays])]
                .sort((x, y) => x - y)
                .map((value) => (
                  <NativeSelectOption key={value} value={value}>
                    {expireText(value)}
                  </NativeSelectOption>
                ))}
            </NativeSelect>
          </Field>
          <p className="text-xs text-muted-foreground sm:col-span-3">
            Older or surplus articles are deleted as soon as you change these, and then on every check. Newest articles are kept first.
          </p>
        </div>
      </div>

      <div className="grid gap-3">
        <div className="flex flex-wrap items-center gap-3">
          <Input
            type="search"
            aria-label="Search feeds"
            placeholder="Search by name or address"
            className="max-w-sm min-w-48 flex-1"
            value={query}
            onChange={(event) => {
              setQuery(event.target.value);
              setPageIndex(0);
            }}
          />
          <NativeSelect
            size="sm"
            aria-label="Status"
            value={status}
            onChange={(event) => {
              setStatus(event.target.value as Status);
              setPageIndex(0);
            }}
          >
            <NativeSelectOption value="all">All feeds</NativeSelectOption>
            <NativeSelectOption value="failing">Failing</NativeSelectOption>
            <NativeSelectOption value="waiting">Not fetched yet</NativeSelectOption>
          </NativeSelect>
          <span className="text-sm text-muted-foreground">
            {matching.length === feeds.length ? `${feeds.length} feeds` : `${matching.length} of ${feeds.length} feeds`}
          </span>
        </div>

        <div className="flex min-h-9 flex-wrap items-center gap-3">
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={allMatchingSelected} disabled={matching.length === 0} onChange={toggleAllMatching} />
            Select all {matching.length} shown by the search and filter
          </label>
          {selected.size > 0 &&
            (confirming ? (
              <span className="flex items-center gap-2 text-sm">
                Unfollow {selected.size} feed{selected.size === 1 ? "" : "s"} and delete their articles?
                <Button type="button" size="sm" variant="destructive" disabled={busy} onClick={() => void unfollow([...selected])}>
                  Unfollow {selected.size}
                </Button>
                <Button type="button" size="sm" variant="ghost" onClick={() => setConfirming(false)}>
                  Cancel
                </Button>
              </span>
            ) : (
              <>
                <span className="text-sm text-muted-foreground">{selected.size} selected</span>
                <Button type="button" size="sm" variant="outline" disabled={busy} onClick={() => setConfirming(true)}>
                  <Trash2 /> Unfollow selected
                </Button>
                <Button type="button" size="sm" variant="ghost" onClick={() => setSelected(new Set())}>
                  Clear selection
                </Button>
              </>
            ))}
        </div>

        {loaded && feeds.length === 0 ? (
          <EmptyState title="No feeds yet">Follow a feed address above, or import an OPML file from another reader.</EmptyState>
        ) : loaded && matching.length === 0 ? (
          <EmptyState title="No feeds match">Change the search or the status filter.</EmptyState>
        ) : (
          <div className="overflow-x-auto rounded-xl border">
            <table className="w-full text-sm">
              <caption className="sr-only">Feeds you follow</caption>
              <thead className="bg-muted/40 text-left text-xs text-muted-foreground">
                <tr>
                  <th scope="col" className="w-10 p-2">
                    <span className="sr-only">Select</span>
                  </th>
                  <th scope="col" className="p-2 font-medium">
                    Feed
                  </th>
                  <th scope="col" className="p-2 font-medium">
                    Status
                  </th>
                  <th scope="col" className="p-2 font-medium">
                    Last checked
                  </th>
                  <th scope="col" className="w-24 p-2">
                    <span className="sr-only">Actions</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {rows.map((feed) => {
                  const home = safeWebUrl(feed.siteUrl);
                  return (
                    <tr key={feed.id} className="border-t align-top">
                      <td className="p-2">
                        <input
                          type="checkbox"
                          aria-label={`Select ${feed.title}`}
                          checked={selected.has(feed.id)}
                          onChange={() => toggle(feed.id)}
                        />
                      </td>
                      <td className="max-w-0 min-w-48 p-2">
                        <div className="truncate font-medium" title={feed.title}>
                          {feed.title}
                        </div>
                        <div className="truncate text-xs text-muted-foreground" title={feed.url}>
                          {feed.url}
                        </div>
                      </td>
                      <td className="max-w-64 p-2">
                        {statusOf(feed) === "failing" ? (
                          <span className="text-destructive">{feed.lastError}</span>
                        ) : statusOf(feed) === "ok" ? (
                          <span className="text-muted-foreground">Working</span>
                        ) : (
                          <span className="text-muted-foreground">Not fetched yet</span>
                        )}
                      </td>
                      <td className="p-2 whitespace-nowrap text-muted-foreground">{when(feed.lastAttemptUtc)}</td>
                      <td className="p-2">
                        <span className="flex justify-end gap-1">
                          {home && (
                            <Button
                              type="button"
                              size="icon-xs"
                              variant="ghost"
                              aria-label={`Open ${feed.title} website`}
                              title="Website"
                              onClick={() => openExternal(home)}
                            >
                              <ExternalLink />
                            </Button>
                          )}
                          <Button
                            type="button"
                            size="icon-xs"
                            variant="ghost"
                            aria-label={`Check ${feed.title} now`}
                            title="Check now"
                            disabled={busy}
                            onClick={() => void refreshFeed(feed)}
                          >
                            <RefreshCw />
                          </Button>
                          <Button
                            type="button"
                            size="icon-xs"
                            variant="ghost"
                            aria-label={`Unfollow ${feed.title}`}
                            title="Unfollow"
                            disabled={busy}
                            onClick={() => void unfollow([feed.id])}
                          >
                            <Trash2 />
                          </Button>
                        </span>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        )}

        {matching.length > rowsPerPage && (
          <div className="flex items-center justify-between gap-3 text-sm">
            <span className="text-muted-foreground">
              {current * rowsPerPage + 1}–{Math.min((current + 1) * rowsPerPage, matching.length)} of {matching.length}
            </span>
            <span className="flex gap-2">
              <Button type="button" size="sm" variant="outline" disabled={current === 0} onClick={() => setPageIndex(current - 1)}>
                Previous
              </Button>
              <Button
                type="button"
                size="sm"
                variant="outline"
                disabled={current >= pageCount - 1}
                onClick={() => setPageIndex(current + 1)}
              >
                Next
              </Button>
            </span>
          </div>
        )}
      </div>

      {importing && (
        <ImportDialog
          api={api}
          onClose={() => setImporting(false)}
          onImported={(message) => {
            setImporting(false);
            setNotice(message);
            void load();
          }}
        />
      )}
    </section>
  );
}
