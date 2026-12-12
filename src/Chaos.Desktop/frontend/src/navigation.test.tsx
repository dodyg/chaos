import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React from "react";
import { containerRpc, recurrenceRpc, taskRpc, type ContainerResponse, type TaskResponse, type ListTasksResponse } from "#neoastra";

const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost" });
Object.defineProperties(globalThis, {
  window: { value: dom.window, configurable: true },
  document: { value: dom.window.document, configurable: true },
  navigator: { value: dom.window.navigator, configurable: true },
  HTMLElement: { value: dom.window.HTMLElement, configurable: true },
  getComputedStyle: { value: dom.window.getComputedStyle.bind(dom.window), configurable: true },
  requestAnimationFrame: { value: (callback: FrameRequestCallback) => setTimeout(() => callback(Date.now()), 0), configurable: true },
  cancelAnimationFrame: { value: (handle: number) => clearTimeout(handle), configurable: true },
});
const { render, screen, waitFor, cleanup, act, within, fireEvent } = await import("@testing-library/react");
const userEvent = (await import("@testing-library/user-event")).default;
const { App } = await import("./App");

function row(id: string, title: string): TaskResponse {
  return {
    id,
    title,
    spaceId: "space",
    containerId: id,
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
  };
}

test("completion filtering covers sections and preserves full ordering when hidden tasks intervene", async () => {
  const container: ContainerResponse = {
    id: "project",
    name: "Sprint",
    kind: "Project",
    version: "1",
    archived: false,
    deadlineDate: null,
    defaultCategory: null,
  };
  const items = [
    {
      ...row("first", "First open task"),
      containerId: "project",
      sectionId: "phase",
      notes: "## Full details\n\nA **rendered** description.",
    },
    { ...row("done", "Completed task"), containerId: "project", sectionId: "phase", status: "Done" },
    { ...row("last", "Last open task"), containerId: "project", sectionId: "phase", status: "InProgress" },
    { ...row("cancelled", "Cancelled task"), containerId: "project", status: "Cancelled" },
  ];
  const moves: number[] = [];
  const api = {
    taskRpc: {
      ...taskRpc,
      listInbox: async () => ({ ok: true, tasks: [], error: null }),
      listDeleted: async () => ({ ok: true, tasks: [], error: null }),
      reorder: async (request: { insertionIndex: number }) => {
        moves.push(request.insertionIndex);
        return { ok: true, task: items[0], error: null, operationId: "move", warning: null };
      },
    },
    containerRpc: {
      ...containerRpc,
      list: async () => ({ ok: true, containers: [container], error: null }),
      listDeleted: async () => ({ ok: true, containers: [], error: null }),
      tasks: async () => ({ ok: true, tasks: items, error: null }),
      sections: async () => ({ ok: true, sections: [{ id: "phase", title: "Phase", version: "1" }], error: null }),
      deletedSections: async () => ({ ok: true, sections: [], error: null }),
    },
  };
  const user = userEvent.setup({ document: dom.window.document });
  render(<App initialView="tasks" api={api} templates={<></>} />, { container: dom.window.document.body });
  try {
    await user.click(await screen.findByRole("button", { name: "Sprint" }));
    await screen.findByRole("button", { name: "Completed task" });
    await user.click(within(screen.getByRole("radiogroup", { name: "Completion" })).getByRole("radio", { name: "Open" }));
    assert.equal(screen.queryByRole("button", { name: "Completed task" }) === null, true);
    assert.equal(screen.queryByRole("button", { name: "Cancelled task" }) === null, true);
    assert.ok(screen.getByRole("button", { name: "Last open task" }));
    await user.click(screen.getByRole("button", { name: "View First open task" }));
    const panel = screen.getByRole("complementary", { name: "View task" });
    assert.ok(within(panel).getByRole("heading", { name: "Full details" }));
    assert.equal(within(panel).queryByRole("textbox", { name: "Title" }), null);
    await user.click(within(panel).getByRole("button", { name: "Edit task" }));
    assert.ok(screen.getByRole("textbox", { name: "Title" }));
    await user.click(screen.getByRole("button", { name: "Close task editor" }));
    const source = screen.getByRole("button", { name: "First open task" }).closest("li")!;
    const target = screen.getByRole("button", { name: "Last open task" }).closest("li")!.firstElementChild!;
    const dataTransfer = { setData() {}, effectAllowed: "", dropEffect: "" };
    fireEvent.dragStart(within(source).getByTitle("Drag to reorder"), { dataTransfer });
    fireEvent.dragOver(target, { dataTransfer, clientY: 100 });
    const drop = new dom.window.MouseEvent("drop", { bubbles: true, cancelable: true, clientY: 100 });
    Object.defineProperty(drop, "dataTransfer", { value: dataTransfer });
    fireEvent(target, drop);
    await waitFor(() => assert.deepEqual(moves, [2]));
    await user.click(within(screen.getByRole("radiogroup", { name: "Completion" })).getByRole("radio", { name: "Finished" }));
    assert.ok(screen.getByRole("button", { name: "Completed task" }));
    assert.ok(screen.getByRole("button", { name: "Cancelled task" }));
    assert.equal(screen.queryByRole("button", { name: "First open task" }) === null, true);
    assert.ok(screen.getByText("Showing 2 of 4 tasks"));
    await user.click(within(screen.getByRole("radiogroup", { name: "Completion" })).getByRole("radio", { name: "All" }));
    assert.ok(screen.getByRole("button", { name: "First open task" }));
    assert.ok(screen.getByText("Showing 4 of 4 tasks"));
  } finally {
    cleanup();
  }
});

