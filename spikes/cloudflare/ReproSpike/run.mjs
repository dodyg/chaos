const B = "https://chaos-spike-repro.dodyg.workers.dev";
const phase = async (label, path, n, conc = 1) => {
  const codes = {}; const ms = []; let slow = 0; let sample = "";
  let issued = 0;
  const worker = async () => { while (issued < n) { issued++; const s = performance.now(); try { const r = await fetch(B + path); const t = await r.text(); codes[r.status] = (codes[r.status] || 0) + 1; if (r.status !== 200 && !sample) sample = t.slice(0, 120).replace(/\s+/g, " "); } catch (e) { codes.ERR = (codes.ERR || 0) + 1; } const d = performance.now() - s; ms.push(d); if (d > 5000) slow++; } };
  await Promise.all(Array.from({ length: conc }, worker));
  ms.sort((a, b) => a - b);
  console.log(label.padEnd(26), JSON.stringify(codes), "p50", ms[Math.floor(ms.length / 2)].toFixed(0), "max", ms[ms.length - 1].toFixed(0), slow ? "slow>5s=" + slow : "", sample);
};
const exp = process.argv[2];
const E = {
  sync: async () => { await phase("sync x300", "/sync", 300); },
  rsa: async () => { await phase("rsa x40", "/rsa", 40); await phase("sync after rsa x30", "/sync", 30); },
  cpu: async () => { await phase("cpu/3000 x40", "/cpu/3000", 40); await phase("sync after cpu x30", "/sync", 30); },
  async: async () => { await phase("async x200", "/async", 200); await phase("delay x100", "/delay", 100); },
  conc: async () => { await phase("sync conc20 x400", "/sync", 400, 20); await phase("delay conc20 x200", "/delay", 200, 20); },
  throw: async () => { await phase("throw x20", "/throw", 20); await phase("sync after throw x30", "/sync", 30); },
  alloc: async () => { await phase("alloc50 x20", "/alloc/50", 20); await phase("alloc100 x10", "/alloc/100", 10); await phase("sync after alloc x30", "/sync", 30); },
  mix: async () => { await Promise.all([phase("delay100 conc6 x60", "/delay/100", 60, 6), phase("sync conc6 x200", "/sync", 200, 6)]); await phase("sync after x40", "/sync", 40); },
  rsaconc: async () => { await phase("rsa conc5 x30", "/rsa", 30, 5); await phase("sync after x30", "/sync", 30); },
};
await E[exp]();
