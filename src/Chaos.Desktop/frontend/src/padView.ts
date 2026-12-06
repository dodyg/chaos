/**
 * Pure helpers for the pad's month and type views and its Markdown export, kept apart from
 * the component so they are tested without a DOM.
 */

export type PadType = "note" | "drawing" | "site" | "photo" | "voice";

export const padTypes: readonly { value: PadType; label: string }[] = [
  { value: "note", label: "Notes" },
  { value: "site", label: "Sites" },
  { value: "photo", label: "Photos" },
  { value: "voice", label: "Voice notes" },
  { value: "drawing", label: "Drawings" },
];

export function padTypeLabel(type: PadType): string {
  return padTypes.find((entry) => entry.value === type)?.label.replace(/s$/, "") ?? "Note";
}

/** The fields of a pad item the views read. */
export type PadViewItem = {
  id: string;
  markdown: string;
  kind: string;
  createdAtUtc: string;
  tagIds: readonly string[];
};

const urlLine = /^<?https?:\/\/\S+>?$/i;

/**
 * What kind of entry a pad item is. Drawings are stored as such; the other kinds are plain
 * Markdown, recognised by the shape Chaos gives them: a site note is an address on its own
 * line at the top (after an optional title), a photo note starts with an image, a voice note
 * with the microphone title.
 */
export function padType(item: Pick<PadViewItem, "markdown" | "kind">): PadType {
  if (item.kind === "drawing") return "drawing";
  const lines = item.markdown
    .split("\n")
    .map((line) => line.trim())
    .filter(Boolean);
  const first = lines[0] ?? "";
  if (first.startsWith("🎙")) return "voice";
  if (/^!\[[^\]]*\]\(chaos:attachment\//.test(first)) return "photo";
  if (urlLine.test(first) || (first.startsWith("#") && urlLine.test(lines[1] ?? ""))) return "site";
  return "note";
}

function parse(createdAtUtc: string): Date | null {
  const date = new Date(createdAtUtc);
  return Number.isNaN(date.getTime()) ? null : date;
}

/** "2026-11" in local time, or "" when the item has no usable date. */
export function monthKey(createdAtUtc: string): string {
  const date = parse(createdAtUtc);
  if (!date) return "";
  return `${date.getFullYear()}-${String(date.getMonth() + 1).padStart(2, "0")}`;
}

export function monthLabel(key: string): string {
  const [year, month] = key.split("-").map(Number);
  if (!year || !month) return "No date";
  return new Date(year, month - 1, 1).toLocaleDateString(undefined, { month: "long", year: "numeric" });
}

/** The months that hold items, newest first. */
export function monthsOf(items: readonly Pick<PadViewItem, "createdAtUtc">[]): string[] {
  return [...new Set(items.map((item) => monthKey(item.createdAtUtc)).filter(Boolean))].sort().reverse();
}

export type PadFilter = { month: string; types: readonly PadType[]; tagId: string };

export function filterPad<T extends PadViewItem>(items: readonly T[], filter: PadFilter): T[] {
  return items.filter(
    (item) =>
      (!filter.month || monthKey(item.createdAtUtc) === filter.month) &&
      (filter.types.length === 0 || filter.types.includes(padType(item))) &&
      (!filter.tagId || item.tagIds.includes(filter.tagId)),
  );
}

function dateOf(createdAtUtc: string): string {
  const date = parse(createdAtUtc);
  if (!date) return "";
  return `${monthKey(createdAtUtc)}-${String(date.getDate()).padStart(2, "0")}`;
}

export type PadExportOptions = {
  items: readonly PadViewItem[];
  /** The entry's current text, which may be newer than the loaded one. */
  textOf?: (item: PadViewItem) => string;
  tagPath: (tagId: string) => string | undefined;
  filter: PadFilter;
  archived: boolean;
  exportedOn: string;
};

/** A one-line description of the filters the export was made with. */
export function describeFilter(filter: PadFilter, archived: boolean, tagPath: (tagId: string) => string | undefined): string {
  const parts = [archived ? "archived notes" : "pad notes"];
  if (filter.month) parts.push(monthLabel(filter.month));
  if (filter.types.length > 0)
    parts.push(filter.types.map((type) => padTypes.find((entry) => entry.value === type)?.label.toLowerCase() ?? type).join(" and "));
  if (filter.tagId) parts.push(`#${tagPath(filter.tagId) ?? filter.tagId}`);
  return parts.join(", ");
}

/**
 * The listed entries as one Markdown document, newest month first and oldest entry first inside
 * a month. Each entry is its own text under a rule with a line of facts; a note's own headings
 * are left alone. Drawings and attachments cannot travel in text, so they say so.
 */
export function exportPadMarkdown({ items, textOf, tagPath, filter, archived, exportedOn }: PadExportOptions): string {
  const out: string[] = [
    "# Personal pad",
    "",
    `${describeFilter(filter, archived, tagPath)}. ${items.length} ${items.length === 1 ? "entry" : "entries"}, exported ${exportedOn}.`,
    "",
  ];
  const sorted = [...items].sort((a, b) => a.createdAtUtc.localeCompare(b.createdAtUtc));
  const byMonth = new Map<string, PadViewItem[]>();
  for (const item of sorted) {
    const key = monthKey(item.createdAtUtc);
    byMonth.set(key, [...(byMonth.get(key) ?? []), item]);
  }
  for (const key of [...byMonth.keys()].sort().reverse()) {
    out.push(`## ${monthLabel(key)}`, "");
    for (const item of byMonth.get(key) ?? []) {
      const text = textOf ? textOf(item) : item.markdown;
      const type = padType(item);
      const tags = item.tagIds.map((id) => `#${tagPath(id) ?? id}`);
      out.push("---", "");
      out.push(`*${[dateOf(item.createdAtUtc), padTypeLabel(type), ...tags].filter(Boolean).join(" · ")}*`, "");
      out.push(type === "drawing" ? "_Drawing. Drawings are not included in the export._" : text.trim() || "_Empty note._", "");
    }
  }
  return `${out.join("\n").trimEnd()}\n`;
}

/** A file name for the export, such as pad-2026-11.md or pad-notes.md. */
export function exportFileName(filter: PadFilter, archived: boolean): string {
  return `${["pad", archived ? "archived" : "", filter.month, ...filter.types].filter(Boolean).join("-")}.md`;
}
