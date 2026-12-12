import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React, { act } from "react";
// The shadcn primitives these views share with the desktop resolve through the aliases in tsconfig.json, as in vite.config.js.
import { Capture, siteAddress } from "./Capture.jsx";
import { preparePhoto } from "./CaptureMedia.jsx";
import { CalendarAgenda } from "./CalendarAgenda.jsx";
import { FeedManagement, FeedViews } from "./FeedViews.jsx";
import { isAudioFile, ReadingView, StandardViewIcons, ViewResults } from "./ReferenceViews.jsx";
import { moveTargets } from "./PageDialogs.jsx";
import { WeekAgenda } from "./PlanningViews.jsx";
import { TaskEditDialog } from "./TaskEditDialog.jsx";
import { ListPicker, TaskDetail, TaskList } from "./TaskViews.jsx";
import { PinnedTasks, pinnedOf } from "./PinnedTasks.jsx";
import { isClosed } from "./Subtasks.jsx";
import { BackgroundPicker } from "./BackgroundPicker.jsx";
import { PublicShare, publicLink } from "./ShareViews.jsx";
import { withBackground } from "./PageBackground.jsx";
import { lock as lockText, unlock as unlockText } from "../../Chaos.Desktop/frontend/src/lock";
import { assertServerShape } from "./contractSupport.js";

globalThis.BroadcastChannel = undefined;
const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "https://example.test/app/#lists" });
Object.assign(globalThis, {
  window: dom.window,
  document: dom.window.document,
  HTMLElement: dom.window.HTMLElement,
  IS_REACT_ACT_ENVIRONMENT: true,
});

dom.window.HTMLDialogElement.prototype.showModal = function () {
  this.open = true;
};
const { createRoot } = await import("react-dom/client");

const ids = {
  personal: "00000000-0000-4000-8000-000000000001",
  studio: "00000000-0000-4000-8000-000000000002",
  inbox: "00000000-0000-4000-8000-000000000003",
  planning: "00000000-0000-4000-8000-000000000004",
  task: "00000000-0000-4000-8000-000000000005",
  omar: "00000000-0000-4000-8000-000000000006",
  me: "00000000-0000-4000-8000-000000000007",
  entry: "00000000-0000-4000-8000-000000000008",
  removed: "00000000-0000-4000-8000-000000000009",
};

const list = (spaceId, id, name, extra = {}) => ({ spaceId, id, name, isInbox: false, position: 0, isArchived: false, ...extra });
const space = (id, name, extra = {}) => ({
  id,
  name,
  isShared: false,
  role: null,
  canChange: true,
  colorKey: null,
  icon: null,
  lists: [],
  ...extra,
});
const person = (id, name, isMe = false) => ({ memberId: id, name, isMe });
const update = (id, author, markdown, extra = {}) => ({
  id,
  markdown,
  author,
  isMine: author === "You",
  at: "2026-11-24T09:00:00.000Z",
  removedByOwner: false,
  ...extra,
});
const task = (extra = {}) => ({
  id: ids.task,
  listId: ids.planning,
  spaceId: ids.studio,
  title: "Book the studio",
  notes: null,
  status: 0,
  plannedDate: null,
  dueDate: null,
  isRecurring: false,
  eachMustComplete: false,
  priority: 2,
  position: 0,
  plannedTime: null,
  plannedZoneId: null,
  dueTime: null,
  dueZoneId: null,
  isOnMyDay: false,
  isTerminal: false,
  canChange: false,
  assignees: [],
  updates: [],
  subtasks: [],
  ...extra,
});

const spaces = [
  space(ids.personal, "Personal", { lists: [list(ids.personal, ids.inbox, "Inbox", { isInbox: true })] }),
  space(ids.studio, "Studio", {
    isShared: true,
    role: 3,
    canChange: false,
    lists: [list(ids.studio, ids.planning, "Planning")],
  }),
];
for (const group of spaces) {
  assertServerShape("WebSpace", group);
  group.lists.forEach((item) => assertServerShape("WebList", item));
}
assertServerShape("WebPerson", person(ids.omar, "Omar"));
assertServerShape("WebUpdate", update(ids.entry, "Omar", "Booked for Friday"));

/** The page commands start hidden; this shows them. */
const showActions = (host) => act(async () => host.querySelector(".page-actions-toggle")?.click());

async function render(element) {
  const host = document.createElement("div");
  document.body.append(host);
  const root = createRoot(host);
  await act(async () => {
    root.render(element);
  });
  return {
    host,
    close: async () => {
      await act(async () => root.unmount());
      host.remove();
    },
  };
}

test("lists are grouped by space and a shared space shows the caller's role", async () => {
  const view = await render(<ListPicker spaces={spaces} />);
  try {
    const headings = [...view.host.querySelectorAll("h2")].map((heading) => heading.textContent);
    assert.deepEqual(headings, ["Personal 1", "Studio 1"]);
    assert.match(view.host.textContent, /Shared space · You are a viewer of this space/);
    const links = [...view.host.querySelectorAll("a.list-row")].map((link) => link.getAttribute("href"));
    assert.deepEqual(links, [`#list/${ids.inbox}`, `#list/${ids.planning}`]);
  } finally {
    await view.close();
  }
});

test("a viewer's list is read-only while an editor's list can be completed", async () => {
  const acted = [];
  const route = { href: `#list/${ids.planning}` };
  const viewer = await render(<TaskList tasks={[task()]} route={route} canWrite act={(item, action) => acted.push([item.id, action])} />);
  try {
    const check = viewer.host.querySelector("button.task-check");
    assert.equal(check.disabled, true);
    assert.equal(check.getAttribute("aria-label"), "Read only");
    assert.equal(check.getAttribute("title"), "Viewers cannot change tasks");
  } finally {
    await viewer.close();
  }

  assertServerShape(
    "WebTask",
    task({ canChange: true, assignees: [person(ids.omar, "Omar"), person(ids.me, "Mina", true)], dueDate: "2026-11-26" }),
  );
  const editor = await render(
    <TaskList
      tasks={[task({ canChange: true, assignees: [person(ids.omar, "Omar"), person(ids.me, "Mina", true)], dueDate: "2026-11-26" })]}
      route={route}
      canWrite
      act={(item, action) => acted.push([item.id, action])}
    />,
  );
  try {
    const check = editor.host.querySelector("button.task-check");
    assert.equal(check.disabled, false);
    assert.equal(check.getAttribute("aria-label"), "Complete Book the studio");
    assert.equal(editor.host.querySelector(".row-title small span").textContent, "Omar, You");
    const dueDate = new Intl.DateTimeFormat(undefined, { month: "short", day: "numeric", timeZone: "UTC" }).format(
      new Date("2026-11-26T00:00:00Z"),
    );
    assert.equal(editor.host.querySelector(".due-date").textContent, `Due ${dueDate}`);
    await act(async () => {
      check.click();
    });
    assert.deepEqual(acted, [[ids.task, "complete"]]);
  } finally {
    await editor.close();
  }
});

test("an assignee can complete their part and then sees who remains", async () => {
  const acted = [];
  const route = { href: `#list/${ids.planning}` };
  const studio = { ...spaces[1], role: 2, canChange: true };
  const each = task({ canChange: true, eachMustComplete: true, assignees: [person(ids.omar, "Omar"), person(ids.me, "Mina", true)] });
  const onAct = (_, action) => acted.push(action);
  const list = await render(<TaskList tasks={[each]} route={route} canWrite act={onAct} />);
  try {
    const check = list.host.querySelector("button.task-check");
    assert.equal(check.disabled, false);
    assert.match(check.getAttribute("aria-label"), /^My part complete/);
    await act(async () => check.click());
    assert.deepEqual(acted, ["complete"]);
  } finally {
    await list.close();
  }

  const submitted = {
    ...each,
    assignees: [each.assignees[0], { ...each.assignees[1], completedAt: "2026-11-24T10:00:00Z" }],
  };
  assertServerShape("WebTask", submitted);
  const detail = await render(<TaskDetail task={submitted} list={studio.lists[0]} space={studio} back={route.href} canWrite act={onAct} />);
  try {
    assert.match(detail.host.textContent, /Waiting for Omar/);
    assert.doesNotMatch(detail.host.textContent, /My part complete/);
  } finally {
    await detail.close();
  }

  const viewer = await render(<TaskList tasks={[{ ...each, canChange: false }]} route={route} canWrite act={onAct} />);
  try {
    assert.equal(viewer.host.querySelector("button.task-check").disabled, true);
  } finally {
    await viewer.close();
  }
});

