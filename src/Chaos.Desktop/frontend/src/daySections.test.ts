import { describe, it } from "node:test";
import assert from "node:assert/strict";
import { addSection, groupBySection, moveSection, removeSection, renameSection } from "./daySections";

describe("day sections", () => {
  const base = addSection(addSection([], "Morning", "a"), "Afternoon", "b");

  it("adds, renames and ignores blank names", () => {
    assert.deepEqual(
      base.map((s) => s.name),
      ["Morning", "Afternoon"],
    );
    assert.equal(addSection(base, "   ").length, 2);
    assert.equal(renameSection(base, "a", " Early ")[0].name, "Early");
    assert.equal(renameSection(base, "a", " ")[0].name, "Morning");
  });

  it("reorders and removes sections", () => {
    assert.deepEqual(
      moveSection(base, "b", -1).map((s) => s.id),
      ["b", "a"],
    );
    assert.deepEqual(
      moveSection(base, "a", -1).map((s) => s.id),
      ["a", "b"],
    );
    assert.deepEqual(
      removeSection(base, "a").map((s) => s.id),
      ["b"],
    );
  });

  it("groups rows, unsectioned first, keeping empty sections and ignoring unknown sections", () => {
    const groups = groupBySection(base, { t2: "b", t3: "a", t4: "gone" }, ["t1", "t2", "t3", "t4"], (id) => id);
    assert.deepEqual(
      groups.map((g) => [g.section?.id ?? null, g.rows]),
      [
        [null, ["t1", "t4"]],
        ["a", ["t3"]],
        ["b", ["t2"]],
      ],
    );
  });
});
