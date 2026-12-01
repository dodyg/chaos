import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React from "react";
import type { FeedDto, FeedItemDto, FeedImportOpmlRequest } from "#neoastra";

const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost" });
Object.defineProperties(globalThis, {
  window: { value: dom.window, configurable: true },
  document: { value: dom.window.document, configurable: true },
  navigator: { value: dom.window.navigator, configurable: true },
  HTMLElement: { value: dom.window.HTMLElement, configurable: true },
  DOMParser: { value: dom.window.DOMParser, configurable: true },
  getComputedStyle: { value: dom.window.getComputedStyle.bind(dom.window), configurable: true },
});
const { render, screen, waitFor, within, cleanup } = await import("@testing-library/react");
const userEvent = (await import("@testing-library/user-event")).default;
const { Feeds } = await import("./Feeds");
const { sanitizeFeedHtml, safeWebUrl } = await import("./feedHtml");
type Api = NonNullable<React.ComponentProps<typeof Feeds>["api"]>;

function feed(patch: Partial<FeedDto> = {}): FeedDto {
  return {
    id: "f1",
    url: "https://example.com/feed",
    title: "Example Cast",
    siteUrl: null,
    lastAttemptUtc: null,
    lastSuccessUtc: null,
    lastError: null,
    ...patch,
  };
}

function item(patch: Partial<FeedItemDto> = {}): FeedItemDto {
  return {
    feedId: "f1",
    externalId: "a",
    feedTitle: "Example Cast",
    title: "Episode one",
    link: "https://example.com/1",
    author: null,
    publishedUtc: "2026-11-30T08:00:00.000Z",
    html: "<p>Show notes</p>",
    imageUrl: null,
    enclosureUrl: null,
    enclosureType: null,
    ...patch,
  };
}

function fakeApi(items: FeedItemDto[], extra: Partial<Api> = {}): Api {
  const ok = { ok: true as const, error: null };
  return {
    list: async () => ({ ...ok, feeds: [feed()], settings: { refreshMinutes: 10, maxItemsPerFeed: 500, expireDays: 0 } }),
    items: async () => ({ ...ok, items }),
    subscribe: async () => ({ ...ok, feed: feed(), refreshError: null }),
    unsubscribe: async () => ok,
    unsubscribeMany: async (request: { feedIds: readonly string[] }) => ({ ...ok, removed: request.feedIds.length }),
    refresh: async () => ({ ...ok, newItems: 0, failed: 0 }),
    setSettings: async () => ok,
    previewOpml: async () => ({ ...ok, feeds: [] }),
    importOpml: async () => ({ ...ok, added: 0, skipped: 0, invalid: 0 }),
    ...extra,
  } as unknown as Api;
}

test("the sanitizer keeps reading markup and drops scripts, handlers, bad links and trackers", () => {
  const html = sanitizeFeedHtml(
    `<p onclick="x()">Hi <a href="javascript:alert(1)">bad</a> <a href="/rel" onclick="y()">ok</a></p><script>alert(1)</script>` +
      `<img src="/pic.png" onerror="z()"><img src="https://t.example/p.gif" width="1" height="1"><iframe src="https://evil"></iframe>`,
    "https://example.com/post/1",
  );
  assert.ok(!/script|onclick|onerror|javascript:|iframe|t\.example/.test(html), html);
  assert.ok(html.includes('href="https://example.com/rel"'));
  assert.ok(html.includes('src="https://example.com/pic.png"'));
  assert.equal(safeWebUrl("data:text/html,x"), null);
});

test("the river shows an article with its picture and a player for a podcast", async () => {
  const api = fakeApi([
    item({ imageUrl: "https://example.com/cover.jpg", enclosureUrl: "https://example.com/ep1.mp3", enclosureType: "audio/mpeg" }),
    item({
      externalId: "b",
      title: "Inline picture",
      html: '<p><img src="https://example.com/x.png" alt="x"></p>',
      imageUrl: "https://example.com/x.png",
    }),
  ]);
  render(<Feeds api={api} openExternal={() => {}} pollMs={0} />);

  const first = await screen.findByRole("article", { name: "Episode one" });
  assert.equal(first.querySelector("img")?.getAttribute("src"), "https://example.com/cover.jpg");
  const player = first.querySelector("audio");
  assert.equal(player?.getAttribute("src"), "https://example.com/ep1.mp3");
  assert.equal(player?.hasAttribute("controls"), true);
  const second = screen.getByRole("article", { name: "Inline picture" });
  assert.equal(second.querySelectorAll("img").length, 1, "a lead picture already in the body is not shown twice");
  cleanup();
});

