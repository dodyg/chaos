import React, { useEffect, useRef, useState } from "react";
import { Check, ChevronLeft, ChevronRight, CircleAlert, ExternalLink, Globe, Rss } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";

const date = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });
const pageSize = 50;

export function FeedViews({ feeds, id, manage, session, loadArticles, canWrite, save, backgroundPicker }) {
  const feed = feeds.find((item) => item.id === id);
  if (id && !feed) {
    return (
      <>
        <BackToFeeds />
        <div className="empty">
          <h1>Feed unavailable</h1>
        </div>
      </>
    );
  }

  const feedIds = (feed ? [id] : feeds.map((item) => item.id).sort()).join(",");
  return (
    <FeedScreen
      key={session.deviceId + "/" + feedIds}
      feed={feed}
      feedIds={feedIds}
      feeds={feeds}
      manage={manage}
      deviceId={session.deviceId}
      loadArticles={loadArticles}
      canWrite={canWrite}
      save={save}
      backgroundPicker={backgroundPicker}
    />
  );
}

function FeedScreen({ feed, feedIds, feeds, manage, deviceId, loadArticles, canWrite, save, backgroundPicker }) {
  const [revision, setRevision] = useState(0);
  const [result, setResult] = useState(null);
  // `result` fills in as each feed answers; `done` is set once all have, so one slow publisher does not hold the page back.
  const checking = Boolean(feedIds) && (result?.revision !== revision || !result.done);
  useEffect(() => {
    if (!feedIds) return;
    const request = new AbortController();
    // The first load (revision 0) reads the cache; Refresh and Check feeds ask the publishers again.
    const show = (data, done) => {
      if (!request.signal.aborted) setResult({ ...data, revision, done });
    };
    loadTimeline(feedIds, deviceId, loadArticles, request.signal, revision > 0, (data) => show(data, false)).then((data) =>
      show(data, true),
    );
    return () => request.abort();
  }, [deviceId, feedIds, loadArticles, revision]);

  const refresh = () => setRevision((value) => value + 1);
  if (manage) {
    return <FeedManagement feeds={feeds} canWrite={canWrite} save={save} errors={result?.errors} checking={checking} onCheck={refresh} />;
  }

  return (
    <>
      {feed && <BackToFeeds />}
      <div className="screen-heading">
        <h1>{feed?.title ?? "Feeds"}</h1>
        {!feed && (
          <a href="#feeds/manage" className="feed-manage-link">
            Manage feeds <ChevronRight size={16} />
          </a>
        )}
        {!feed && backgroundPicker}
      </div>
      {feedIds ? (
        <FeedArticles
          key={revision}
          feeds={feeds}
          individual={Boolean(feed)}
          result={result?.revision === revision ? result : null}
          onRefresh={refresh}
          canWrite={canWrite}
          save={save}
        />
      ) : (
        <p className="reading-meta">Add an RSS or Atom feed to start reading.</p>
      )}
    </>
  );
}

function BackToFeeds() {
  return (
    <a href="#feeds" className="back">
      <ChevronLeft size={18} />
      Feeds
    </a>
  );
}

export function FeedManagement({ feeds, canWrite, save, errors, checking, onCheck }) {
  const [url, setUrl] = useState("");

  async function follow(event) {
    event.preventDefault();
    const address = url.trim();
    if (address && (await save("/feeds/follow", { url: address }, "Feed followed."))) setUrl("");
  }

  return (
    <>
      <BackToFeeds />
      <div className="screen-heading">
        <h1>Manage feeds</h1>
        {feeds.length > 0 && onCheck && (
          <Button type="button" variant="outline" disabled={checking} onClick={onCheck}>
            Check feeds
          </Button>
        )}
      </div>
      <form className="feed-subscribe" onSubmit={follow}>
        <label htmlFor="feed-url">RSS or Atom URL</label>
        <div>
          <Input
            id="feed-url"
            inputMode="url"
            autoCapitalize="none"
            value={url}
            onChange={(event) => setUrl(event.target.value)}
            required
            maxLength={2000}
            disabled={!canWrite}
          />
          <Button type="submit" disabled={!canWrite || !url.trim()}>
            Follow
          </Button>
        </div>
      </form>
      {checking && (
        <p role="status" className="reading-meta">
          Checking feeds…
        </p>
      )}
      {feeds.length ? (
        <ul className="rows">
          {feeds.map((feed) => (
            <li key={feed.id} className="feed-subscription">
              <a href={"#feeds/" + feed.id} className="list-row">
                <span className="list-icon">
                  <Rss size={18} aria-hidden="true" />
                </span>
                <span className="row-title">
                  {feed.title}
                  <small>{feed.url}</small>
                  {errors?.has(feed.id) && (
                    <small className="feed-load-error">
                      <CircleAlert size={14} aria-hidden="true" />
                      <span>Could not load feed. {errors.get(feed.id)}</span>
                    </small>
                  )}
                </span>
              </a>
              <Button
                type="button"
                variant="outline"
                disabled={!canWrite}
                aria-label={"Unfollow " + feed.title}
                onClick={() => save("/feeds/" + feed.id + "/unfollow", null, "Feed unfollowed.")}
              >
                Unfollow
              </Button>
            </li>
          ))}
        </ul>
      ) : (
        <p className="reading-meta">You’re following no feeds yet.</p>
      )}
    </>
  );
}