test("deleting an active repeating task offers skip or end and delete", async () => {
  const repeated = { ...row("repeat", "Repeated"), containerId: "inbox" };
  let ended = false;
  const api = {
    taskRpc: {
      ...taskRpc,
      listInbox: async () => ({ ok: true, tasks: [repeated], error: null }),
      listDeleted: async () => ({ ok: true, tasks: [], error: null }),
    },
    containerRpc: {
      ...containerRpc,
      list: async () => ({ ok: true, containers: [], error: null }),
      listDeleted: async () => ({ ok: true, containers: [], error: null }),
    },
    recurrenceRpc: {
      ...recurrenceRpc,
      get: async () => ({
        ok: true,
        rule: {
          mode: "FixedSchedule",
          frequency: "Day",
          interval: 1,
          anchorDate: "2026-11-10",
          anchorTime: null,
          zoneId: "UTC",
          weekdays: [],
          monthDay: null,
          ordinal: null,
          ordinalWeekday: null,
          monthOfYear: null,
          endKind: "Never",
          count: null,
          untilDate: null,
        },
        ended: false,
        occurrences: [
          {
            taskId: repeated.id,
            nominalKey: "2026-11-10T00:00:00",
            effectiveLocal: "2026-11-10T00:00:00",
            state: "Active",
            completedAtUtc: null,
            revision: "1",
          },
        ],
        error: null,
        rotation: null,
        nextHosts: null,
      }),
      endAndDelete: async (request: { operationId: string }) => {
        ended = true;
        return { ok: true, task: repeated, operationId: request.operationId, error: null, warning: null };
      },
    },
  };
  const user = userEvent.setup({ document: dom.window.document });
  render(<App initialView="tasks" api={api} templates={<></>} />, { container: dom.window.document.body });
  await screen.findByRole("button", { name: "Repeated" });
  await user.click(screen.getByRole("button", { name: "Delete Repeated" }));
  const dialog = await screen.findByRole("dialog", { name: "Delete repeating task?" });
  assert.ok(within(dialog).getByRole("button", { name: "Skip this occurrence" }));
  await user.click(within(dialog).getByRole("button", { name: "End and delete" }));
  await waitFor(() => assert.equal(ended, true));
  cleanup();
});

test("a delayed previous list cannot replace the selected list", async () => {
  let finishA!: (value: ListTasksResponse) => void;
  const slowA = new Promise<ListTasksResponse>((resolve) => {
    finishA = resolve;
  });
  let requestedA = false;
  let finishedA = false;
  const containers: ContainerResponse[] = ["a", "b"].map((id) => ({
    id,
    name: id.toUpperCase(),
    kind: "List",
    version: "1",
    archived: false,
    deadlineDate: null,
    defaultCategory: null,
  }));
  const api = {
    taskRpc: {
      ...taskRpc,
      listInbox: async () => ({ ok: true, tasks: [], error: null }),
      listDeleted: async (request: { containerId: string | null }) => {
        if (request.containerId === "a") finishedA = true;
        return { ok: true, tasks: [], error: null };
      },
    },
    containerRpc: {
      ...containerRpc,
      list: async () => ({ ok: true, containers, error: null }),
      listDeleted: async () => ({ ok: true, containers: [], error: null }),
      tasks: async (request: { containerId: string }) => {
        if (request.containerId === "a") {
          requestedA = true;
          return slowA;
        }
        return { ok: true, tasks: [row("b", "Task B")], error: null };
      },
      sections: async () => ({ ok: true, sections: [], error: null }),
      deletedSections: async () => ({ ok: true, sections: [], error: null }),
    },
  };
  const user = userEvent.setup({ document: dom.window.document });
  render(<App initialView="tasks" api={api} templates={<></>} />, { container: dom.window.document.body });
  await screen.findByRole("button", { name: "A" });
  await user.click(within(screen.getByRole("navigation", { name: "Lists and projects" })).getByRole("button", { name: "A" }));
  await waitFor(() => assert.equal(requestedA, true));
  await user.click(within(screen.getByRole("navigation", { name: "Lists and projects" })).getByRole("button", { name: "B" }));
  await screen.findByRole("button", { name: "Task B" });
  await act(async () => {
    finishA({ ok: true, tasks: [row("a", "Task A")], error: null });
    await slowA;
  });
  await waitFor(() => assert.equal(finishedA, true));
  assert.equal(screen.queryByRole("button", { name: "Task A" }), null);
  assert.ok(screen.getByRole("button", { name: "Task B" }));
  cleanup();
});