test("an article without a title shows no title, and Open original is an icon with a name", async () => {
  const opened: string[] = [];
  render(<Feeds api={fakeApi([item({ title: "", html: "<p>Just a note</p>" })])} openExternal={(url) => opened.push(url)} pollMs={0} />);

  const article = await screen.findByRole("article", { name: "Article from Example Cast" });
  assert.equal(within(article).queryByRole("heading"), null);
  const open = within(article).getByRole("button", { name: "Open original" });
  assert.equal(open.textContent, "");
  await userEvent.setup().click(open);
  assert.deepEqual(opened, ["https://example.com/1"]);
  cleanup();
});

test("opening an article link goes through the host", async () => {
  const opened: string[] = [];
  const api = fakeApi([item({ html: '<p><a href="https://example.com/more">more</a></p>' })]);
  const user = userEvent.setup();
  render(<Feeds api={api} openExternal={(url) => opened.push(url)} pollMs={0} />);

  const article = await screen.findByRole("article", { name: "Episode one" });
  await user.click(within(article).getByRole("link", { name: "more" }));
  assert.equal(within(article).queryByRole("button", { name: /Mark/ }), null, "reading is not tracked");

  assert.deepEqual(opened, ["https://example.com/more"]);
  cleanup();
});

test("importing lets the person choose which feeds to follow", async () => {
  let sent: FeedImportOpmlRequest | null = null;
  const api = fakeApi([item()], {
    previewOpml: async () => ({
      ok: true,
      error: null,
      feeds: [
        { title: "Alpha", feedUrl: "https://alpha.example/feed", siteUrl: null, category: "News", alreadySubscribed: false },
        { title: "Beta", feedUrl: "https://beta.example/feed", siteUrl: null, category: "News", alreadySubscribed: false },
        { title: "Gamma", feedUrl: "https://gamma.example/feed", siteUrl: null, category: null, alreadySubscribed: true },
      ],
    }),
    importOpml: async (request) => {
      sent = request;
      return { ok: true, error: null, added: 1, skipped: 0, invalid: 0 };
    },
  });
  const user = userEvent.setup();
  render(<Feeds api={api} openExternal={() => {}} pollMs={0} />);

  await user.click(await screen.findByRole("button", { name: "Manage feeds" }));
  await user.click(await screen.findByRole("button", { name: /Import OPML/ }));
  const dialog = await screen.findByRole("dialog");
  const file = new dom.window.File(["<opml/>"], "feeds.opml", { type: "text/xml" });
  await user.upload(within(dialog).getByLabelText("OPML file") as HTMLInputElement, file as unknown as File);

  const gamma = await within(dialog).findByRole("checkbox", { name: /Gamma/ });
  assert.equal((gamma as HTMLInputElement).disabled, true);
  await user.click(within(dialog).getByRole("checkbox", { name: /Beta/ }));
  await user.click(within(dialog).getByRole("button", { name: "Subscribe to 1 feed" }));

  await waitFor(() => assert.ok(sent));
  assert.deepEqual(sent!.feeds, [{ feedUrl: "https://alpha.example/feed", title: "Alpha" }]);
  cleanup();
});

