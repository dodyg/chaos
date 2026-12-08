# Cloudflare spikes

Results of phase S of [CLOUDFLARE.md](../CLOUDFLARE.md). One section per spike.

## S0 Branch, tooling, hello Worker — PASS (2026-12-08)

- SharpFlare / NetWasm / wrangler / .NET SDK versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1
  (run through `npx --yes wrangler`; not installed globally), .NET SDK 11.0.100, Node v26.8.2, templates
  `SharpFlare.Templates` 0.1.0.
- What was built (paths): `spikes/cloudflare/` (`Directory.Build.props`, `Directory.Packages.props`, `global.json`,
  `.gitignore`) and `spikes/cloudflare/ChaosSpike/` (template `sharpflare-http`).
- Commands run (exact):
  - `git switch -c cloudflare origin/main`, then `git cherry-pick fae8ff2` (plan was not on `main`)
  - `dotnet new install SharpFlare.Templates --prerelease`
  - `dotnet new sharpflare-http -n ChaosSpike`
  - `dotnet build -c Release` (in `ChaosSpike/`)
  - `npx --yes wrangler dev --port 8787`, then `curl.exe -s http://localhost:8787/` and `.../hello/chaos`
  - `npx --yes wrangler deploy --dry-run --outdir dist`
  - `npx --yes wrangler dev --env fast --port 8788`
- Observations:
  - **Plan deviations found.**
    1. `SharpFlare.Sdk` `0.1.0-preview.1` (the version in CLOUDFLARE.md and in the template output) does not exist on
       nuget.org. Error: `Unable to find package SharpFlare.Sdk with version (= 0.1.0-preview.1) ... Nearest version: 0.1.0`.
       Only `0.1.0` exists.
    2. The SDK does not choose a `NetWasm.Sdk` version. Without one the build fails with
       `Could not resolve SDK "NetWasm.Sdk" ... no version specified in the project or global.json`. SharpFlare's own repo
       pins `NetWasm.Sdk` `0.16.0` in `global.json` `msbuild-sdks`. `spikes/cloudflare/global.json` does the same, and
       repeats the root `sdk` block (11.0.100, `rollForward: disable`) because a nested `global.json` replaces the root one.
       The project file then says `<Project Sdk="SharpFlare.Sdk">` with no version. NetWasm 0.16.1 also exists.
    3. Wrangler is **not** installed globally (`wrangler` not found; only `@google/gemini-cli` in global npm). `npx` works
       and `wrangler whoami` shows a logged-in account with API permissions.
  - Release build, cold: 67.5 s, wasm 484.4 KB (496,031 bytes), 0 warnings, on .NET 11.0.100.
  - `curl /` returned `{"Message":"Hello from SharpFlare!","Method":"GET","Path":"/","Environment":"development"}`;
    `curl /hello/chaos` returned `Hello, chaos!`.
  - `wrangler deploy --dry-run`: `Total Upload: 641.33 KiB / gzip: 200.98 KiB`. `dist/`: wasm 496,031, `shim.js` 160,689,
    `shim.js.map` 578,171. `build/worker/`: `shim.mjs` 4,926, `sharpflare-host.mjs` 23,191, `ChaosSpike.raw-adapter.mjs` 42,411.
  - S0.5: Wrangler accepts `build` per environment. `env.fast.build.command = "dotnet build ChaosSpike.csproj"` (Debug)
    ran, served `Hello, fast!`, and produced a 2,249.6 KB wasm (no `wasm-opt`). Debug rebuild with no changes: 6.7 s;
    Release rebuild with no IL change: 7.7 s. A rebuild after a real code change was not timed yet.
    Top-level `vars` are not inherited by `env.fast` (Wrangler behaviour); repeat them if a spike needs them.
- Verdict against the pass criteria: PASS. Both curls return the template's responses locally and the dry run succeeds.
- Consequence for phase C: CLOUDFLARE.md section 2.1 and S0.3 should name `SharpFlare.Sdk` 0.1.0 and the
  `NetWasm.Sdk` pin. Every Worker folder needs its own `global.json` with `msbuild-sdks`; `src/Chaos.Cloudflare` will
  need either the same, or a root `global.json` entry (the root has none today).
