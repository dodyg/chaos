import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React from "react";
import {
  padRpc,
  tagRpc,
  type CaptureDraftDto,
  type CapturePreviewRequest,
  type PadItemResponse,
  type PadMakeTaskRequest,
  type PadSaveRequest,
} from "#neoastra";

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
const { render, screen, waitFor, cleanup, fireEvent } = await import("@testing-library/react");
const userEvent = (await import("@testing-library/user-event")).default;
const { ScratchPad, titleFromSelection } = await import("./ScratchPad");
const { DraftRegistry } = await import("./padAutosave");

function note(id: string, markdown: string, draftVersion = "1"): PadItemResponse {
  return {
    id,
    spaceId: "",
    shareToken: null,
    markdown,
    version: "2",
    draftVersion,
    archived: false,
    archivedAtUtc: null,
    deleted: false,
    createdAtUtc: "2026-11-01T00:00:00Z",
    updatedAtUtc: "2026-11-01T00:00:00Z",
    tagIds: [],
    tasks: [],
    kind: "text",
    previewAttachmentId: null,
    width: 0,
    height: 0,
  };
}

/** A pad API over in-memory notes; `failSaves` makes every autosave fail like a full disk. */
function padApi(notes: PadItemResponse[], options: { failSaves?: boolean } = {}) {
  const saves: PadSaveRequest[] = [];
  const made: PadMakeTaskRequest[] = [];
  const api = {
    ...padRpc,
    list: async () => ({ ok: true, items: notes, error: null }),
    listDeleted: async () => ({ ok: true, items: [], error: null }),
    reviewStatus: async () => ({ ok: true, due: false, lastReviewedAtUtc: null, suggestions: [], error: null }),
    save: async (request: PadSaveRequest) => {
      saves.push(request);
      if (options.failSaves)
        return {
          ok: false,
          item: null,
          applied: false,
          error: { kind: "storageFull", message: "The disk is full.", fields: [], correlationId: "c" },
        };
      const index = notes.findIndex((row) => row.id === request.itemId);
      notes[index] = {
        ...notes[index],
        markdown: request.markdown,
        draftVersion: request.clientRevision,
        version: String(Number(notes[index].version) + 1),
      };
      return { ok: true, item: notes[index], applied: true, error: null };
    },
    makeTask: async (request: PadMakeTaskRequest) => {
      made.push(request);
      return { ok: true, task: null, error: null };
    },
  } as unknown as typeof padRpc;
  return { api, saves, made };
}

const tagApi = {
  ...tagRpc,
  targetTags: async () => ({ ok: true, tagIds: [], error: null }),
  suggest: async () => ({ ok: true, tags: [], error: null }),
} as unknown as typeof tagRpc;

/** Quick add for Make task: "today" in the selection becomes the planned date. */
const captureApi = {
  preview: async (request: CapturePreviewRequest) => {
    const at = request.text.indexOf("today");
    const title = at < 0 ? request.text : request.text.slice(0, at).trim();
    const draft: CaptureDraftDto = {
      title,
      notes: null,
      containerId: null,
      priority: "Normal",
      estimateMinutes: null,
      plannedDate: at < 0 ? null : "2026-11-10",
      plannedTime: null,
      dueDate: null,
      dueTime: null,
      zoneId: "UTC",
      recurrence: null,
      reminders: [],
      tagIds: [],
      tagPaths: [],
      assigneeIds: [],
      delegateToId: null,
      waitingOn: null,
      followUpDate: null,
      followUpTime: null,
      subtasks: [],
      category: null,
    };
    const tokens =
      at < 0
        ? []
        : [{ kind: "PlannedDate", start: at, end: at + 5, text: "today", language: "en", state: "Applied", summary: "Planned today" }];
    return {
      ok: true,
      isBatch: false,
      errors: [],
      capturedAtUtc: null,
      error: null,
      items: [
        {
          lineNumber: 1,
          sourceStart: 0,
          text: request.text,
          draft,
          tokens,
          warnings: [],
          languages: [],
          needsTitle: !title,
          tags: [],
          containerCandidates: [],
          firstOccurrence: null,
        },
      ],
    };
  },
};

function renderPad(api: typeof padRpc, registry: InstanceType<typeof DraftRegistry>, errors: string[] = []) {
  return render(
    <ScratchPad
      api={api}
      tagApi={tagApi}
      captureApi={captureApi}
      registry={registry}
      containers={[{ id: "inbox", name: "Inbox", kind: "Inbox", version: "1", archived: false, deadlineDate: null, defaultCategory: null }]}
      tags={[]}
      revision={0}
      focus={null}
      links={{}}
      onChanged={() => {}}
      onOpenTask={() => {}}
      onError={(message) => {
        if (message) errors.push(message);
      }}
    />,
    { container: dom.window.document.body },
  );
}

