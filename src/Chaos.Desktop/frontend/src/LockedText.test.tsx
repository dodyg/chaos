import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";
import React from "react";

const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost" });
Object.defineProperties(globalThis, {
  window: { value: dom.window, configurable: true },
  document: { value: dom.window.document, configurable: true },
  navigator: { value: dom.window.navigator, configurable: true },
  HTMLElement: { value: dom.window.HTMLElement, configurable: true },
  getComputedStyle: { value: dom.window.getComputedStyle.bind(dom.window), configurable: true },
});
const { render, screen, waitFor, cleanup, fireEvent } = await import("@testing-library/react");
const { LockedBody, LockSetup, PublicBanner } = await import("./LockedText");
const { lock, isLocked } = await import("./lock");

const password = "a long enough password";

test("LockSetup refuses a short or mismatched password, then seals the text", async () => {
  const sealed: string[] = [];
  render(<LockSetup noun="page" plain="the secret" onCancel={() => {}} onLock={async (text) => (sealed.push(text), true)} />);
  const [first, second] = screen.getAllByLabelText(/password/i) as HTMLInputElement[];
  fireEvent.change(first!, { target: { value: "short" } });
  fireEvent.change(second!, { target: { value: "short" } });
  fireEvent.click(screen.getByRole("button", { name: "Lock" }));
  assert.match((await screen.findByRole("alert")).textContent ?? "", /at least 10/);
  fireEvent.change(first!, { target: { value: password } });
  fireEvent.change(second!, { target: { value: password + "x" } });
  fireEvent.click(screen.getByRole("button", { name: "Lock" }));
  await waitFor(() => assert.match(screen.getByRole("alert").textContent ?? "", /not the same/));
  fireEvent.change(second!, { target: { value: password } });
  fireEvent.click(screen.getByRole("button", { name: "Lock" }));
  await waitFor(() => assert.equal(sealed.length, 1));
  assert.ok(isLocked(sealed[0]));
  assert.ok(!sealed[0]!.includes("secret"));
  cleanup();
});

test("LockedBody rejects a wrong password, opens with the right one, saves sealed text and removes the lock", async () => {
  const { envelope } = await lock("the secret", password);
  const saved: string[] = [];
  const removed: string[] = [];
  render(
    <LockedBody
      envelope={envelope}
      noun="note"
      onSave={async (text) => (saved.push(text), true)}
      onRemoveLock={async (text) => (removed.push(text), true)}
    />,
  );
  fireEvent.change(screen.getByLabelText("Password"), { target: { value: "not the password" } });
  fireEvent.click(screen.getByRole("button", { name: "Unlock" }));
  await waitFor(() => assert.match(screen.getByRole("alert").textContent ?? "", /password/i), { timeout: 5000 });
  fireEvent.change(screen.getByLabelText("Password"), { target: { value: password } });
  fireEvent.click(screen.getByRole("button", { name: "Unlock" }));
  const area = (await screen.findByLabelText("Unlocked note", undefined, { timeout: 5000 })) as HTMLTextAreaElement;
  assert.equal(area.value, "the secret");
  fireEvent.change(area, { target: { value: "the secret, edited" } });
  fireEvent.click(screen.getByRole("button", { name: "Save" }));
  await waitFor(() => assert.equal(saved.length, 1));
  assert.ok(isLocked(saved[0]) && !saved[0]!.includes("edited"));
  fireEvent.click(screen.getByRole("button", { name: /Remove lock/ }));
  await waitFor(() => assert.deepEqual(removed, ["the secret, edited"]));
  cleanup();
});

test("PublicBanner says the item is public and offers the link and Stop sharing", () => {
  let stopped = 0;
  render(<PublicBanner noun="page" link="https://x/app/#share/page/a/b/c" busy={false} onStop={() => stopped++} onCopied={() => {}} />);
  assert.match(screen.getByLabelText("Public").textContent ?? "", /anyone with the link can read this page/i);
  fireEvent.click(screen.getByRole("button", { name: "Stop sharing" }));
  assert.equal(stopped, 1);
  assert.ok(screen.getByRole("button", { name: "Copy link" }));
  cleanup();
});
