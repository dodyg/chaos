import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React from "react";
import {
  containerRpc,
  myDayRpc,
  pageRpc,
  queryRpc,
  summaryRpc,
  tagRpc,
  taskRpc,
  type QueryRowResponse,
  type TagResponse,
  type TaskQueryRequest,
  type TaskResponse,
} from "#neoastra";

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
  requestAnimationFrame: { value: (callback: FrameRequestCallback) => setTimeout(() => callback(Date.now()), 0), configurable: true },
  cancelAnimationFrame: { value: (handle: number) => clearTimeout(handle), configurable: true },
});
const { render, screen, waitFor, cleanup, within, fireEvent } = await import("@testing-library/react");
const userEvent = (await import("@testing-library/user-event")).default;
const { App } = await import("./App");
const { TagPicker } = await import("./tags");

function task(id: string, title: string): TaskResponse {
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
  };
}
function tag(id: string, path: string, parentId: string | null = null): TagResponse {
  return {
    id,
    name: path.split("/").at(-1)!,
    path,
    parentId,
    color: path === "home" ? "green" : null,
    pinned: false,
    archived: false,
    version: "1",
    depth: path.split("/").length - 1,
  };
}
function resultRow(item: TaskResponse, tagIds: string[] = [], matches: string[] = ["Task"]): QueryRowResponse {
  return {
    task: item,
    containerName: "Inbox",
    containerArchived: false,
    tagIds,
    matches,
    groupDate: null,
    waitingPerson: null,
    nextFollowUpAtUtc: null,
    lastActivityAtUtc: null,
    delegatedTo: null,
  };
}

test("shared tag picker shows space suggestions first and marks personal links private", async () => {
  const personal = tag("personal", "review");
  const shared = tag("shared", "review");
  const api = {
    ...tagRpc,
    listSpace: async () => ({ ok: true, tags: [shared], error: null }),
    targetTags: async () => ({ ok: true, tagIds: [personal.id], error: null }),
    suggest: async () => ({ ok: true, tags: [personal], error: null }),
  };
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <TagPicker targetKind="Task" targetId="task" label="Tags" tags={[personal]} api={api} shared spaceId="team" onChanged={() => {}} />,
    { container: dom.window.document.body },
  );
  try {
    assert.ok(await screen.findByLabelText("Only you see this tag"));
    await user.type(screen.getByLabelText("Tags"), "review");
    const suggestions = await screen.findByRole("list", { name: "Tag suggestions" });
    await waitFor(() => assert.equal(within(suggestions).getAllByText(/Space tag|Your tag/).length, 1));
    assert.ok(within(suggestions).getByText("Space tag"));
  } finally {
    cleanup();
  }
});

const tags = [tag("home", "home"), tag("garden", "home/garden", "home"), tag("work", "work")];

test("a task context menu changes its status without offering Done", async () => {
  const item = task("t1", "Plan the meeting");
  const requests: Parameters<typeof taskRpc.setStatus>[0][] = [];
  const base = api({ inbox: [item] });
  const appApi = {
    ...base,
    taskRpc: {
      ...base.taskRpc,
      setStatus: async (request: Parameters<typeof taskRpc.setStatus>[0]) => {
        requests.push(request);
        return {
          ok: true,
          task: { ...item, status: request.status, version: "2" },
          operationId: request.operationId,
          warning: null,
          error: null,
          replayed: false,
        };
      },
    },
  };
  render(<App initialView="tasks" templates={<></>} api={appApi} />, { container: dom.window.document.body });
  fireEvent.contextMenu(await screen.findByRole("button", { name: item.title }));
  const menu = await screen.findByRole("menu", { name: `Actions for ${item.title}` });
  assert.ok(within(menu).getByRole("menuitem", { name: "Set Priority" }));
  assert.equal(within(menu).queryByRole("menuitem", { name: "In Progress" }), null);
  fireEvent.keyDown(within(menu).getByRole("menuitem", { name: "Set status" }), { key: "ArrowRight" });
  const statusMenu = await screen.findByRole("menu", { name: "Set status" });
  assert.equal(within(statusMenu).queryByRole("menuitem", { name: "Done" }), null);
  fireEvent.click(within(statusMenu).getByRole("menuitem", { name: "In Progress" }));
  await waitFor(() => assert.equal(requests.length, 1));
  assert.equal(requests[0].taskId, item.id);
  assert.equal(requests[0].expectedVersion, item.version);
  assert.equal(requests[0].status, "InProgress");
  cleanup();
});

