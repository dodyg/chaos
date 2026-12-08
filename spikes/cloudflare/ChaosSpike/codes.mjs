const B = process.argv[2], p = process.argv[3], n = +process.argv[4]; const c = {}; const first = [];
for (let i = 1; i <= n; i++) { const r = await fetch(B + p); const t = await r.text(); c[r.status] = (c[r.status] || 0) + 1; if (r.status !== 200 && first.length < 3) first.push(i + ":" + r.status + " " + t.slice(0, 100).replace(/\s+/g, " ")); }
console.log(p, JSON.stringify(c), first.join(" | "));
