// S4 experiment only: registers stream.mjs as the "chaos.stream" host module in SharpFlare's generated shim.
// SharpFlare 0.1.0's shim only registers "sharpflare.host", and does not copy NetWasmJavaScriptModule files.
import { copyFileSync, readFileSync, writeFileSync } from "node:fs";
const dir = "build/worker/";
copyFileSync("stream.mjs", dir + "stream.mjs");
let s = readFileSync(dir + "shim.mjs", "utf8");
if (!s.includes("chaos.stream")) {
  s = s.replace('import { createSharpFlareHost } from "./sharpflare-host.mjs";',
    'import { createSharpFlareHost } from "./sharpflare-host.mjs";\nimport * as chaosStream from "./stream.mjs";');
  const before = s;
  s = s.replace(/const consumerModules = usesSharpFlareHost\s*\?\s*Object\.freeze\(\{ "sharpflare\.host": createSharpFlareHost\(\) \}\)\s*:\s*Object\.freeze\(\{\}\);/,
    'const consumerModules = Object.freeze({ ...(usesSharpFlareHost ? { "sharpflare.host": createSharpFlareHost() } : {}), "chaos.stream": chaosStream });');
  if (s === before) throw new Error("patch-shim: consumerModules pattern not found");
  writeFileSync(dir + "shim.mjs", s);
}
console.log("patched shim.mjs");
