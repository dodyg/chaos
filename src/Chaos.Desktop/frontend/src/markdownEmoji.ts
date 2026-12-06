import { gemoji, nameToEmoji } from "gemoji";

export type EmojiMatch = { emoji: string; name: string; description: string };

export function renderEmojiText(value: string): string {
  return value.replace(/:([a-z0-9_+-]+):/g, (shortcode, name: string) =>
    Object.hasOwn(nameToEmoji, name) ? nameToEmoji[name] : shortcode,
  );
}

const commonNames = new Set([
  "smile",
  "thumbsup",
  "heart",
  "tada",
  "white_check_mark",
  "eyes",
  "rocket",
  "warning",
  "memo",
  "thinking",
  "fire",
  "sparkles",
]);
export const commonEmoji = gemoji
  .filter(({ names }) => names.some((name) => commonNames.has(name)))
  .map(({ emoji, names, description }) => ({ emoji, name: names[0], description }));

export function searchEmoji(query: string, limit: number): EmojiMatch[] {
  const exact: EmojiMatch[] = [];
  const prefixes: EmojiMatch[] = [];
  const others: EmojiMatch[] = [];
  for (const { emoji, names, tags, description } of gemoji) {
    const prefix = names.find((name) => name.startsWith(query));
    if (names.includes(query)) exact.push({ emoji, name: query, description });
    else if (prefix) prefixes.push({ emoji, name: prefix, description });
    else {
      const alias = names.find((name) => name.includes(query));
      if (alias || tags.some((tag) => tag.includes(query)) || description.includes(query)) {
        others.push({ emoji, name: alias ?? names[0], description });
      }
    }
  }
  return [...exact, ...prefixes, ...others].slice(0, limit);
}

/** A shortcode at the caret, including a closing colon if the user has already typed it. */
export function emojiQueryAt(text: string, caret: number): { start: number; query: string } | null {
  const match = /(?:^|[\s([{>"'])(:([a-z0-9_+-]{1,64}):?)$/i.exec(text.slice(Math.max(0, caret - 68), caret));
  return match ? { start: caret - match[1].length, query: match[2].toLowerCase() } : null;
}

/** Textareas expose the source offset, so mirror the wrapping to find the caret's line. */
export function emojiMenuPosition(textarea: HTMLTextAreaElement): { top: number; above: boolean } {
  const style = getComputedStyle(textarea);
  const mirror = document.createElement("div");
  Object.assign(mirror.style, {
    position: "fixed",
    visibility: "hidden",
    boxSizing: "border-box",
    width: `${textarea.clientWidth}px`,
    padding: style.padding,
    font: style.font,
    letterSpacing: style.letterSpacing,
    lineHeight: style.lineHeight,
    tabSize: style.tabSize,
    whiteSpace: "pre-wrap",
    overflowWrap: "break-word",
  });
  const caret = document.createElement("span");
  mirror.append(textarea.value.slice(0, textarea.selectionStart), caret);
  caret.textContent = textarea.value.slice(textarea.selectionStart) || ".";
  document.body.append(mirror);
  const lineTop = textarea.clientTop + caret.offsetTop - textarea.scrollTop;
  mirror.remove();
  const lineHeight = Number.parseFloat(style.lineHeight) || 20;
  const viewportTop = textarea.getBoundingClientRect().top + lineTop;
  const above = window.innerHeight - viewportTop < 245 && viewportTop > 245;
  return { top: textarea.offsetTop + lineTop + (above ? -4 : lineHeight + 4), above };
}
