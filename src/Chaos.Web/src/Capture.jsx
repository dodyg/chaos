import React, { useEffect, useRef, useState } from "react";
import { BookOpen, Camera, ChevronLeft, Globe, ListTodo, Mic, Plus, StickyNote, X } from "lucide-react";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { NativeSelect, NativeSelectOption } from "@/components/ui/native-select";
import { useSubmissionId } from "./PlanningViews.jsx";
import { spaceOf } from "./TaskViews.jsx";
import { MarkdownField } from "./MarkdownField.jsx";
import { PhotoPanel, VoicePanel } from "./CaptureMedia.jsx";
import { voiceTitle } from "../../Chaos.Desktop/frontend/src/voice";

const kinds = {
  task: { label: "Task", heading: "New task", Icon: ListTodo },
  pad: { label: "Pad note", heading: "Personal pad", Icon: StickyNote },
  daily: { label: "Daily page", heading: "Daily page entry", Icon: BookOpen },
  voice: { label: "Pad voice", heading: "Pad voice note", Icon: Mic },
  site: { label: "Pad site", heading: "Pad site", Icon: Globe },
  photo: { label: "Pad photo", heading: "Pad photo", Icon: Camera },
};

/** Accepts "example.com/x" too; only http and https addresses are saved. Returns null for anything else. */
export function siteAddress(text) {
  const trimmed = (text ?? "").trim();
  if (!trimmed || /\s/.test(trimmed)) return null;
  try {
    const url = new URL(trimmed.includes("://") ? trimmed : `https://${trimmed}`);
    return ["http:", "https:"].includes(url.protocol) && url.hostname ? url.href : null;
  } catch {
    return null;
  }
}