test("list and project sections collapse independently and bulk selection skips hidden rows", async () => {
  const container: ContainerResponse = {
    id: "project",
    name: "Project",
    kind: "List",
    version: "1",
    archived: false,
    deadlineDate: null,
    defaultCategory: null,
  };
  const containers: ContainerResponse[] = [
    { ...container, id: "list", name: "List" },
    { ...container, kind: "Project" },
  ];
  const api = {
    taskRpc: {
      ...taskRpc,
      listInbox: async () => ({ ok: true, tasks: [], error: null }),
      listDeleted: async () => ({ ok: true, tasks: [], error: null }),
    },
    containerRpc: {
      ...containerRpc,
      list: async () => ({ ok: true, containers, error: null }),
      listDeleted: async () => ({ ok: true, containers: [], error: null }),
      tasks: async ({ containerId }: { containerId: string }) => ({
        ok: true,
        tasks: [
          { ...row("one", "Loose task"), containerId, sectionId: null },
          { ...row("two", "Section task"), containerId, sectionId: "section" },
        ],
        error: null,
      }),
      sections: async () => ({ ok: true, sections: [{ id: "section", title: "Phase", version: "1" }], error: null }),
      progress: async () => ({ ok: true, doneCount: 0, totalCount: 2, doneSubtaskCount: 0, totalSubtaskCount: 0, error: null }),
      deletedSections: async () => ({ ok: true, sections: [], error: null }),
    },
  };
  const user = userEvent.setup({ document: dom.window.document });
  render(<App initialView="tasks" api={api} templates={<></>} />, { container: dom.window.document.body });
  try {
    for (const item of containers) {
      const sidebar = within(await screen.findByRole("navigation", { name: "Lists and projects" }));
      await user.click(await sidebar.findByRole("button", { name: item.name }));
      const phase = await screen.findByRole("button", { name: /^Phase/ });
      const unsectioned = screen.getByRole("button", { name: /^Unsectioned/ });
      assert.match(phase.textContent ?? "", /1$/);
      assert.match(unsectioned.textContent ?? "", /1$/);
      assert.equal(phase.getAttribute("aria-expanded"), "true");
      assert.ok(screen.getByRole("button", { name: "View Section task" }));
      await user.click(phase);
      assert.equal(phase.getAttribute("aria-expanded"), "false");
      assert.equal(screen.queryByRole("list", { name: "Phase tasks" }), null);
      assert.ok(screen.getByRole("button", { name: "Loose task" }));

      await user.click(screen.getByRole("button", { name: "Select" }));
      await user.click(screen.getByRole("button", { name: "Select all 1" }));
      assert.ok(screen.getByRole("checkbox", { name: "Select Loose task", checked: true }));
      await user.click(screen.getByRole("button", { name: "Done selecting" }));

      await user.click(unsectioned);
      assert.equal(screen.queryByRole("button", { name: "Loose task" }), null);
      assert.equal(phase.getAttribute("aria-expanded"), "false");
      phase.focus();
      await user.keyboard("{Enter}");
      assert.ok(screen.getByRole("button", { name: "Section task" }));
      assert.equal(unsectioned.getAttribute("aria-expanded"), "false");
    }
  } finally {
    cleanup();
  }
});

