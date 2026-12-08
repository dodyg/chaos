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

## S1 Shared libraries under NetWasm — PARTIAL (2026-12-08)

- SharpFlare / NetWasm / wrangler / .NET SDK versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1, .NET SDK 11.0.100.
- What was built (paths): `spikes/cloudflare/shared/Chaos.{Domain,Sync,Application,FeedSources}.Netwasm/` (scratch projects that compile
  the original `src/` sources as plain `net10.0`), `spikes/cloudflare/shared/S1Cases/S1Cases.cs` (the shared test cases),
  `spikes/cloudflare/S1Reference/` (net11.0 console), and the `/s1/*` routes in `spikes/cloudflare/ChaosSpike/Worker.cs`.
  No file under `src/` was changed.
- Commands run (exact): `dotnet build -c Release [-m:1]` in `ChaosSpike/` and in each scratch project;
  `dotnet run -c Release` in `S1Reference/`; `npx --yes wrangler dev --port N` and `curl` per route; `wrangler deploy --dry-run --outdir dist`.
- Observations:
  - **S1.1 plain `ProjectReference` from `net10.0-netwasm`: FAIL.**
    `error NU1201: Project Chaos.Domain is not compatible with net10.0-netwasm1.0 (.NETCoreApp,Version=v10.0). Project Chaos.Domain supports: net11.0`.
  - **S1.2 (a) scratch copy compiled as `net10.0`:** all four libraries compile and link into the Worker with **no source changes** and no
    C# version problem (`LangVersion=latest` on SDK 11 is C# 15). The root `Directory.Build.props` was not involved because
    `spikes/cloudflare/` does not import it.
  - **S1.3 `net11.0-netwasm` exists** and builds. A `net11.0-netwasm` Worker can `ProjectReference` the **real, unchanged `net11.0`
    projects** (`src/Chaos.Domain`, `src/Chaos.Sync`). That is the preferred method: no scratch copies, no multi-targeting, no `net10.0` porting cost
    (zero compile errors to list). One build error appeared when a parallel build referenced `Chaos.Application` through the chain:
    `CS0009: Metadata file '...\Chaos.Sync\obj\Release\net11.0\ref\Chaos.Sync.dll' could not be opened -- PE image doesn't contain managed metadata`.
    It did not repeat with `-m:1`, so builds of the Worker use `-m:1` until understood.
  - **S1.4 Chaos.Application:** referencing it fails the NetWasm compile, on both `net10.0` and `net11.0` chains:
    `NETWASMCOMPILETASK : error NW1004: type identity '[System.Text.Json]System.Text.Json.Schema.JsonSchemaExporterContext' was not found [package Microsoft.Extensions.AI.Abstractions 11.0.1 ...]`.
    Cause: three files use Microsoft.Extensions.AI (`Agents/LocalAgentPadPageTools.cs`, `LocalAgentTools.cs`, `LocalAgentWorkTools.cs`). Excluding those three files
    and the package reference, `Chaos.Application` (the other 135 files) compiles and links.
  - **S1.4 Chaos.FeedSources (Rocket.Syndication) compiles but cannot run.** With it linked, every request, including `/` and `/hello/x`, returns 500:
    `TypeError: raw provider method is invalid at rcMethod (ChaosSpike.raw-adapter.mjs:1301)`, from the import
    `wasi:filesystem/types@0.3.2 Descriptor.unlinkFileAt`, which workerd does not supply. Bisect: a Worker whose only code is
    `System.Xml.Linq.XDocument.Parse("<rss>…")` fails identically (1747.5 KB wasm), so the cause is `System.Xml` in NetWasm 0.16.0, not Rocket or Chaos code.
    NetWasm 0.16.1 does not help: `NWSDK108: [JSImport] methods in 'SharpFlare' import module 'sharpflare.host', which nothing supplies` (incompatible with SharpFlare 0.1.0).
  - **S1.5 outputs** (Worker versus `net11.0` `S1Reference`, byte-for-byte on the JSON):
    | Route | Result |
    | --- | --- |
    | `/s1/recurrence` (daily, Mon/Wed, last Friday, 5 dates each, zone `UTC`) | equal |
    | `/s1/routing` (task, space, space_member, profile, board_setting) | equal |
    | `/s1/merge` (newer wins, older loses, purge) | equal |
    | `/s1/quickadd?zone=UTC` ("Pay rent every month on the 1st at 9am #home !high") | equal |
    | `/s1/quickadd?zone=Africa/Cairo` | **500** `type#34: The timezone is not present in the selected asset.` (the subject of S2) |
    | `/s1/feed` | not runnable (System.Xml, above); the `net11.0` reference returns the expected feed |
  - **S1.6 size:** Domain + Sync, Release: wasm 1970.4 KB, `wrangler deploy --dry-run` upload **2128.97 KiB / gzip 617.60 KiB**.
    (Template alone: 641.33 KiB / 200.98 KiB.) Scratch `net10.0` chain with Domain+Sync only: wasm 1972.3 KB. With FeedSources linked: wasm 3925.4 KB, upload 4089.93 KiB / gzip 1099.59 KiB.
