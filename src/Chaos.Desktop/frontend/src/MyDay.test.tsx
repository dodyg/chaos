import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React from "react";
import {
  myDayRpc,
  queryRpc,
  type DayClockResponse,
  type DayDiaryUpdateDto,
  type DaySummaryResponse,
  type PageResponse,
  type QueryRowResponse,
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
});
const { render, screen, waitFor, cleanup, fireEvent, within } = await import("@testing-library/react");
const userEvent = (await import("@testing-library/user-event")).default;
const { MyDay, addDays, nextCheckDelay, laneToDayIndex, dayMarkdown } = await import("./MyDay");
const { TaskStaleness } = await import("./TaskStaleness");
const { taskDragType } = await import("./tags");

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
const row = (item: TaskResponse): QueryRowResponse => ({
  task: item,
  containerName: "Inbox",
  containerArchived: false,
  tagIds: [],
  matches: [],
  groupDate: null,
  waitingPerson: null,
  nextFollowUpAtUtc: null,
  lastActivityAtUtc: null,
  delegatedTo: null,
});
const clock = (today: string): DayClockResponse => ({ today, nextDayStartsAtUtc: `${addDays(today, 1)}T00:00:00.0000000Z`, zoneId: "UTC" });
const summary = (date: string, today: string, open = 0): DaySummaryResponse => ({
  date,
  clock: clock(today),
  exists: true,
  editable: date >= today,
  openCount: open,
  finishedCount: 0,
  remainingMinutes: 0,
  unknownEstimates: open,
  availableMinutes: 480,
  workAllowanceMinutes: 60,
  workMinutes: 0,
  busyMinutes: 0,
  freeMinutes: 480,
  meetingsDontFit: false,
  meetings: [],
  sections: [],
  taskSections: [],
});

/** A fake day service: one chosen task per date in `days`, suggestions for today, and a log of changes. */
function fakes(today: string, days: Record<string, TaskResponse[]>, suggested: TaskResponse[] = [], reason = "Overdue") {
  const calls: { method: string; request: unknown }[] = [];
  const queries: TaskQueryRequest[] = [];
  let sections: { id: string; name: string }[] = [];
  const assigned: Record<string, string> = {};
  const withSections = (day: DaySummaryResponse): DaySummaryResponse => ({
    ...day,
    sections,
    taskSections: Object.entries(assigned).map(([taskId, sectionId]) => ({ taskId, sectionId })),
  });
  const change = (method: string) => async (request: { date?: string; fromDate?: string }) => {
    calls.push({ method, request });
    return { ok: true, day: summary(request.date ?? request.fromDate ?? today, today), changed: 1, replayed: false, error: null };
  };
  const api = {
    ...myDayRpc,
    clock: async () => ({ ok: true, clock: clock(today), error: null }),
    open: async (request: { date: string | null }) => ({
      ok: true,
      day: withSections(summary(request.date ?? today, today, (days[request.date ?? today] ?? []).length)),
      diaryUpdates: [],
      error: null,
    }),
    suggestions: async (request: Record<string, never>) => {
      calls.push({ method: "suggestions", request });
      return {
        ok: true,
        suggestions: suggested.map((item) => ({ task: item, containerName: "Inbox", reason })),
        error: null,
      };
    },
    sections: async (request: { date: string; sections: { id: string; name: string }[] }) => {
      calls.push({ method: "sections", request });
      sections = request.sections;
      for (const [taskId, id] of Object.entries(assigned)) if (!sections.some((s) => s.id === id)) delete assigned[taskId];
      return { ok: true, day: withSections(summary(request.date, today)), changed: 1, replayed: false, error: null };
    },
    assignSection: async (request: { date: string; taskId: string; sectionId: string | null }) => {
      calls.push({ method: "assignSection", request });
      if (request.sectionId) assigned[request.taskId] = request.sectionId;
      else delete assigned[request.taskId];
      return { ok: true, day: withSections(summary(request.date, today)), changed: 1, replayed: false, error: null };
    },
    add: change("add"),
    remove: change("remove"),
    move: change("move"),
    carryOver: change("carryOver"),
  } as unknown as typeof myDayRpc;
  const query = {
    ...queryRpc,
    run: async (request: TaskQueryRequest) => {
      queries.push(request);
      const rows = request.statuses?.length ? [] : (days[request.day ?? today] ?? []).map(row);
      return { ok: true, rows, totalCount: rows.length, nextCursor: null, error: null };
    },
  } as unknown as typeof queryRpc;
  return { api, query, calls, queries };
}

