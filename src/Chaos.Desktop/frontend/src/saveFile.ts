/**
 * Saving a text file where the person chooses. The WebView's Save dialog (the File System Access
 * API) lets them pick the folder and file name, and remembers the folder for next time; where it
 * is missing the text is downloaded under the suggested name instead.
 */

type SaveHandle = { name: string; createWritable: () => Promise<{ write: (data: Blob) => Promise<void>; close: () => Promise<void> }> };
type SavePicker = (options: {
  suggestedName: string;
  id?: string;
  startIn?: string;
  types?: { description: string; accept: Record<string, string[]> }[];
}) => Promise<SaveHandle>;

export type SaveOutcome = { kind: "saved"; name: string } | { kind: "downloaded"; name: string } | { kind: "cancelled" };

export async function saveMarkdownFile(
  suggestedName: string,
  text: string,
  env: { showSaveFilePicker?: SavePicker } = window as unknown as { showSaveFilePicker?: SavePicker },
): Promise<SaveOutcome> {
  const blob = new Blob([text], { type: "text/markdown" });
  const picker = env.showSaveFilePicker;
  if (typeof picker === "function") {
    try {
      const handle = await picker.call(env, {
        suggestedName,
        id: "pad-export",
        startIn: "documents",
        types: [{ description: "Markdown", accept: { "text/markdown": [".md"] } }],
      });
      const writable = await handle.createWritable();
      await writable.write(blob);
      await writable.close();
      return { kind: "saved", name: handle.name };
    } catch (error) {
      if (error instanceof Error && error.name === "AbortError") return { kind: "cancelled" };
      // Any other failure (a blocked picker, a folder that cannot be written): fall through to the download.
    }
  }
  const url = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = url;
  link.download = suggestedName;
  link.click();
  URL.revokeObjectURL(url);
  return { kind: "downloaded", name: suggestedName };
}
