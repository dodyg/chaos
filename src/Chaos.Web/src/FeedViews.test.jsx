import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React, { act } from "react";
import { createRoot } from "react-dom/client";
import { FeedViews } from "./FeedViews.jsx";
import { assertServerShape } from "./contractSupport.js";

const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "https://example.test/app/#feeds" });
Object.assign(globalThis, {
  window: dom.window,
  document: dom.window.document,
  IS_REACT_ACT_ENVIRONMENT: true,
});

test("the feed river merges articles by date and keeps working if a publisher fails", async () => {
  const feeds = [
    { id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", title: "First", url: "https://first.example/rss" },
    { id: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", title: "Second", url: "https://second.example/rss" },
    { id: "cccccccc-cccc-cccc-cccc-cccccccccccc", title: "Failed", url: "https://failed.example/rss" },
  ];
  for (const feed of feeds) assertServerShape("WebFeed", feed);
  const articles = [
    { id: "shared-id", title: "Older article", publishedAt: "2026-12-04T13:00:00Z", link: null, excerpt: null },
    { id: "shared-id", title: "Newer article", publishedAt: "2026-12-05T13:00:00Z", link: null, excerpt: "A summary" },
    { id: "undated", title: "Undated article", publishedAt: null, link: null, excerpt: null },
  ];
  for (const article of articles) assertServerShape("WebFeedArticle", article);
  const loadArticles = async (_session, id) => {
    if (id === feeds[0].id) return { articles: [articles[2], articles[0]] };
    if (id === feeds[1].id) return { articles: [articles[1]] };
    throw new Error("Publisher unavailable");
  };

  const container = document.createElement("div");
  const root = createRoot(container);
  try {
    await act(async () => root.render(<FeedViews feeds={feeds} session={{ deviceId: "phone" }} loadArticles={loadArticles} />));
    assert.deepEqual(
      [...container.querySelectorAll("article h2")].map((heading) => heading.textContent),
      ["Newer article", "Older article", "Undated article"],
    );
    assert.equal(container.querySelector("article a").getAttribute("href"), "#feeds/" + feeds[1].id);
    assert.equal(container.querySelector('a[href="#feeds/manage"]').textContent.trim(), "Manage feeds");
    assert.match(container.querySelector('[role="alert"]').textContent, /Could not load one feed/);
  } finally {
    await act(async () => root.unmount());
  }
});

test("Manage feeds shows each publisher's failure and clears recovered feeds after a check", async () => {
  const feeds = [
    { id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", title: "First", url: "https://first.example/rss" },
    { id: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", title: "Second", url: "https://second.example/rss" },
    { id: "cccccccc-cccc-cccc-cccc-cccccccccccc", title: "Third", url: "https://third.example/rss" },
  ];
  let recovered = false;
  const calls = [];
  const loadArticles = async (_session, id) => {
    calls.push(id);
    if (id === feeds[0].id && !recovered) throw new Error("The feed returned HTTP 403.");
    if (id === feeds[2].id) throw new Error("That address did not return valid feed XML.");
    return { articles: [] };
  };
  const props = { feeds, session: { deviceId: "phone" }, loadArticles };
  const container = document.createElement("div");
  const root = createRoot(container);
  const errorFor = (feed) => container.querySelector(`a[href="#feeds/${feed.id}"] .feed-load-error`)?.textContent;

  try {
    await act(async () => root.render(<FeedViews {...props} />));
    await act(async () => root.render(<FeedViews {...props} manage />));
    assert.equal(calls.length, 3);
    assert.match(errorFor(feeds[0]), /Could not load feed\. The feed returned HTTP 403\./);
    assert.equal(errorFor(feeds[1]), undefined);
    assert.match(errorFor(feeds[2]), /Could not load feed\. That address did not return valid feed XML\./);

    recovered = true;
    await act(async () => container.querySelector(".screen-heading button").click());
    assert.equal(calls.length, 6);
    assert.equal(errorFor(feeds[0]), undefined);
    assert.match(errorFor(feeds[2]), /did not return valid feed XML/);
  } finally {
    await act(async () => root.unmount());
  }
});

test("opening the Feeds page reads the cache and only Refresh asks the publishers again", async () => {
  const feeds = [
    { id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", title: "First", url: "https://first.example/rss" },
    { id: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", title: "Second", url: "https://second.example/rss" },
  ];
  const calls = [];
  const loadArticles = async (_session, id, _signal, refresh) => {
    calls.push({ id, refresh });
    return { articles: [] };
  };
  const container = document.createElement("div");
  const root = createRoot(container);

  try {
    await act(async () => root.render(<FeedViews feeds={feeds} session={{ deviceId: "phone" }} loadArticles={loadArticles} />));
    assert.equal(calls.length, 2);
    assert.ok(
      calls.every((call) => !call.refresh),
      "opening the page must not ask for a refresh",
    );

    await act(async () => container.querySelector("button.feed-refresh").click());
    assert.equal(calls.length, 4);
    assert.ok(
      calls.slice(2).every((call) => call.refresh === true),
      "Refresh feeds must ask the publishers again",
    );
  } finally {
    await act(async () => root.unmount());
  }
});

test("articles show as each feed answers, so a slow publisher does not hold the page back", async () => {
  const feeds = [
    { id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", title: "Quick", url: "https://quick.example/rss" },
    { id: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", title: "Slow", url: "https://slow.example/rss" },
  ];
  let release;
  const slow = new Promise((resolve) => (release = resolve));
  const loadArticles = async (_session, id) => {
    if (id === feeds[1].id) return slow;
    return { articles: [{ id: "q1", title: "From the quick feed", publishedAt: "2026-12-05T13:00:00Z", link: null, excerpt: null }] };
  };
  const container = document.createElement("div");
  const root = createRoot(container);

  try {
    await act(async () => root.render(<FeedViews feeds={feeds} session={{ deviceId: "phone" }} loadArticles={loadArticles} />));
    assert.deepEqual(
      [...container.querySelectorAll("article h2")].map((heading) => heading.textContent),
      ["From the quick feed"],
    );
    assert.match(container.querySelector('[role="status"]').textContent, /Loading more articles/);
    assert.equal(container.querySelector("button.feed-refresh").disabled, true);

    await act(async () =>
      release({ articles: [{ id: "s1", title: "From the slow feed", publishedAt: "2026-12-06T13:00:00Z", link: null, excerpt: null }] }),
    );
    assert.deepEqual(
      [...container.querySelectorAll("article h2")].map((heading) => heading.textContent),
      ["From the slow feed", "From the quick feed"],
    );
    assert.equal(container.querySelector('[role="status"]'), null);
    assert.equal(container.querySelector("button.feed-refresh").disabled, false);
  } finally {
    await act(async () => root.unmount());
  }
});
