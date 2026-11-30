import React from "react";
import { feedsRpc, type FeedDto, type FeedItemDto, type OpmlCandidateDto } from "#neoastra";
import { CheckCheck, ExternalLink, FileUp, Rss, RefreshCw, Trash2 } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { NativeSelect, NativeSelectOption } from "@/components/ui/native-select";
import { Count, EmptyState, Field, InlineError, PageHeader, SegmentedRadio } from "@/components/common";
import { Modal } from "./Sharing";
import { containsImage, safeWebUrl, sanitizeFeedHtml } from "./feedHtml";

export type FeedsApi = Pick<
  typeof feedsRpc,
  "list" | "items" | "subscribe" | "unsubscribe" | "setRead" | "markAllRead" | "refresh" | "setSettings" | "previewOpml" | "importOpml"
>;

const pageSize = 100;
const intervalChoices = [1, 5, 10, 15, 30, 60, 120, 360, 720, 1440];
const intervalText = (minutes: number) =>
  minutes < 60
    ? `${minutes} minute${minutes === 1 ? "" : "s"}`
    : minutes === 60
      ? "1 hour"
      : minutes % 60 === 0 && minutes < 1440
        ? `${minutes / 60} hours`
        : "24 hours";

function dayHeading(iso: string) {
  return new Date(iso).toLocaleDateString(undefined, { weekday: "long", day: "numeric", month: "long", year: "numeric" });
}

const dayKey = (iso: string) => new Date(iso).toLocaleDateString("en-CA");