test("dragging a task below a sibling sends the corresponding reorder", async () => {
  const first = { ...row("first", "First"), containerId: "inbox" };
  const second = { ...row("second", "Second"), containerId: "inbox" };
  let requested: { taskId: string; insertionIndex: number; expectedVersion: string } | null = null;
  const api = {
    taskRpc: {
      ...taskRpc,
      listInbox: async () => ({ ok: true, tasks: [first, second], error: null }),
      listDeleted: async () => ({ ok: true, tasks: [], error: null }),
      reorder: async (request: { operationId: string; taskId: string; expectedVersion: string; insertionIndex: number }) => {
        requested = request;
        return { ok: true, operationId: request.operationId, task: first, error: null, warning: null };
      },
    },
    containerRpc: {
      ...containerRpc,
      list: async () => ({ ok: true, containers: [], error: null }),
      listDeleted: async () => ({ ok: true, containers: [], error: null }),
    },
  };
  render(<App initialView="tasks" api={api} templates={<></>} />, { container: dom.window.document.body });
  const firstButton = await screen.findByRole("button", { name: "First" });
  const secondButton = screen.getByRole("button", { name: "Second" });
  const source = firstButton.closest("li")!;
  const target = secondButton.closest("li")!.firstElementChild!;
  const dataTransfer = { setData() {}, effectAllowed: "", dropEffect: "" };
  fireEvent.dragStart(within(source).getByTitle("Drag to reorder"), { dataTransfer });
  fireEvent.dragOver(target, { dataTransfer, clientY: 100 });
  const drop = new dom.window.MouseEvent("drop", { bubbles: true, cancelable: true, clientY: 100 });
  Object.defineProperty(drop, "dataTransfer", { value: dataTransfer });
  fireEvent(target, drop);
  await waitFor(() =>
    assert.deepEqual(
      requested && { taskId: requested.taskId, insertionIndex: requested.insertionIndex, expectedVersion: requested.expectedVersion },
      { taskId: "first", insertionIndex: 1, expectedVersion: "1" },
    ),
  );
  cleanup();
});

test("dragging onto a different section does not reorder the wrong sibling set", async () => {
  const container: ContainerResponse = {
    id: "project",
    name: "Project",
    kind: "List",
    version: "1",
    archived: false,
    deadlineDate: null,
    defaultCategory: null,
  };
  let reordered = false;
  const api = {
    taskRpc: {
      ...taskRpc,
      listInbox: async () => ({ ok: true, tasks: [], error: null }),
      listDeleted: async () => ({ ok: true, tasks: [], error: null }),
      reorder: async (request: { operationId: string }) => {
        reordered = true;
        return { ok: true, operationId: request.operationId, task: row("one", "Outside"), error: null, warning: null };
      },
    },
    containerRpc: {
      ...containerRpc,
      list: async () => ({ ok: true, containers: [container], error: null }),
      listDeleted: async () => ({ ok: true, containers: [], error: null }),
      tasks: async () => ({
        ok: true,
        tasks: [
          { ...row("one", "Outside"), containerId: "project" },
          { ...row("two", "Inside"), containerId: "project", sectionId: "section" },
        ],
        error: null,
      }),
      sections: async () => ({ ok: true, sections: [{ id: "section", title: "Phase", version: "1" }], error: null }),
      deletedSections: async () => ({ ok: true, sections: [], error: null }),
    },
  };
  const user = userEvent.setup({ document: dom.window.document });
  render(<App initialView="tasks" api={api} templates={<></>} />, { container: dom.window.document.body });
  await screen.findByRole("button", { name: "Project" });
  await user.click(within(screen.getByRole("navigation", { name: "Lists and projects" })).getByRole("button", { name: "Project" }));
  const outside = (await screen.findByRole("button", { name: "Outside" })).closest("li")!;
  const inside = (await screen.findByRole("button", { name: "Inside" })).closest("li")!;
  const dataTransfer = { setData() {}, effectAllowed: "", dropEffect: "" };
  fireEvent.dragStart(within(outside).getByTitle("Drag to reorder"), { dataTransfer });
  fireEvent.drop(inside, { dataTransfer });
  assert.equal(reordered, false);
  cleanup();
});

