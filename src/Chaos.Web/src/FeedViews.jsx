import React, { useEffect, useState } from "react";
import { ChevronLeft, ChevronRight, ExternalLink, Rss } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";

const date = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });
const pageSize = 50;

export function FeedViews({ feeds, id, session, loadArticles }) {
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
    <>
      {feed && <BackToFeeds />}
      <div className="screen-heading">
        <h1>{feed?.title ?? "Feeds"}</h1>
        {!feed && (
          <a href="#feeds/manage" className="feed-manage-link">
            Manage feeds <ChevronRight size={16} />
          </a>
        )}
      </div>
      {feedIds ? (
        <FeedArticles
          key={session.deviceId + "/" + feedIds}
          feedIds={feedIds}
          feeds={feeds}
          deviceId={session.deviceId}
          individual={Boolean(feed)}
          loadArticles={loadArticles}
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

export function FeedManagement({ feeds, canWrite, save }) {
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

async function loadTimeline(feedIds, deviceId, loadArticles, signal) {
  const ids = feedIds.split(",");
  const entries = [];
  const errors = [];
  let next = 0;
  // Limit simultaneous publisher requests while letting one failed feed leave the others readable.
  await Promise.all(
    Array.from({ length: Math.min(6, ids.length) }, async () => {
      while (next < ids.length && !signal.aborted) {
        const feedId = ids[next++];
        try {
          const { articles } = await loadArticles({ deviceId }, feedId, signal);
          for (const article of articles) {
            const published = article.publishedAt ? Date.parse(article.publishedAt) : -Infinity;
            entries.push({ feedId, article, published });
          }
        } catch (error) {
          errors.push(error.message);
        }
      }
    }),
  );
  entries.sort((a, b) => b.published - a.published || a.feedId.localeCompare(b.feedId) || a.article.id.localeCompare(b.article.id));
  return { entries, errors };
}

function FeedArticles({ feedIds, feeds, deviceId, individual, loadArticles }) {
  const [revision, setRevision] = useState(0);
  const [result, setResult] = useState(null);
  const [visible, setVisible] = useState(pageSize);
  useEffect(() => {
    const request = new AbortController();
    loadTimeline(feedIds, deviceId, loadArticles, request.signal).then((data) => {
      if (!request.signal.aborted) setResult(data);
    });
    return () => request.abort();
  }, [deviceId, feedIds, loadArticles, revision]);

  const titles = new Map(feeds.map((feed) => [feed.id, feed.title]));
  const failures = result?.errors.length ?? 0;
  return (
    <>
      <button
        className="back feed-refresh"
        type="button"
        disabled={!result}
        onClick={() => {
          setResult(null);
          setVisible(pageSize);
          setRevision((value) => value + 1);
        }}
      >
        {individual ? "Refresh feed" : "Refresh feeds"}
      </button>
      {!result && (
        <p role="status" className="reading-meta">
          Loading articles…
        </p>
      )}
      {failures > 0 && (
        <p role="alert" className="reading-meta">
          {individual ? result.errors[0] : failures === 1 ? "Could not load one feed." : "Could not load " + failures + " feeds."}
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
              </article>
            </li>
          ))}
        </ul>
      ) : (
        result && failures === 0 && <p className="reading-meta">No articles are available yet.</p>
      )}
      {result?.entries.length > visible && (
        <Button type="button" variant="outline" className="feed-show-more" onClick={() => setVisible((count) => count + pageSize)}>
          Show more articles
        </Button>
      )}
    </>
  );
}
