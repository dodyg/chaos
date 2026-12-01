import { test } from "node:test";
import assert from "node:assert/strict";
import { JSDOM } from "jsdom";

const dom = new JSDOM("<!doctype html><html><body></body></html>", { url: "http://localhost" });
Object.defineProperties(globalThis, { document: { value: dom.window.document, configurable: true } });
const { saveMarkdownFile } = await import("./saveFile");

test("the Save dialog's file is written and named in the outcome", async () => {
  const written: Blob[] = [];
  let options: { suggestedName?: string } = {};
  const outcome = await saveMarkdownFile("pad.md", "# hi", {
    showSaveFilePicker: async (given) => {
      options = given;
      return { name: "chosen.md", createWritable: async () => ({ write: async (blob) => void written.push(blob), close: async () => {} }) };
    },
  });
  assert.deepEqual(outcome, { kind: "saved", name: "chosen.md" });
  assert.equal(options.suggestedName, "pad.md");
  assert.equal(await written[0].text(), "# hi");
});

test("closing the dialog cancels without a download", async () => {
  const outcome = await saveMarkdownFile("pad.md", "x", {
    showSaveFilePicker: async () => {
      throw new DOMException("closed", "AbortError");
    },
  });
  assert.deepEqual(outcome, { kind: "cancelled" });
});

test("without a Save dialog the text is downloaded under the suggested name", async () => {
  let clicked = "";
  Object.assign(URL, { createObjectURL: () => "blob:x", revokeObjectURL: () => {} });
  dom.window.HTMLAnchorElement.prototype.click = function (this: HTMLAnchorElement) {
    clicked = this.download;
  };
  const outcome = await saveMarkdownFile("pad.md", "x", {});
  assert.deepEqual(outcome, { kind: "downloaded", name: "pad.md" });
  assert.equal(clicked, "pad.md");
});