test("calendar helpers add days across month ends and check again soon after midnight", () => {
  assert.equal(addDays("2026-02-28", 1), "2026-03-01");
  assert.equal(addDays("2026-01-01", -1), "2025-12-31");
  const now = Date.parse("2026-11-10T23:59:30Z");
  assert.equal(nextCheckDelay(clock("2026-11-10"), now), 31_000);
  assert.equal(nextCheckDelay(clock("2026-11-10"), Date.parse("2026-11-10T08:00:00Z")), 60_000);
});

test("in-progress rows show time since the latest task or diary activity", async () => {
  const old = new Date(Date.now() - 10 * 86_400_000).toISOString();
  const recent = new Date(Date.now() - 2 * 86_400_000).toISOString();
  const active = task("active", "Active task", { status: "InProgress", updatedAtUtc: old });
  const other = task("other", "Other task", { updatedAtUtc: old });
  const { api, query } = fakes("2026-11-10", { "2026-11-10": [active, other] });
  const originalRun = query.run;
  const queryWithActivity = {
    ...query,
    run: async (request: TaskQueryRequest) => {
      const result = await originalRun(request);
      return { ...result, rows: result.rows.map((item) => (item.task.id === active.id ? { ...item, lastActivityAtUtc: recent } : item)) };
    },
  };
  render(
    <MyDay
      clock={clock("2026-11-10")}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={queryWithActivity}
      onOpen={() => {}}
      onChanged={() => {}}
    />,
    { container: dom.window.document.body },
  );
  assert.ok(await screen.findByRole("img", { name: "Inactive 2 days" }));
  assert.equal(screen.queryByRole("img", { name: "Inactive 10 days" }), null);
  cleanup();
});

test("staleness turns amber after one day and red after three", () => {
  const makeTask = (days: number) =>
    task("t", "Task", { status: "InProgress", updatedAtUtc: new Date(Date.now() - days * 86_400_000).toISOString() });
  const view = render(<TaskStaleness task={makeTask(0)} lastActivityAtUtc={null} />, { container: dom.window.document.body });
  assert.ok(screen.getByRole("img", { name: "Active today" }).className.includes("text-muted-foreground"));
  view.rerender(<TaskStaleness task={makeTask(1)} lastActivityAtUtc={null} />);
  assert.ok(screen.getByRole("img", { name: "Inactive 1 day" }).className.includes("text-amber-600"));
  view.rerender(<TaskStaleness task={makeTask(3)} lastActivityAtUtc={null} />);
  assert.ok(screen.getByRole("img", { name: "Inactive 3 days" }).className.includes("text-red-600"));
  cleanup();
});

test("suggestions load only on request and adding one sends today's date", async () => {
  const late = task("t1", "Pay the invoice", { dueDate: "2026-11-08" });
  const { api, query, calls, queries } = fakes("2026-11-10", {}, [late]);
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <MyDay
      clock={clock("2026-11-10")}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={query}
      onOpen={() => {}}
      onChanged={() => {}}
    />,
    { container: dom.window.document.body },
  );
  await screen.findByText("Nothing chosen yet.");
  await waitFor(() => assert.equal(queries.length, 2));
  assert.equal(calls.length, 0);
  assert.equal(screen.queryByText("Pay the invoice"), null);
  await user.click(screen.getByRole("button", { name: "Get suggestions" }));
  await screen.findByText("Pay the invoice");
  assert.deepEqual(
    calls.map((call) => call.method),
    ["suggestions"],
  );
  assert.ok(queries.every((request) => request.view === "MyDay" && request.day === "2026-11-10"));
  await user.click(screen.getByRole("button", { name: "Add Pay the invoice to My Day" }));
  await waitFor(() =>
    assert.deepEqual(
      calls.map((call) => call.method),
      ["suggestions", "add"],
    ),
  );
  await waitFor(() => assert.equal(screen.queryByText("Pay the invoice"), null));
  assert.deepEqual(calls[1].request, {
    operationId: (calls[1].request as { operationId: string }).operationId,
    date: "2026-11-10",
    taskId: "t1",
  });
  cleanup();
});

