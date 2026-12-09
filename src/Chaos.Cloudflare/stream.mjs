// A ReadableStream whose controller C# can write to later (spike S4). Handles are small integers.
const streams = new Map();
let next = 1;
const enc = new TextEncoder();

export function open() {
  const id = next++;
  const s = { controller: null, closed: false };
  s.readable = new ReadableStream({
    start(c) { s.controller = c; },
    cancel() { s.closed = true; },
  });
  streams.set(id, s);
  return id;
}
export function response(id, contentType) {
  const s = streams.get(id);
  return new Response(s.readable, { headers: { "content-type": contentType, "cache-control": "no-store" } });
}
export function write(id, text) {
  const s = streams.get(id);
  if (!s || s.closed) return false;
  try { s.controller.enqueue(enc.encode(text)); return true; } catch { s.closed = true; return false; }
}
export function isClosed(id) { const s = streams.get(id); return !s || s.closed; }
export function close(id) {
  const s = streams.get(id);
  if (s && !s.closed) { s.closed = true; try { s.controller.close(); } catch {} }
  streams.delete(id);
}
