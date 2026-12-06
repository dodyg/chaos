import { test } from "node:test";
import assert from "node:assert/strict";
import { exportFileName, exportPadMarkdown, filterPad, monthKey, monthsOf, padType, type PadViewItem } from "./padView";

function item(id: string, markdown: string, createdAtUtc: string, tagIds: string[] = [], kind = "text"): PadViewItem {
  return { id, markdown, createdAtUtc, tagIds, kind };
}

const items = [
  item("a", "Buy milk", "2026-10-15T12:00:00Z"),
  item("b", "# Relate\n\nhttps://relatedb.ai/\n\nWorth reading.", "2026-11-10T12:00:00Z", ["t1"]),
  item("c", "https://example.com/x\n\nSummarizing", "2026-11-12T12:00:00Z", ["t1", "t2"]),
  item("d", "![photo](chaos:attachment/1)\n", "2026-11-20T12:00:00Z"),
  item("e", "🎙️ Voice note, 10:15\n\n[a.webm](chaos:attachment/2)", "2026-11-21T12:00:00Z"),
  item("f", "", "2026-11-22T12:00:00Z", [], "drawing"),
];

test("padType recognises each kind of entry", () => {
  assert.deepEqual(
    items.map((entry) => padType(entry)),
    ["note", "site", "site", "photo", "voice", "drawing"],
  );
});

test("months are listed newest first and filter by creation month", () => {
  assert.deepEqual(monthsOf(items), ["2026-11", "2026-10"]);
  assert.equal(monthKey("not a date"), "");
  assert.deepEqual(
    filterPad(items, { month: "2026-10", types: [], tagId: "" }).map((entry) => entry.id),
    ["a"],
  );
});

test("filters combine month, type and tag", () => {
  const found = filterPad(items, { month: "2026-11", types: ["site"], tagId: "t2" });
  assert.deepEqual(
    found.map((entry) => entry.id),
    ["c"],
  );
});

test("several types can be chosen at once", () => {
  const found = filterPad(items, { month: "", types: ["photo", "voice"], tagId: "" });
  assert.deepEqual(
    found.map((entry) => entry.id),
    ["d", "e"],
  );
  assert.equal(exportFileName({ month: "2026-11", types: ["photo", "voice"], tagId: "" }, false), "pad-2026-11-photo-voice.md");
});

test("export groups by month, keeps note text and names tags", () => {
  const text = exportPadMarkdown({
    items: filterPad(items, { month: "", types: [], tagId: "t1" }),
    tagPath: (id) => ({ t1: "reading/unread", t2: "ideas" })[id],
    filter: { month: "", types: [], tagId: "t1" },
    archived: false,
    exportedOn: "2026-12-01",
  });
  assert.match(text, /^# Personal pad\n\npad notes, #reading\/unread\. 2 entries, exported 2026-12-01\./);
  assert.match(text, /\*2026-11-10 · Site · #reading\/unread\*\n\n# Relate/);
  assert.match(text, /\*2026-11-12 · Site · #reading\/unread · #ideas\*/);
  assert.ok(text.indexOf("Relate") < text.indexOf("example.com"));
  assert.ok(!text.includes("Buy milk"));
});

test("export says drawings are not included and names the file after the filter", () => {
  const text = exportPadMarkdown({
    items: [items[5]],
    tagPath: () => undefined,
    filter: { month: "", types: ["drawing"], tagId: "" },
    archived: false,
    exportedOn: "x",
  });
  assert.match(text, /Drawings are not included/);
  assert.equal(exportFileName({ month: "2026-11", types: ["site"], tagId: "" }, false), "pad-2026-11-site.md");
  assert.equal(exportFileName({ month: "", types: [], tagId: "" }, true), "pad-archived.md");
});
