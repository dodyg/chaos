import assert from "node:assert/strict";
import test from "node:test";
import { isLocked, lock, LockError, lockSettings, minPasswordLength, passwordProblem, seal, unlock } from "./lock";

const password = "correct horse battery";

test("text locked with a password opens with it, keeps unicode, and is not readable in the envelope", async () => {
  const text = "# Private\n\nPasswords: hunter2 — café 日本語 🔒\n";
  const { envelope } = await lock(text, password);
  assert.equal(isLocked(envelope), true);
  assert.equal(isLocked(text), false);
  assert.equal(envelope.includes("Private"), false);
  assert.match(envelope, /^chaos-lock:1:\d+:\d+:\d+:[\w-]+:[\w-]+:[\w-]+$/);
  assert.equal((await unlock(envelope, password)).text, text);
});

test("a wrong password, a changed header and a changed ciphertext all fail the check", async () => {
  const { envelope } = await lock("secret", password);
  await assert.rejects(
    () => unlock(envelope, "not the password"),
    (error: LockError) => error.reason === "wrong-password",
  );

  const parts = envelope.split(":");
  const lowerCost = [...parts];
  lowerCost[3] = String(Number(parts[3]) - 1); // fewer passes: a different key, and the header no longer matches
  await assert.rejects(
    () => unlock(lowerCost.join(":"), password),
    (error: LockError) => error.reason === "wrong-password",
  );

  const flipped = [...parts];
  const last = flipped[7];
  flipped[7] = (last[0] === "A" ? "B" : "A") + last.slice(1);
  await assert.rejects(
    () => unlock(flipped.join(":"), password),
    (error: LockError) => error.reason === "wrong-password",
  );
});

test("each lock uses its own salt and nonce, and saving with the same key reuses the salt but not the nonce", async () => {
  const first = await lock("same text", password);
  const second = await lock("same text", password);
  assert.notEqual(first.envelope, second.envelope);
  assert.notEqual(first.envelope.split(":")[5], second.envelope.split(":")[5]);

  const again = await seal("same text", first.key);
  assert.equal(again.split(":")[5], first.envelope.split(":")[5]);
  assert.notEqual(again.split(":")[6], first.envelope.split(":")[6]);
  assert.equal((await unlock(again, password)).text, "same text");
});

test("an opened lock hands back a key, so an edit is sealed without deriving again", async () => {
  const { envelope } = await lock("v1", password);
  const opened = await unlock(envelope, password);
  const edited = await seal("v2", opened.key);
  assert.equal((await unlock(edited, password)).text, "v2");
});

test("the password is normalised, so the same characters typed differently still open it", async () => {
  const { envelope } = await lock("x", "pässword-pässword"); // composed ä
  assert.equal((await unlock(envelope, "pässword-pässword")).text, "x"); // a + combining diaeresis
});

test("damaged, newer and hostile envelopes are refused before any work is done", async () => {
  const { envelope } = await lock("x", password);
  const parts = envelope.split(":");
  const reason = async (text: string) =>
    unlock(text, password).then(
      () => null,
      (error: LockError) => error.reason,
    );
  assert.equal(await reason("not locked"), "damaged");
  assert.equal(await reason(parts.slice(0, 7).join(":")), "damaged");
  assert.equal(await reason([parts[0], "2", ...parts.slice(2)].join(":")), "unsupported");
  assert.equal(await reason([...parts.slice(0, 2), "4194304", ...parts.slice(3)].join(":")), "damaged"); // 4 GiB of memory
  assert.equal(await reason([...parts.slice(0, 5), "!!!", ...parts.slice(6)].join(":")), "damaged");
  assert.equal(await reason([...parts.slice(0, 7), "AAAA"].join(":")), "damaged");
});

test("a new lock needs a real passphrase, and the settings are the ones recorded in the envelope", async () => {
  assert.equal(passwordProblem("short"), `Use at least ${minPasswordLength} characters.`);
  assert.equal(passwordProblem("long enough here"), null);
  await assert.rejects(
    () => lock("x", "short"),
    (error: LockError) => error.reason === "unsupported",
  );
  const { envelope } = await lock("x", password);
  const [, , m, t, p] = envelope.split(":");
  assert.deepEqual({ m: Number(m), t: Number(t), p: Number(p) }, lockSettings);
});
