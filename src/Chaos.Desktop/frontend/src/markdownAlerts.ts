import type { RootContent } from "mdast";

export const markdownAlerts = {
  note: { title: "Note", color: "text-blue-700 dark:text-blue-400" },
  tip: { title: "Tip", color: "text-green-700 dark:text-green-400" },
  important: { title: "Important", color: "text-purple-700 dark:text-purple-400" },
  warning: { title: "Warning", color: "text-amber-700 dark:text-amber-400" },
  caution: { title: "Caution", color: "text-red-700 dark:text-red-400" },
};
export type MarkdownAlertType = keyof typeof markdownAlerts;
const alertMarker = /^\[!(note|tip|important|warning|caution)\][\t ]*(?:\r\n?|\n|$)/i;

export function splitMarkdownAlert(node: RootContent, source: string) {
  if (node.type !== "blockquote") return null;
  const [firstBlock, ...blocks] = node.children;
  if (firstBlock?.type !== "paragraph") return null;
  const [firstInline, ...inlines] = firstBlock.children;
  const offset = firstInline?.position?.start.offset;
  if (firstInline?.type !== "text" || offset === undefined) return null;

  // Match the source line so escaped markers and markers followed by inline formatting stay ordinary quotes.
  const match = alertMarker.exec(source.slice(offset));
  if (!match) return null;
  const type = match[1].toLowerCase() as MarkdownAlertType;
  const remainingText = firstInline.value.replace(alertMarker, "");
  if (inlines[0]?.type === "break" && !remainingText) inlines.shift();
  if (remainingText) inlines.unshift({ ...firstInline, value: remainingText });
  if (inlines.length) blocks.unshift({ ...firstBlock, children: inlines });
  return { type, blocks };
}