test("a task context menu adds the clicked task to today's My Day", async () => {
  const item = task("t1", "Plan the meeting");
  const today = new Date().toISOString().slice(0, 10);
  const requests: Parameters<typeof myDayRpc.add>[0][] = [];
  const appApi = {
    ...api({ inbox: [item] }),
    myDayRpc: {
      ...myDayRpc,
      clock: async () => ({
        ok: true,
        clock: { today, nextDayStartsAtUtc: new Date(Date.now() + 86_400_000).toISOString(), zoneId: "UTC" },
        error: null,
      }),
      add: async (request: Parameters<typeof myDayRpc.add>[0]) => {
        requests.push(request);
        return { ok: true, changed: 1, day: null, error: null, replayed: false };
      },
    },
  };

  render(<App initialView="tasks" templates={<></>} api={appApi} />, { container: dom.window.document.body });
  try {
    fireEvent.contextMenu(await screen.findByRole("button", { name: item.title }));
    const action = await screen.findByRole("menuitem", { name: "Add to My Day" });
    await waitFor(() => assert.equal(action.getAttribute("aria-disabled"), null));
    fireEvent.click(action);
    await screen.findByText(`Added “${item.title}” to My Day.`);
    assert.deepEqual(
      requests.map(({ date, taskId }) => ({ date, taskId })),
      [{ date: today, taskId: item.id }],
    );
  } finally {
    cleanup();
  }
});

/** A quiet API: empty inbox, known tags and counts; individual tests override what they observe. */
function api(overrides: { tagRpc?: Partial<typeof tagRpc>; queryRpc?: Partial<typeof queryRpc>; inbox?: TaskResponse[] } = {}) {
  return {
    taskRpc: {
      ...taskRpc,
      listInbox: async () => ({ ok: true, tasks: overrides.inbox ?? [], error: null }),
      listDeleted: async () => ({ ok: true, tasks: [], error: null }),
    },
    containerRpc: {
      ...containerRpc,
      list: async () => ({ ok: true, containers: [], error: null }),
      listDeleted: async () => ({ ok: true, containers: [], error: null }),
    },
    tagRpc: {
      ...tagRpc,
      list: async () => ({ ok: true, tags, error: null }),
      listDeleted: async () => ({ ok: true, tags: [], error: null }),
      targetTags: async () => ({ ok: true, tagIds: [], error: null }),
      suggest: async () => ({ ok: true, tags: [], error: null }),
      ...overrides.tagRpc,
    },
    queryRpc: {
      ...queryRpc,
      counts: async () => ({
        ok: true,
        views: [{ view: "Today", count: 3 }],
        tags: [
          { tagId: "home", count: 2 },
          { tagId: "garden", count: 1 },
          { tagId: "work", count: 1 },
        ],
        containers: [],
        error: null,
      }),
      run: async () => ({ ok: true, rows: [], totalCount: 0, nextCursor: null, error: null }),
      ...overrides.queryRpc,
    },
  };
}

test("the tag tree nests tags, shows counts and opens a tag view whose result opens the editor", async () => {
  const requests: TaskQueryRequest[] = [];
  const found = { ...task("t1", "Weed the beds"), notes: "## Garden details\n\nWater the beds." };
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <App
      initialView="tasks"
      templates={<></>}
      api={api({
        queryRpc: {
          run: async (request: TaskQueryRequest) => {
            requests.push(request);
            return { ok: true, rows: [resultRow(found, ["garden"])], totalCount: 1, nextCursor: null, error: null };
          },
        },
        tagRpc: { targetTags: async () => ({ ok: true, tagIds: ["garden"], error: null }) },
      })}
    />,
    { container: dom.window.document.body },
  );

  const tree = await screen.findByRole("navigation", { name: "Tags" });
  const home = within(tree).getByRole("button", { name: /^home\d*$/ });
  await waitFor(() => assert.match(home.textContent ?? "", /2$/));
  assert.equal(within(tree).queryByRole("button", { name: /garden/ }), null, "nested tags wait behind their parent");
  await user.click(within(tree).getByRole("button", { name: "Expand home" }));
  assert.equal(within(tree).getByRole("button", { name: /garden/ }).parentElement!.style.paddingLeft, "0.85rem");
  assert.match(within(screen.getByRole("navigation", { name: "Views" })).getByRole("button", { name: /Today/ }).textContent ?? "", /3$/);

  await user.click(home);
  await screen.findByRole("heading", { name: "#home" });
  await waitFor(() =>
    assert.deepEqual(requests.at(-1) && { view: requests.at(-1)!.view, tagId: requests.at(-1)!.tagId }, { view: "Tag", tagId: "home" }),
  );
  const results = await screen.findByRole("list", { name: "Results" });
  assert.ok(within(results).getByText("home/garden"));
  await user.click(within(results).getByRole("button", { name: "View Weed the beds" }));
  const panel = screen.getByRole("complementary", { name: "View task" });
  assert.ok(within(panel).getByRole("heading", { name: "Garden details" }));
  assert.equal(within(panel).queryByRole("textbox", { name: "Title" }), null);
  await user.click(within(results).getByRole("button", { name: "Weed the beds" }));
  await user.click(screen.getByRole("tab", { name: "Details" })); // tags live on the editor's Details tab
  const applied = await screen.findByRole("list", { name: "Tags applied" });
  assert.ok(within(applied).getByText("home/garden"));
  cleanup();
});