test("a task an agent handed back is suggested as waiting for your review", async () => {
  const handedBack = task("r1", "Review the draft", { status: "NeedsReview" });
  const { api, query } = fakes("2026-11-10", {}, [handedBack], "WaitingForReview");
  render(
    <MyDay
      clock={clock("2026-11-10")}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={query}
      onOpen={() => {}}
      onChanged={() => {}}
    />,
    { container: dom.window.document.body },
  );
  await userEvent.setup({ document: dom.window.document }).click(screen.getByRole("button", { name: "Get suggestions" }));
  const suggestions = await screen.findByRole("list", { name: "Suggested tasks" });
  assert.ok(within(suggestions).getByText("Review the draft"));
  assert.ok(within(suggestions).getByText("Waiting for your review"));
  cleanup();
});

test("an earlier day is read-only but reviewable, and its unfinished work can be carried to today", async () => {
  const left = task("t2", "Draft the report");
  const { api, query, calls } = fakes("2026-11-10", { "2026-11-09": [left], "2026-11-10": [] });
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <MyDay
      clock={clock("2026-11-10")}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={query}
      onOpen={() => {}}
      onChanged={() => {}}
    />,
    { container: dom.window.document.body },
  );
  await screen.findByText("Nothing chosen yet.");
  await user.click(screen.getByRole("button", { name: "Previous day" }));
  await screen.findByRole("heading", { name: "Yesterday" });
  await screen.findByText("Draft the report");
  assert.equal(screen.queryByRole("button", { name: /Remove Draft the report/ }), null);
  await user.click(screen.getByRole("button", { name: "Carry unfinished to today" }));
  await waitFor(() =>
    assert.deepEqual(
      calls.map((call) => call.method),
      ["carryOver"],
    ),
  );
  assert.equal((calls[0].request as { fromDate: string }).fromDate, "2026-11-09");
  cleanup();
});

test("when the local date rolls over, a person looking at today moves to the new today", async () => {
  const { api, query, queries } = fakes("2026-11-11", {
    "2026-11-10": [task("t3", "Old day task")],
    "2026-11-11": [task("t4", "New day task")],
  });
  const props = { revision: 0, selectedTaskId: null, busy: false, api, queryApi: query, onOpen: () => {}, onChanged: () => {} };
  const view = render(<MyDay clock={clock("2026-11-10")} {...props} />, { container: dom.window.document.body });
  await screen.findByText("Old day task");
  view.rerender(<MyDay clock={clock("2026-11-11")} {...props} />);
  await screen.findByText("New day task");
  assert.equal(screen.queryByText("Old day task"), null);
  assert.ok(queries.some((request) => request.day === "2026-11-11"));
  cleanup();
});

test("chosen tasks can be reordered with a drag handle or keyboard and removed from the day", async () => {
  const { api, query, calls } = fakes("2026-11-10", { "2026-11-10": [task("a", "First"), task("b", "Second")] });
  const user = userEvent.setup({ document: dom.window.document });
  const viewed: TaskResponse[] = [];
  render(
    <MyDay
      clock={clock("2026-11-10")}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={query}
      onOpen={() => {}}
      onView={(task) => {
        viewed.push(task);
      }}
      onChanged={() => {}}
    />,
    { container: dom.window.document.body },
  );
  await screen.findByText("Second");
  await user.click(screen.getByRole("button", { name: "View First" }));
  assert.equal(viewed[0]?.id, "a");
  assert.equal(screen.queryByRole("button", { name: /Move .* (up|down)/ }), null);
  fireEvent.keyDown(screen.getByRole("button", { name: "Reorder First" }), { key: "ArrowUp" });
  assert.equal(calls.length, 0);
  const dataTransfer = { effectAllowed: "", dropEffect: "", setData: () => {} };
  fireEvent.dragStart(screen.getByRole("button", { name: "Reorder Second" }), { dataTransfer });
  assert.equal(dataTransfer.effectAllowed, "move");
  const firstRow = screen.getByRole("button", { name: "First" }).closest("li")!.firstElementChild!;
  Object.defineProperty(firstRow, "getBoundingClientRect", { value: () => ({ top: 0, height: 40 }) });
  fireEvent.dragOver(firstRow, { dataTransfer, clientY: 1 });
  assert.equal(dataTransfer.dropEffect, "move");
  fireEvent.drop(firstRow, { dataTransfer, clientY: 1 });
  await waitFor(() => assert.equal(calls.length, 1));
  assert.deepEqual({ ...(calls[0].request as object), operationId: "" }, { operationId: "", date: "2026-11-10", taskId: "b", index: 0 });
  await waitFor(() => assert.equal((screen.getByRole("button", { name: "Reorder First" }) as HTMLButtonElement).disabled, false));
  fireEvent.keyDown(screen.getByRole("button", { name: "Reorder First" }), { key: "ArrowDown" });
  await waitFor(() => assert.equal(calls.length, 2));
  assert.deepEqual({ ...(calls[1].request as object), operationId: "" }, { operationId: "", date: "2026-11-10", taskId: "a", index: 1 });
  await waitFor(() =>
    assert.equal((screen.getByRole("button", { name: "Remove First from My Day" }) as HTMLButtonElement).disabled, false),
  );
  await user.click(screen.getByRole("button", { name: "Remove First from My Day" }));
  await waitFor(() =>
    assert.deepEqual(
      calls.map((call) => call.method),
      ["move", "move", "remove"],
    ),
  );
  cleanup();
});