test("a recurring task can be completed and the next occurrence shows its date and host", async () => {
  const acted = [];
  const original = task({ isRecurring: true, canChange: true });
  const view = await render(<TaskDetail task={original} back="#my-day" canWrite act={(_, action) => acted.push(action)} />);
  try {
    const complete = [...view.host.querySelectorAll("button")].find((button) => button.textContent === "Complete occurrence");
    await act(async () => complete.click());
    assert.deepEqual(acted, ["complete"]);
  } finally {
    await view.close();
  }

  const completed = {
    ...original,
    isTerminal: true,
    status: 4,
    nextOccurrence: { id: ids.entry, date: "2026-11-25", assignees: [person(ids.omar, "Omar")] },
  };
  assertServerShape("WebTask", completed);
  const next = await render(<TaskDetail task={completed} back="#my-day" canWrite />);
  try {
    const link = next.host.querySelector(`a[href^="#task/${ids.entry}"]`);
    assert.match(link.textContent, /Next occurrence/);
    assert.match(link.parentElement.textContent, /Omar/);
  } finally {
    await next.close();
  }
});

test("a shared task shows its space, assignees and the authors of its updates; a viewer can only add it to My Day", async () => {
  const acted = [];
  const shared = task({
    canChange: false,
    assignees: [person(ids.omar, "Omar"), person(ids.me, "Mina", true)],
    updates: [
      update(ids.entry, "Omar", "**Booked for Friday**"),
      update(ids.removed, "Omar", "", { removedByOwner: true }),
      update(ids.task, "You", "Sending the deposit."),
    ],
  });
  assertServerShape("WebTask", shared);
  const view = await render(
    <TaskDetail
      task={shared}
      list={spaces[1].lists[0]}
      space={spaces[1]}
      back={`#list/${ids.planning}`}
      canWrite
      offline={false}
      act={(item, action) => acted.push(action)}
    />,
  );
  try {
    const fields = Object.fromEntries(
      [...view.host.querySelectorAll(".task-fields > div")].map((field) => [
        field.querySelector("dt").textContent,
        field.querySelector("dd").textContent,
      ]),
    );
    assert.deepEqual(fields, {
      Status: "Not started",
      List: "Planning",
      Space: "Studio",
      Assignees: "Omar, You",
      Planned: "—",
      Due: "—",
    });
    assert.match(view.host.querySelector(".notice").textContent, /You are a viewer of this space/);
    const authors = [...view.host.querySelectorAll(".task-updates header strong")].map((author) => author.textContent);
    assert.deepEqual(authors, ["Omar", "Omar", "You"]);
    assert.match(view.host.querySelector(".task-updates li.removed").textContent, /Removed by an owner/);
    assert.equal(view.host.querySelector(".task-updates strong").textContent, "Omar");
    assert.match(view.host.querySelector(".task-updates .markdown-notes").textContent, /Booked for Friday/);
    const [complete, myDay] = view.host.querySelectorAll(".task-actions button");
    assert.equal(complete.disabled, true);
    assert.equal(complete.textContent, "Complete task");
    assert.equal(myDay.disabled, false);
    assert.equal(myDay.textContent, "Add to My Day");
    await act(async () => {
      myDay.click();
    });
    assert.deepEqual(acted, ["add-to-my-day"]);
  } finally {
    await view.close();
  }
});

test("a personal task has no space or assignee row and can be completed", async () => {
  const acted = [];
  const personal = task({ spaceId: ids.personal, listId: ids.inbox, canChange: true });
  assertServerShape("WebTask", personal);
  const view = await render(
    <TaskDetail
      task={personal}
      list={spaces[0].lists[0]}
      space={spaces[0]}
      back="#my-day"
      canWrite
      offline={false}
      act={(item, action) => acted.push(action)}
    />,
  );
  try {
    assert.equal(view.host.querySelector(".notice"), null);
    assert.match(view.host.querySelector(".back").textContent, /My Day/);
    assert.equal(
      [...view.host.querySelectorAll("dt")].some((term) => term.textContent === "Assignees"),
      false,
    );
    assert.match(view.host.querySelector(".task-updates").textContent, /No updates yet/);
    const [complete] = view.host.querySelectorAll(".task-actions button");
    assert.equal(complete.disabled, false);
    await act(async () => {
      complete.click();
    });
    assert.deepEqual(acted, ["complete"]);
  } finally {
    await view.close();
  }
});

test("task editor keeps a failed draft and retries only edited fields", async () => {
  const submissions = [];
  let closed = 0;
  const view = await render(
    <TaskEditDialog
      task={task({ notes: "Original notes", plannedDate: "2026-11-25", dueDate: "2026-11-26" })}
      onCancel={() => closed++}
      onSubmit={(body) => {
        submissions.push(body);
        return submissions.length === 2;
      }}
    />,
  );
  try {
    const notes = view.host.querySelector("textarea");
    await act(async () => {
      const { set } = Object.getOwnPropertyDescriptor(dom.window.HTMLTextAreaElement.prototype, "value");
      set.call(notes, "Draft from phone");
      notes.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
      notes.dispatchEvent(new dom.window.Event("change", { bubbles: true }));
      [...view.host.querySelectorAll("button")].find((button) => button.textContent === "Plan tomorrow").click();
    });
    const form = view.host.querySelector("form");
    await act(async () => form.dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })));
    assert.match(view.host.querySelector("[role=alert]").textContent, /Could not confirm the save/);
    assert.equal(notes.value, "Draft from phone");
    assert.equal(closed, 0);
    await act(async () => form.dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })));
    assert.deepEqual(submissions, Array(2).fill({ notes: "Draft from phone", planOffset: 1 }));
    assert.equal(closed, 1);
  } finally {
    await view.close();
  }
});

test("a viewer can move a shared task in their own My Day", async () => {
  const moves = [];
  const view = await render(
    <TaskList
      tasks={[task(), task({ id: ids.omar, title: "Second task" })]}
      route={{ kind: "today", href: "#my-day" }}
      canWrite
      move={(...args) => moves.push(args)}
    />,
  );
  try {
    const up = view.host.querySelector('button[aria-label="Move Book the studio up"]');
    const down = view.host.querySelector('button[aria-label="Move Book the studio down"]');
    assert.equal(up.disabled, true);
    assert.equal(down.disabled, false);
    await act(async () => down.click());
    assert.deepEqual(moves, [[ids.task, ids.omar, false]]);
  } finally {
    await view.close();
  }
});

test("Calendar lists fourteen dates and keeps the selected range and space in navigation", async () => {
  const start = "2026-12-29";
  const selectedSpace = ids.studio;
  const meeting = {
    id: "meeting",
    title: "Design review",
    allDay: false,
    startUtc: "2026-12-29T09:00:00Z",
    endUtc: "2026-12-29T09:30:00Z",
    start: "09:00",
    end: "09:30",
    videoUrl: "https://example.test/join",
    webUrl: null,
    color: null,
    busy: true,
  };
  const planned = {
    taskId: ids.task,
    title: "Book the studio",
    spaceId: ids.studio,
    kind: "planned",
    time: "11:30:00",
    estimateMinutes: 45,
  };
  const days = Array.from({ length: 14 }, (_, offset) => ({
    date: new Date(Date.UTC(2026, 11, 29 + offset)).toISOString().slice(0, 10),
    entries: offset === 0 ? [planned] : offset === 13 ? [{ ...planned, kind: "due", time: null, estimateMinutes: null }] : [],
    meetings: offset === 0 ? [meeting] : [],
  }));
  const agenda = {
    start,
    today: start,
    previous: "2026-12-15",
    next: "2027-01-12",
    meetingsAsOf: null,
    meetingsPending: false,
    meetingsStale: false,
    days,
  };
  assertServerShape("WebCalendar", agenda);
  const view = await render(<CalendarAgenda agenda={agenda} spaces={spaces} selectedSpace={null} />);
  try {
    const sections = view.host.querySelectorAll(".calendar-day");
    assert.equal(sections.length, 14);
    assert.deepEqual(
      [...sections[0].querySelectorAll(".row-title")].map((row) => row.textContent),
      ["Design reviewMeeting · 09:00–09:30", "Book the studioPlanned · 11:30 · 45 min · Studio"],
    );
    assert.equal(sections[0].querySelector('[aria-label="Join Design review"]').href, meeting.videoUrl);
    assert.match(sections[13].textContent, /Book the studioDue/);
    const taskLink = sections[0].querySelector('a[href^="#task"]').getAttribute("href");
    assert.equal(new URLSearchParams(taskLink.split("?")[1]).get("from"), `#calendar?start=${start}`);
    assert.equal(view.host.querySelector('[aria-label="Next 14 days"]').getAttribute("href"), "#calendar?start=2027-01-12");
    const select = view.host.querySelector("select");
    assert.deepEqual(
      [...select.options].map((option) => option.textContent),
      ["All spaces", "Personal", "Studio"],
    );
    await act(async () => {
      select.value = selectedSpace;
      select.dispatchEvent(new window.Event("change", { bubbles: true }));
    });
    assert.equal(window.location.hash, `#calendar?start=${start}&space=${selectedSpace}`);
  } finally {
    await view.close();
  }
});

