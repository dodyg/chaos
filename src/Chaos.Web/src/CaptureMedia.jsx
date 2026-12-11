import React, { useEffect, useRef, useState } from "react";
import { Camera, Mic, RotateCcw, Square } from "lucide-react";
import { Button } from "@/components/ui/button";
import {
  classifyMicError,
  extensionFor,
  formatElapsed,
  maxVoiceMs,
  micMessage,
  pickMimeType,
  recorderSupported,
} from "../../Chaos.Desktop/frontend/src/voice";

/** The server takes up to 10 MB per upload; a recording stops well before that (about ten minutes on the largest encodings). */
export const maxUploadBytes = 10 * 1024 * 1024;
const recordingCapMs = Math.min(maxVoiceMs, 10 * 60 * 1000);
const photoTypes = ["image/png", "image/jpeg", "image/gif", "image/webp"];

/** Makes an object URL for a blob for as long as it is shown, then frees it. */
function useObjectUrl(blob) {
  const [url, setUrl] = useState(null);
  useEffect(() => {
    let made = null;
    try {
      made = blob && typeof URL.createObjectURL === "function" ? URL.createObjectURL(blob) : null;
    } catch {
      made = null; // a preview is a nicety; saving does not need it
    }
    setUrl(made);
    return () => made && URL.revokeObjectURL(made);
  }, [blob]);
  return url;
}

/**
 * Records with the device microphone (MediaRecorder). Calls onChange with { blob, name, startedAt } when a recording is ready,
 * and with null while recording or after "Record again".
 */
export function VoicePanel({ onChange, onError }) {
  const [state, setState] = useState("idle");
  const [elapsed, setElapsed] = useState(0);
  const [clip, setClip] = useState(null);
  const recorder = useRef(null);
  const stream = useRef(null);
  const timer = useRef(null);
  const url = useObjectUrl(clip?.blob);
  const supported =
    typeof navigator !== "undefined" &&
    recorderSupported({ mediaDevices: navigator.mediaDevices, MediaRecorder: globalThis.MediaRecorder });

  useEffect(
    () => () => {
      clearInterval(timer.current);
      if (recorder.current?.state === "recording") recorder.current.onstop = null;
      if (recorder.current?.state === "recording") recorder.current.stop();
      stream.current?.getTracks().forEach((track) => track.stop());
    },
    [],
  );

  function finish(value) {
    setClip(value);
    onChange(value);
  }

  async function start() {
    onError(null);
    onChange(null);
    setClip(null);
    setState("starting");
    try {
      stream.current = await navigator.mediaDevices.getUserMedia({ audio: true });
    } catch (error) {
      setState("idle");
      return onError(micMessage(classifyMicError(error)));
    }
    const mime = pickMimeType((type) => MediaRecorder.isTypeSupported(type));
    const chunks = [];
    const startedAt = new Date();
    try {
      recorder.current = mime ? new MediaRecorder(stream.current, { mimeType: mime }) : new MediaRecorder(stream.current);
    } catch (error) {
      stream.current.getTracks().forEach((track) => track.stop());
      setState("idle");
      return onError(micMessage(classifyMicError(error)));
    }
    recorder.current.ondataavailable = (event) => event.data.size > 0 && chunks.push(event.data);
    recorder.current.onstop = () => {
      clearInterval(timer.current);
      stream.current?.getTracks().forEach((track) => track.stop());
      const type = recorder.current?.mimeType || mime || "audio/webm";
      const blob = new Blob(chunks, { type });
      setState("idle");
      if (blob.size === 0) return onError("Nothing was recorded. Check that the microphone is on and try again.");
      if (blob.size > maxUploadBytes) return onError("That recording is too long to save here. Record a shorter one.");
      finish({ blob, name: `voice-note.${extensionFor(type)}`, startedAt });
    };
    recorder.current.start();
    setElapsed(0);
    setState("recording");
    timer.current = setInterval(() => {
      const ms = Date.now() - startedAt.getTime();
      setElapsed(ms);
      if (ms >= recordingCapMs) recorder.current?.stop();
    }, 250);
  }

  if (!supported)
    return (
      <p className="notice" role="status">
        {micMessage("unsupported")}
      </p>
    );

  return (
    <div className="voice-panel">
      {state === "recording" ? (
        <>
          <p className="voice-time" role="timer" aria-label="Recording time">
            {formatElapsed(elapsed)}
          </p>
          <Button type="button" className="mobile-action" onClick={() => recorder.current?.stop()}>
            <Square size={18} />
            Stop recording
          </Button>
        </>
      ) : clip ? (
        <>
          {url && <audio controls src={url} aria-label="Your recording" />}
          <Button type="button" variant="outline" className="mobile-action" onClick={start}>
            <RotateCcw size={18} />
            Record again
          </Button>
        </>
      ) : (
        <Button type="button" variant="outline" className="mobile-action" disabled={state === "starting"} onClick={start}>
          <Mic size={18} />
          {state === "starting" ? "Starting…" : "Start recording"}
        </Button>
      )}
    </div>
  );
}

