import React, { useEffect, useState } from "react";
import { ChevronLeft, ChevronRight, ExternalLink, Rss } from "lucide-react";

const date = new Intl.DateTimeFormat(undefined, { dateStyle: "medium" });

export function FeedViews({ feeds, id, session, loadArticles }) {
  if (!id) {
    return (
      <>
        <div className="screen-heading">
          <h1>Feeds</h1>
        </div>
        {feeds.length > 0 ? (
          <ul className="rows">
            {feeds.map((feed) => (
              <li key={feed.id}>
                <a href={`#feeds/${feed.id}`} className="list-row">
                  <span className="list-icon">
                    <Rss size={18} />
                  </span>
                  <span className="row-title">{feed.title}</span>
                  <ChevronRight className="row-arrow" size={18} />
                </a>
              </li>
            ))}
          </ul>
        ) : (
          <p className="reading-meta">Follow an RSS or Atom feed on desktop to see it here.</p>
        )}
      </>
    );
  }
  const feed = feeds.find((item) => item.id === id);
  return (
    <>
      <a href="#feeds" className="back">
        <ChevronLeft size={18} />
        Feeds
      </a>
      {feed ? (
        <FeedArticles key={`${session.deviceId}/${id}`} feed={feed} session={session} loadArticles={loadArticles} />
      ) : (
        <div className="empty">
          <h1>Feed unavailable</h1>
        </div>
      )}
    </>
  );
}

function FeedArticles({ feed, session, loadArticles }) {
  const [revision, setRevision] = useState(0);
  const [result, setResult] = useState(null);
  const deviceId = session.deviceId;
  const id = feed.id;
  useEffect(() => {
    const request = new AbortController();
    loadArticles({ deviceId }, id, request.signal).then(
      ({ articles }) => {
        if (!request.signal.aborted) setResult({ articles });
      },
      (error) => {
        if (!request.signal.aborted) setResult({ error: error.message });
      },
    );
    return () => request.abort();
  }, [deviceId, id, loadArticles, revision]);

  return (
    <>
      <div className="screen-heading">
        <h1>{feed.title}</h1>
      </div>
      <button
        className="back feed-refresh"
        type="button"
        disabled={!result}
        onClick={() => {
          setResult(null);
          setRevision((value) => value + 1);
        }}
      >
        Refresh feed
      </button>
      {!result ? (
        <p role="status" className="reading-meta">
          Loading articles…
        </p>
      ) : result.error ? (
        <p role="alert" className="reading-meta">
          {result.error}
        </p>
      ) : result.articles.length > 0 ? (
        <ul className="rows feed-articles">
          {result.articles.map((article) => (
            <li key={article.id}>
              <article className="feed-article">
                <h2>
                  {article.link ? (
                    <a href={article.link} target="_blank" rel="noopener noreferrer">
                      {article.title || "Open article"} <ExternalLink size={14} />
                    </a>
                  ) : (
                    article.title || "Untitled article"
                  )}
                </h2>
                {article.publishedAt && <time dateTime={article.publishedAt}>{date.format(new Date(article.publishedAt))}</time>}
                {article.excerpt && <p>{article.excerpt}</p>}
              </article>
            </li>
          ))}
        </ul>
      ) : (
        <p className="reading-meta">No articles are available from this feed.</p>
      )}
    </>
  );
}
