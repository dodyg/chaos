import type { MarkdownAlertType } from "./markdownAlerts";

export function checklistStateOffset(text: string, start: number, contentStart: number): number | null {
  const marker = text.slice(start, contentStart).search(/\[[ xX\t]\]/);
  return marker < 0 ? null : start + marker + 1;
}

/**
 * Pure text transforms behind the Markdown toolbar (PLAN §9): each acts on the actual
 * selection and returns the replaced range plus the selection to restore, so the editor can
 * apply it as one native edit (keeping the textarea's own undo history and caret).
 */
export type FormatAction =
  "heading" | "bold" | "italic" | "strike" | "bullets" | "numbers" | "checklist" | "quote" | "code" | "codeBlock" | "link" | "table";

export type TextEdit = {
  /** Range of the original text to replace. */
  start: number;
  end: number;
  insert: string;
  /** Selection after the edit, in the new text. */
  selectionStart: number;
  selectionEnd: number;
};

export function alertEdit(text: string, start: number, end: number, type: MarkdownAlertType): TextEdit {
  const before = text.slice(0, start);
  const after = text.slice(end);
  const leading = before && !before.endsWith("\n\n") ? (before.endsWith("\n") ? "\n" : "\n\n") : "";
  const trailing = after && !after.startsWith("\n\n") ? (after.startsWith("\n") ? "\n" : "\n\n") : "";
  const marker = `> [!${type.toUpperCase()}]\n`;
  const body = (text.slice(start, end).replace(/\n$/, "") || "Alert text")
    .split("\n")
    .map((line) => (line ? `> ${line}` : ">"))
    .join("\n");
  const bodyStart = start + leading.length + marker.length;
  return {
    start,
    end,
    insert: leading + marker + body + trailing,
    selectionStart: bodyStart + (body.startsWith("> ") ? 2 : 1),
    selectionEnd: bodyStart + body.length,
  };
}

const wrappers: Partial<Record<FormatAction, [string, string, string]>> = {
  bold: ["**", "**", "bold text"],
  italic: ["*", "*", "italic text"],
  strike: ["~~", "~~", "struck text"],
  code: ["`", "`", "code"],
};

const linePrefixes: Partial<Record<FormatAction, (index: number) => string>> = {
  heading: () => "## ",
  bullets: () => "- ",
  numbers: (index) => `${index + 1}. `,
  checklist: () => "- [ ] ",
  quote: () => "> ",
};

const checklistLine = /^([ \t]*)([-+*]|\d{1,9}[.)])([ \t]+)(\[[ xX\t]\](?:[ \t]+|(?=\r?$)))?/;

function formatChecklist(lines: string[]) {
  const markers = lines.map((line) => checklistLine.exec(line));
  const nonblank = lines.filter((line) => line.trim());
  const remove = nonblank.length > 0 && markers.filter((marker) => marker?.[4]).length === nonblank.length;
  return lines.map((line, index) => {
    if (lines.length > 1 && !line.trim()) return line;
    const marker = markers[index];
    if (marker) {
      const [, indent, bullet, space, checkbox] = marker;
      if (checkbox && !remove) return line;
      return indent + bullet + space + (remove ? "" : "[ ] ") + line.slice(marker[0].length);
    }
    const indent = /^[ \t]*/.exec(line)![0];
    return indent + "- [ ] " + line.slice(indent.length);
  });
}