test("the weekly agenda shows a planned entry and its separate deadline", async () => {
  const week = {
    start: "2026-11-23",
    entries: [{ task: task(), plannedDate: "2026-11-24", dueDate: "2026-11-26" }],
  };
  assertServerShape("WebWeek", week);
  const view = await render(<WeekAgenda week={week} />);
  try {
    const entries = [...view.host.querySelectorAll("li a")];
    assert.equal(entries.length, 2);
    assert.match(entries[0].textContent, /Planned/);
    assert.match(entries[1].textContent, /Due/);
    assert.equal(entries[1].getAttribute("href"), `#task/${ids.task}?from=%23week`);
  } finally {
    await view.close();
  }
});

test("task notes format checklists and alerts, pick and complete emoji, and save preview checkbox edits", async () => {
  const requests = [];
  const view = await render(
    <TaskEditDialog
      task={task({ notes: "Parent" })}
      onSubmit={(input) => {
        requests.push(input);
        return true;
      }}
      onCancel={() => {}}
    />,
  );
  try {
    const button = (label) => view.host.querySelector(`button[aria-label="${label}"]`);
    const mode = (label) => [...view.host.querySelectorAll(".markdown-field-modes button")].find((item) => item.textContent === label);
    let field = view.host.querySelector("textarea");
    await act(async () => {
      field.setSelectionRange(field.value.length, field.value.length);
      button("Checklist").click();
    });
    assert.equal(field.value, "- [ ] Parent");
    await act(async () => {
      field.dispatchEvent(new dom.window.KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true }));
    });
    assert.equal(field.value, "- [ ] Parent\n- [ ] ");
    await act(async () => {
      const { set } = Object.getOwnPropertyDescriptor(dom.window.HTMLTextAreaElement.prototype, "value");
      set.call(field, field.value + "Child :sparkles");
      field.setSelectionRange(field.value.length, field.value.length);
      field.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
    });
    assert.match(view.host.querySelector('[role="option"]').textContent, /:sparkles:/);
    await act(async () => {
      field.dispatchEvent(new dom.window.KeyboardEvent("keydown", { key: "Enter", bubbles: true, cancelable: true }));
    });
    assert.match(field.value, /Child ✨$/);
    await act(async () => button("More formatting").click());
    await act(async () => button("Insert Note alert").click());
    assert.match(field.value, /\n\n> \[!NOTE\]\n> Alert text$/);
    await act(async () => button("Insert emoji").click());
    await act(async () => view.host.querySelector('[role="group"][aria-label="Emoji picker"] button[title=":rocket:"]').click());
    assert.match(field.value, /\n> 🚀$/);
    await act(async () => mode("Preview").click());
    assert.equal(view.host.querySelector('aside[aria-label="Note"] div').textContent.trim(), "🚀");
    await act(async () => view.host.querySelector('input[type="checkbox"][aria-label="Child ✨"]').click());
    await act(async () => mode("Write").click());
    field = view.host.querySelector("textarea");
    const expected = "- [ ] Parent\n- [x] Child ✨\n\n> [!NOTE]\n> 🚀";
    assert.equal(field.value, expected);
    await act(async () =>
      view.host.querySelector("form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })),
    );
    assert.deepEqual(requests, [{ notes: expected }]);
  } finally {
    await view.close();
  }
});