test("dragging moves a task into a collapsed section and back to unsectioned", async (context) => {
  context.after(cleanup);
  const container: ContainerResponse = {
    id: "project",
    name: "Project",
    kind: "List",
    version: "1",
    archived: false,
    deadlineDate: null,
    defaultCategory: null,
  };
  let current = { ...row("one", "Outside"), containerId: "project" };
  const moves: Parameters<typeof containerRpc.moveTask>[0][] = [];
  const api = {
    taskRpc: {
      ...taskRpc,
      listInbox: async () => ({ ok: true, tasks: [], error: null }),
      listDeleted: async () => ({ ok: true, tasks: [], error: null }),
    },
    containerRpc: {
      ...containerRpc,
      list: async () => ({ ok: true, containers: [container], error: null }),
      listDeleted: async () => ({ ok: true, containers: [], error: null }),
      tasks: async () => ({ ok: true, tasks: [current], error: null }),
      sections: async () => ({ ok: true, sections: [{ id: "section", title: "Phase", version: "1" }], error: null }),
      moveTask: async (request: Parameters<typeof containerRpc.moveTask>[0]) => {
        moves.push(request);
        current = { ...current, sectionId: request.sectionId, version: String(Number(current.version) + 1) };
        return { ok: true, operationId: request.operationId, task: current, error: null, warning: null };
      },
    },
  };
  const user = userEvent.setup({ document: dom.window.document });
  render(<App initialView="tasks" api={api} templates={<></>} />, { container: dom.window.document.body });
  await user.click(within(await screen.findByRole("navigation", { name: "Lists and projects" })).getByRole("button", { name: "Project" }));
  await screen.findByRole("button", { name: "Outside" });
  const data = new Map<string, string>();
  const dataTransfer = {
    setData: (type: string, value: string) => {
      data.set(type, value);
    },
    getData: (type: string) => data.get(type) ?? "",
    get types() {
      return [...data.keys()];
    },
    effectAllowed: "",
    dropEffect: "",
  };
  function dragTo(target: HTMLElement) {
    const source = screen.getByRole("button", { name: "Outside" }).closest("li")!;
    fireEvent.dragStart(within(source).getByTitle("Drag to reorder"), { dataTransfer });
    fireEvent.dragOver(target, { dataTransfer });
    fireEvent.drop(target, { dataTransfer });
  }
  const phase = await screen.findByRole("region", { name: "Phase tasks" });
  const phaseToggle = within(phase).getByRole("button", { name: /^Phase/ });
  await user.click(phaseToggle);
  dragTo(phase);
  await waitFor(() => assert.equal(moves.length, 1));
  await waitFor(() => assert.match(phaseToggle.textContent ?? "", /1$/));
  assert.equal(within(phase).queryByRole("list"), null);
  await user.click(phaseToggle);
  await waitFor(() => assert.ok(within(screen.getByRole("region", { name: "Phase tasks" })).getByRole("button", { name: "Outside" })));
  assert.equal(moves[0].sectionId, "section");
  dragTo(screen.getByRole("region", { name: "Unsectioned tasks" }));
  await waitFor(() => assert.equal(moves.length, 2));
  assert.equal(moves[1].sectionId, null);
  assert.equal(moves[1].expectedVersion, "2");
});

test("dragging a list in the list navigation reorders it and keeps the Inbox first", async () => {
  const containers: ContainerResponse[] = [
    { id: "inbox", name: "Inbox", kind: "Inbox", version: "1", archived: false, deadlineDate: null, defaultCategory: null },
    { id: "a", name: "Alpha", kind: "List", version: "2", archived: false, deadlineDate: null, defaultCategory: null },
    { id: "b", name: "Beta", kind: "Project", version: "5", archived: false, deadlineDate: null, defaultCategory: null },
  ];
  const calls: Parameters<typeof containerRpc.reorder>[0][] = [];
  let listCalls = 0;
  const api = {
    taskRpc: {
      ...taskRpc,
      listInbox: async () => ({ ok: true, tasks: [], error: null }),
      listDeleted: async () => ({ ok: true, tasks: [], error: null }),
    },
    containerRpc: {
      ...containerRpc,
      list: async () => {
        listCalls++;
        return { ok: true, containers, error: null };
      },
      listDeleted: async () => ({ ok: true, containers: [], error: null }),
      reorder: async (request: Parameters<typeof containerRpc.reorder>[0]) => {
        calls.push(request);
        return { ok: true, container: containers[2], error: null };
      },
    },
  };
  render(<App initialView="tasks" api={api} templates={<></>} />, { container: dom.window.document.body });
  const nav = await screen.findByRole("navigation", { name: "Lists and projects" });
  const alpha = within(nav).getByRole("button", { name: "Alpha" }).closest("li")!;
  const beta = within(nav).getByRole("button", { name: "Beta" }).closest("li")!;
  assert.equal(within(nav).queryByRole("button", { name: "Inbox" }), null);
  const dataTransfer = { setData() {}, effectAllowed: "", dropEffect: "" };
  fireEvent.dragStart(within(beta).getByTitle("Drag to reorder"), { dataTransfer });
  fireEvent.dragOver(alpha, { dataTransfer, clientY: 0 });
  fireEvent.drop(alpha, { dataTransfer, clientY: 0 });
  await waitFor(() => assert.equal(listCalls, 2));
  assert.deepEqual(
    calls.map((r) => ({ containerId: r.containerId, expectedVersion: r.expectedVersion, insertionIndex: r.insertionIndex })),
    [{ containerId: "b", expectedVersion: "5", insertionIndex: 1 }],
  );
  cleanup();
});