test("chosen tasks offer completion and task submenus while earlier days remain read-only", async () => {
  const item = task("a", "Plan the meeting");
  const { api, query } = fakes("2026-11-10", { "2026-11-10": [item], "2026-11-09": [item] });
  const changes: string[] = [];
  const categories: string[] = [];
  const priorities: string[] = [];
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <MyDay
      clock={clock("2026-11-10")}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={query}
      onOpen={() => {}}
      onChanged={() => {}}
      onSetStatus={(_, status) => changes.push(status)}
      onSetCategory={(_, category) => categories.push(category)}
      onSetPriority={(_, priority) => priorities.push(priority)}
    />,
    { container: dom.window.document.body },
  );
  await user.click(await screen.findByRole("checkbox", { name: "Mark Plan the meeting as done" }));
  assert.deepEqual(changes, ["Done"]);
  fireEvent.contextMenu(screen.getByRole("button", { name: "Plan the meeting" }));
  const menu = await screen.findByRole("menu", { name: "Actions for Plan the meeting" });
  assert.equal(within(menu).queryByRole("menuitem", { name: "In Progress" }), null);
  fireEvent.keyDown(within(menu).getByRole("menuitem", { name: "Set status" }), { key: "ArrowRight" });
  const statusMenu = await screen.findByRole("menu", { name: "Set status" });
  assert.equal(within(statusMenu).queryByRole("menuitem", { name: "Done" }), null);
  fireEvent.click(within(statusMenu).getByRole("menuitem", { name: "In Progress" }));
  assert.deepEqual(changes, ["Done", "InProgress"]);
  fireEvent.contextMenu(screen.getByRole("button", { name: "Plan the meeting" }));
  assert.equal(screen.queryByRole("menuitem", { name: "Work" }), null);
  fireEvent.keyDown(await screen.findByRole("menuitem", { name: "Category" }), { key: "ArrowRight" });
  fireEvent.click(within(await screen.findByRole("menu", { name: "Category" })).getByRole("menuitem", { name: "Work" }));
  assert.deepEqual(categories, ["Work"]);
  fireEvent.contextMenu(screen.getByRole("button", { name: "Plan the meeting" }));
  fireEvent.keyDown(await screen.findByRole("menuitem", { name: "Set Priority" }), { key: "ArrowRight" });
  fireEvent.click(within(await screen.findByRole("menu", { name: "Set Priority" })).getByRole("menuitem", { name: "Urgent" }));
  assert.deepEqual(priorities, ["Urgent"]);
  await user.click(screen.getByRole("button", { name: "Previous day" }));
  await screen.findByRole("heading", { name: "Yesterday" });
  await screen.findByRole("button", { name: "Plan the meeting" });
  assert.equal(screen.queryByRole("checkbox", { name: "Mark Plan the meeting as done" }), null);
  fireEvent.contextMenu(screen.getByRole("button", { name: "Plan the meeting" }));
  const pastMenu = await screen.findByRole("menu", { name: "Actions for Plan the meeting" });
  assert.equal(within(pastMenu).queryByRole("menuitem", { name: "Set Priority" }), null);
  cleanup();
});

test("a lane insertion index maps onto the day's single manual order", () => {
  const day = ["w1", "p1", "w2", "p2", "w3"];
  const work = ["w1", "w2", "w3"];
  assert.equal(laneToDayIndex(day, work, "w3", 0), 0);
  assert.equal(laneToDayIndex(day, work, "w1", 1), 3);
  assert.equal(laneToDayIndex(day, work, "w1", 2), 4);
  assert.equal(laneToDayIndex(day, ["p1"], "p1", 0), 1);
});