export function formatEdit(text: string, selectionStart: number, selectionEnd: number, action: FormatAction): TextEdit {
  const start = Math.min(selectionStart, selectionEnd);
  const end = Math.max(selectionStart, selectionEnd);
  const selected = text.slice(start, end);

  const wrapper = wrappers[action];
  if (wrapper) {
    const [open, close, placeholder] = wrapper;
    // Toggle off when the selection is already wrapped.
    if (selected.startsWith(open) && selected.endsWith(close) && selected.length >= open.length + close.length) {
      const inner = selected.slice(open.length, selected.length - close.length);
      return { start, end, insert: inner, selectionStart: start, selectionEnd: start + inner.length };
    }
    const inner = selected || placeholder;
    return {
      start,
      end,
      insert: `${open}${inner}${close}`,
      selectionStart: start + open.length,
      selectionEnd: start + open.length + inner.length,
    };
  }

  const prefix = linePrefixes[action];
  if (prefix) {
    const lineStart = text.lastIndexOf("\n", start - 1) + 1;
    const nextBreak = text.indexOf("\n", end > start && text[end - 1] === "\n" ? end - 1 : end);
    const lineEnd = nextBreak === -1 ? text.length : nextBreak;
    const lines = text.slice(lineStart, lineEnd).split("\n");
    const prefixes = lines.map((_, index) => prefix(index));
    const allPrefixed = lines.every((line, index) => line.startsWith(prefixes[index]));
    const replaced = (
      action === "checklist"
        ? formatChecklist(lines)
        : lines.map((line, index) => (allPrefixed ? line.slice(prefixes[index].length) : `${prefixes[index]}${line}`))
    ).join("\n");
    if (action === "checklist" && start === end) {
      const caret = Math.max(lineStart, start + replaced.length - (lineEnd - lineStart));
      return { start: lineStart, end: lineEnd, insert: replaced, selectionStart: caret, selectionEnd: caret };
    }
    return { start: lineStart, end: lineEnd, insert: replaced, selectionStart: lineStart, selectionEnd: lineStart + replaced.length };
  }

  if (action === "codeBlock") {
    const body = selected || "code";
    const before = start > 0 && text[start - 1] !== "\n" ? "\n" : "";
    const insert = `${before}\`\`\`\n${body}\n\`\`\`\n`;
    const bodyStart = start + before.length + 4;
    return { start, end, insert, selectionStart: bodyStart, selectionEnd: bodyStart + body.length };
  }

  if (action === "link") {
    const label = selected || "link text";
    const insert = `[${label}](https://)`;
    const urlStart = start + label.length + 3;
    return { start, end, insert, selectionStart: urlStart, selectionEnd: urlStart + "https://".length };
  }

  // table
  const before = start > 0 && text[start - 1] !== "\n" ? "\n\n" : "";
  const insert = `${before}| Column | Column |\n| --- | --- |\n| ${selected || "Cell"} | Cell |\n`;
  return { start, end, insert, selectionStart: start + before.length + 2, selectionEnd: start + before.length + 8 };
}

/** The `[[query` being typed right before the caret, for the internal-link autocomplete. */
export function linkQueryAt(text: string, caret: number): { start: number; query: string } | null {
  const match = /\[\[([^\]\n[]{0,60})$/.exec(text.slice(Math.max(0, caret - 64), caret));
  if (!match) return null;
  return { start: caret - match[0].length, query: match[1] };
}

/** A mention query at a word boundary; email addresses do not open the picker. */
export function mentionQueryAt(text: string, caret: number): { start: number; query: string } | null {
  const match = /(?:^|[\s(])@([^@\n\[\]]{0,60})$/.exec(text.slice(0, caret));
  if (!match) return null;
  return { start: caret - match[1].length - 1, query: match[1] };
}

export function memberLinkMarkdown(name: string, memberId: string): string {
  const label = name.replace(/[[\]\\]/g, (character) => `\\${character}`);
  return `[@${label}](chaos:member/${memberId})`;
}

/** Markdown for an internal task link: a readable label plus the stable ID. */
export function taskLinkMarkdown(title: string, taskId: string): string {
  const label = title.replace(/[[\]\\]/g, (character) => `\\${character}`);
  return `[${label}](chaos:task/${taskId})`;
}

/** Markdown for an internal pad-note link: a readable label plus the stable note ID. */
export function padLinkMarkdown(label: string, itemId: string): string {
  const text = label.replace(/[[\]\\]/g, (character) => `\\${character}`);
  return `[${text}](chaos:pad/${itemId})`;
}

/** Markdown for an internal page link: a readable label plus the stable page ID, so renames and moves keep it working. */
export function pageLinkMarkdown(title: string, pageId: string): string {
  const label = title.replace(/[[\]\\]/g, (character) => `\\${character}`);
  return `[${label}](chaos:page/${pageId})`;
}

/** Markdown for an internal list or project link. */
export function listLinkMarkdown(name: string, containerId: string): string {
  const label = name.replace(/[[\]\\]/g, (character) => `\\${character}`);
  return `[${label}](chaos:list/${containerId})`;
}
