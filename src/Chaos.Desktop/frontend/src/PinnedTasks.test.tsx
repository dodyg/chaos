import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React from "react";
import { type TaskResponse } from "#neoastra";

const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost" });
Object.defineProperties(globalThis, {
  window: { value: dom.window, configurable: true },
  document: { value: dom.window.document, configurable: true },
  navigator: { value: dom.window.navigator, configurable: true },
  HTMLElement: { value: dom.window.HTMLElement, configurable: true },
  Element: { value: dom.window.Element, configurable: true },
  Node: { value: dom.window.Node, configurable: true },
  DOMRect: { value: dom.window.DOMRect, configurable: true },
  CustomEvent: { value: dom.window.CustomEvent, configurable: true },
  MutationObserver: { value: dom.window.MutationObserver, configurable: true },
  getComputedStyle: { value: dom.window.getComputedStyle.bind(dom.window), configurable: true },
});
const { render, screen, waitFor, cleanup, within, fireEvent } = await import("@testing-library/react");
const userEvent = (await import("@testing-library/user-event")).default;
const { PinnedTasks, pinnedOf, maxPinned } = await import("./PinnedTasks");

function task(id: string, title: string, patch: Partial<TaskResponse> = {}): TaskResponse {
  return {
    id,
    title,
    spaceId: "space",
    containerId: "inbox",
    notes: "",
    status: "NotStarted",
    plannedDate: null,
    dueDate: null,
    version: "1",
    createdAtUtc: "2026-01-01T00:00:00Z",
    updatedAtUtc: "2026-01-01T00:00:00Z",
    priority: "Normal",
    estimateMinutes: null,
    category: "Personal",
    plannedTime: null,
    plannedZoneId: null,
    dueTime: null,
    dueZoneId: null,
    sectionId: null,
    claimedById: null,
    claimedAtUtc: null,
    claimExpiresAtUtc: null,
    agentReady: false,
    agentAssigneeId: null,
    pinnedAtUtc: null,
    ...patch,
  };
}

test("the pinned set is the first six pins, oldest first, and ignores unpinned tasks", () => {
  const items = Array.from({ length: 8 }, (_, index) =>
    task(`t${index}`, `Task ${index}`, { pinnedAtUtc: index === 3 ? null : `2026-02-0${index + 1}T00:00:00Z` }),
  );
  const pinned = pinnedOf(items);
  assert.equal(pinned.length, maxPinned);
  assert.deepEqual(
    pinned.map((row) => row.id),
    ["t0", "t1", "t2", "t4", "t5", "t6"],
  );
});

test("pinned tasks show as cards that open the task and can be unpinned", async () => {
  const opened: string[] = [];
  const unpinned: string[] = [];
  const items = [
    task("a", "Alpha", { pinnedAtUtc: "2026-02-01T00:00:00Z", dueDate: "2030-01-01", priority: "Urgent" }),
    task("b", "Bravo", { pinnedAtUtc: "2026-02-02T00:00:00Z", status: "Done" }),
  ];
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <PinnedTasks
      tasks={pinnedOf(items)}
      busy={false}
      locked={false}
      selectedId={null}
      onOpen={(row) => opened.push(row.id)}
      onUnpin={(row) => unpinned.push(row.id)}
    />,
    { container: dom.window.document.body },
  );
  const region = screen.getByRole("region", { name: "Pinned tasks" });
  assert.ok(within(region).getByText("2 of 6"));
  assert.equal(within(region).getAllByRole("listitem").length, 2);
  assert.ok(within(region).getByText("Urgent"));
  await user.click(within(region).getByRole("button", { name: "Alpha" }));
  await user.click(within(region).getByRole("button", { name: "Unpin Bravo" }));
  assert.deepEqual(opened, ["a"]);
  assert.deepEqual(unpinned, ["b"]);
  cleanup();
});

test("nothing is drawn when no task is pinned", () => {
  render(<PinnedTasks tasks={[]} busy={false} locked={false} selectedId={null} onOpen={() => {}} onUnpin={() => {}} />, {
    container: dom.window.document.body,
  });
  assert.equal(screen.queryByRole("region", { name: "Pinned tasks" }), null);
  cleanup();
});
