// Usage: node sse.mjs <url> [label] [maxSeconds]. Prints each chunk with elapsed ms since the request started.
const [url, label = "client", max = "20"] = process.argv.slice(2);
const t0 = Date.now();
const ac = new AbortController();
setTimeout(() => ac.abort(), Number(max) * 1000);
try {
  const res = await fetch(url, { signal: ac.signal });
  console.log(`${label} status=${res.status} type=${res.headers.get("content-type")} headers_at=${Date.now() - t0}ms`);
  const dec = new TextDecoder();
  for await (const chunk of res.body) {
    console.log(`${label} +${Date.now() - t0}ms ${JSON.stringify(dec.decode(chunk))}`);
  }
  console.log(`${label} closed_at=${Date.now() - t0}ms`);
} catch (e) { console.log(`${label} ended at ${Date.now() - t0}ms: ${e.name}`); }