test("a day mixing work and personal shows lanes with their own totals; a focus shows one category and asks the server for it", async () => {
  const items = [
    task("w1", "Ship release", { category: "Work", estimateMinutes: 90 }),
    task("p1", "Water plants", { estimateMinutes: 15 }),
  ];
  const { api, query, queries } = fakes("2026-11-10", { "2026-11-10": items }, [task("s1", "Gym", { dueDate: "2026-11-08" })]);
  const changed: string[] = [];
  const view = render(
    <MyDay
      clock={clock("2026-11-10")}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={query}
      onOpen={() => {}}
      onChanged={() => {}}
      onSetCategory={(item, category) => changed.push(`${item.id}:${category}`)}
    />,
    { container: dom.window.document.body },
  );
  const work = await screen.findByRole("list", { name: "Work chosen tasks" });
  assert.ok(within(work).getByText("Ship release"));
  assert.ok(within(screen.getByRole("list", { name: "Personal chosen tasks" })).getByText("Water plants"));
  const byCategory = screen.getByRole("status", { name: "Today by category" });
  assert.ok(within(byCategory).getByText("More work than planned"));
  assert.match(byCategory.textContent ?? "", /1 open · 1 h 30 minof 1 h/);
  assert.ok(queries.every((request) => request.category === null));

  view.rerender(
    <MyDay
      clock={clock("2026-11-10")}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={query}
      onOpen={() => {}}
      onChanged={() => {}}
      focus="Work"
    />,
  );
  await waitFor(() => assert.equal(queries.at(-1)?.category, "Work"));
  await screen.findByText("Work only");
  assert.equal(screen.queryByRole("list", { name: "Work chosen tasks" }), null);
  assert.equal(screen.queryByText("No work suggestions right now."), null);
  await userEvent.setup({ document: dom.window.document }).click(screen.getByRole("button", { name: "Get suggestions" }));
  assert.ok(await screen.findByText("No work suggestions right now."));
  assert.deepEqual(changed, []);
  cleanup();
});

test("the diary toolbar icon toggles updates for the selected date", async () => {
  const today = "2026-11-10";
  const yesterday = "2026-11-09";
  const { api, query } = fakes(today, {});
  const updates: Record<string, DayDiaryUpdateDto[]> = {
    [today]: [
      {
        id: "w",
        taskId: "task-w",
        taskTitle: "Send proposal",
        category: "Work",
        entryAtUtc: `${today}T14:32:00Z`,
        localTime: "14:32:00",
        markdown: "**Sent** to the client.",
      },
      {
        id: "p",
        taskId: "task-p",
        taskTitle: "Call clinic",
        category: "Personal",
        entryAtUtc: `${today}T10:00:00Z`,
        localTime: "10:00:00",
        markdown: "Appointment booked.",
      },
    ],
    [yesterday]: [
      {
        id: "old",
        taskId: "task-w",
        taskTitle: "Send proposal",
        category: "Work",
        entryAtUtc: `${yesterday}T09:15:00Z`,
        localTime: "09:15:00",
        markdown: "Completed the draft.",
      },
    ],
  };
  const dayApi = {
    ...api,
    open: async (request: Parameters<typeof api.open>[0]) => ({
      ...(await api.open(request)),
      diaryUpdates: updates[request.date ?? today] ?? [],
    }),
  };
  const opened: string[] = [];
  const props = {
    clock: clock(today),
    revision: 0,
    selectedTaskId: null,
    busy: false,
    api: dayApi,
    queryApi: query,
    onOpen: () => {},
    onOpenTask: (id: string) => opened.push(id),
    onChanged: () => {},
    background: { kind: "default" } as const,
    onBackgroundChange: () => true,
  };
  const user = userEvent.setup({ document: dom.window.document });
  const view = render(<MyDay {...props} />, { container: dom.window.document.body });
  const diaryButton = screen.getByRole("button", { name: "Diary updates" });
  const display = within(screen.getByRole("group", { name: "My Day display" }));
  assert.deepEqual(display.getAllByRole("button"), [display.getByRole("button", { name: "My Day background" }), diaryButton]);
  const dateNavigation = within(screen.getByRole("navigation", { name: "Day navigation" }));
  assert.equal(dateNavigation.getAllByRole("button").length, 3);
  const actions = within(screen.getByRole("group", { name: "Day actions" }));
  assert.ok(actions.getByRole("button", { name: "Section" }));
  assert.ok(actions.getByRole("button", { name: "Copy" }));
  assert.equal(diaryButton.textContent, "");
  assert.equal(diaryButton.getAttribute("aria-expanded"), "false");
  assert.equal(screen.queryByRole("region", { name: "Diary updates" }), null);
  await user.click(diaryButton);
  assert.equal(diaryButton.getAttribute("aria-expanded"), "true");

  const diary = within(await screen.findByRole("region", { name: "Diary updates" }));
  assert.equal(diary.getByText("Sent").tagName, "STRONG");
  assert.equal(diary.getByText("14:32").getAttribute("datetime"), `${today}T14:32:00Z`);
  assert.ok(diary.getByText("Appointment booked."));
  await user.click(diary.getByRole("button", { name: "Send proposal" }));
  assert.deepEqual(opened, ["task-w"]);

  view.rerender(<MyDay {...props} focus="Work" />);
  assert.equal(diary.queryByText("Appointment booked."), null);
  await user.click(screen.getByRole("button", { name: "Previous day" }));
  const historical = within(await screen.findByRole("region", { name: "Diary updates" }));
  assert.ok(historical.getByText("Completed the draft."));
  assert.equal(historical.queryByText("Sent"), null);

  updates[yesterday] = [];
  view.rerender(<MyDay {...props} revision={1} focus="Work" />);
  assert.ok(await historical.findByText("No diary updates for this day."));

  await user.click(diaryButton);
  assert.equal(diaryButton.getAttribute("aria-expanded"), "false");
  assert.equal(screen.queryByRole("region", { name: "Diary updates" }), null);
  cleanup();
});

