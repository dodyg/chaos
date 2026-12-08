const B = process.argv[2], p = process.argv[3], n = +process.argv[4];
const codes = {}; const ms = [];
for (let i = 0; i < n; i++) { const s = performance.now(); const r = await fetch(B + p); await r.arrayBuffer(); ms.push(performance.now() - s); codes[r.status] = (codes[r.status] || 0) + 1; }
ms.sort((a, b) => a - b);
console.log(p, JSON.stringify(codes), "p50", ms[Math.floor(n / 2)].toFixed(0), "p95", ms[Math.floor(n * 0.95)].toFixed(0), "max", ms[n - 1].toFixed(0));
