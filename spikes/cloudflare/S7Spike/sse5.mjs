const B = process.argv[2]; const minutes = +process.argv[3];
const t0 = Date.now(); let events = 0, bytes = 0, ended = "still open";
const ac = new AbortController();
let r; for (let k = 0; k < 10; k++) { r = await fetch(B + "/s7/hub/long/events", { signal: ac.signal }); if (r.status === 200) break; console.log("retry after", r.status); }
console.log("connected", r.status);
(async () => { try { const rd = r.body.getReader(); for (;;) { const { value, done } = await rd.read(); if (done) { ended = "closed by server after " + Math.round((Date.now() - t0) / 1000) + " s"; break; } bytes += value.length; events += new TextDecoder().decode(value).split("data:").length - 1; } } catch (e) { ended = "error " + e.message; } })();
let n = 0;
while (Date.now() - t0 < minutes * 60000 && ended === "still open") {
  await new Promise((s) => setTimeout(s, 30000)); n++;
  const e = await fetch(B + "/s7/hub/long/emit/m" + n); console.log(Math.round((Date.now() - t0) / 1000) + "s emit ->", await e.text(), "events so far", events);
}
console.log("RESULT", ended, "events", events, "sent", n, "elapsed s", Math.round((Date.now() - t0) / 1000));
ac.abort(); process.exit(0);