test("a selection's first line becomes the quick-add title without list or heading markers", () => {
  assert.equal(titleFromSelection("- [ ] call Sam\nabout the boat"), "call Sam");
  assert.equal(titleFromSelection("## Plan trip"), "Plan trip");
  assert.equal(titleFromSelection("   \n"), "");
});

test("Make task reads the selection with quick add, saves the latest text first, then sends UTF-16 offsets", async () => {
  const notes = [note("n1", "Ideas\n- call 😀 Sam")];
  const { api, saves, made } = padApi(notes);
  const user = userEvent.setup({ document: dom.window.document });
  renderPad(api, new DraftRegistry());

  await user.click(await screen.findByRole("button", { name: "Open note: Ideas" }));
  const area = (await screen.findByLabelText("Note")) as HTMLTextAreaElement;
  await user.type(area, " today");
  const text = area.value;
  assert.equal(text, "Ideas\n- call 😀 Sam today");
  const quote = "call 😀 Sam today";
  const start = text.indexOf(quote);
  area.setSelectionRange(start, start + quote.length);
  fireEvent.select(area);

  await user.click(screen.getByRole("button", { name: "Make task" }));
  assert.equal((screen.getByLabelText("Make task from selection") as HTMLTextAreaElement).value, quote);
  const title = (await screen.findByLabelText("Title")) as HTMLInputElement;
  assert.equal(title.value, "call 😀 Sam"); // "today" became the planned date
  await user.click(screen.getByRole("button", { name: "Create task" }));

  await waitFor(() => assert.equal(made.length, 1));
  // Six typed characters: revisions 2..7 from the loaded draft version 1; Make task waited for the last one.
  assert.equal(saves.at(-1)?.clientRevision, "7");
  assert.equal(saves.at(-1)?.markdown, text);
  assert.equal(made[0].sourceRevision, "7");
  assert.equal(made[0].start, start); // the emoji counts as two UTF-16 units, like the store
  assert.equal(made[0].end, start + quote.length);
  assert.equal(made[0].quote, quote);
  assert.equal(made[0].draft?.title, "call 😀 Sam");
  assert.equal(made[0].draft?.plannedDate, "2026-11-10");
  cleanup();
});

test("a failed save survives leaving the pad and is offered for retry or copy on return", async () => {
  const notes = [note("n1", "draft")];
  const { api, saves } = padApi(notes, { failSaves: true });
  const registry = new DraftRegistry();
  const user = userEvent.setup({ document: dom.window.document });
  renderPad(api, registry);

  await user.click(await screen.findByRole("button", { name: "Open note: draft" }));
  const area = (await screen.findByLabelText("Note")) as HTMLTextAreaElement;
  await user.type(area, " with more");
  assert.equal(await registry.flushAll(), false); // what the app does when the user navigates away
  assert.ok(saves.length > 0);
  cleanup(); // the pad view is gone

  renderPad(api, registry);
  const closed = await screen.findByRole("button", { name: "Open note: draft with more" });
  assert.match(closed.closest("li, article, div.flex")?.parentElement?.textContent ?? "", /Not saved/);
  await user.click(closed);
  assert.equal(((await screen.findByLabelText("Note")) as HTMLTextAreaElement).value, "draft with more");
  const alert = screen.getByRole("alert");
  assert.match(alert.textContent ?? "", /The disk is full\./);
  assert.ok(screen.getByRole("button", { name: "Retry" }));
  assert.ok(screen.getByRole("button", { name: "Copy text" }));
  cleanup();
});

test("a new note opens above saved notes and is stored only after typing", async () => {
  const notes: PadItemResponse[] = [note("n1", "Existing")];
  const { api, saves } = padApi(notes);
  const creates: string[] = [];
  const withCreate = {
    ...api,
    create: async (request: { markdown: string }) => {
      creates.push(request.markdown);
      const created = note(`n${notes.length + 1}`, request.markdown, "0");
      notes.push(created);
      return { ok: true, items: [created], error: null };
    },
  } as unknown as typeof padRpc;
  const registry = new DraftRegistry();
  renderPad(withCreate, registry);
  await screen.findByRole("button", { name: /Open note: Existing/ });

  fireEvent.click(screen.getByRole("button", { name: /New note/ }));
  assert.ok(screen.getByText(/close it untouched and it is gone/));
  fireEvent.click(screen.getByRole("button", { name: "Close note" }));
  assert.deepEqual(creates, [], "an untouched new note is never stored");
  assert.equal(notes.length, 1);

  fireEvent.click(screen.getByRole("button", { name: /New note/ }));
  const editor = dom.window.document.getElementById("pad-new") as HTMLTextAreaElement;
  const list = screen.getByRole("list", { name: "Pad notes" });
  assert.equal(list.firstElementChild, editor.closest("li"));
  fireEvent.change(editor, { target: { value: "B" } });
  await waitFor(() => assert.deepEqual(creates, ["B"]));
  await waitFor(() => assert.equal(screen.queryByText(/close it untouched and it is gone/), null));
  assert.equal(list.firstElementChild, dom.window.document.getElementById("pad-new")?.closest("li"));
  fireEvent.change(dom.window.document.getElementById("pad-new") as HTMLTextAreaElement, { target: { value: "Buy bread" } });
  fireEvent.click(screen.getByRole("button", { name: "Close note" }));
  await waitFor(() => assert.equal(saves.at(-1)?.markdown, "Buy bread"));
  assert.deepEqual(creates, ["B"], "later typing saves the stored note instead of creating another");
  cleanup();
});

