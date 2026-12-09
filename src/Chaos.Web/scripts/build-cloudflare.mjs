// Builds the PWA for the Cloudflare Worker's static assets (CLOUDFLARE.md, CF1).
// The output folder is set before Vite loads its config, so vite.config.js reads CHAOS_WEB_OUT_DIR.
import { fileURLToPath } from "node:url";
import { build } from "vite";

process.env.CHAOS_WEB_OUT_DIR = fileURLToPath(new URL("../../Chaos.Cloudflare/public/app", import.meta.url));
await build({ root: fileURLToPath(new URL("..", import.meta.url)) });