/**
 * Shrinks a photo before it is sent: at most 2048 pixels on the long side, as a JPEG, with the camera's rotation applied. Animated
 * GIFs and anything the browser cannot draw are sent as they are, if they are a supported type and small enough.
 */
export async function preparePhoto(file) {
  const original = { blob: file, name: file.name || "photo", width: null, height: null };
  const sendable = photoTypes.includes(file.type) && file.size <= maxUploadBytes;
  if (file.type === "image/gif" || typeof createImageBitmap !== "function" || typeof document === "undefined") {
    if (!sendable) throw new Error("Choose a JPEG, PNG, GIF or WebP photo of up to 10 MB.");
    return original;
  }
  try {
    const bitmap = await createImageBitmap(file, { imageOrientation: "from-image" });
    const scale = Math.min(1, 2048 / Math.max(bitmap.width, bitmap.height));
    const canvas = document.createElement("canvas");
    canvas.width = Math.max(1, Math.round(bitmap.width * scale));
    canvas.height = Math.max(1, Math.round(bitmap.height * scale));
    canvas.getContext("2d").drawImage(bitmap, 0, 0, canvas.width, canvas.height);
    bitmap.close?.();
    const blob = await new Promise((resolve) => canvas.toBlob(resolve, "image/jpeg", 0.85));
    if (!blob || blob.size > maxUploadBytes) throw new Error("too big");
    return { blob, name: `${(file.name || "photo").replace(/\.[^.]*$/, "") || "photo"}.jpg`, width: canvas.width, height: canvas.height };
  } catch {
    if (!sendable) throw new Error("This photo could not be read. Choose a JPEG, PNG or WebP photo of up to 10 MB.");
    return original;
  }
}

/** Picks a photo (the phone offers its camera or library) and previews it. Calls onChange with { blob, name, width, height } or null. */
export function PhotoPanel({ onChange, onError }) {
  const [photo, setPhoto] = useState(null);
  const [reading, setReading] = useState(false);
  const input = useRef(null);
  const url = useObjectUrl(photo?.blob);

  async function pick(event) {
    const file = event.target.files?.[0];
    event.target.value = "";
    if (!file) return;
    onError(null);
    setReading(true);
    try {
      const ready = await preparePhoto(file);
      setPhoto(ready);
      onChange(ready);
    } catch (error) {
      setPhoto(null);
      onChange(null);
      onError(error.message);
    } finally {
      setReading(false);
    }
  }

  return (
    <div className="photo-panel">
      {url && <img src={url} alt="Selected photo" />}
      <input ref={input} type="file" accept="image/*" hidden aria-label="Photo file" onChange={pick} />
      <Button type="button" variant="outline" className="mobile-action" disabled={reading} onClick={() => input.current?.click()}>
        <Camera size={18} />
        {reading ? "Preparing…" : photo ? "Choose another photo" : "Take or choose a photo"}
      </Button>
    </div>
  );
}