- Verdict against the pass criteria: **PARTIAL.** Domain and Sync (the two libraries the plan calls its main benefit) compile by one method and every
  S1.5 output equals `net11.0` apart from time zones. Application needs three files out. FeedSources cannot run on NetWasm 0.16.0 because of `System.Xml`.
- Consequence for phase C:
  - CF3: `Chaos.Server.Core` can target `net11.0` and be referenced by a `net11.0-netwasm` Worker directly. Drop the multi-targeting idea in section 3.1.
  - CF3: the three Microsoft.Extensions.AI agent-tool files stay out of anything the Worker references, so they move out of `Chaos.Application` (or into a desktop-only project).
  - Feeds are dropped (owner decision 2026-12-08, section 1.4): the four `/v1/web/feeds*` endpoints answer 501 on the Worker; `Chaos.FeedSources` is not referenced.
  - Time zones (S2) decide whether `QuickAddParser`, `RecurrenceCalculator` and `MeetingTime` run with IANA ids other than UTC.

## S2 Time zones — FAIL (2026-12-08)

- SharpFlare / NetWasm / wrangler / .NET SDK versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1, .NET SDK 11.0.100.
- What was built (paths): `spikes/cloudflare/shared/S1Cases/S2Cases.cs` (`/s2/tz`), `S2Custom.cs` (`/s2/custom`, the F2b probe), routes in `ChaosSpike/Worker.cs`,
  reference output from `S1Reference/Program.cs` (`net11.0`, Windows).