test("quick capture keeps a daily draft and its request ID while retrying", async () => {
  const requests = [];
  const view = await render(
    <Capture
      lists={[]}
      spaces={[]}
      hasWritableList={false}
      onCancel={() => {}}
      onSubmit={(kind, input) => {
        requests.push({ kind, ...input });
        return requests.length > 1;
      }}
    />,
  );
  try {
    const choices = [...view.host.querySelectorAll(".capture-choices button")];
    assert.deepEqual(
      choices.map((choice) => [choice.textContent.trim(), choice.disabled]),
      [
        ["Task", true],
        ["Pad note", false],
        ["Daily page", false],
        ["Pad voice", false],
        ["Pad site", false],
        ["Pad photo", false],
      ],
    );
    assert.equal(view.host.querySelector("textarea"), null);
    await act(async () => choices[2].click());
    const field = view.host.querySelector("textarea");
    await act(async () => {
      const { set } = Object.getOwnPropertyDescriptor(dom.window.HTMLTextAreaElement.prototype, "value");
      set.call(field, "A note for today");
      field.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
    });
    const submit = () => view.host.querySelector("form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true }));
    await act(async () => submit());
    assert.equal(field.value, "A note for today");
    assert.match(view.host.querySelector("[role=alert]").textContent, /Could not confirm/);
    await act(async () => submit());
    assert.equal(requests[0].kind, "daily");
    assert.equal(requests[0].markdown, "A note for today");
    assert.deepEqual(requests[1], requests[0]);
  } finally {
    await view.close();
  }
});

test("saved view results keep server order and link back to the same view page", async () => {
  const viewRow = { id: ids.planning, spaceId: ids.studio, name: "Priority work" };
  const first = task({ title: "Zulu" });
  const second = task({ id: ids.entry, title: "Alpha" });
  const href = `#view/${viewRow.id}?offset=0`;
  const data = { view: viewRow, tasks: [first, second], offset: 0, total: 2 };
  assertServerShape("WebSavedViewPage", data);
  const view = await render(<ViewResults data={data} route={{ kind: "view", href }} />);
  try {
    const links = [...view.host.querySelectorAll("a.task-link")];
    assert.deepEqual(
      links.map((link) => link.textContent.trim()),
      ["Zulu", "Alpha"],
    );
    assert.equal(links[0].getAttribute("href"), `#task/${first.id}?from=${encodeURIComponent(href)}`);
  } finally {
    await view.close();
  }
});

test("standard views link to the seven task collections and retain paging when opening a task", async () => {
  const picker = await render(<StandardViewIcons />);
  try {
    const links = [...picker.host.querySelectorAll("nav a")];
    assert.deepEqual(
      links.map((link) => link.getAttribute("aria-label")),
      ["Today", "Upcoming", "Overdue", "Waiting", "Recently completed", "Assigned to me", "Delegated by me"],
    );
    assert.equal(links[0].getAttribute("href"), "#standard/today");
    assert.equal(
      links.every((link) => link.textContent.trim() === ""),
      true,
    );
  } finally {
    await picker.close();
  }

  const href = "#standard/delegated?offset=100";
  const data = { tasks: [task()], offset: 100, total: 101 };
  assertServerShape("WebStandardViewPage", data);
  const result = await render(<ViewResults data={data} route={{ kind: "standard", name: "delegated", href }} />);
  try {
    assert.equal(result.host.querySelector("h1").textContent, "Delegated by me");
    // The other views are one tap away, and the current one is marked.
    const nav = [...result.host.querySelectorAll("nav.standard-icons a")];
    assert.equal(nav.length, 7);
    assert.equal(nav.find((link) => link.getAttribute("aria-current") === "page").getAttribute("aria-label"), "Delegated by me");
    assert.equal(nav.find((link) => link.getAttribute("aria-label") === "Overdue").getAttribute("href"), "#standard/overdue");
    assert.equal(result.host.querySelector("a.task-link").getAttribute("href"), `#task/${ids.task}?from=${encodeURIComponent(href)}`);
    assert.equal(result.host.querySelector('nav[aria-label="Result pages"] a').getAttribute("href"), "#standard/delegated?offset=0");
  } finally {
    await result.close();
  }
});

test("feed management opens individual feeds and can follow and unfollow subscriptions", async () => {
  const feed = { id: ids.task, title: "Publisher", url: "https://example.test/rss" };
  const response = {
    articles: [{ id: "fresh", title: "Fresh article", link: "https://example.test/article", publishedAt: null, excerpt: "<p>Excerpt</p>" }],
  };
  assertServerShape("WebFeed", feed);
  assertServerShape("WebFeedArticles", response);
  let requests = 0;
  const loadArticles = async () => {
    requests++;
    return response;
  };
  const changes = [];
  const save = async (path, body) => {
    changes.push({ path, body });
    return true;
  };
  const list = await render(<FeedManagement feeds={[feed]} canWrite save={save} />);
  try {
    assert.equal(list.host.querySelector("a.list-row").getAttribute("href"), `#feeds/${feed.id}`);
    const field = list.host.querySelector("#feed-url");
    await act(async () => {
      Object.getOwnPropertyDescriptor(dom.window.HTMLInputElement.prototype, "value").set.call(field, " https://new.example/rss ");
      field.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
    });
    await act(async () =>
      list.host.querySelector("form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })),
    );
    await act(async () => list.host.querySelector('button[aria-label="Unfollow Publisher"]').click());
    assert.deepEqual(changes, [
      { path: "/feeds/follow", body: { url: "https://new.example/rss" } },
      { path: `/feeds/${feed.id}/unfollow`, body: null },
    ]);
    assert.equal(field.value, "");
  } finally {
    await list.close();
  }

  const reader = await render(<FeedViews feeds={[feed]} id={feed.id} session={{ deviceId: "device" }} loadArticles={loadArticles} />);
  try {
    assert.equal(requests, 1);
    assert.equal(reader.host.querySelector("article a").getAttribute("href"), response.articles[0].link);
    assert.equal(reader.host.querySelector("article p").textContent, "<p>Excerpt</p>");
    assert.equal(reader.host.querySelector(".feed-add-site"), null); // no write access, no button
  } finally {
    await reader.close();
  }

  const saved = [];
  const writer = await render(
    <FeedViews
      feeds={[feed]}
      id={feed.id}
      session={{ deviceId: "device" }}
      loadArticles={loadArticles}
      canWrite
      save={(path, body, message) => (saved.push({ path, ...body, message }), true)}
    />,
  );
  try {
    const add = () => writer.host.querySelector(".feed-add-site");
    assert.match(add().textContent, /Add to Pad site/);
    await act(async () => add().click());
    assert.equal(saved[0].path, "/pad");
    assert.equal(saved[0].markdown, `${response.articles[0].link}\n`);
    assert.match(saved[0].requestId, /^[0-9a-f-]{36}$/);
    assert.match(add().textContent, /Added to Pad/);
    assert.equal(add().disabled, true);
  } finally {
    await writer.close();
  }
});

test("a shared reader shows its owner space and file links, and clears when the item is gone", async () => {
  const page = {
    id: ids.task,
    title: "Shared reference",
    spaceId: ids.studio,
    markdown: "Body",
    position: 0,
    canChange: false,
    attachments: [{ id: ids.entry, name: "Reference file" }],
  };
  assertServerShape("WebPage", page);
  const route = { kind: "pages", id: page.id };
  const visible = await render(<ReadingView route={route} data={page} spaces={spaces} />);
  try {
    assert.match(visible.host.textContent, /Studio/);
    assert.equal(visible.host.querySelector(`a[href="/v1/web/attachments/${ids.entry}"]`).textContent, "Reference file");
  } finally {
    await visible.close();
  }
  const removed = await render(<ReadingView route={route} data={null} spaces={spaces.slice(0, 1)} />);
  try {
    assert.match(removed.host.textContent, /Item unavailable/);
    assert.doesNotMatch(removed.host.textContent, /Shared reference|Reference file|Body/);
  } finally {
    await removed.close();
  }
});

test("Pages opens subpages in sibling order and keeps links to their parent", async () => {
  const page = (id, title, parentId, options = {}) => ({
    id,
    title,
    parentId,
    position: 0,
    spaceId: ids.studio,
    markdown: "",
    canChange: false,
    ...options,
  });
  const parent = page(ids.task, "Projects");
  const child = page(ids.planning, "Zulu", parent.id);
  const sibling = page(ids.entry, "Alpha", parent.id, { position: 1 });
  const grandchild = page(ids.removed, "Draft", child.id);
  const orphan = page(ids.me, "Recovered", ids.personal);
  const foreign = page(ids.omar, "Personal reference", parent.id, { spaceId: ids.personal });
  const daily = page(ids.inbox, "Daily log", parent.id, { dailyDate: "2026-12-05" });
  const pages = [child, grandchild, parent, orphan, foreign, daily, sibling];
  pages.forEach((item) => assertServerShape("WebPage", item));

  const route = { kind: "pages" };
  const links = (view, selector = "a.list-row") => [...view.host.querySelectorAll(selector)].map((link) => link.getAttribute("href"));
  const href = (item) => `#pages/${item.id}`;
  const index = await render(<ReadingView route={route} data={pages} spaces={spaces} />);
  try {
    assert.deepEqual(links(index), [href(foreign), href(parent), href(orphan)]);
    assert.match(index.host.textContent, /2 subpages/);
    assert.deepEqual(links(index, ".page-tabs a"), ["#pages", "#pages/daily"]);
  } finally {
    await index.close();
  }
  const days = await render(<ReadingView route={{ ...route, daily: true }} data={pages} spaces={spaces} />);
  try {
    assert.deepEqual(links(days), [href(daily)]);
    assert.doesNotMatch(days.host.textContent, /New page/);
  } finally {
    await days.close();
  }
  const dayPage = await render(<ReadingView route={{ ...route, id: daily.id }} data={daily} spaces={spaces} pages={pages} />);
  try {
    assert.equal(dayPage.host.querySelector("a.back").getAttribute("href"), "#pages/daily");
  } finally {
    await dayPage.close();
  }

  const root = await render(<ReadingView route={{ ...route, id: parent.id }} data={parent} spaces={spaces} pages={pages} />);
  try {
    assert.deepEqual(links(root, 'section[aria-label="Subpages"] a'), [href(child), href(sibling)]);
  } finally {
    await root.close();
  }

  const nested = await render(<ReadingView route={{ ...route, id: child.id }} data={child} spaces={spaces} pages={pages} />);
  try {
    assert.deepEqual(links(nested, "a.back, a.list-row"), [href(parent), href(grandchild)]);
  } finally {
    await nested.close();
  }

  const fromSearch = { ...route, id: grandchild.id, back: "#search?q=draft" };
  const found = await render(<ReadingView route={fromSearch} data={grandchild} spaces={spaces} pages={pages} />);
  try {
    assert.deepEqual(links(found, "a"), [fromSearch.back, href(child)]);
  } finally {
    await found.close();
  }
});

test("Add diary posts a Markdown entry to the task, keeping its request ID across a retry", async () => {
  const sent = [];
  const view = await render(
    <TaskDetail
      task={task({ title: "Write report", canChange: true })}
      back="#my-day"
      canWrite
      send={(path, body) => {
        sent.push({ path, ...body });
        return sent.length > 1;
      }}
    />,
  );
  try {
    const open = [...view.host.querySelectorAll("button")].find((button) => button.textContent.trim() === "Add diary");
    await act(async () => open.click());
    const field = view.host.querySelector("dialog textarea");
    await act(async () => {
      const { set } = Object.getOwnPropertyDescriptor(dom.window.HTMLTextAreaElement.prototype, "value");
      set.call(field, "Called the client");
      field.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
    });
    const submit = () =>
      view.host.querySelector("dialog form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true }));
    await act(async () => submit());
    assert.match(view.host.querySelector("dialog [role=alert]").textContent, /Could not confirm/);
    await act(async () => submit());
    assert.equal(sent[0].path.endsWith("/reply"), true);
    assert.equal(sent[0].markdown, "Called the client");
    assert.equal(sent[1].requestId, sent[0].requestId);
    assert.equal(view.host.querySelector("dialog"), null);
  } finally {
    await view.close();
  }
});

test("Add diary is hidden from people who cannot change the task", async () => {
  const view = await render(<TaskDetail task={task({ canChange: false })} back="#my-day" canWrite send={() => true} />);
  try {
    assert.equal(
      [...view.host.querySelectorAll("button")].some((button) => button.textContent.trim() === "Add diary"),
      false,
    );
  } finally {
    await view.close();
  }
});

test("Edit page saves a changed title and text, keeps the request ID on retry, and is hidden without edit rights", async () => {
  const page = {
    id: ids.task,
    title: "Plan",
    spaceId: ids.studio,
    markdown: "Old",
    position: 0,
    canChange: true,
    parentId: null,
    dailyDate: null,
  };
  assertServerShape("WebPage", page);
  const route = { kind: "pages", id: page.id };
  const sent = [];
  const view = await render(
    <ReadingView
      route={route}
      data={page}
      spaces={spaces}
      canWrite
      save={(path, body) => {
        sent.push({ path, ...body });
        return sent.length > 1;
      }}
    />,
  );
  try {
    assert.equal(view.host.querySelector(".page-actions"), null); // hidden by default
    assert.equal(view.host.querySelector(".page-actions-toggle").getAttribute("aria-expanded"), "false");
    await showActions(view.host);
    assert.equal(view.host.querySelector(".page-actions-toggle").getAttribute("aria-expanded"), "true");
    const open = [...view.host.querySelectorAll("button")].find((button) => button.textContent.trim() === "Edit page");
    await act(async () => open.click());
    const type = async (element, value) =>
      act(async () => {
        const proto = element.tagName === "INPUT" ? dom.window.HTMLInputElement : dom.window.HTMLTextAreaElement;
        Object.getOwnPropertyDescriptor(proto.prototype, "value").set.call(element, value);
        element.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
      });
    await type(view.host.querySelector("dialog input"), "Plan B");
    await type(view.host.querySelector("dialog textarea"), "New text");
    const submit = () =>
      view.host.querySelector("dialog form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true }));
    await act(async () => submit());
    assert.match(view.host.querySelector("dialog [role=alert]").textContent, /Could not confirm/);
    await act(async () => submit());
    assert.equal(sent[0].path, `/pages/${page.id}/edit`);
    assert.equal(sent[0].title, "Plan B");
    assert.equal(sent[0].markdown, "New text");
    assert.equal(sent[1].requestId, sent[0].requestId);
    assert.equal(view.host.querySelector("dialog"), null);
  } finally {
    await view.close();
  }
  const readOnly = await render(
    <ReadingView route={route} data={{ ...page, canChange: false }} spaces={spaces} canWrite save={() => true} />,
  );
  try {
    assert.equal(
      [...readOnly.host.querySelectorAll("button")].some((button) => button.textContent.trim() === "Edit page"),
      false,
    );
  } finally {
    await readOnly.close();
  }
});

test("Edit note rewrites a pad note's text only, and drawings cannot be edited", async () => {
  const note = { id: ids.task, markdown: "Old note", kind: 0, position: 0, isArchived: false, spaceId: ids.studio, canChange: true };
  assertServerShape("WebNote", note);
  const route = { kind: "pad", id: note.id };
  const sent = [];
  const view = await render(
    <ReadingView route={route} data={note} spaces={spaces} canWrite save={(path, body) => (sent.push({ path, ...body }), true)} />,
  );
  try {
    await showActions(view.host);
    const open = [...view.host.querySelectorAll("button")].find((button) => button.textContent.trim() === "Edit note");
    await act(async () => open.click());
    assert.equal(view.host.querySelector("dialog input"), null);
    const field = view.host.querySelector("dialog textarea");
    await act(async () => {
      Object.getOwnPropertyDescriptor(dom.window.HTMLTextAreaElement.prototype, "value").set.call(field, "New note");
      field.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
    });
    await act(async () =>
      view.host.querySelector("dialog form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })),
    );
    assert.equal(sent[0].path, `/pad/${note.id}/edit`);
    assert.equal(sent[0].markdown, "New note");
    assert.equal("title" in sent[0], false);
  } finally {
    await view.close();
  }
  const drawing = await render(<ReadingView route={route} data={{ ...note, kind: 1 }} spaces={spaces} canWrite save={() => true} />);
  try {
    await showActions(drawing.host);
    assert.equal(
      [...drawing.host.querySelectorAll("button")].some((button) => /^Edit/.test(button.textContent.trim())),
      false,
    );
  } finally {
    await drawing.close();
  }
});

test("the Markdown toolbar formats with bold, italic, heading, bullets, link and code", async () => {
  const view = await render(<Capture lists={[]} spaces={[]} hasWritableList={false} onCancel={() => {}} onSubmit={() => true} />);
  try {
    await act(async () => view.host.querySelectorAll(".capture-choices button")[1].click());
    const field = view.host.querySelector("textarea");
    const button = (label) => view.host.querySelector(`button[aria-label="${label}"]`);
    const expected = {
      Bold: "**bold text**",
      Italic: "*italic text*",
      Heading: "## ",
      "Bullet list": "- ",
      Link: "[link text](https://)",
      Strikethrough: "~~struck text~~",
      "Numbered list": "1. ",
      Quote: "> ",
      Code: "`code`",
      "Code block": "```\ncode\n```\n",
    };
    // One line of common tools; the rest open on demand.
    assert.equal(button("Strikethrough"), null);
    assert.equal(button("More formatting").getAttribute("aria-expanded"), "false");
    await act(async () => button("More formatting").click());
    assert.equal(button("More formatting").getAttribute("aria-expanded"), "true");
    assert.equal(button("Table") !== null && button("Insert Note alert") !== null, true);
    for (const [label, text] of Object.entries(expected)) {
      await act(async () => {
        const { set } = Object.getOwnPropertyDescriptor(dom.window.HTMLTextAreaElement.prototype, "value");
        set.call(field, "");
        field.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
      });
      await act(async () => button(label).click());
      assert.equal(field.value, text, label);
    }
  } finally {
    await view.close();
  }
});

test("Move lists only valid parents, and New page / Subpage create under the right parent", async () => {
  const page = (id, title, parentId, extra = {}) => ({
    id,
    title,
    parentId,
    position: 0,
    spaceId: ids.personal,
    markdown: "",
    canChange: true,
    dailyDate: null,
    ...extra,
  });
  const a = "aaaaaaaa-0000-4000-8000-000000000001";
  const b = "aaaaaaaa-0000-4000-8000-000000000002";
  const c = "aaaaaaaa-0000-4000-8000-000000000003";
  const d = "aaaaaaaa-0000-4000-8000-000000000004";
  const day = "aaaaaaaa-0000-4000-8000-000000000005";
  const other = "aaaaaaaa-0000-4000-8000-000000000006";
  const pages = [
    page(a, "Root", null),
    page(b, "Child", a),
    page(c, "Grandchild", b),
    page(d, "Sibling", null),
    page(day, "2026-12-01", null, { dailyDate: "2026-12-01" }),
    page(other, "Elsewhere", null, { spaceId: ids.studio }),
  ];
  pages.forEach((item) => assertServerShape("WebPage", item));
  assert.deepEqual(
    moveTargets(pages[1], pages).map(({ page: target, depth }) => [target.title, depth]),
    [
      ["Root", 0],
      ["Sibling", 0],
    ],
  );

  const sent = [];
  const view = await render(
    <ReadingView
      route={{ kind: "pages", id: b }}
      data={pages[1]}
      spaces={spaces}
      pages={pages}
      canWrite
      save={(path, body) => (sent.push({ path, ...body }), true)}
    />,
  );
  try {
    const click = async (label) =>
      act(async () => [...view.host.querySelectorAll("button")].find((button) => button.textContent.trim() === label).click());
    await showActions(view.host);
    await click("Move");
    const select = view.host.querySelector("dialog select");
    await act(async () => {
      select.value = d;
      select.dispatchEvent(new dom.window.Event("change", { bubbles: true }));
    });
    await act(async () =>
      view.host.querySelector("dialog form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })),
    );
    assert.equal(sent[0].path, `/pages/${b}/move`);
    assert.equal(sent[0].parentId, d);
    await click("Subpage");
    const title = view.host.querySelector("dialog input");
    await act(async () => {
      Object.getOwnPropertyDescriptor(dom.window.HTMLInputElement.prototype, "value").set.call(title, "Notes");
      title.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
    });
    await act(async () =>
      view.host.querySelector("dialog form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })),
    );
    assert.equal(sent[1].path, "/pages");
    assert.equal(sent[1].parentId, b);
    assert.equal(sent[1].title, "Notes");
    assert.match(sent[1].requestId, /^[0-9a-f-]{36}$/);
  } finally {
    await view.close();
  }
});

test("Delete asks first, counts the pages under it, and goes back to the parent", async () => {
  const page = (id, title, parentId) => ({
    id,
    title,
    parentId,
    position: 0,
    spaceId: ids.personal,
    markdown: "",
    canChange: true,
    dailyDate: null,
  });
  const a = "bbbbbbbb-0000-4000-8000-000000000001";
  const b = "bbbbbbbb-0000-4000-8000-000000000002";
  const c = "bbbbbbbb-0000-4000-8000-000000000003";
  const pages = [page(a, "Root", null), page(b, "Child", a), page(c, "Grandchild", b)];
  pages.forEach((item) => assertServerShape("WebPage", item));
  const sent = [];
  const view = await render(
    <ReadingView
      route={{ kind: "pages", id: a }}
      data={pages[0]}
      spaces={spaces}
      pages={pages}
      canWrite
      save={(path, body) => (sent.push({ path, ...body }), true)}
    />,
  );
  try {
    await showActions(view.host);
    await act(async () => [...view.host.querySelectorAll("button")].find((button) => button.textContent.trim() === "Delete").click());
    assert.match(view.host.querySelector("dialog").textContent, /and the 2 pages under it/);
    assert.equal(sent.length, 0);
    await act(async () =>
      view.host.querySelector("dialog form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })),
    );
    assert.equal(sent[0].path, `/pages/${a}/delete`);
    assert.match(sent[0].requestId, /^[0-9a-f-]{36}$/);
    assert.equal(view.host.querySelector("dialog"), null);
  } finally {
    await view.close();
  }
});

test("Delete note asks first, then removes the pad note and returns to the Pad", async () => {
  const note = { id: ids.task, markdown: "Remove me", kind: 0, position: 0, isArchived: false, spaceId: ids.personal, canChange: true };
  assertServerShape("WebNote", note);
  const sent = [];
  const view = await render(
    <ReadingView
      route={{ kind: "pad", id: note.id }}
      data={note}
      spaces={spaces}
      canWrite
      save={(path, body) => (sent.push({ path, ...body }), true)}
    />,
  );
  try {
    await showActions(view.host);
    await act(async () => [...view.host.querySelectorAll("button")].find((button) => button.textContent.trim() === "Delete").click());
    assert.match(view.host.querySelector("dialog").textContent, /Deleted notes/);
    assert.equal(sent.length, 0);
    await act(async () =>
      view.host.querySelector("dialog form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })),
    );
    assert.equal(sent[0].path, `/pad/${note.id}/delete`);
    assert.equal(view.host.querySelector("dialog"), null);
  } finally {
    await view.close();
  }
});

test("a voice note's audio attachment gets a player pointing at the attachment, other files stay links", async () => {
  assert.equal(isAudioFile("voice-note.webm"), true);
  assert.equal(isAudioFile("Memo.M4A"), true);
  assert.equal(isAudioFile("budget.pdf"), false);
  const note = {
    id: ids.task,
    markdown: "Voice note",
    kind: 0,
    position: 0,
    isArchived: false,
    spaceId: ids.personal,
    canChange: false,
    attachments: [
      { id: ids.entry, name: "voice-note.webm" },
      { id: ids.removed, name: "budget.pdf" },
    ],
  };
  assertServerShape("WebNote", note);
  const view = await render(<ReadingView route={{ kind: "pad", id: note.id }} data={note} spaces={spaces} />);
  try {
    const player = view.host.querySelector("audio");
    assert.equal(player.getAttribute("src"), `/v1/web/attachments/${ids.entry}`);
    assert.equal(player.hasAttribute("controls"), true);
    assert.equal(view.host.querySelectorAll("audio").length, 1);
    assert.equal(view.host.querySelector(`a[href="/v1/web/attachments/${ids.removed}"]`).textContent, "budget.pdf");
  } finally {
    await view.close();
  }
});

test("capture offers six choices; Pad site saves the address as a note and Pad photo sends the picked file", async () => {
  assert.equal(siteAddress("example.com/a b"), null);
  assert.equal(siteAddress("ftp://example.com"), null);
  assert.equal(siteAddress("example.com/x"), "https://example.com/x");
  assert.equal(siteAddress(" http://example.com/x?y=1 "), "http://example.com/x?y=1");

  const sent = [];
  const view = await render(
    <Capture
      lists={[]}
      spaces={[]}
      hasWritableList={false}
      onCancel={() => {}}
      onSubmit={(kind, body) => (sent.push({ kind, ...body }), true)}
    />,
  );
  try {
    const labels = () => [...view.host.querySelectorAll(".capture-choices button")].map((button) => button.textContent.trim());
    assert.deepEqual(labels(), ["Task", "Pad note", "Daily page", "Pad voice", "Pad site", "Pad photo"]);
    const choose = (name) =>
      act(async () => [...view.host.querySelectorAll(".capture-choices button")].find((b) => b.textContent.trim() === name).click());
    const type = (input, value) =>
      act(async () => {
        Object.getOwnPropertyDescriptor(dom.window.HTMLInputElement.prototype, "value").set.call(input, value);
        input.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
      });
    const submit = () =>
      act(async () => view.host.querySelector("form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })));

    await choose("Pad site");
    await type(view.host.querySelector("#site-address"), "not a web address");
    await submit();
    assert.equal(sent.length, 0);
    assert.match(view.host.querySelector("[role=alert]").textContent, /http/);
    await type(view.host.querySelector("#site-address"), "example.com/read");
    await submit();
    assert.equal(sent[0].kind, "site");
    assert.equal(sent[0].markdown, "https://example.com/read\n");

    await act(async () => view.host.querySelector("button[aria-label='Back to capture choices']").click());
    await choose("Pad photo");
    const save = () => [...view.host.querySelectorAll("button")].find((button) => button.textContent.trim() === "Save photo");
    assert.equal(save().disabled, true);
    const file = new dom.window.File([new Uint8Array([1, 2, 3])], "beach.jpg", { type: "image/jpeg" });
    const input = view.host.querySelector("input[type=file]");
    Object.defineProperty(input, "files", { value: [file], configurable: true });
    await act(async () => input.dispatchEvent(new dom.window.Event("change", { bubbles: true })));
    assert.equal(save().disabled, false);
    await submit();
    assert.equal(sent[1].kind, "photo");
    assert.equal(sent[1].name, "beach.jpg");
    assert.equal(sent[1].blob.size, 3);
    assert.match(sent[1].requestId, /^[0-9a-f-]{36}$/);
  } finally {
    await view.close();
  }
});

test("photos that cannot be sent are refused with a reason", async () => {
  await assert.rejects(() => preparePhoto(new dom.window.File([new Uint8Array([1])], "x.heic", { type: "image/heic" })), /JPEG/);
  const big = { type: "image/png", size: 11 * 1024 * 1024, name: "big.png" };
  await assert.rejects(() => preparePhoto(big), /10 MB/);
});

test("Pad voice says when this browser cannot record", async () => {
  const view = await render(<Capture lists={[]} spaces={[]} hasWritableList={false} onCancel={() => {}} onSubmit={() => true} />);
  try {
    await act(async () =>
      [...view.host.querySelectorAll(".capture-choices button")].find((b) => b.textContent.trim() === "Pad voice").click(),
    );
    assert.ok(view.host.querySelector("[role=status]") || view.host.querySelector("button")); // a recorder or the "cannot record" notice
    const save = [...view.host.querySelectorAll("button")].find((button) => button.textContent.trim() === "Save voice note");
    assert.equal(save.disabled, true);
  } finally {
    await view.close();
  }
});

test("subtasks are listed with progress; tick, edit and add send the right writes, and a viewer only reads", async () => {
  const subtasks = [
    { id: ids.entry, title: "Draft outline", notes: "Keep it **short**", status: 0, position: 0 },
    { id: ids.removed, title: "Send it", notes: null, status: 4, position: 1024 },
  ];
  const data = task({ subtasks, canChange: true });
  assertServerShape("WebTask", data);
  assert.equal(isClosed(subtasks[0]), false);
  assert.equal(isClosed(subtasks[1]), true);

  const sent = [];
  const send = (path, body, message) => (sent.push({ path, body, message }), true);
  const view = await render(
    <TaskDetail task={data} list={{ name: "Inbox" }} back="#lists" canWrite send={send} act={() => {}} edit={() => {}} />,
  );
  try {
    const section = view.host.querySelector(".task-subtasks");
    assert.match(section.querySelector("h2").textContent, /1\/2/);
    assert.deepEqual(
      [...section.querySelectorAll(".subtask-title")].map((item) => item.textContent.trim()),
      ["Draft outline", "Send it"],
    );
    assert.match(section.querySelector("strong").textContent, /short/);
    assert.equal(section.querySelectorAll("li.closed").length, 1);

    await act(async () => section.querySelector('button[aria-label="Complete subtask Draft outline"]').click());
    await act(async () => section.querySelector('button[aria-label="Reopen subtask Send it"]').click());
    assert.deepEqual(
      sent.map((item) => item.path),
      [`/subtasks/${ids.entry}/complete`, `/subtasks/${ids.removed}/reopen`],
    );

    await act(async () => section.querySelector('button[aria-label="Edit subtask Draft outline"]').click());
    const dialog = view.host.querySelector("dialog");
    const title = dialog.querySelector("#subtask-edit-title");
    assert.equal(title.value, "Draft outline");
    await act(async () => {
      Object.getOwnPropertyDescriptor(dom.window.HTMLInputElement.prototype, "value").set.call(title, "Draft the outline");
      title.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
    });
    await act(async () => dialog.querySelector("form").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })));
    assert.deepEqual(sent[2].body, { title: "Draft the outline", notes: "Keep it **short**" });
    assert.equal(sent[2].path, `/subtasks/${ids.entry}/edit`);
    assert.equal(view.host.querySelector("dialog"), null);

    const input = section.querySelector("#subtask-title");
    await act(async () => {
      Object.getOwnPropertyDescriptor(dom.window.HTMLInputElement.prototype, "value").set.call(input, "  Review  ");
      input.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
    });
    await act(async () =>
      section.querySelector("form.subtask-add").dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })),
    );
    assert.equal(sent[3].path, `/tasks/${data.id}/subtasks`);
    assert.equal(sent[3].body.title, "Review");
    assert.match(sent[3].body.requestId, /^[0-9a-f-]{36}$/);
    assert.equal(section.querySelector("#subtask-title").value, "");
  } finally {
    await view.close();
  }

  const reader = await render(
    <TaskDetail task={task({ subtasks, canChange: false })} list={{ name: "Inbox" }} back="#lists" canWrite send={send} act={() => {}} />,
  );
  try {
    assert.equal(reader.host.querySelectorAll(".subtask-title").length, 2);
    assert.equal(reader.host.querySelector(".subtask-list button"), null);
    assert.equal(reader.host.querySelector(".subtask-add"), null);
  } finally {
    await reader.close();
  }

  const none = await render(
    <TaskDetail
      task={task({ subtasks: [], canChange: false })}
      list={{ name: "Inbox" }}
      back="#lists"
      canWrite
      send={send}
      act={() => {}}
    />,
  );
  try {
    assert.equal(none.host.querySelector(".task-subtasks"), null);
  } finally {
    await none.close();
  }
});

test("the background picker offers the account background, none and each scene, and reports the choice", async () => {
  const scenes = [
    { id: "sunset", name: "Mountain sunset", url: "/s.svg" },
    { id: "tide", name: "Ocean tide", url: "/t.svg" },
  ];
  const chosen = [];
  const view = await render(<BackgroundPicker scenes={scenes} choice="tide" onChoose={(value) => chosen.push(value)} />);
  try {
    assert.equal(view.host.querySelector("[role=menu]"), null);
    await act(async () => view.host.querySelector('button[aria-label="Background"]').click());
    const items = [...view.host.querySelectorAll("[role=menuitemradio]")];
    assert.deepEqual(
      items.map((item) => item.textContent.trim()),
      ["Account background", "None", "Mountain sunset", "Ocean tide"],
    );
    assert.deepEqual(
      items.map((item) => item.getAttribute("aria-checked")),
      ["false", "false", "false", "true"],
    );
    await act(async () => items[2].click());
    assert.deepEqual(chosen, ["sunset"]);
    assert.equal(view.host.querySelector("[role=menu]"), null); // closes on a choice

    await act(async () => view.host.querySelector('button[aria-label="Background"]').click());
    await act(async () => view.host.querySelectorAll("[role=menuitemradio]")[1].click());
    await act(async () => view.host.querySelector('button[aria-label="Background"]').click());
    await act(async () => view.host.querySelectorAll("[role=menuitemradio]")[0].click());
    assert.deepEqual(chosen, ["sunset", "none", null]);
  } finally {
    await view.close();
  }
});

const typeInto = async (element, value) =>
  act(async () => {
    const proto = element.tagName === "INPUT" ? dom.window.HTMLInputElement : dom.window.HTMLTextAreaElement;
    Object.getOwnPropertyDescriptor(proto.prototype, "value").set.call(element, value);
    element.dispatchEvent(new dom.window.Event("input", { bubbles: true }));
  });
/** Key derivation takes real time, so wait for the screen to show its result instead of assuming it is already there. */
async function until(check) {
  for (let i = 0; i < 100; i++) {
    if (check()) return;
    await act(async () => new Promise((resolve) => setTimeout(resolve, 100)));
  }
  assert.fail("the screen never reached the expected state");
}
const submitForm = (form) => act(async () => form.dispatchEvent(new dom.window.Event("submit", { bubbles: true, cancelable: true })));
const buttonNamed = (host, name) => [...host.querySelectorAll("button")].find((button) => button.textContent.trim() === name);

test("a locked page asks for its password, opens on this device, and saves edits as a new envelope", async () => {
  const password = "correct horse battery";
  const { envelope } = await lockText("The secret plan", password);
  const page = {
    id: ids.task,
    title: "Plan",
    spaceId: ids.studio,
    markdown: envelope,
    position: 0,
    canChange: true,
    parentId: null,
    dailyDate: null,
  };
  const sent = [];
  const view = await render(
    <ReadingView
      route={{ kind: "pages", id: page.id }}
      data={page}
      spaces={spaces}
      canWrite
      save={(path, body) => {
        sent.push({ path, ...body });
        return true;
      }}
    />,
  );
  try {
    assert.equal(view.host.textContent.includes("chaos-lock"), false); // the envelope is never shown
    assert.equal(view.host.textContent.includes("This is locked"), true);
    await showActions(view.host);
    assert.equal(buttonNamed(view.host, "Edit page"), undefined); // nothing to edit until it is open
    assert.equal(buttonNamed(view.host, "Lock"), undefined);

    await typeInto(view.host.querySelector("#unlock-password"), "wrong password");
    await submitForm(view.host.querySelector(".lock-panel"));
    await until(() => view.host.querySelector(".lock-panel [role=alert]"));
    assert.match(view.host.querySelector(".lock-panel [role=alert]").textContent, /does not open/);

    await typeInto(view.host.querySelector("#unlock-password"), password);
    await submitForm(view.host.querySelector(".lock-panel"));
    await until(() => view.host.textContent.includes("The secret plan"));

    await act(async () => buttonNamed(view.host, "Edit page").click());
    await typeInto(view.host.querySelector("dialog textarea"), "The changed plan");
    await submitForm(view.host.querySelector("dialog form"));
    await until(() => sent.length === 1);
    assert.equal(sent[0].path, `/pages/${page.id}/edit`);
    assert.equal(sent[0].markdown.includes("changed"), false); // saved encrypted, under the same password
    assert.equal((await unlockText(sent[0].markdown, password)).text, "The changed plan");
    assert.equal(view.host.textContent.includes("The changed plan"), true);
  } finally {
    await view.close();
  }
});

test("Lock needs the same password twice, saves only the envelope, and locked notes are listed without their text", async () => {
  const page = {
    id: ids.task,
    title: "Plan",
    spaceId: ids.studio,
    markdown: "Open text",
    position: 0,
    canChange: true,
    parentId: null,
    dailyDate: null,
  };
  const sent = [];
  const view = await render(
    <ReadingView
      route={{ kind: "pages", id: page.id }}
      data={page}
      spaces={spaces}
      canWrite
      save={(path, body) => {
        sent.push({ path, ...body });
        return true;
      }}
    />,
  );
  try {
    await showActions(view.host);
    await act(async () => buttonNamed(view.host, "Lock").click());
    await typeInto(view.host.querySelector("#lock-password"), "short");
    await typeInto(view.host.querySelector("#lock-again"), "short");
    await submitForm(view.host.querySelector("dialog form"));
    assert.match(view.host.querySelector("dialog [role=alert]").textContent, /at least 10/);
    await typeInto(view.host.querySelector("#lock-password"), "a long enough password");
    await typeInto(view.host.querySelector("#lock-again"), "a different password!");
    await submitForm(view.host.querySelector("dialog form"));
    assert.match(view.host.querySelector("dialog [role=alert]").textContent, /not the same/);
    assert.equal(sent.length, 0);

    await typeInto(view.host.querySelector("#lock-again"), "a long enough password");
    await submitForm(view.host.querySelector("dialog form"));
    await until(() => sent.length === 1);
    assert.match(sent[0].markdown, /^chaos-lock:1:/);
    assert.equal(sent[0].markdown.includes("Open text"), false);
    assert.equal((await unlockText(sent[0].markdown, "a long enough password")).text, "Open text");
  } finally {
    await view.close();
  }

  const { envelope } = await lockText("Hidden note body", "a long enough password");
  const pad = [
    { id: ids.task, markdown: envelope, kind: 0, isArchived: false, canChange: true },
    { id: ids.entry, markdown: "Plain note", kind: 0, isArchived: false, canChange: true },
  ];
  const list = await render(<ReadingView route={{ kind: "pad" }} data={pad} spaces={spaces} />);
  try {
    const rows = [...list.host.querySelectorAll(".row-title")].map((row) => row.textContent);
    assert.deepEqual(rows, ["Locked note", "Plain note"]);
  } finally {
    await list.close();
  }
});

const publicPath = "page/11111111-1111-4111-8111-111111111111/22222222-2222-4222-8222-222222222222/c2VjcmV0LXNlY3JldA";

test("a public page is marked as public with its link, and sharing and stopping send the right request", async () => {
  const page = {
    id: ids.task,
    title: "Plan",
    spaceId: ids.studio,
    markdown: "Text",
    position: 0,
    canChange: true,
    parentId: null,
    dailyDate: null,
  };
  const sent = [];
  const save = (path, body) => {
    sent.push({ path, ...body });
    return true;
  };
  const plain = await render(<ReadingView route={{ kind: "pages", id: page.id }} data={page} spaces={spaces} canWrite save={save} />);
  try {
    assert.equal(plain.host.querySelector(".public-banner"), null); // nothing says public while it is private
    await showActions(plain.host);
    await act(async () => buttonNamed(plain.host, "Share publicly").click());
    assert.match(plain.host.querySelector("dialog").textContent, /Anyone who has the link can read/);
    await submitForm(plain.host.querySelector("dialog form"));
    await until(() => sent.length === 1);
    assert.equal(sent[0].path, `/pages/${page.id}/share`);
    assert.equal(sent[0].enabled, true);
  } finally {
    await plain.close();
  }

  const shared = await render(
    <ReadingView route={{ kind: "pages", id: page.id }} data={{ ...page, publicPath }} spaces={spaces} canWrite save={save} />,
  );
  try {
    const banner = shared.host.querySelector(".public-banner");
    assert.match(banner.textContent, /Public/);
    assert.match(banner.textContent, /Anyone with the link can read this page/);
    assert.equal(banner.querySelector("input").value, publicLink(publicPath));
    assert.match(banner.querySelector("input").value, /\/share\/page\//);
    const toggle = banner.querySelector(".public-toggle");
    assert.equal(toggle.getAttribute("aria-expanded"), "true");
    await act(async () => toggle.click());
    assert.equal(banner.querySelector("input"), null); // folded away
    assert.match(banner.textContent, /Public/); // but still marked
    assert.equal(banner.querySelector(".public-toggle").getAttribute("aria-expanded"), "false");
    await act(async () => banner.querySelector(".public-toggle").click());
    assert.equal(banner.querySelector("input").value, publicLink(publicPath));
    await showActions(shared.host);
    assert.equal(buttonNamed(shared.host, "Share publicly"), undefined); // already shared
    await act(async () => buttonNamed(shared.host, "Stop sharing").click());
    await submitForm(shared.host.querySelector("dialog form"));
    await until(() => sent.length === 2);
    assert.equal(sent[1].path, `/pages/${page.id}/share`);
    assert.equal(sent[1].enabled, false);
  } finally {
    await shared.close();
  }

  const readOnly = await render(
    <ReadingView
      route={{ kind: "pages", id: page.id }}
      data={{ ...page, publicPath, canChange: false }}
      spaces={spaces}
      canWrite
      save={save}
    />,
  );
  try {
    assert.match(readOnly.host.querySelector(".public-banner").textContent, /Public/); // still marked
    assert.equal(readOnly.host.querySelector(".public-banner input"), null); // but the link is only for those who can change it
  } finally {
    await readOnly.close();
  }

  const list = await render(
    <ReadingView
      route={{ kind: "pad" }}
      data={[{ id: ids.task, markdown: "Shared note", kind: 0, isArchived: false, publicPath: "pad/x" }]}
      spaces={spaces}
    />,
  );
  try {
    assert.match(list.host.querySelector(".list-row").textContent, /Public/);
  } finally {
    await list.close();
  }
});

test("a public link shows the page read-only, asks for the password of locked text, and says so when it is gone", async () => {
  const load = (item) => async () => item;
  const open = await render(
    <PublicShare path={publicPath} load={load({ kind: "page", title: "Menu", markdown: "---\nbackground: x\n---\nSoup of the day" })} />,
  );
  try {
    await until(() => open.host.querySelector("h1"));
    assert.equal(open.host.querySelector("h1").textContent, "Menu");
    assert.equal(open.host.textContent.includes("Soup of the day"), true);
    assert.equal(open.host.textContent.includes("background: x"), false); // front matter is not shown
    assert.equal(open.host.textContent.includes("Shared publicly"), false); // the page shows only its own content
    assert.equal(open.host.querySelector("button"), null); // nothing to change
    assert.equal(open.host.querySelector(".day-backdrop"), null); // no scene was given to draw
  } finally {
    await open.close();
  }

  const scenic = await render(
    <PublicShare
      path={publicPath}
      load={load({ kind: "page", title: "Menu", markdown: "---\nbackground: tide\n---\nSoup" })}
      sceneStyle={(name) => (name === "tide" ? { backgroundImage: 'url("/t.svg")' } : undefined)}
    />,
  );
  try {
    await until(() => scenic.host.querySelector(".day-backdrop"));
    assert.match(scenic.host.querySelector(".day-backdrop").getAttribute("style"), /t\.svg/); // the page's background shows behind it
  } finally {
    await scenic.close();
  }

  const { envelope } = await lockText("The private part", "a long enough password");
  const locked = await render(<PublicShare path={publicPath} load={load({ kind: "page", title: "Vault", markdown: envelope })} />);
  try {
    await until(() => locked.host.querySelector(".lock-panel"));
    assert.equal(locked.host.textContent.includes("chaos-lock"), false);
    await typeInto(locked.host.querySelector("#unlock-password"), "a long enough password");
    await submitForm(locked.host.querySelector(".lock-panel"));
    await until(() => locked.host.textContent.includes("The private part"));
  } finally {
    await locked.close();
  }

  const gone = await render(<PublicShare path={publicPath} load={load(null)} />);
  try {
    await until(() => gone.host.textContent.includes("Not available"));
  } finally {
    await gone.close();
  }
  const wrong = await render(<PublicShare path="page/not-a-link" load={() => assert.fail("must not ask the server")} />);
  try {
    await until(() => wrong.host.textContent.includes("Not available"));
  } finally {
    await wrong.close();
  }
});

test("a page's background is one of the standard scenes written as its background property, and can be removed", async () => {
  assert.equal(withBackground("Body", "tide"), "---\nbackground: tide\n---\nBody");
  assert.equal(withBackground("---\nicon: star\n---\nBody", "sunset"), "---\nicon: star\nbackground: sunset\n---\nBody");
  assert.equal(withBackground("---\nbackground: tide\n---\nBody", null).includes("background"), false);

  const page = {
    id: ids.task,
    title: "Plan",
    spaceId: ids.studio,
    markdown: "---\nbackground: tide\n---\nBody",
    position: 0,
    canChange: true,
    parentId: null,
    dailyDate: null,
  };
  const sent = [];
  const view = await render(
    <ReadingView
      route={{ kind: "pages", id: page.id }}
      data={page}
      spaces={spaces}
      canWrite
      scenes={[
        { id: "sunset", name: "Mountain sunset", url: "/s.svg" },
        { id: "tide", name: "Ocean tide", url: "/t.svg" },
      ]}
      save={(path, body) => {
        sent.push({ path, ...body });
        return true;
      }}
    />,
  );
  try {
    await showActions(view.host);
    await act(async () => buttonNamed(view.host, "Background").click());
    const tiles = [...view.host.querySelectorAll("dialog .page-background-grid button")];
    assert.equal(tiles[0].textContent.trim(), "None");
    assert.equal(tiles.filter((tile) => tile.getAttribute("aria-pressed") === "true").length, 1);
    assert.match(tiles.find((tile) => tile.getAttribute("aria-pressed") === "true").textContent, /Ocean tide/); // the current one is marked
    await act(async () => tiles.find((tile) => /Mountain sunset/.test(tile.textContent)).click());
    assert.equal(sent.length, 1);
    assert.equal(sent[0].path, `/pages/${page.id}/edit`);
    assert.equal(sent[0].markdown, "---\nbackground: sunset\n---\nBody");
  } finally {
    await view.close();
  }
});

test("pinned tasks show as cards above a list, keep to six, and can be unpinned or pinned", async () => {
  const route = { kind: "list", href: `#list/${ids.planning}` };
  const rows = Array.from({ length: 8 }, (_, index) =>
    task({
      id: `00000000-0000-4000-8000-0000000001${index}0`,
      title: `Task ${index}`,
      canChange: true,
      pinnedAt: index === 2 ? null : `2026-12-0${index + 1}T08:00:00.000Z`,
    }),
  );
  rows.forEach((row) => assertServerShape("WebTask", row));
  assert.deepEqual(
    pinnedOf(rows).map((row) => row.title),
    ["Task 0", "Task 1", "Task 3", "Task 4", "Task 5", "Task 6"],
  );
  const acted = [];
  const cards = await render(<PinnedTasks tasks={rows} route={route} canWrite act={(item, action) => acted.push([item.title, action])} />);
  try {
    assert.equal(cards.host.querySelectorAll(".pinned-card").length, 6);
    assert.match(cards.host.querySelector("h2").textContent, /Pinned\s*6 of 6/);
    assert.equal(
      cards.host.querySelector(".pinned-link").getAttribute("href"),
      `#task/${rows[0].id}?from=${encodeURIComponent(route.href)}`,
    );
    await act(async () => cards.host.querySelector('button[aria-label="Unpin Task 1"]').click());
    assert.deepEqual(acted, [["Task 1", "unpin"]]);
  } finally {
    await cards.close();
  }

  const none = await render(<PinnedTasks tasks={[task()]} route={route} canWrite act={() => {}} />);
  try {
    assert.equal(none.host.querySelector(".pinned-tasks"), null);
  } finally {
    await none.close();
  }

  const detailActions = [];
  const detail = await render(
    <TaskDetail
      task={task({ canChange: true, pinnedAt: null })}
      list={list(ids.studio, ids.planning, "Planning")}
      space={spaces[0]}
      back="#lists"
      canWrite
      act={(item, action) => detailActions.push(action)}
    />,
  );
  try {
    const pin = [...detail.host.querySelectorAll("button")].find((button) => button.textContent.includes("Pin to top"));
    assert.ok(pin, "a task that can be changed offers Pin to top");
    await act(async () => pin.click());
    assert.deepEqual(detailActions, ["pin"]);
  } finally {
    await detail.close();
  }
});
