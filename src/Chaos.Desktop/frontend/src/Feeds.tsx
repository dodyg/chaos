import React from "react";
import { feedsRpc, siteRpc, type FeedDto, type FeedItemDto } from "#neoastra";
import { BookmarkPlus, Check, ExternalLink, ImagePlus, ListChecks, RefreshCw } from "lucide-react";
import { DayBackgroundSettings, type DayBackground } from "./MyDayBackground";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { EmptyState, InlineError, PageHeader } from "@/components/common";
import { FeedManager } from "./FeedManager";
import type { FeedsApi } from "./feedsApi";
import { containsImage, safeWebUrl, sanitizeFeedHtml } from "./feedHtml";

export type { FeedsApi } from "./feedsApi";

const pageSize = 100;
function dayHeading(iso: string) {
  return new Date(iso).toLocaleDateString(undefined, { weekday: "long", day: "numeric", month: "long", year: "numeric" });
}

const dayKey = (iso: string) => new Date(iso).toLocaleDateString("en-CA");

/** One article inside the river: publisher markup is sanitized, a lead picture is shown when the body has none, a podcast gets a player. */
function Article({
  item,
  onOpen,
  onAddToPad,
  padState,
}: {
  item: FeedItemDto;
  onOpen: (url: string) => void;
  onAddToPad: (item: FeedItemDto) => void;
  padState: "idle" | "busy" | "added";
}) {
  const html = React.useMemo(() => (item.html ? sanitizeFeedHtml(item.html, item.link) : ""), [item.html, item.link]);
  const lead = safeWebUrl(item.imageUrl, item.link);
  const audio = safeWebUrl(item.enclosureUrl, item.link);
  const link = safeWebUrl(item.link);
  return (
    <article aria-label={item.title || `Article from ${item.feedTitle}`} className="grid gap-1.5 rounded-sm border bg-card px-4 py-[5px]">
      <p className="text-xs text-muted-foreground">
        {item.feedTitle}
        {item.author ? ` · ${item.author}` : ""} ·{" "}
        {new Date(item.publishedUtc).toLocaleTimeString(undefined, { hour: "2-digit", minute: "2-digit" })}
      </p>
      {item.title && (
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
      )}
      {lead && !containsImage(item.html, lead) && (
        <img src={lead} alt="" loading="lazy" referrerPolicy="no-referrer" className="max-h-96 w-full rounded-lg object-cover" />
      )}
      {audio && (
        <audio controls preload="none" src={audio} aria-label={item.title ? `Play ${item.title}` : "Play episode"} className="w-full">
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
        {link && (
          <Button
            type="button"
            size="icon-sm"
            variant="ghost"
            aria-label="Open original"
            title="Open original"
            onClick={() => onOpen(link)}
          >
            <ExternalLink />
          </Button>
        )}
        {link && (
          <Button
            type="button"
            size="icon-sm"
            variant="ghost"
            aria-label={padState === "added" ? "Added to your pad" : "Add to your pad as a new site"}
            title={padState === "added" ? "Added to your pad" : "Add to your pad as a new site"}
            disabled={padState !== "idle"}
            onClick={() => onAddToPad(item)}
          >
            {padState === "added" ? <Check /> : <BookmarkPlus />}
          </Button>
        )}
      </div>
    </article>
  );
}

/** The RSS reader: every followed feed in one river of news, newest first, with the full article, its pictures and podcast players. */
export function Feeds({
  api = feedsRpc,
  openExternal,
  pollMs = 30000,
  debounceMs = 300,
  siteApi = siteRpc,
  background,
  onBackgroundChange,
}: {
  background?: DayBackground;
  onBackgroundChange?: (background: DayBackground) => boolean;
  api?: FeedsApi;
  openExternal: (url: string) => void;
  pollMs?: number;
  debounceMs?: number;
  siteApi?: Pick<typeof siteRpc, "add">;
}) {
  const [feeds, setFeeds] = React.useState<FeedDto[]>([]);
  const [items, setItems] = React.useState<FeedItemDto[]>([]);
  const [text, setText] = React.useState("");
  const [query, setQuery] = React.useState("");
  const [limit, setLimit] = React.useState(pageSize);
  const [busy, setBusy] = React.useState(false);
  const [loaded, setLoaded] = React.useState(false);
  const [error, setError] = React.useState<string | null>(null);
  const [notice, setNotice] = React.useState<string | null>(null);
  const [padBusy, setPadBusy] = React.useState<string | null>(null);
  const [padAdded, setPadAdded] = React.useState<Set<string>>(new Set());
  const [page, setPage] = React.useState<"river" | "manage">("river");
  const [showBackground, setShowBackground] = React.useState(false);

  const load = React.useCallback(async () => {
    try {
      const [list, river] = await Promise.all([api.list({}), api.items({ query: query || null, limit })]);
      if (!list.ok) setError(list.error?.message ?? "Could not load your feeds.");
      else if (!river.ok) setError(river.error?.message ?? "Could not load your articles.");
      else {
        setFeeds([...list.feeds]);
        setItems([...river.items]);
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : "Could not load your feeds.");
    } finally {
      setLoaded(true);
    }
  }, [api, query, limit]);

  // What is typed becomes the search a moment after the typing stops.
  React.useEffect(() => {
    const trimmed = text.trim();
    if (trimmed === query) return;
    const timer = setTimeout(() => {
      setQuery(trimmed);
      setLimit(pageSize);
    }, debounceMs);
    return () => clearTimeout(timer);
  }, [text, query, debounceMs]);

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

  /** Sends an article's address to the scratch pad as a "new site" note; the summary is written in the background. */
  async function addToPad(item: FeedItemDto) {
    if (!item.link) return;
    const key = `${item.feedId}|${item.externalId}`;
    setPadBusy(key);
    setError(null);
    try {
      const result = await siteApi.add({ operationId: crypto.randomUUID(), url: item.link });
      if (!result.ok) {
        setError(result.error?.fields?.map((field) => field.message).join("; ") || result.error?.message || "The site could not be added.");
        return;
      }
      setPadAdded((current) => new Set(current).add(key));
      setNotice("Added to your pad. The summary is written in the background and appears in the note when it is ready.");
    } catch (e) {
      setError(e instanceof Error ? e.message : "The site could not be added.");
    } finally {
      setPadBusy(null);
    }
  }

  const padStateOf = (item: FeedItemDto) => {
    const key = `${item.feedId}|${item.externalId}`;
    return padAdded.has(key) ? "added" : padBusy === key ? "busy" : "idle";
  };

  async function refreshNow() {
    const result = await act(() => api.refresh({ feedId: null, onlyDue: false }));
    if (!result) return;
    setNotice(
      `${result.newItems} new article${result.newItems === 1 ? "" : "s"}${result.failed ? `, ${result.failed} feed${result.failed === 1 ? "" : "s"} failed` : ""}.`,
    );
    await load();
  }

  const days: { key: string; heading: string; rows: FeedItemDto[] }[] = [];
  for (const item of items) {
    const key = dayKey(item.publishedUtc);
    const day = days.at(-1);
    if (day?.key === key) day.rows.push(item);
    else days.push({ key, heading: dayHeading(item.publishedUtc), rows: [item] });
  }

  if (page === "manage") {
    return (
      <FeedManager
        api={api}
        openExternal={openExternal}
        onBack={() => {
          setPage("river");
          void load();
        }}
      />
    );
  }

  return (
    <section aria-labelledby="feeds-title" className="grid gap-5">
      <PageHeader
        eyebrow="Reading"
        title="Feeds"
        titleId="feeds-title"
        subtitle="One river of news from every feed you follow."
        actions={
          <>
            {background && onBackgroundChange && (
              <Button
                type="button"
                variant={showBackground ? "secondary" : "outline"}
                size="icon"
                aria-label="Feeds background"
                title="Change the background"
                aria-expanded={showBackground}
                aria-controls="day-background-settings"
                onClick={() => setShowBackground((value) => !value)}
              >
                <ImagePlus />
              </Button>
            )}
            <Button type="button" variant="outline" disabled={busy || feeds.length === 0} onClick={() => void refreshNow()}>
              <RefreshCw /> Refresh now
            </Button>
            <Button type="button" variant="outline" onClick={() => setPage("manage")}>
              <ListChecks /> Manage feeds
            </Button>
          </>
        }
      />

      {background && onBackgroundChange && showBackground && (
        <DayBackgroundSettings
          title="Background"
          background={background}
          onSave={onBackgroundChange}
          onClose={() => setShowBackground(false)}
        />
      )}

      {error && <InlineError>{error}</InlineError>}
      {notice && (
        <p role="status" className="text-sm text-muted-foreground">
          {notice}
        </p>
      )}

      <Input
        type="search"
        aria-label="Search articles"
        placeholder="Search articles"
        className="max-w-xl"
        value={text}
        onChange={(event) => setText(event.target.value)}
      />

      {loaded && feeds.length === 0 ? (
        <EmptyState title="No feeds yet">Open Manage feeds to follow a feed address or import an OPML file from another reader.</EmptyState>
      ) : loaded && items.length === 0 ? (
        query ? (
          <EmptyState title="No articles match">Try other words, or clear the search.</EmptyState>
        ) : (
          <EmptyState title="No articles yet">Articles appear after the first fetch.</EmptyState>
        )
      ) : query ? (
        <div className="grid gap-3">
          <p role="status" className="text-sm text-muted-foreground">
            {items.length} article{items.length === 1 ? "" : "s"}, best match first.
          </p>
          {items.map((item) => (
            <Article
              key={`${item.feedId}|${item.externalId}`}
              item={item}
              onOpen={openExternal}
              onAddToPad={(row) => void addToPad(row)}
              padState={padStateOf(item)}
            />
          ))}
          {items.length >= limit && (
            <Button type="button" variant="outline" onClick={() => setLimit((current) => current + pageSize)}>
              Show more
            </Button>
          )}
        </div>
      ) : (
        <div className="grid gap-6">
          {days.map((day) => (
            <section key={day.key} aria-label={day.heading} className="grid gap-3">
              <h3 className="text-[0.7rem] font-semibold tracking-wider text-muted-foreground uppercase">{day.heading}</h3>
              {day.rows.map((item) => (
                <Article
                  key={`${item.feedId}|${item.externalId}`}
                  item={item}
                  onOpen={openExternal}
                  onAddToPad={(row) => void addToPad(row)}
                  padState={padStateOf(item)}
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
    </section>
  );
}