test("a search box replaces the feed selector and asks for the typed text", async () => {
  const asked: (string | null)[] = [];
  const api = fakeApi([item()], {
    items: async (request) => {
      asked.push(request.query);
      return {
        ok: true,
        error: null,
        items: request.query ? [item({ title: "A match" })] : [item(), item({ externalId: "b", title: "Other" })],
      };
    },
  });
  const user = userEvent.setup();
  render(<Feeds api={api} openExternal={() => {}} pollMs={0} debounceMs={0} />);

  await screen.findByRole("article", { name: "Episode one" });
  assert.equal(screen.queryByLabelText("Feed"), null, "the feed selector is gone");
  await user.type(screen.getByLabelText("Search articles"), "fox");

  await screen.findByRole("article", { name: "A match" });
  assert.equal(screen.queryByRole("article", { name: "Episode one" }), null);
  assert.ok(screen.getByText(/1 article, best match first/));
  assert.equal(asked.at(0), null);
  assert.equal(asked.at(-1), "fox");

  await user.clear(screen.getByLabelText("Search articles"));
  await screen.findByRole("article", { name: "Episode one" });
  assert.equal(asked.at(-1), null);
  cleanup();
});

test("a search with no results says so", async () => {
  const api = fakeApi([item()], { items: async (request) => ({ ok: true, error: null, items: request.query ? [] : [item()] }) });
  const user = userEvent.setup();
  render(<Feeds api={api} openExternal={() => {}} pollMs={0} debounceMs={0} />);

  await user.type(await screen.findByLabelText("Search articles"), "zzz");

  assert.ok(await screen.findByText("No articles match"));
  cleanup();
});

test("the refresh interval is chosen under Manage feeds", async () => {
  const saved: number[] = [];
  const api = fakeApi([item()], {
    setSettings: async (request) => {
      saved.push(request.refreshMinutes);
      return { ok: true, error: null };
    },
  });
  const user = userEvent.setup();
  render(<Feeds api={api} openExternal={() => {}} pollMs={0} />);

  await user.click(await screen.findByRole("button", { name: "Manage feeds" }));
  const select = screen.getByLabelText("Check feeds every") as HTMLSelectElement;
  assert.equal(select.value, "10");
  await user.selectOptions(select, "30");

  assert.deepEqual(saved, [30]);
  cleanup();
});

function manyFeeds(count: number): FeedDto[] {
  return Array.from({ length: count }, (_, index) =>
    feed({
      id: `f${index}`,
      title: `Feed ${String(index).padStart(3, "0")}`,
      url: `https://site${index}.example/rss`,
      lastSuccessUtc: "2026-11-30T08:00:00.000Z",
      lastAttemptUtc: "2026-11-30T08:00:00.000Z",
      lastError: index % 10 === 0 ? "The feed was not found at that address." : null,
    }),
  );
}

test("the manage page pages, searches and filters a long list of feeds", async () => {
  const api = fakeApi([item()], {
    list: async () => ({
      ok: true,
      error: null,
      feeds: manyFeeds(120),
      settings: { refreshMinutes: 10, maxItemsPerFeed: 500, expireDays: 0 },
    }),
  });
  const user = userEvent.setup();
  render(<Feeds api={api} openExternal={() => {}} pollMs={0} />);

  await user.click(await screen.findByRole("button", { name: "Manage feeds" }));
  await screen.findByRole("heading", { name: "Manage feeds" });
  assert.equal(screen.getAllByRole("row").length, 51, "one header row and 50 feeds on the first page");
  await user.click(screen.getByRole("button", { name: "Next" }));
  assert.equal(screen.getAllByRole("row").length, 51);
  await user.click(screen.getByRole("button", { name: "Next" }));
  assert.equal(screen.getAllByRole("row").length, 21, "the last page holds the remaining 20");

  await user.type(screen.getByLabelText("Search feeds"), "site7");
  assert.ok(screen.getByText(/of 120 feeds/));
  assert.equal(screen.getAllByRole("row").length, 12, "site7 and site70 to site79");

  await user.clear(screen.getByLabelText("Search feeds"));
  await user.selectOptions(screen.getByLabelText("Status"), "failing");
  assert.equal(screen.getAllByRole("row").length, 13, "every tenth feed fails");
  cleanup();
});

