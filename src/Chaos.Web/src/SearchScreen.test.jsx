import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React, { act } from "react";
import { createRoot } from "react-dom/client";
import { assertServerShape } from "./contractSupport.js";

globalThis.BroadcastChannel = undefined;
const { SearchScreen } = await import("./SearchScreen.jsx");
const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "https://example.test/app/#search" });
Object.assign(globalThis, {
  window: dom.window,
  document: dom.window.document,
  HTMLElement: dom.window.HTMLElement,
  history: dom.window.history,
  IS_REACT_ACT_ENVIRONMENT: true,
});

async function render(props) {
  const element = document.createElement("div");
  document.body.append(element);
  const root = createRoot(element);
  await act(async () => {
    root.render(<SearchScreen {...props} />);
  });
  return {
    element,
    refresh: async (revision) => {
      await act(async () => root.render(<SearchScreen {...props} revision={revision} />));
    },
    close: async () => {
      await act(async () => root.unmount());
      element.remove();
    },
  };
}

test("groups results and links back to the search", async () => {
  const result = {
    truncated: false,
    items: [
      { kind: "task", id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", title: "Task", detail: "Inbox", snippet: null, isTerminal: false },
      { kind: "page", id: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", title: "Page", detail: "Page", snippet: "match" },
    ],
  };
  assertServerShape("WebSearchResult", result);
  const search = async () => result;
  const added = [];
  const view = await render({
    initialQuery: "hello & world",
    session: { deviceId: "device" },
    offline: false,
    canWrite: true,
    addToDay: (item) => added.push(item.id),
    search,
  });
  try {
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 350));
    });
    assert.match(view.element.textContent, /2 results/);
    assert.match(view.element.textContent, /Tasks/);
    assert.match(view.element.textContent, /Pages/);
    const links = [...view.element.querySelectorAll(".rows a")];
    assert.equal(links.length, 2);
    assert.match(decodeURIComponent(links[0].getAttribute("href")), /from=#search\?q=hello%20%26%20world/);
    const add = view.element.querySelector('button[aria-label="Add Task to My Day"]');
    await act(async () => add.click());
    assert.deepEqual(added, [result.items[0].id]);
  } finally {
    await view.close();
  }
});

test("offline search explains that a connection is needed", async () => {
  const view = await render({ initialQuery: "hello", session: null, offline: true });
  try {
    assert.match(view.element.textContent, /Connect to search/);
  } finally {
    await view.close();
  }
});

test("a membership refresh replaces search results in the open screen", async () => {
  const seen = [];
  const view = await render({
    initialQuery: "blueprint",
    session: { deviceId: "device" },
    offline: false,
    search: async () => {
      seen.push(true);
      return {
        truncated: false,
        items:
          seen.length === 1
            ? [{ kind: "page", id: "bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb", title: "Shared blueprint", spaceName: "Team" }]
            : [],
      };
    },
  });
  try {
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 350));
    });
    assert.match(view.element.textContent, /Shared blueprint/);
    await view.refresh(1);
    assert.doesNotMatch(view.element.textContent, /Shared blueprint/);
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 350));
    });
    assert.match(view.element.textContent, /No results found/);
  } finally {
    await view.close();
  }
});