test("the meetings icon toggles the panel and is absent on days with no meetings", async () => {
  const today = "2026-11-10";
  const { api, query } = fakes(today, {});
  const meetings = [
    {
      id: "m",
      eventId: "m",
      date: today,
      title: "Standup",
      start: "09:00",
      end: "09:30",
      sourceId: "calendar",
      sourceName: "Calendar",
      color: null,
      location: null,
      allDay: false,
      busy: true,
      videoUrl: "https://meet.example/x",
      webUrl: null,
    },
  ];
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <MyDay
      clock={clock(today)}
      revision={0}
      selectedTaskId={null}
      busy={false}
      queryApi={query}
      api={{
        ...api,
        open: async (request) => ({
          ...(await api.open(request)),
          day: { ...summary(request.date ?? today, today), meetings: request.date === today ? meetings : [] },
        }),
      }}
      onOpen={() => {}}
      onChanged={() => {}}
    />,
  );
  try {
    const toggle = await screen.findByRole("button", { name: "Meetings" });
    assert.equal(toggle.getAttribute("aria-expanded"), "true");
    assert.ok(screen.getByRole("region", { name: "Meetings today" }));
    await user.click(toggle);
    assert.equal(toggle.getAttribute("aria-expanded"), "false");
    assert.equal(screen.queryByRole("region", { name: "Meetings today" }), null);
    await user.click(toggle);
    assert.ok(screen.getByRole("button", { name: "Join Standup" }));
    await user.click(screen.getByRole("button", { name: "Previous day" }));
    assert.equal(screen.queryByRole("button", { name: "Meetings" }), null);
  } finally {
    cleanup();
  }
});

test("dayMarkdown lists meetings and tasks as Markdown", () => {
  const meetings = [
    {
      id: "m",
      title: "Standup",
      start: "09:00",
      end: "09:30",
      allDay: false,
      busy: true,
      videoUrl: "https://meet.example/x",
      webUrl: null,
    },
  ] as never;
  const text = dayMarkdown(
    "My Day: Tuesday",
    meetings,
    [row(task("a", "Write\nreport", { priority: "High", dueDate: "2026-11-20", estimateMinutes: 90 })), row(task("b", "Call"))],
    [row(task("c", "Done thing", { status: "Done" }))],
  );
  assert.equal(
    text,
    [
      "# My Day: Tuesday",
      "",
      "## Meetings",
      "",
      "- 09:00–09:30 [Standup](https://meet.example/x)",
      "",
      "## Tasks",
      "",
      "- [ ] Write report (Inbox, High, due 2026-11-20, 1 h 30 min)",
      "- [ ] Call (Inbox)",
      "",
      "## Finished",
      "",
      "- [x] Done thing (Inbox)",
      "",
    ].join("\n"),
  );
  assert.equal(dayMarkdown("D", [], [], []), "# D\n\nNothing chosen.\n");
});