test("selecting every match and unfollowing asks first and removes them together", async () => {
  const removed: string[][] = [];
  const api = fakeApi([item()], {
    list: async () => ({
      ok: true,
      error: null,
      feeds: manyFeeds(120),
      settings: { refreshMinutes: 10, maxItemsPerFeed: 500, expireDays: 0 },
    }),
    unsubscribeMany: async (request) => {
      removed.push([...request.feedIds]);
      return { ok: true, error: null, removed: request.feedIds.length };
    },
  });
  const user = userEvent.setup();
  render(<Feeds api={api} openExternal={() => {}} pollMs={0} />);

  await user.click(await screen.findByRole("button", { name: "Manage feeds" }));
  await user.selectOptions(await screen.findByLabelText("Status"), "failing");
  await user.click(screen.getByLabelText(/Select all 12 shown/));
  await user.click(screen.getByRole("button", { name: /Unfollow selected/ }));
  assert.equal(removed.length, 0, "nothing happens before the person confirms");
  await user.click(screen.getByRole("button", { name: "Unfollow 12" }));

  await waitFor(() => assert.equal(removed.length, 1));
  assert.equal(removed[0].length, 12);
  assert.ok(removed[0].every((id) => Number(id.slice(1)) % 10 === 0));
  cleanup();
});

test("how long articles are kept is set on the manage page", async () => {
  const saved: { refreshMinutes: number; maxItemsPerFeed: number; expireDays: number }[] = [];
  let current = { refreshMinutes: 10, maxItemsPerFeed: 500, expireDays: 0 };
  const api = fakeApi([item()], {
    list: async () => ({ ok: true, error: null, feeds: [feed()], settings: { ...current } }),
    setSettings: async (request) => {
      current = { ...request };
      saved.push({ ...request });
      return { ok: true, error: null };
    },
  });
  const user = userEvent.setup();
  render(<Feeds api={api} openExternal={() => {}} pollMs={0} />);

  await user.click(await screen.findByRole("button", { name: "Manage feeds" }));
  const keep = (await screen.findByLabelText("Keep at most, per feed")) as HTMLSelectElement;
  const expire = screen.getByLabelText("Delete articles older than") as HTMLSelectElement;
  assert.equal(keep.value, "500");
  assert.equal(expire.value, "0");
  await user.selectOptions(keep, "100");
  await user.selectOptions(expire, "30");

  assert.deepEqual(saved.at(-1), { refreshMinutes: 10, maxItemsPerFeed: 100, expireDays: 30 });
  cleanup();
});

test("an article's link can be added to the pad as a new site", async () => {
  const added: { url: string }[] = [];
  const siteApi = {
    add: async (request: { operationId: string; url: string }) => {
      added.push({ url: request.url });
      return { ok: true as const, item: null, error: null };
    },
  } as unknown as NonNullable<React.ComponentProps<typeof Feeds>["siteApi"]>;
  const user = userEvent.setup();
  render(<Feeds api={fakeApi([item()])} siteApi={siteApi} openExternal={() => {}} pollMs={0} />);

  const article = await screen.findByRole("article", { name: "Episode one" });
  await user.click(within(article).getByRole("button", { name: "Add to your pad as a new site" }));

  assert.deepEqual(added, [{ url: "https://example.com/1" }]);
  const done = await within(article).findByRole("button", { name: "Added to your pad" });
  assert.equal((done as HTMLButtonElement).disabled, true, "one click adds the note once");
  assert.ok(await screen.findByText(/Added to your pad\./));
  cleanup();
});

test("a failed add to the pad shows the reason and can be tried again", async () => {
  const siteApi = {
    add: async () => ({ ok: false as const, item: null, error: { message: "The pad is full." } }),
  } as unknown as NonNullable<React.ComponentProps<typeof Feeds>["siteApi"]>;
  const user = userEvent.setup();
  render(<Feeds api={fakeApi([item()])} siteApi={siteApi} openExternal={() => {}} pollMs={0} />);

  const article = await screen.findByRole("article", { name: "Episode one" });
  await user.click(within(article).getByRole("button", { name: "Add to your pad as a new site" }));

  assert.ok(await screen.findByText("The pad is full."));
  assert.equal((within(article).getByRole("button", { name: "Add to your pad as a new site" }) as HTMLButtonElement).disabled, false);
  cleanup();
});