/** One article inside the river: publisher markup is sanitized, a lead picture is shown when the body has none, a podcast gets a player. */
function Article({
  item,
  onToggleRead,
  onOpen,
}: {
  item: FeedItemDto;
  onToggleRead: (item: FeedItemDto) => void;
  onOpen: (url: string) => void;
}) {
  const html = React.useMemo(() => (item.html ? sanitizeFeedHtml(item.html, item.link) : ""), [item.html, item.link]);
  const lead = safeWebUrl(item.imageUrl, item.link);
  const audio = safeWebUrl(item.enclosureUrl, item.link);
  const link = safeWebUrl(item.link);
  return (
    <article aria-label={item.title} className={`grid gap-2 rounded-xl border p-4 ${item.read ? "opacity-70" : "bg-card"}`}>
      <p className="text-xs text-muted-foreground">
        {item.feedTitle}
        {item.author ? ` · ${item.author}` : ""} ·{" "}
        {new Date(item.publishedUtc).toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" })}
      </p>
      <h3 className="text-lg leading-snug font-semibold">
        {link ? (
          <a
            href={link}
            className="hover:underline"
            onClick={(event) => {
              event.preventDefault();
              onOpen(link);
            }}
          >
            {item.title}
          </a>
        ) : (
          item.title
        )}
      </h3>
      {lead && !containsImage(item.html, lead) && (
        <img src={lead} alt="" loading="lazy" referrerPolicy="no-referrer" className="max-h-96 w-full rounded-lg object-cover" />
      )}
      {audio && (
        <audio controls preload="none" src={audio} aria-label={`Play ${item.title}`} className="w-full">
          <a href={audio}>Download the episode</a>
        </audio>
      )}
      {html && (
        <div
          className="feed-content grid gap-2 text-sm leading-relaxed break-words [&_a]:text-primary [&_a]:underline [&_blockquote]:border-l-2 [&_blockquote]:pl-3 [&_img]:h-auto [&_img]:max-w-full [&_img]:rounded-md [&_pre]:overflow-x-auto [&_pre]:rounded-md [&_pre]:bg-muted [&_pre]:p-2 [&_table]:block [&_table]:overflow-x-auto"
          onClick={(event) => {
            const anchor = (event.target as HTMLElement).closest("a");
            if (anchor) {
              event.preventDefault();
              const href = safeWebUrl(anchor.getAttribute("href"));
              if (href) onOpen(href);
            }
          }}
          dangerouslySetInnerHTML={{ __html: html }}
        />
      )}
      <div className="flex flex-wrap gap-2">
        <Button type="button" size="sm" variant="outline" onClick={() => onToggleRead(item)}>
          {item.read ? "Mark unread" : "Mark read"}
        </Button>
        {link && (
          <Button type="button" size="sm" variant="ghost" onClick={() => onOpen(link)}>
            <ExternalLink /> Open original
          </Button>
        )}
      </div>
    </article>
  );
}

/** Choose which feeds of an OPML file to follow. Nothing is subscribed until the person confirms. */
function ImportDialog({ api, onClose, onImported }: { api: FeedsApi; onClose: () => void; onImported: (message: string) => void }) {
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

/** The RSS reader: every followed feed in one river of news, newest first, with the full article, its pictures and podcast players. */
export function Feeds({
  api = feedsRpc,
  openExternal,
  pollMs = 30000,
}: {
  api?: FeedsApi;
  openExternal: (url: string) => void;
  pollMs?: number;
}) {
  const [feeds, setFeeds] = React.useState<FeedDto[]>([]);
  const [items, setItems] = React.useState<FeedItemDto[]>([]);
  const [minutes, setMinutes] = React.useState(10);
  const [feedId, setFeedId] = React.useState("");
  const [filter, setFilter] = React.useState<"unread" | "all">("unread");
  const [limit, setLimit] = React.useState(pageSize);
  const [address, setAddress] = React.useState("");
  const [busy, setBusy] = React.useState(false);
  const [loaded, setLoaded] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  const [notice, setNotice] = React.useState<string | null>(null);
  const [importing, setImporting] = React.useState(false);
  const [managing, setManaging] = React.useState(false);

  const load = React.useCallback(async () => {
    try {
      const [list, river] = await Promise.all([
        api.list({}),
        api.items({ feedId: feedId || null, unreadOnly: filter === "unread", limit }),
      ]);
      if (!list.ok) setError(list.error?.message ?? "Could not load your feeds.");
      else if (!river.ok) setError(river.error?.message ?? "Could not load your articles.");
      else {
        setFeeds([...list.feeds]);
        setMinutes(list.refreshMinutes);
        setItems([...river.items]);
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load your feeds.");
    } finally {
      setLoaded(true);
    }
  }, [api, feedId, filter, limit]);

  React.useEffect(() => {
    void load();
    if (pollMs <= 0) return;
    const timer = setInterval(() => void load(), pollMs);
    return () => clearInterval(timer);
  }, [load, pollMs]);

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

  async function subscribe(event: React.FormEvent) {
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

  async function refreshNow() {
    const result = await act(() => api.refresh({ feedId: feedId || null, onlyDue: false }));
    if (!result) return;
    setNotice(
      `${result.newItems} new article${result.newItems === 1 ? "" : "s"}${result.failed ? `, ${result.failed} feed${result.failed === 1 ? "" : "s"} failed` : ""}.`,
    );
    await load();
  }

  async function toggleRead(item: FeedItemDto) {
    const result = await act(() => api.setRead({ items: [{ feedId: item.feedId, externalId: item.externalId }], read: !item.read }));
    if (result) await load();
  }

  async function markAllRead() {
    const result = await act(() => api.markAllRead({ feedId: feedId || null }));
    if (result) await load();
  }

  async function unsubscribe(feed: FeedDto) {
    const result = await act(() => api.unsubscribe({ feedId: feed.id }));
    if (!result) return;
    if (feedId === feed.id) setFeedId("");
    await load();
  }

  async function changeInterval(value: number) {
    setMinutes(value);
    await act(() => api.setSettings({ refreshMinutes: value }));
  }

  const unreadTotal = feeds.reduce((sum, feed) => sum + feed.unread, 0);
  const days: { key: string; heading: string; rows: FeedItemDto[] }[] = [];
  for (const item of items) {
    const key = dayKey(item.publishedUtc);
    const day = days.at(-1);
    if (day?.key === key) day.rows.push(item);
    else days.push({ key, heading: dayHeading(item.publishedUtc), rows: [item] });
  }

  return (
    <section aria-labelledby="feeds-title" className="grid gap-5">
      <PageHeader
        eyebrow="Reading"
        title="Feeds"
        titleId="feeds-title"
        subtitle={
          <>
            One river of news from every feed you follow.
            <Count>{unreadTotal} unread</Count>
          </>
        }
        actions={
          <>
            <Button type="button" variant="outline" disabled={busy || feeds.length === 0} onClick={() => void refreshNow()}>
              <RefreshCw /> Refresh now
            </Button>
            <Button type="button" variant="outline" onClick={() => setImporting(true)}>
              <FileUp /> Import OPML
            </Button>
          </>
        }
      />

      <form className="flex flex-wrap items-end gap-2" onSubmit={(event) => void subscribe(event)}>
        <Field label="Feed address" className="min-w-64 flex-1">
          <Input value={address} onChange={(event) => setAddress(event.target.value)} placeholder="https://example.com/feed.xml" />
        </Field>
        <Button type="submit" disabled={busy || !address.trim()}>
          <Rss /> Follow
        </Button>
      </form>

      {error && <InlineError>{error}</InlineError>}
      {notice && (
        <p role="status" className="text-sm text-muted-foreground">
          {notice}
        </p>
      )}

      <div className="flex flex-wrap items-center gap-3">
        <NativeSelect
          size="sm"
          aria-label="Feed"
          value={feedId}
          onChange={(event) => {
            setFeedId(event.target.value);
            setLimit(pageSize);
          }}
        >
          <NativeSelectOption value="">All feeds</NativeSelectOption>
          {feeds.map((feed) => (
            <NativeSelectOption key={feed.id} value={feed.id}>
              {feed.title}
              {feed.unread ? ` (${feed.unread})` : ""}
            </NativeSelectOption>
          ))}
        </NativeSelect>
        <SegmentedRadio
          label="Show"
          value={filter}
          options={[
            ["unread", "Unread"],
            ["all", "All"],
          ]}
          onChange={(value) => {
            setFilter(value);
            setLimit(pageSize);
          }}
        />
        <Button type="button" size="sm" variant="ghost" disabled={busy || unreadTotal === 0} onClick={() => void markAllRead()}>
          <CheckCheck /> Mark all read
        </Button>
        <Button type="button" size="sm" variant="ghost" aria-expanded={managing} onClick={() => setManaging((open) => !open)}>
          Manage feeds
        </Button>
      </div>

      {managing && (
        <div className="grid gap-3 rounded-xl border p-4">
          <Field label="Check feeds every" className="max-w-xs">
            <NativeSelect value={minutes} onChange={(event) => void changeInterval(Number(event.target.value))}>
              {[...new Set([...intervalChoices, minutes])]
                .sort((a, b) => a - b)
                .map((value) => (
                  <NativeSelectOption key={value} value={value}>
                    {intervalText(value)}
                  </NativeSelectOption>
                ))}
            </NativeSelect>
          </Field>
          {feeds.length === 0 && <p className="text-sm text-muted-foreground">You do not follow any feeds yet.</p>}
          <ul className="grid gap-1">
            {feeds.map((feed) => (
              <li key={feed.id} className="flex items-center justify-between gap-3 text-sm">
                <span className="grid min-w-0">
                  <span className="truncate font-medium">{feed.title}</span>
                  <span className="truncate text-xs text-muted-foreground">{feed.lastError ?? feed.url}</span>
                </span>
                <Button
                  type="button"
                  size="sm"
                  variant="ghost"
                  aria-label={`Unfollow ${feed.title}`}
                  disabled={busy}
                  onClick={() => void unsubscribe(feed)}
                >
                  <Trash2 />
                </Button>
              </li>
            ))}
          </ul>
        </div>
      )}

      {loaded && feeds.length === 0 ? (
        <EmptyState title="No feeds yet">Paste a feed address above, or import an OPML file from another reader.</EmptyState>
      ) : loaded && items.length === 0 ? (
        <EmptyState title={filter === "unread" ? "You are all caught up" : "No articles yet"}>
          {filter === "unread" ? "Show All to read older articles." : "Articles appear after the first fetch."}
        </EmptyState>
      ) : (
        <div className="grid gap-6">
          {days.map((day) => (
            <section key={day.key} aria-label={day.heading} className="grid gap-3">
              <h3 className="text-[0.7rem] font-semibold tracking-wider text-muted-foreground uppercase">{day.heading}</h3>
              {day.rows.map((item) => (
                <Article
                  key={`${item.feedId}|${item.externalId}`}
                  item={item}
                  onToggleRead={(row) => void toggleRead(row)}
                  onOpen={openExternal}
                />
              ))}
            </section>
          ))}
          {items.length >= limit && (
            <Button type="button" variant="outline" onClick={() => setLimit((current) => current + pageSize)}>
              Show more
            </Button>
          )}
        </div>
      )}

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
