// S4 helper: a ReadableStream whose controller C# can write to later. Handles are small integers.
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
  return new Response(s.readable, { headers: { "content-type": contentType, "cache-control": "no-cache" } });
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

// S4.4: write raw bytes, and read an R2 range as bytes (so C# can decrypt a chunk and write it, never holding the whole object).
export function writeBytes(id, bytes) {
  const s = streams.get(id);
  if (!s || s.closed) return false;
  try { s.controller.enqueue(new Uint8Array(bytes)); return true; } catch { s.closed = true; return false; }
}
export async function r2Size(bucket, key) {
  const h = await bucket.head(key);
  return h ? h.size : -1;
}
export async function r2Range(bucket, key, offset, length) {
  const o = await bucket.get(key, { range: { offset, length } });
  if (!o) return new Uint8Array(0);
  return new Uint8Array(await o.arrayBuffer());
}

// S8.2: multipart through the raw binding. JSObject has no method calls, so each call is a helper.
export async function mpCreate(bucket, key) { const u = await bucket.createMultipartUpload(key); return u.uploadId; }
export async function mpPart(bucket, key, uploadId, n, bytes) {
  const u = bucket.resumeMultipartUpload(key, uploadId);
  const p = await u.uploadPart(n, new Uint8Array(bytes));
  return JSON.stringify(p);
}
export async function mpComplete(bucket, key, uploadId, partsJson) {
  const u = bucket.resumeMultipartUpload(key, uploadId);
  const o = await u.complete(JSON.parse(partsJson));
  return o.size;
}
export async function mpAbort(bucket, key, uploadId) { await bucket.resumeMultipartUpload(key, uploadId).abort(); }