test("the Daily page icon hides and restores the preview while Copy still includes its entire body", async (context) => {
  const written: string[] = [];
  const opened: string[] = [];
  const today = "2026-11-10";
  const { api, query } = fakes(today, { [today]: [task("a", "Plan the meeting")] });
  const frontMatter = "---\nbackground: clouds\n---\n";
  const body = "A **decision** was made.\n\n- Send the summary.\n- Review the draft.\n- Book a meeting.\n- Update the plan.";
  const scrollHeight = Object.getOwnPropertyDescriptor(dom.window.Element.prototype, "scrollHeight")!.get!;
  const clientHeight = Object.getOwnPropertyDescriptor(dom.window.Element.prototype, "clientHeight")!.get!;
  context.mock.getter(dom.window.Element.prototype, "scrollHeight", function (this: Element) {
    return this.matches('[data-slot="daily-page-preview"]') ? 140 : scrollHeight.call(this);
  });
  context.mock.getter(dom.window.Element.prototype, "clientHeight", function (this: Element) {
    return this.matches('[data-slot="daily-page-preview"]') ? 64 : clientHeight.call(this);
  });
  const page: PageResponse = {
    id: "daily",
    spaceId: "space",
    shareToken: null,
    parentPageId: null,
    title: today,
    markdown: frontMatter + body,
    dailyDate: today,
    version: "1",
    draftVersion: "0",
    createdAtUtc: today + "T09:00:00Z",
    updatedAtUtc: today + "T09:00:00Z",
    deleted: false,
    icon: null,
    tagIds: [],
    tasks: [],
    backlinks: [],
  };
  const user = userEvent.setup({ document: dom.window.document });
  Object.defineProperty(dom.window.navigator, "clipboard", {
    value: {
      writeText: async (value: string) => {
        written.push(value);
      },
    },
    configurable: true,
  });
  render(
    <MyDay
      clock={clock(today)}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={query}
      pageApi={{
        getDaily: async ({ date }) => ({
          ok: true,
          page: date === today ? page : { ...page, dailyDate: date, markdown: frontMatter },
          error: null,
        }),
      }}
      onOpen={() => {}}
      onChanged={() => {}}
      onOpenDailyPage={(date) => opened.push(date)}
    />,
    { container: dom.window.document.body },
  );
  try {
    await screen.findByText("Plan the meeting");
    const display = within(screen.getByRole("group", { name: "My Day display" }));
    const dailyPageButton = display.getByRole("button", { name: "Daily page preview" });
    assert.equal(display.getByRole("button", { name: "Diary updates" }).nextElementSibling, dailyPageButton);
    assert.equal(dailyPageButton.getAttribute("aria-expanded"), "true");
    const notes = within(await screen.findByRole("region", { name: "Daily page" }));
    const more = notes.getByRole("button", { name: "Show more" });
    const preview = document.getElementById(more.getAttribute("aria-controls")!)!;
    assert.equal(more.getAttribute("aria-expanded"), "false");
    assert.ok(preview.firstElementChild?.hasAttribute("inert"));
    await user.click(notes.getByRole("button", { name: "Open daily page" }));
    assert.deepEqual(opened, [today]);
    await user.click(more);
    assert.equal(notes.getByRole("button", { name: "Show less" }).getAttribute("aria-expanded"), "true");
    assert.equal(preview.firstElementChild?.hasAttribute("inert"), false);
    assert.equal(notes.getByText("decision").tagName, "STRONG");
    assert.equal(notes.getAllByRole("listitem").at(-1)?.textContent, "Update the plan.");
    assert.equal(notes.queryByText(/background:/), null);
    await user.click(dailyPageButton);
    assert.equal(dailyPageButton.getAttribute("aria-expanded"), "false");
    assert.equal(screen.queryByRole("region", { name: "Daily page" }), null);

    await user.click(screen.getByRole("button", { name: "Copy" }));
    await screen.findByRole("button", { name: "Copied" });
    assert.ok(written[0].includes(`\n## Daily page\n\n${body}\n\n## Tasks\n\n- [ ] Plan the meeting (Inbox)\n`));

    await user.click(dailyPageButton);
    assert.equal(dailyPageButton.getAttribute("aria-expanded"), "true");
    assert.ok(screen.getByRole("region", { name: "Daily page" }));
    await user.click(notes.getByRole("button", { name: "Show less" }));

    await user.click(screen.getByRole("button", { name: "Previous day" }));
    await screen.findByRole("heading", { name: "Yesterday" });
    assert.equal(screen.queryByRole("region", { name: "Daily page" }), null);
    assert.equal(screen.queryByRole("button", { name: "Daily page preview" }), null);
    await user.click(screen.getByRole("button", { name: "Open daily page" }));
    assert.deepEqual(opened, [today, addDays(today, -1)]);
    const copy = screen.getByRole<HTMLButtonElement>("button", { name: /^Cop(y|ied)$/ });
    await waitFor(() => assert.equal(copy.disabled, false));
    await user.click(copy);
    await waitFor(() => assert.equal(written.length, 2));
    assert.match(written[1], /^# My Day: .*2026\n\nNothing chosen\.\n$/);
  } finally {
    cleanup();
  }
});

test("tasks can be organized under sections that are saved with the day", async () => {
  const { api, query, calls } = fakes("2026-11-10", { "2026-11-10": [task("a", "First"), task("b", "Second")] });
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <MyDay
      clock={clock("2026-11-10")}
      revision={0}
      selectedTaskId={null}
      busy={false}
      api={api}
      queryApi={query}
      onOpen={() => {}}
      onChanged={() => {}}
    />,
    { container: dom.window.document.body },
  );
  await screen.findByText("Second");
  assert.equal(screen.queryByRole("region", { name: "Morning section" }), null);
  await user.click(screen.getByRole("button", { name: "Section" }));
  await user.type(screen.getByRole("textbox", { name: "Section name" }), "Morning");
  await user.click(screen.getByRole("button", { name: "Add section" }));
  const morning = await screen.findByRole("region", { name: "Morning section" });
  assert.ok(within(morning).getByText("Nothing here yet.", { exact: false }));
  const unsectioned = within(screen.getByRole("region", { name: "Tasks without a section" }));
  const noSectionToggle = unsectioned.getByRole("button", { name: /No section/ });
  assert.equal(noSectionToggle.getAttribute("aria-expanded"), "true");
  await user.click(noSectionToggle);
  assert.equal(noSectionToggle.getAttribute("aria-expanded"), "false");
  assert.equal(unsectioned.queryByRole("list"), null);
  assert.ok(within(morning).getByText("Nothing here yet.", { exact: false }));
  await user.keyboard("{Enter}");
  assert.ok(unsectioned.getByRole("button", { name: "Second" }));

  const morningToggle = within(morning).getByRole("button", { name: /^Morning/ });
  await user.click(morningToggle);
  assert.equal(morningToggle.getAttribute("aria-expanded"), "false");

  const dataTransfer = { types: [taskDragType], dropEffect: "", getData: () => "b" };
  fireEvent.dragOver(morning, { dataTransfer });
  fireEvent.drop(morning, { dataTransfer });
  await waitFor(() => assert.match(morningToggle.textContent ?? "", /1$/));
  assert.equal(within(morning).queryByRole("list"), null);
  await user.click(morningToggle);
  await waitFor(() => assert.ok(within(screen.getByRole("list", { name: "Morning tasks" })).getByText("Second")));
  assert.ok(within(screen.getByRole("list", { name: "Tasks without a section" })).getByText("First"));
  assert.deepEqual(
    calls.map((call) => call.method),
    ["sections", "assignSection"],
    "only the sections are written, never the tasks",
  );
  const sectionId = (calls[0].request as { sections: { id: string }[] }).sections[0].id;
  assert.deepEqual({ ...(calls[1].request as object), operationId: "" }, { operationId: "", date: "2026-11-10", taskId: "b", sectionId });

  fireEvent.contextMenu(screen.getByRole("button", { name: "First" }));
  assert.equal(screen.queryByRole("menuitem", { name: "Morning" }), null);
  fireEvent.keyDown(await screen.findByRole("menuitem", { name: "Move to section" }), { key: "ArrowRight" });
  const moveMenu = await screen.findByRole("menu", { name: "Move to section" });
  assert.equal(within(moveMenu).getByRole("menuitem", { name: "No section" }).getAttribute("aria-disabled"), "true");
  fireEvent.click(within(moveMenu).getByRole("menuitem", { name: "Morning" }));
  await waitFor(() => assert.ok(within(screen.getByRole("list", { name: "Morning tasks" })).getByText("First")));
  assert.equal(calls[2].method, "assignSection");
  assert.deepEqual({ ...(calls[2].request as object), operationId: "" }, { operationId: "", date: "2026-11-10", taskId: "a", sectionId });

  await user.click(screen.getByRole("button", { name: "Delete section Morning" }));
  await waitFor(() => assert.equal(screen.queryByRole("region", { name: "Morning section" }), null));
  assert.ok(screen.getByText("Second"));
});
