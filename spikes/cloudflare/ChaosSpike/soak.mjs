const B = process.argv[2], p = process.argv[3], n = +process.argv[4];
let first = -1, ok = 0, bad = 0, seq = "";
for (let i = 1; i <= n; i++) { const r = await fetch(B + p); await r.arrayBuffer(); if (r.status === 200) ok++; else { bad++; if (first < 0) first = i; } if (i % 50 === 0) seq += ` [${i}: ok=${ok} bad=${bad}]`; }
console.log(p, "first failure at request", first, seq);