test("search runs the typed words and pages with the server cursor", async () => {
  const requests: TaskQueryRequest[] = [];
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <App
      initialView="tasks"
      templates={<></>}
      api={api({
        queryRpc: {
          run: async (request: TaskQueryRequest) => {
            requests.push(request);
            return request.cursor === null
              ? {
                  ok: true,
                  rows: [resultRow(task("a", "Call landlord"), [], ["Subtask"])],
                  totalCount: 2,
                  nextCursor: "page-2",
                  error: null,
                }
              : { ok: true, rows: [resultRow(task("b", "Landlord deposit"))], totalCount: 2, nextCursor: null, error: null };
          },
        },
      })}
    />,
    { container: dom.window.document.body },
  );

  const search = within(screen.getByRole("search"));
  await user.type(await search.findByRole("searchbox", { name: "Search tasks" }), "landlord{Enter}");
  const results = await screen.findByRole("list", { name: "Results" });
  assert.ok(within(results).getByText("Matched in a subtask"));
  assert.deepEqual({ view: requests.at(-1)!.view, text: requests.at(-1)!.text }, { view: "Search", text: "landlord" });
  await user.click(screen.getByRole("button", { name: "Load more (1 more)" }));
  await within(results).findByRole("button", { name: "Landlord deposit" });
  assert.equal(requests.at(-1)!.cursor, "page-2");
  assert.equal(within(results).getAllByRole("listitem").length, 2);
  assert.equal(screen.queryByRole("button", { name: /Load more/ }), null);
  cleanup();
});