test("New site sends the address to the local summarizer, opens the summary note and reports a failure", async () => {
  const notes: PadItemResponse[] = [];
  const { api } = padApi(notes);
  const added: string[] = [];
  const errors: string[] = [];
  const siteApi = {
    add: async (request: { url: string }) => {
      added.push(request.url);
      if (request.url.includes("down"))
        return { ok: false, item: null, error: { message: "Chaos could not reach the local model.", fields: [] } };
      const created = note("s1", "https://example.com/a\n\n_Summarizing in the background…_\n", "0");
      notes.push(created);
      return { ok: true, item: created, error: null };
    },
  } as unknown as typeof import("#neoastra").siteRpc;
  const user = userEvent.setup({ document: dom.window.document });
  render(
    <ScratchPad
      api={api}
      tagApi={tagApi}
      siteApi={siteApi}
      captureApi={captureApi}
      registry={new DraftRegistry()}
      containers={[]}
      tags={[]}
      revision={0}
      focus={null}
      links={{}}
      onChanged={() => {}}
      onOpenTask={() => {}}
      onError={(message) => {
        if (message) errors.push(message);
      }}
    />,
    { container: dom.window.document.body },
  );

  await user.click(await screen.findByRole("button", { name: /New site/ }));
  const input = await screen.findByLabelText("Web address");
  await user.type(input, "https://down.example.com/x");
  await user.click(screen.getByRole("button", { name: "Add site" }));
  await waitFor(() => assert.deepEqual(errors, ["Chaos could not reach the local model."]));

  await user.clear(input);
  await user.type(input, "https://example.com/a");
  await user.click(screen.getByRole("button", { name: "Add site" }));
  await waitFor(() => assert.equal(added.at(-1), "https://example.com/a"));
  await screen.findByRole("button", { name: /Open note: https:\/\/example\.com\/a/ });
  assert.ok(screen.getByText(/written in the background/));
  assert.equal(screen.queryByLabelText("Web address"), null, "the form closes once the site is added");
  cleanup();
});

test("browse and export lists notes by month, filters them by type and goes back to the pad", async () => {
  const notes = [
    { ...note("a", "Buy milk"), createdAtUtc: "2026-10-15T12:00:00Z" },
    { ...note("b", "# Relate\n\nhttps://relatedb.ai/\n\nWorth reading."), createdAtUtc: "2026-11-10T12:00:00Z" },
    { ...note("c", "Call Sam"), createdAtUtc: "2026-11-12T12:00:00Z" },
  ];
  const { api } = padApi(notes);
  const user = userEvent.setup({ document: dom.window.document });
  renderPad(api, new DraftRegistry());
  await user.click(await screen.findByRole("button", { name: /Browse and export/ }));
  await screen.findByRole("heading", { name: "Browse and export" });
  await waitFor(() => assert.ok(screen.getByText("3 entries")));
  assert.equal(screen.getAllByRole("heading", { level: 3 }).length, 2, "one heading per month");

  await user.click(screen.getByRole("button", { name: "Sites" }));
  await waitFor(() => assert.ok(screen.getByText("1 entry")));
  await user.click(screen.getByRole("button", { name: "Notes" }));
  await waitFor(() => assert.ok(screen.getByText("3 entries")));
  await user.click(screen.getByRole("button", { name: "Notes" }));
  await waitFor(() => assert.ok(screen.getByText("1 entry")));
  assert.ok(screen.getByRole("button", { name: "Relate" }));
  assert.equal(screen.queryByRole("button", { name: "Buy milk" }), null);

  let copied = "";
  Object.defineProperty(dom.window.navigator, "clipboard", {
    value: { writeText: async (text: string) => void (copied = text) },
    configurable: true,
  });
  await user.click(screen.getByRole("button", { name: /Copy as Markdown/ }));
  await screen.findByText(/Copied 1 entry as Markdown/);
  assert.ok(copied.startsWith("# Personal pad\n"));
  assert.match(copied, /# Relate/);
  assert.ok(!copied.includes("Buy milk"), "only the listed entries are copied");

  await user.click(screen.getByRole("button", { name: /Back to the pad/ }));
  await screen.findByRole("heading", { name: "Personal pad" });
  assert.equal(screen.queryByRole("group", { name: "Type" }), null, "the pad itself carries no filters");
  cleanup();
});