- Commands run (exact): `dotnet build -c Release -m:1`; `npx --yes wrangler dev --port N`; `curl http://localhost:N/s2/tz`; `/s2/custom`.
- Observations:
  - `GET /s2/tz`: **only `UTC` is found.** The other five zones (`Africa/Cairo`, `America/New_York`, `Europe/London`, `Asia/Jakarta`, `Australia/Lord_Howe`) each return
    `type#35: The timezone is not present in the selected asset.` The `net11.0` reference finds all six (for example Cairo offsets `02:00 02:00 03:00 02:00`, London `00:00 00:00 01:00 00:00`).
  - **F2a (NetWasm time-zone option):** NetWasm 0.16.0 has `NetWasmTimeZone` items and `NetWasmTimeZoneMode=Full`. With
    `<NetWasmTimeZone Include="Africa/Cairo;America/New_York;Europe/London;Asia/Jakarta;Australia/Lord_Howe" />` the build succeeds and writes
    `obj/.../ChaosSpike.wasm.tz-info` (**2,936,962 bytes** for 5 zones), but it is not copied into `build/worker/`, and the generated `shim.mjs` has `emptyFilesystem` with no
    preopens, no environment and no sidecar mounting. NetWasm's host mounts the file into the guest file system (`netwasm/program-sidecar-materializer.mjs`) and sets `TZ`. SharpFlare 0.1.0's shim does neither,
    so the option has no effect. Using it would mean patching the generated shim after every build. Not done: that is a workaround for a missing SharpFlare capability (rule 11).
  - **F2b (rule data in C#):** `TimeZoneInfo.CreateCustomTimeZone` with an adjustment rule (US rules, as in `S2Custom.NewYork`) works on `net11.0` (offsets equal the system zone) and fails on NetWasm:
    `type#7: Custom timezone definitions are not supported.` So generated rule data cannot produce a `TimeZoneInfo`; the Domain code that takes `TimeZoneInfo` parameters
    (`MeetingTime`, `ReminderTiming`, `SummarySchedule`, `QuickAddParser.ToUtc`, and the `FindSystemTimeZoneById` calls in `QuickAddParser`, `RecurrenceCalculator`, `RecurrenceRule`) would have to change to an own zone type.
  - Local time zone use in Domain (Grep of `TimeZoneInfo` in `src/Chaos.Domain`): 7 files.
- Verdict against the pass criteria: **FAIL.** Not all IDs are found.
- Consequence for phase C: the owner chose an own zone type (CLOUDFLARE.md section 1.4). Without it the Worker would support only `UTC` zone ids. Every feature that converts between an account's zone and UTC is affected: recurrence, quick add,
  reminders and quiet hours, My Day and week boundaries, meeting free time, summaries. Options are listed in the progress note in CLOUDFLARE.md; the owner chooses.

## S3 Cryptography — PASS (2026-12-08)

- SharpFlare / NetWasm / wrangler / .NET SDK versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1, .NET SDK 11.0.100.
- What was built (paths): `spikes/cloudflare/shared/S1Cases/S3Cases.cs` (`GET /s3/crypto`, `GET /s3/blob`), `S3Fixture.g.cs` (generated), `spikes/cloudflare/S3Fixtures/`
  (net11.0 console; compiles the real `src/Chaos.Server/Blobs/BlobCrypto.cs` unchanged; `gen` writes fixtures, `decrypt` checks a Worker blob). `BlobCrypto.cs` is also compiled into the Worker.
  The fixture file holds throwaway TEST keys that protect nothing.
- Commands run (exact): `dotnet run -c Release -- gen ../shared/S1Cases/S3Fixture.g.cs`; `dotnet build -c Release -m:1`; `npx --yes wrangler dev --port 8794`;
  `curl http://localhost:8794/s3/crypto`; `curl -o blob.bin .../s3/blob`; `dotnet run -c Release -- decrypt blob.bin <keyHex> 1048583`.
- Observations (local `wrangler dev`, so timings are indicative only; S10 measures the deployed Worker):
  | Check | Result | ms (first run / second run) |
  | --- | --- | --- |
  | 1 `SHA256.HashData`, 1 MiB, digest equals net11.0 | pass | 47 / 20 |
  | 2 `HMACSHA256`, RFC 4231 case 2 | pass | 3 / 0 |
  | 3 `RandomNumberGenerator.GetBytes(32)` twice differ, not all zero; `GetInt32(1000)` 48 and 47 distinct in 50 draws | pass | 7 / 2 |
  | 4a `AesGcm` 1 MiB encrypt then decrypt | pass | encrypt 31 / 18, decrypt 21 / 17 |
  | 4b decrypt ciphertext made by the net11.0 `BlobCrypto` (3000 bytes) | pass | 10 / 2 |
  | 4c tampered tag throws `CryptographicException` | pass | 2 / 1 |
  | 4d `BlobCrypto` 2.5 MiB (three chunks) encrypt, then a range decrypt from byte 1000, stored size equals `EncryptedSize` | pass | 124 / 118 |
  | 4e reverse direction: the Worker's `BlobCrypto` blob (1,048,583 bytes plain, 1,048,639 stored) decrypted by the net11.0 `BlobCrypto`; SHA-256 equal (`931f74f2…a5ee`) | pass | n/a |
  | 5 `ECDsa` P-256: `ImportFromPem` PKCS#8, verify a net11.0 ES256 signature, sign and verify (64-byte signature), reject another message, generate a key | pass | 154 / 32 |
  | 6 `RSA` 2048: `ImportFromPem`, verify a net11.0 RS256 signature, sign and verify | pass | 75 / 20 |
  | 7 `HKDF.DeriveKey` | **does not compile**: `CS0103: The name 'HKDF' does not exist in the current context`. Chaos does not use HKDF (`FileKeyWrapper` wraps data keys with AES-256-GCM), so nothing is lost. | n/a |
  - Wasm with the crypto code and `BlobCrypto` linked: 3832.4 KB; `wrangler deploy --dry-run` upload 4001.67 KiB / gzip 1316.43 KiB.
- Verdict against the pass criteria: **PASS.** Items 1–5 pass in managed code and no interop is needed, so S3b was not run. Item 4's 1 MiB timing (encrypt 18–31 ms, decrypt 17–21 ms locally) is under 50 ms; the deployed number comes from S10.
- Consequence for phase C: no change. `ISecretKeys`/blob crypto can reuse `BlobCrypto` unchanged. Sign in with Apple (ES256) and local RS256 ID-token verification are possible, so D-CF6 is not needed. Remember the 1 MiB chunk size is 2 chunks of memory (about 2 MiB plus nonce and tag buffers) per request against the 128 MB isolate limit.