export function Capture({ lists, spaces, listId, hasWritableList, disabled, onCancel, onSubmit }) {
  const dialog = useRef(null);
  const [idFor] = useSubmissionId();
  // null shows the chooser; picking a kind opens its form.
  const [kind, setKind] = useState(null);
  const [markdown, setMarkdown] = useState("");
  const [error, setError] = useState(null);
  const [title, setTitle] = useState("");
  const [list, setList] = useState(lists.find((item) => item.id === listId)?.id ?? lists.find((item) => item.isInbox)?.id ?? "");
  const [planned, setPlanned] = useState("");
  const [site, setSite] = useState("");
  // A recording or photo, once ready: { blob, name, ... }.
  const [media, setMedia] = useState(null);
  useEffect(() => {
    dialog.current.showModal();
  }, []);

  async function submit(event) {
    event.preventDefault();
    const cleaned = title.trim();
    if (disabled) return;
    if (kind === "task" && (!cleaned || Array.from(cleaned).length > 500)) {
      setError("Enter a task title of up to 500 characters.");
      return;
    }
    if (kind === "site" && !siteAddress(site)) {
      setError("Enter a web address that starts with http:// or https://.");
      return;
    }
    setError(null);
    if (kind === "voice" || kind === "photo") {
      if (!media) return;
      const { blob, name, width, height, startedAt } = media;
      const title = kind === "voice" ? voiceTitle(startedAt) : "";
      const requestId = idFor([kind, name, blob.size, blob.type, title]);
      const saved = await onSubmit(kind, { blob, name, title, width, height, requestId });
      if (!saved) setError("Could not confirm the save. Try again when connected.");
      return;
    }
    const input =
      kind === "site"
        ? { markdown: `${siteAddress(site)}\n` }
        : kind === "task"
          ? { title: cleaned, listId: list || null, plannedDate: planned || null }
          : { markdown };
    const saved = await onSubmit(kind, { ...input, requestId: idFor([kind, input]) });
    if (!saved) setError("Could not confirm the save. Try again when connected.");
  }

  return (
    <dialog ref={dialog} className="composer" aria-labelledby="capture-heading" onCancel={onCancel}>
      <form onSubmit={submit}>
        <div className="composer-heading">
          {kind && (
            <Button
              type="button"
              variant="ghost"
              size="icon"
              className="icon-button"
              aria-label="Back to capture choices"
              onClick={() => {
                setKind(null);
                setError(null);
                setMedia(null);
              }}
            >
              <ChevronLeft />
            </Button>
          )}
          <h2 id="capture-heading">{kind ? kinds[kind].heading : "Capture"}</h2>
          <Button type="button" variant="ghost" size="icon" className="icon-button" aria-label="Close" onClick={onCancel}>
            <X />
          </Button>
        </div>
        {!kind ? (
          <div className="capture-choices">
            {Object.entries(kinds).map(([key, { label, Icon }]) => (
              <button key={key} type="button" disabled={key === "task" && !hasWritableList} onClick={() => setKind(key)}>
                <Icon size={30} />
                {label}
              </button>
            ))}
          </div>
        ) : kind === "task" ? (
          <>
            <Label htmlFor="title">Title</Label>
            <Input
              id="title"
              autoFocus
              required
              value={title}
              onChange={(event) => setTitle(event.target.value)}
              placeholder="What needs doing?"
            />
            <div className="form-fields">
              <div>
                <Label htmlFor="list">List</Label>
                <NativeSelect id="list" value={list} onChange={(event) => setList(event.target.value)}>
                  <NativeSelectOption value="" disabled>
                    Choose a list
                  </NativeSelectOption>
                  {lists.map((item) => {
                    // A list in a shared space is named with its space, so two lists called "Planning" stay apart.
                    const space = spaceOf(spaces, item.spaceId);
                    return (
                      <NativeSelectOption key={item.id} value={item.id}>
                        {space?.isShared ? `${space.name} · ${item.name}` : item.name}
                      </NativeSelectOption>
                    );
                  })}
                </NativeSelect>
              </div>
              <div>
                <Label htmlFor="planned">Planned date</Label>
                <Input
                  id="planned"
                  type="date"
                  min="0001-01-01"
                  max="9999-12-31"
                  value={planned}
                  onChange={(event) => setPlanned(event.target.value)}
                />
              </div>
            </div>
          </>
        ) : kind === "voice" ? (
          <VoicePanel onChange={setMedia} onError={setError} />
        ) : kind === "photo" ? (
          <PhotoPanel onChange={setMedia} onError={setError} />
        ) : kind === "site" ? (
          <>
            <Label htmlFor="site-address">Web address</Label>
            <Input
              id="site-address"
              autoFocus
              type="url"
              inputMode="url"
              autoCapitalize="none"
              autoCorrect="off"
              value={site}
              onChange={(event) => setSite(event.target.value)}
              placeholder="https://example.com/article"
            />
            <p className="reading-meta">
              Saved as a pad note with the address. The summary the desktop writes is not made for sites added here.
            </p>
          </>
        ) : (
          <div className="task-conversation">
            <Label htmlFor="capture-text">{kind === "pad" ? "Note" : "Daily page entry"}</Label>
            <MarkdownField
              id="capture-text"
              label={kind === "pad" ? "Note" : "Daily page entry"}
              rows={9}
              value={markdown}
              onChange={setMarkdown}
              required
            />
          </div>
        )}
        {kind && error && (
          <p className="form-error" role="alert">
            {error}
          </p>
        )}
        {kind && (
          <Button
            className="mobile-action"
            disabled={
              disabled ||
              (kind === "task"
                ? !title.trim() || !list
                : kind === "voice" || kind === "photo"
                  ? !media
                  : kind === "site"
                    ? !site.trim()
                    : !markdown.trim())
            }
          >
            <Plus size={20} />
            {{ task: "Add task", pad: "Save note", voice: "Save voice note", site: "Save site", photo: "Save photo" }[kind] ??
              "Append entry"}
          </Button>
        )}
      </form>
    </dialog>
  );
}
