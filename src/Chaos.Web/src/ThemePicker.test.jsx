import assert from "node:assert/strict";
import test from "node:test";
import { pickTheme, readThemeChoice } from "./ThemePicker.jsx";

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