async function loadTimeline(feedIds, deviceId, loadArticles, signal, refresh, onProgress) {
  const ids = feedIds.split(",");
  const entries = [];
  const errors = new Map();
  let next = 0;
  const snapshot = () => ({
    entries: [...entries].sort(
      (a, b) => b.published - a.published || a.feedId.localeCompare(b.feedId) || a.article.id.localeCompare(b.article.id),
    ),
    errors: new Map(errors),
  });
  // Limit simultaneous publisher requests while letting one failed feed leave the others readable.
  await Promise.all(
    Array.from({ length: Math.min(6, ids.length) }, async () => {
      while (next < ids.length && !signal.aborted) {
        const feedId = ids[next++];
        try {
          const { articles } = await loadArticles({ deviceId }, feedId, signal, refresh);
          for (const article of articles) {
            const published = article.publishedAt ? Date.parse(article.publishedAt) : -Infinity;
            entries.push({ feedId, article, published });
          }
        } catch (error) {
          errors.set(feedId, error?.message || "An unexpected error occurred.");
        }
        if (!signal.aborted) onProgress?.(snapshot());
      }
    }),
  );
  return snapshot();
}

function FeedArticles({ feeds, individual, result, onRefresh, canWrite, save }) {
  const [visible, setVisible] = useState(pageSize);
  // Articles already added to the Pad in this view, and one request ID per article so a retry cannot add a second note.
  const [added, setAdded] = useState(() => new Set());
  const requests = useRef(new Map());

  async function addToPad(key, link) {
    if (!requests.current.has(key)) requests.current.set(key, crypto.randomUUID());
    const saved = await save("/pad", { markdown: `${link}\n`, requestId: requests.current.get(key) }, "Added to Pad.");
    if (saved) setAdded((current) => new Set(current).add(key));
  }

  const titles = new Map(feeds.map((feed) => [feed.id, feed.title]));
  const failures = result?.errors.size ?? 0;
  return (
    <>
      <button className="back feed-refresh" type="button" disabled={!result?.done} onClick={onRefresh}>
        {individual ? "Refresh feed" : "Refresh feeds"}
      </button>
      {!result?.done && (
        <p role="status" className="reading-meta">
          {result?.entries.length > 0 ? "Loading more articles…" : "Loading articles…"}
        </p>
      )}
      {failures > 0 && (
        <p role="alert" className="reading-meta">
          {individual
            ? result.errors.values().next().value
            : failures === 1
              ? "Could not load one feed."
              : "Could not load " + failures + " feeds."}
        </p>
      )}
      {result?.entries.length > 0 ? (
        <ul className="rows feed-articles">
          {result.entries.slice(0, visible).map(({ article, feedId }) => (
            <li key={feedId + "/" + article.id}>
              <article className="feed-article">
                <div className="feed-article-meta">
                  {!individual && <a href={"#feeds/" + feedId}>{titles.get(feedId)}</a>}
                  {article.publishedAt && <time dateTime={article.publishedAt}>{date.format(new Date(article.publishedAt))}</time>}
                </div>
                <h2>
                  {article.link ? (
                    <a href={article.link} target="_blank" rel="noopener noreferrer">
                      {article.title || "Open article"} <ExternalLink size={14} />
                    </a>
                  ) : (
                    article.title || "Untitled article"
                  )}
                </h2>
                {article.excerpt && <p>{article.excerpt}</p>}
                {save && article.link && (
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    className="feed-add-site"
                    disabled={!canWrite || added.has(feedId + "/" + article.id)}
                    onClick={() => addToPad(feedId + "/" + article.id, article.link)}
                  >
                    {added.has(feedId + "/" + article.id) ? <Check size={15} /> : <Globe size={15} />}
                    {added.has(feedId + "/" + article.id) ? "Added to Pad" : "Add to Pad site"}
                  </Button>
                )}
              </article>
            </li>
          ))}
        </ul>
      ) : (
        result?.done && failures === 0 && <p className="reading-meta">No articles are available yet.</p>
      )}
      {result?.entries.length > visible && (
        <Button type="button" variant="outline" className="feed-show-more" onClick={() => setVisible((count) => count + pageSize)}>
          Show more articles
        </Button>
      )}
    </>
  );
}
