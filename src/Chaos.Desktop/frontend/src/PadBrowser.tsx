import React from "react";
import { padRpc, type PadItemResponse, type TagResponse } from "#neoastra";
import { ArrowLeft, Copy, Download, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { NativeSelect, NativeSelectOption } from "@/components/ui/native-select";
import { Banner, EmptyState, PageHeader } from "@/components/common";
import { padExcerpt } from "./ScratchPad";
import { saveMarkdownFile } from "./saveFile";
import {
  exportFileName,
  exportPadMarkdown,
  filterPad,
  monthKey,
  monthLabel,
  monthsOf,
  padType,
  padTypeLabel,
  padTypes,
  type PadFilter,
} from "./padView";

type Props = {
  api?: typeof padRpc;
  tags: TagResponse[];
  /** Bumped by the app after outside changes: the list reloads. */
  revision: number;
  /** The text of a note as it is in the editor right now, when that is newer than the stored one. */
  currentText?: (item: PadItemResponse) => string | undefined;
  onBack: () => void;
  onOpenNote: (item: PadItemResponse) => void;
  onError: (message: string | null) => void;
};

const noFilter: PadFilter = { month: "", types: [], tagId: "" };

/**
 * The pad's browse and export page: every note listed by month, narrowed by type and tag, and
 * saved as a Markdown file. It reads the pad only; notes are still written on the pad itself.
 */
export function PadBrowser({ api = padRpc, tags, revision, currentText, onBack, onOpenNote, onError }: Props) {
  const [archived, setArchived] = React.useState(false);
  const [items, setItems] = React.useState<PadItemResponse[]>([]);
  const [loaded, setLoaded] = React.useState(false);
  const [filter, setFilter] = React.useState<PadFilter>(noFilter);
  const [notice, setNotice] = React.useState<string | null>(null);

  React.useEffect(() => {
    let current = true;
    setLoaded(false);
    void api
      .list({ archived, tagId: null })
      .then((result) => {
        if (!current) return;
        if (!result.ok) throw new Error(result.error?.message ?? "Could not load the pad.");
        setItems([...result.items]);
        setLoaded(true);
      })
      .catch((e: unknown) => onError(e instanceof Error ? e.message : String(e)));
    return () => {
      current = false;
    };
  }, [archived, revision]);

  const shown = React.useMemo(() => filterPad(items, filter), [items, filter]);
  const months = React.useMemo(() => {
    const found = monthsOf(items);
    return filter.month && !found.includes(filter.month) ? [filter.month, ...found] : found;
  }, [items, filter.month]);
  const tagPath = (id: string) => tags.find((tag) => tag.id === id)?.path;
  const filtered = filter.month !== "" || filter.types.length > 0 || filter.tagId !== "";

  function markdownOfList() {
    return exportPadMarkdown({
      items: shown,
      textOf: (item) => currentText?.(item as PadItemResponse) ?? item.markdown,
      tagPath,
      filter,
      archived,
      exportedOn: new Date().toISOString().slice(0, 10),
    });
  }

  const count = `${shown.length} ${shown.length === 1 ? "entry" : "entries"}`;

  async function copyMarkdown() {
    try {
      await navigator.clipboard.writeText(markdownOfList());
      setNotice(`Copied ${count} as Markdown.`);
    } catch {
      onError("Could not copy to the clipboard. Use Export to Markdown to save a file instead.");
    }
  }

  async function exportMarkdown() {
    const outcome = await saveMarkdownFile(exportFileName(filter, archived), markdownOfList());
    if (outcome.kind === "saved") setNotice(`Saved ${count} to ${outcome.name}.`);
    else if (outcome.kind === "downloaded") setNotice(`Exported ${count} to ${outcome.name} in your downloads folder.`);
  }

  // Newest first, with a heading where the month changes.
  const groups: { key: string; rows: PadItemResponse[] }[] = [];
  for (const item of [...shown].sort((a, b) => b.createdAtUtc.localeCompare(a.createdAtUtc))) {
    const key = monthKey(item.createdAtUtc);
    const last = groups[groups.length - 1];
    if (last?.key === key) last.rows.push(item);
    else groups.push({ key, rows: [item] });
  }

  return (
    <section aria-labelledby="pad-browser-title" className="grid gap-5">
      <PageHeader
        eyebrow="Scratch pad"
        title="Browse and export"
        titleId="pad-browser-title"
        subtitle="List notes by month, narrow them by type and tag, and save the list as Markdown."
        actions={
          <Button type="button" variant="outline" onClick={onBack}>
            <ArrowLeft /> Back to the pad
          </Button>
        }
      />

      <div className="flex flex-wrap items-center gap-2" role="group" aria-label="Filters">
        <label className="sr-only" htmlFor="pad-browser-scope">
          Which notes
        </label>
        <NativeSelect
          id="pad-browser-scope"
          value={archived ? "archived" : "pad"}
          onChange={(e) => setArchived(e.target.value === "archived")}
        >
          <NativeSelectOption value="pad">Pad notes</NativeSelectOption>
          <NativeSelectOption value="archived">Archived notes</NativeSelectOption>
        </NativeSelect>
        <label className="sr-only" htmlFor="pad-browser-month">
          Month
        </label>
        <NativeSelect id="pad-browser-month" value={filter.month} onChange={(e) => setFilter({ ...filter, month: e.target.value })}>
          <NativeSelectOption value="">All months</NativeSelectOption>
          {months.map((month) => (
            <NativeSelectOption key={month} value={month}>
              {monthLabel(month)}
            </NativeSelectOption>
          ))}
        </NativeSelect>
        <div className="flex flex-wrap items-center gap-1" role="group" aria-label="Type">
          {padTypes.map((type) => {
            const on = filter.types.includes(type.value);
            return (
              <Button
                key={type.value}
                type="button"
                size="sm"
                variant={on ? "secondary" : "outline"}
                aria-pressed={on}
                onClick={() =>
                  setFilter({ ...filter, types: on ? filter.types.filter((value) => value !== type.value) : [...filter.types, type.value] })
                }
              >
                {type.label}
              </Button>
            );
          })}
        </div>
        <label className="sr-only" htmlFor="pad-browser-tag">
          Tag
        </label>
        <NativeSelect id="pad-browser-tag" value={filter.tagId} onChange={(e) => setFilter({ ...filter, tagId: e.target.value })}>
          <NativeSelectOption value="">All tags</NativeSelectOption>
          {tags.map((tag) => (
            <NativeSelectOption key={tag.id} value={tag.id}>
              #{tag.path}
            </NativeSelectOption>
          ))}
        </NativeSelect>
        {filtered && (
          <Button type="button" variant="ghost" size="sm" onClick={() => setFilter(noFilter)}>
            <X /> Clear filters
          </Button>
        )}
        <span className="ml-auto text-xs text-muted-foreground" role="status">
          {shown.length} {shown.length === 1 ? "entry" : "entries"}
        </span>
        <Button
          type="button"
          variant="outline"
          disabled={shown.length === 0}
          onClick={() => void copyMarkdown()}
          title="Copy the listed entries to the clipboard as Markdown"
        >
          <Copy /> Copy as Markdown
        </Button>
        <Button
          type="button"
          disabled={shown.length === 0}
          onClick={() => void exportMarkdown()}
          title="Choose where to save the listed entries as a Markdown file"
        >
          <Download /> Export to Markdown
        </Button>
      </div>

      {notice && (
        <Banner tone="warning" onDismiss={() => setNotice(null)}>
          {notice}
        </Banner>
      )}

      {loaded && shown.length === 0 && (
        <EmptyState title={filtered ? "No notes match these filters." : archived ? "No archived notes." : "The pad is empty."}>
          {filtered ? "Clear a filter to see more." : "Notes you write on the pad appear here."}
        </EmptyState>
      )}

      {groups.map((group) => (
        <section key={group.key} aria-label={monthLabel(group.key)} className="grid gap-2">
          <h3 className="text-sm font-semibold text-muted-foreground">{monthLabel(group.key)}</h3>
          <ul className="grid gap-1">
            {group.rows.map((item) => {
              const label = padExcerpt(currentText?.(item) ?? item.markdown, item.kind);
              return (
                <li key={item.id} className="flex flex-wrap items-center gap-x-3 gap-y-1 rounded-lg border bg-card px-3 py-2 text-sm">
                  <button
                    type="button"
                    className="min-w-0 flex-1 truncate text-left font-medium underline-offset-2 hover:underline focus-visible:underline"
                    title="Open this note on the pad"
                    onClick={() => onOpenNote(item)}
                  >
                    {label}
                  </button>
                  <span className="text-xs text-muted-foreground">{padTypeLabel(padType(item))}</span>
                  <span className="text-xs text-muted-foreground">{new Date(item.createdAtUtc).toLocaleDateString()}</span>
                  {item.tagIds.map((id) => (
                    <span key={id} className="rounded-full bg-muted px-2 py-0.5 text-xs">
                      #{tagPath(id) ?? id}
                    </span>
                  ))}
                </li>
              );
            })}
          </ul>
        </section>
      ))}
    </section>
  );
}
