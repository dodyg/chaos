/**
 * Makes a publisher's article markup safe to show: only plain reading elements survive, attributes are cut down to a short
 * list, links and pictures must be http(s) (relative ones are resolved against the article's address), and scripts, styles,
 * frames, forms and one-pixel trackers are dropped. The page's CSP is a second wall; this is the first.
 */
const allowedTags = new Set([
  "a",
  "abbr",
  "b",
  "blockquote",
  "br",
  "caption",
  "cite",
  "code",
  "dd",
  "del",
  "div",
  "dl",
  "dt",
  "em",
  "figcaption",
  "figure",
  "h1",
  "h2",
  "h3",
  "h4",
  "h5",
  "h6",
  "hr",
  "i",
  "img",
  "ins",
  "li",
  "mark",
  "ol",
  "p",
  "pre",
  "q",
  "s",
  "small",
  "span",
  "strike",
  "strong",
  "sub",
  "sup",
  "table",
  "tbody",
  "td",
  "tfoot",
  "th",
  "thead",
  "tr",
  "u",
  "ul",
]);
const droppedTags = new Set([
  "script",
  "style",
  "iframe",
  "frame",
  "frameset",
  "object",
  "embed",
  "applet",
  "form",
  "input",
  "button",
  "select",
  "textarea",
  "svg",
  "math",
  "link",
  "meta",
  "base",
  "noscript",
  "template",
  "audio",
  "video",
  "source",
  "track",
  "canvas",
  "head",
  "title",
]);
const allowedAttributes: Record<string, readonly string[]> = {
  a: ["href", "title"],
  img: ["src", "alt", "title", "width", "height"],
  td: ["colspan", "rowspan"],
  th: ["colspan", "rowspan"],
};

/** An absolute http(s) address, or null for anything else (javascript:, data:, mailto:, garbage). */
export function safeWebUrl(value: string | null | undefined, base?: string | null): string | null {
  const text = value?.trim();
  if (!text) return null;
  try {
    const url = new URL(text, base ?? undefined);
    return url.protocol === "http:" || url.protocol === "https:" ? url.href : null;
  } catch {
    return null;
  }
}

export function sanitizeFeedHtml(html: string, baseUrl?: string | null): string {
  const parsed = new DOMParser().parseFromString(`<body>${html}</body>`, "text/html");
  const output = parsed.createElement("div");
  copyChildren(parsed.body, output, parsed, baseUrl ?? null);
  return output.innerHTML;
}

function copyChildren(from: Node, to: Node, doc: Document, base: string | null) {
  for (const child of Array.from(from.childNodes)) {
    if (child.nodeType === 3) {
      to.appendChild(doc.createTextNode(child.textContent ?? ""));
      continue;
    }
    if (child.nodeType !== 1) continue;
    const element = child as Element;
    const tag = element.tagName.toLowerCase();
    if (droppedTags.has(tag)) continue;
    if (!allowedTags.has(tag)) {
      copyChildren(element, to, doc, base); // unknown wrapper: keep its text
      continue;
    }
    if (tag === "img") {
      const src = safeWebUrl(element.getAttribute("src"), base);
      const width = Number(element.getAttribute("width"));
      const height = Number(element.getAttribute("height"));
      if (!src || (width > 0 && width <= 2) || (height > 0 && height <= 2)) continue;
    }
    const copy = doc.createElement(tag);
    for (const name of allowedAttributes[tag] ?? []) {
      const value = element.getAttribute(name);
      if (value === null) continue;
      if (name === "href" || name === "src") {
        const url = safeWebUrl(value, base);
        if (url) copy.setAttribute(name, url);
      } else {
        copy.setAttribute(name, value);
      }
    }
    if (tag === "a" && !copy.getAttribute("href")) {
      copyChildren(element, to, doc, base);
      continue;
    }
    if (tag === "img") {
      copy.setAttribute("loading", "lazy");
      copy.setAttribute("referrerpolicy", "no-referrer");
    }
    copyChildren(element, copy, doc, base);
    to.appendChild(copy);
  }
}

/** The article's text without markup, for a quick "is the lead picture already in the body" check. */
export function containsImage(html: string | null, url: string): boolean {
  return !!html && html.includes(url);
}