test("Back restores prior queries and daily page dates without revisiting the page just left", async () => {
  const requests: TaskQueryRequest[] = [];
  const dailyDates: string[] = [];
  const pageReads: string[] = [];
  const pages = ["Meeting notes", "Project notes"].map((title, index) => ({
    id: `page-${index}`,
    title,
    parentPageId: null,
    position: String(index),
    dailyDate: null,
    icon: null,
    aliases: [],
    version: "1",
    updatedAtUtc: "2026-11-14T00:00:00Z",
    deleted: false,
    wordCount: 0,
  }));
  const appApi = {
    ...api({
      queryRpc: {
        run: async (request) => {
          requests.push(request);
          return { ok: true, rows: [], totalCount: 0, nextCursor: null, error: null };
        },
      },
    }),
    myDayRpc: {
      ...myDayRpc,
      clock: async () => ({
        ok: true,
        clock: { today: "2026-11-14", nextDayStartsAtUtc: "2026-11-15T00:00:00Z", zoneId: "UTC" },
        error: null,
      }),
    },
    pageRpc: {
      ...pageRpc,
      list: async () => ({ ok: true, pages, error: null }),
      get: async ({ pageId }: { pageId: string }) => {
        pageReads.push(pageId);
        return { ok: true, page: null, error: null };
      },
      listDaily: async () => ({ ok: true, pages: [], error: null }),
      listDeleted: async () => ({ ok: true, pages: [], error: null }),
      getDaily: async ({ date }: { date: string }) => {
        dailyDates.push(date);
        return { ok: true, page: null, error: null };
      },
    },
    summaryRpc: { ...summaryRpc, find: async () => ({ ok: true, summary: null, error: null }) },
  };
  const user = userEvent.setup({ document: dom.window.document });
  render(<App initialView="tasks" templates={<></>} api={appApi} />, { container: dom.window.document.body });

  try {
    const back = screen.getByRole<HTMLButtonElement>("button", { name: "Go back" });
    assert.equal(back.disabled, true);
    const overdue = await screen.findByRole("button", { name: /^Overdue/ });
    await user.click(overdue);
    await user.click(overdue);
    await user.click(screen.getByRole("button", { name: /^Assigned to me/ }));
    await user.click(screen.getByRole("button", { name: "Daily page" }));
    await waitFor(() => assert.equal(dailyDates.at(-1), "2026-11-14"));
    await user.click(screen.getByRole("button", { name: "Previous day" }));
    await waitFor(() => assert.equal(dailyDates.at(-1), "2026-11-13"));

    await user.click(screen.getByRole("button", { name: "Pages" }));
    const tree = within(await screen.findByRole("tree", { name: "Pages" }));
    await user.click(tree.getByRole("button", { name: "Meeting notes" }));
    await waitFor(() => assert.equal(pageReads.at(-1), "page-0"));
    await user.click(tree.getByRole("button", { name: "Project notes" }));
    await waitFor(() => assert.equal(pageReads.at(-1), "page-1"));
    await user.click(back);
    await waitFor(() => assert.equal(pageReads.at(-1), "page-0"));
    await user.click(back);
    assert.ok(await screen.findByText("Pages are for writing you keep."));
    await user.click(back);
    await waitFor(() => assert.ok(screen.getByRole("article", { name: /13 November/ })));

    await user.click(back);
    await waitFor(() => assert.equal(dailyDates.at(-1), "2026-11-14"));
    await user.click(back);
    await waitFor(() => assert.equal(requests.at(-1)?.view, "AssignedToMe"));
    await user.click(back);
    await waitFor(() => assert.equal(requests.at(-1)?.view, "Overdue"));
    await user.click(back);
    assert.equal(screen.getByRole("button", { name: /^Inbox/ }).getAttribute("aria-current"), "page");
    assert.equal(back.disabled, true);
  } finally {
    cleanup();
  }
});

test("Back reopens a task at its last tab and steps through its earlier tabs", async () => {
  const item = task("t1", "Prepare the report");
  const base = api({ inbox: [item] });
  const reads: string[] = [];
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <App
      initialView="tasks"
      templates={<></>}
      api={{
        ...base,
        taskRpc: {
          ...base.taskRpc,
          get: async ({ taskId }) => {
            reads.push(taskId);
            return { ok: true, task: { ...item, title: "Updated report", version: "2" }, error: null };
          },
        },
      }}
    />,
    { container: dom.window.document.body },
  );
  try {
    await user.click(await screen.findByRole("button", { name: item.title }));
    await user.click(await screen.findByRole("tab", { name: "Details" }));
    await user.click(screen.getByRole("tab", { name: "Dates" }));
    await user.click(screen.getByRole("button", { name: /^Overdue/ }));
    assert.equal(screen.queryByRole("tab", { name: "Dates" }), null);

    const back = screen.getByRole("button", { name: "Go back" });
    await user.click(back);
    assert.ok(await screen.findByRole("tab", { name: "Dates", selected: true }));
    assert.deepEqual(reads, [item.id]);
    await user.click(back);
    assert.ok(screen.getByRole("tab", { name: "Details", selected: true }));
    await user.click(back);
    assert.ok(screen.getByRole("tab", { name: "Notes", selected: true }));
    assert.deepEqual(reads, [item.id]);
    await user.click(back);
    assert.equal(screen.queryByRole("tab", { name: "Notes" }), null);
  } finally {
    cleanup();
  }
});

