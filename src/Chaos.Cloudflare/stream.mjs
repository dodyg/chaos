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

// CF12: blob storage on R2 through the raw binding (the typed API has no range, list or batch delete). A missing object reads as zero bytes.
export async function r2Put(bucket, key, bytes) { await bucket.put(key, new Uint8Array(bytes)); }
export async function r2Get(bucket, key) {
  const o = await bucket.get(key);
  return o ? new Uint8Array(await o.arrayBuffer()) : new Uint8Array(0);
}
export async function r2Keys(bucket, prefix) {
  const keys = [];
  let cursor;
  do {
    const page = await bucket.list({ prefix, cursor, limit: 1000 });
    for (const o of page.objects) keys.push(o.key);
    cursor = page.truncated ? page.cursor : undefined;
  } while (cursor);
  return JSON.stringify(keys);
}
export async function r2DeleteMany(bucket, keysJson) {
  const keys = JSON.parse(keysJson);
  for (let i = 0; i < keys.length; i += 1000) await bucket.delete(keys.slice(i, i + 1000));
}

// CF12: a download body of known length. A FixedLengthStream sets Content-Length, and writing to it waits for the client (backpressure),
// so a 100 MiB blob is never held in memory.
export function openFixed(length) {
  const id = next++;
  const f = new FixedLengthStream(length);
  streams.set(id, { writer: f.writable.getWriter(), readable: f.readable, closed: false });
  return id;
}
export function responseOf(id, status, headersJson) {
  const s = streams.get(id);
  return new Response(s.readable, { status, headers: JSON.parse(headersJson) });
}
export async function writeChunk(id, bytes) {
  const s = streams.get(id);
  if (!s || s.closed) return false;
  try { await s.writer.write(new Uint8Array(bytes)); return true; } catch { s.closed = true; return false; }
}
export async function finish(id) {
  const s = streams.get(id);
  streams.delete(id);
  if (s && !s.closed) { s.closed = true; try { await s.writer.close(); } catch {} }
}
// A chunk failed its check: the response ends short of its Content-Length, so the client sees a failed transfer, never a complete one.
export async function fail(id) {
  const s = streams.get(id);
  streams.delete(id);
  if (s) { s.closed = true; try { await s.writer.abort(new Error("The stored bytes failed their check.")); } catch {} }
}
