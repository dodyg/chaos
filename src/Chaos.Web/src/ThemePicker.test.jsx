import assert from "node:assert/strict";
import test from "node:test";
import { pickTheme, readModeChoice, readThemeChoice } from "./ThemePicker.jsx";

const stored = (value) => ({ getItem: () => value });
const blocked = {
  getItem: () => {
    throw new Error("blocked");
  },
};

test("a saved preset name is the choice; anything else follows the account", () => {
  assert.equal(readThemeChoice(stored("Midnight")), "Midnight");
  assert.equal(readThemeChoice(stored("Not a theme")), null);
  assert.equal(readThemeChoice(stored(null)), null);
  assert.equal(readThemeChoice(blocked), null);
});

test("the chosen preset wins over the account theme", () => {
  const account = { name: "Mine" };
  assert.equal(pickTheme(null, account), account);
  assert.equal(pickTheme("Unknown", account), account);
  assert.equal(pickTheme("Dracula", account).name, "Dracula");
});

test("a forced light or dark mode overrides the theme's own mode; anything else leaves it", () => {
  assert.equal(readModeChoice(stored("dark")), "dark");
  assert.equal(readModeChoice(stored("light")), "light");
  assert.equal(readModeChoice(stored("system")), null);
  assert.equal(readModeChoice(blocked), null);
  assert.equal(pickTheme("Paper", {}, "dark").mode, "dark");
  assert.equal(pickTheme("Paper", {}, null).mode, "light");
  assert.equal(pickTheme(null, { name: "Mine", mode: "system" }, "light").mode, "light");
});

test("the background choice is a standard scene or none; anything else follows the account", async () => {
  const { readBackgroundChoice, writeBackgroundChoice, sceneNames } = await import("./backgroundChoice.js");
  assert.equal(readBackgroundChoice(stored("sunset")), "sunset");
  assert.equal(readBackgroundChoice(stored("none")), "none");
  assert.equal(readBackgroundChoice(stored("not-a-scene")), null);
  assert.equal(readBackgroundChoice(stored(null)), null);
  assert.equal(readBackgroundChoice(blocked), null);
  assert.equal(sceneNames.length, 24);
  assert.equal(new Set(sceneNames.map(([id]) => id)).size, 24);

  const kept = new Map();
  const storage = {
    setItem: (key, value) => kept.set(key, value),
    removeItem: (key) => kept.delete(key),
    getItem: (key) => kept.get(key) ?? null,
  };
  writeBackgroundChoice(storage, "lake");
  assert.equal(readBackgroundChoice(storage), "lake");
  writeBackgroundChoice(storage, null);
  assert.equal(readBackgroundChoice(storage), null);
  writeBackgroundChoice({ setItem: blocked.getItem, removeItem: blocked.getItem }, "lake"); // does not throw
});