test("view filters start collapsed and stay applied until cleared", async () => {
  const requests: TaskQueryRequest[] = [];
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <App
      initialView="tasks"
      templates={<></>}
      api={api({
        queryRpc: {
          run: async (request: TaskQueryRequest) => {
            requests.push(request);
            return { ok: true, rows: [], totalCount: 0, nextCursor: null, error: null };
          },
        },
      })}
    />,
    { container: dom.window.document.body },
  );

  await user.click(await screen.findByRole("button", { name: /Assigned to me/ }));
  const toggle = await screen.findByRole("button", { name: "Filters" });
  assert.equal(toggle.getAttribute("aria-expanded"), "false");
  assert.equal(screen.queryByRole("form", { name: "Filters" }), null);

  await user.click(toggle);
  assert.equal(toggle.getAttribute("aria-expanded"), "true");
  const filters = await screen.findByRole("form", { name: "Filters" });
  await user.selectOptions(within(filters).getByRole("combobox", { name: "Status" }), "InProgress");
  await waitFor(() => assert.deepEqual(requests.at(-1)!.statuses, ["InProgress"]));
  assert.equal(requests.at(-1)!.view, "AssignedToMe");
  await user.click(toggle);
  assert.equal(toggle.getAttribute("aria-expanded"), "false");
  assert.equal(screen.queryByRole("form", { name: "Filters" }), null);
  assert.deepEqual(requests.at(-1)!.statuses, ["InProgress"]);
  assert.match(toggle.textContent ?? "", /Filters\s*1/);

  await user.click(toggle);
  const reopened = screen.getByRole("form", { name: "Filters" });
  assert.equal((within(reopened).getByRole("combobox", { name: "Status" }) as HTMLSelectElement).value, "InProgress");
  await user.click(within(reopened).getByRole("button", { name: "Clear filters" }));
  await waitFor(() => assert.deepEqual(requests.at(-1)!.statuses, []));
  await user.click(screen.getByRole("button", { name: /Overdue/ }));
  assert.equal(screen.queryByRole("form", { name: "Filters" }), null);
  cleanup();
});

test("a built-in view offers the shared task actions menu", async () => {
  const item = task("overdue", "Send overdue invoice");
  const today = new Date().toISOString().slice(0, 10);
  const additions: Parameters<typeof myDayRpc.add>[0][] = [];
  const requests: Parameters<typeof taskRpc.setStatus>[0][] = [];
  const edits: Parameters<typeof taskRpc.edit>[0][] = [];
  const base = api({
    queryRpc: { run: async () => ({ ok: true, rows: [resultRow(item)], totalCount: 1, nextCursor: null, error: null }) },
  });
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <App
      initialView="tasks"
      templates={<></>}
      api={{
        ...base,
        myDayRpc: {
          ...myDayRpc,
          clock: async () => ({
            ok: true,
            clock: { today, nextDayStartsAtUtc: new Date(Date.now() + 86_400_000).toISOString(), zoneId: "UTC" },
            error: null,
          }),
          add: async (request) => {
            additions.push(request);
            return { ok: true, changed: 1, day: null, error: null, replayed: false };
          },
        },
        taskRpc: {
          ...base.taskRpc,
          edit: async (request) => {
            edits.push(request);
            return {
              ok: true,
              task: { ...item, priority: request.priority },
              warning: null,
              error: null,
              operationId: request.operationId,
            };
          },
          setStatus: async (request) => {
            requests.push(request);
            return { ok: true, task: { ...item, status: request.status }, warning: null, error: null, operationId: request.operationId };
          },
        },
      }}
    />,
    { container: dom.window.document.body },
  );
  try {
    await user.click(await screen.findByRole("button", { name: /Overdue/ }));
    async function openMenu() {
      const row = await screen.findByRole<HTMLButtonElement>("button", { name: item.title });
      await waitFor(() => assert.equal(row.disabled, false));
      fireEvent.contextMenu(row);
      return screen.findByRole("menu", { name: `Actions for ${item.title}` });
    }
    const planningMenu = await openMenu();
    fireEvent.click(await within(planningMenu).findByRole("menuitem", { name: "Add to My Day" }));
    await screen.findByText(`Added “${item.title}” to My Day.`);
    assert.deepEqual(
      additions.map(({ date, taskId }) => ({ date, taskId })),
      [{ date: today, taskId: item.id }],
    );

    const menu = await openMenu();
    assert.ok(within(menu).getByRole("menuitem", { name: "Add Diary" }));
    assert.equal(within(menu).getByRole("menuitem", { name: "Category" }).getAttribute("aria-haspopup"), "menu");
    fireEvent.keyDown(within(menu).getByRole("menuitem", { name: "Set status" }), { key: "ArrowRight" });
    const statusMenu = await screen.findByRole("menu", { name: "Set status" });
    fireEvent.click(within(statusMenu).getByRole("menuitem", { name: "In Progress" }));
    await waitFor(() => assert.equal(requests.length, 1));
    assert.equal(requests[0].taskId, item.id);
    assert.equal(requests[0].expectedVersion, item.version);
    assert.equal(requests[0].status, "InProgress");

    fireEvent.keyDown(within(await openMenu()).getByRole("menuitem", { name: "Set Priority" }), { key: "ArrowRight" });
    const priorityMenu = await screen.findByRole("menu", { name: "Set Priority" });
    assert.equal(within(priorityMenu).getByRole("menuitem", { name: item.priority }).getAttribute("aria-disabled"), "true");
    fireEvent.click(within(priorityMenu).getByRole("menuitem", { name: "High" }));
    await waitFor(() => assert.equal(edits.length, 1));
    assert.equal(edits[0].taskId, item.id);
    assert.equal(edits[0].expectedVersion, item.version);
    assert.equal(edits[0].priority, "High");
    assert.equal(edits[0].category, item.category);

    fireEvent.click(within(await openMenu()).getByRole("menuitem", { name: "Add Diary" }));
    assert.ok(await screen.findByRole("dialog", { name: `Add diary entry to “${item.title}”` }));
  } finally {
    cleanup();
  }
});

