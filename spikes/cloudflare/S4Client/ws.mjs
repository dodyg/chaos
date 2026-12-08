// Usage: node ws.mjs <wsUrl> <label> <maxSeconds>: prints messages with elapsed ms.
const [url, label, max = "12"] = process.argv.slice(2);
const t0 = Date.now();
const ws = new WebSocket(url);
ws.onopen = () => { console.log(`${label} open +${Date.now() - t0}ms`); ws.send("hello"); };
ws.onmessage = (e) => console.log(`${label} +${Date.now() - t0}ms ${JSON.stringify(e.data)}`);
ws.onerror = (e) => console.log(`${label} error ${e.message ?? ""}`);
ws.onclose = (e) => console.log(`${label} close ${e.code}`);
setTimeout(() => { ws.close(); setTimeout(() => process.exit(0), 300); }, Number(max) * 1000);
