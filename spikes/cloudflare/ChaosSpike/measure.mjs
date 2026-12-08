const B = process.argv[2];
const q = (a, p) => a.slice().sort((x, y) => x - y)[Math.floor(a.length * p)];
for (const p of ["/s1/quickadd", "/s1/merge", "/s3/crypto", "/s3/blob", "/hello/x"]) {
  const ms = []; const codes = {}; let sample = "";
  for (let i = 0; i < 100; i++) {
    const s = performance.now(); const r = await fetch(B + p); const b = await r.text(); ms.push(performance.now() - s);
    codes[r.status] = (codes[r.status] || 0) + 1; if (r.status !== 200 && !sample) sample = r.status + " " + b.slice(0, 300).replace(/\s+/g, " ");
  }
  console.log(p, JSON.stringify(codes), "p50", q(ms, 0.5).toFixed(0), "p95", q(ms, 0.95).toFixed(0), "max", Math.max(...ms).toFixed(0), sample);
}