test("dropping a task on a tag tags it without moving it", async () => {
  const linked: Parameters<typeof tagRpc.link>[0][] = [];
  let moved = false;
  render(
    <App
      initialView="tasks"
      templates={<></>}
      api={{
        ...api({
          inbox: [task("t1", "Buy seeds")],
          tagRpc: {
            link: async (request: Parameters<typeof tagRpc.link>[0]) => {
              linked.push(request);
              return { ok: true, tagIds: ["garden"], error: null };
            },
          },
        }),
        containerRpc: {
          ...containerRpc,
          list: async () => ({ ok: true, containers: [], error: null }),
          listDeleted: async () => ({ ok: true, containers: [], error: null }),
          moveTask: async () => {
            moved = true;
            return { ok: true, operationId: "", task: null, error: null, warning: null };
          },
        },
      }}
    />,
    { container: dom.window.document.body },
  );

  const row = (await screen.findByRole("button", { name: "Buy seeds" })).closest("li")!;
  const tree = await screen.findByRole("navigation", { name: "Tags" });
  fireEvent.click(within(tree).getByRole("button", { name: "Expand home" }));
  const garden = within(tree).getByRole("button", { name: /garden/ }).parentElement!;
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
  fireEvent.dragStart(within(row).getByTitle("Drag to reorder"), { dataTransfer });
  fireEvent.dragOver(garden, { dataTransfer });
  fireEvent.drop(garden, { dataTransfer });
  await waitFor(() => assert.equal(linked.length, 1));
  assert.deepEqual(
    { targetKind: linked[0].targetKind, targetId: linked[0].targetId, tagId: linked[0].tagId, path: linked[0].path },
    { targetKind: "Task", targetId: "t1", tagId: "garden", path: null },
  );
  assert.equal(moved, false);
  cleanup();
});

test("the tag picker suggests an existing near match and creates a nested path only when asked", async () => {
  const linked: Parameters<typeof tagRpc.link>[0][] = [];
  const errands = tag("errands", "errands");
  const pickerApi = {
    ...tagRpc,
    targetTags: async () => ({ ok: true, tagIds: [], error: null }),
    suggest: async (request: { text: string }) => ({
      ok: true,
      tags: request.text.toLowerCase().startsWith("errand") ? [errands] : [],
      error: null,
    }),
    link: async (request: Parameters<typeof tagRpc.link>[0]) => {
      linked.push(request);
      return { ok: true, tagIds: request.tagId ? [request.tagId] : ["new"], error: null };
    },
  };
  const user = userEvent.setup({ document: dom.window.document });
  render(<TagPicker targetKind="Task" targetId="t1" label="Tags" tags={[...tags, errands]} api={pickerApi} onChanged={() => {}} />, {
    container: dom.window.document.body,
  });

  const input = screen.getByRole("textbox", { name: "Tags" });
  await user.type(input, "errand");
  const suggestions = await screen.findByRole("list", { name: "Tag suggestions" });
  await within(suggestions).findByRole("button", { name: "Add #errands" });
  assert.ok(within(suggestions).getByRole("button", { name: "Create #errand" }));
  await user.click(within(suggestions).getByRole("button", { name: "Add #errands" }));
  await waitFor(() => assert.equal(linked.length, 1));
  assert.deepEqual({ tagId: linked[0].tagId, path: linked[0].path }, { tagId: "errands", path: null });

  await user.type(input, "home/shed{Enter}");
  await waitFor(() => assert.equal(linked.length, 2));
  assert.deepEqual({ tagId: linked[1].tagId, path: linked[1].path }, { tagId: null, path: "home/shed" });
  cleanup();
});
