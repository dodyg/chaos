import assert from "node:assert/strict";
import test from "node:test";
import { groupBySection, readDisplay } from "./MyDayParts.jsx";

const sections = [
  { id: "a", name: "Morning" },
  { id: "b", name: "Deep work" },
];

test("tasks are grouped unsectioned first, then by section in order, keeping empty sections", () => {
  const groups = groupBySection(sections, [
    { id: 1, daySectionId: "b" },
    { id: 2, daySectionId: null },
    { id: 3, daySectionId: "gone" },
    { id: 4, daySectionId: "b" },
  ]);
  assert.deepEqual(
    groups.map((group) => [group.section?.name ?? null, group.tasks.map((task) => task.id)]),
    [
      [null, [2, 3]],
      ["Morning", []],
      ["Deep work", [1, 4]],
    ],
  );
});

test("display choices default like the desktop and ignore bad saved values", () => {
  const stored = (value) => ({ getItem: () => value });
  assert.deepEqual(readDisplay(stored(null)), { sections: true, dailyPage: true, diary: false });
  assert.deepEqual(readDisplay(stored("not json")), { sections: true, dailyPage: true, diary: false });
  assert.deepEqual(readDisplay(stored('{"diary":true,"sections":"no"}')), { sections: true, dailyPage: true, diary: true });
});
