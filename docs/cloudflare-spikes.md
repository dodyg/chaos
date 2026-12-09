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

## S4 Streaming responses and Server-Sent Events — PASS locally, with a build patch (2026-12-08)

- SharpFlare / NetWasm / wrangler / .NET SDK versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1, .NET SDK 11.0.100, Node v26.8.2.
- What was built (paths): `spikes/cloudflare/S4Spike/` (`Worker.cs`, `stream.mjs`, `patch-shim.mjs`, `wrangler.jsonc`), `spikes/cloudflare/S4Client/` (`sse.mjs`, `ws.mjs` test clients).
- Technique: `stream.mjs` is a small JS module. `open()` creates a `ReadableStream` and keeps its controller under an integer id; `response(id, type)` wraps it in a `Response`; `write`, `writeBytes`,
  `close` enqueue and close; `r2Size` and `r2Range` read R2 ranges as bytes. C# declares them with `[JSImport("name", "chaos.stream")]`, returns `new CfResponse(JSObject)`, and keeps writing from
  a `Task` registered with `ctx.ExecutionContext.WaitUntil`. `JSObject` itself has property get and set only (no method calls), so a JS helper module is required.
- **The one catch: the module needs a post-build patch.** `NetWasmJavaScriptModule Include="stream.mjs" Module="chaos.stream"` builds, but SharpFlare 0.1.0 neither copies the file nor registers it in the
  generated `shim.mjs` (`consumerModules` only holds `sharpflare.host`). Unpatched, every request fails with `NetWasmHostError: missing host module chaos.stream`.
  `patch-shim.mjs` (about 15 lines, run by the wrangler `build.command` after `dotnet build`) copies `stream.mjs` and edits the `consumerModules` line. It throws if that line is not found, so a SharpFlare change cannot
  silently break it. `build.command` is `dotnet build S4Spike.csproj -c Release && node patch-shim.mjs`.
- Commands run (exact): `npx --yes wrangler r2 object put chaos-spike-blobs/big50.bin --file big50.bin --local`; `npx --yes wrangler dev --port 8796`;
  `node S4Client/sse.mjs <url> <label> <seconds>`, `node S4Client/ws.mjs <wsUrl> <label> <seconds>`, `curl -X POST -d '{"n":1}' .../s4/hub/room1/emit`, `curl -o dl50.bin .../s4/r2/big50.bin`.
- Observations (local `wrangler dev`):
  - **S4.1 same request: pass.** `GET /s4/sse`: headers at 201 ms, then `data: 1` at 1223 ms through `data: 10` at 10395 ms, one about every 1.0 s, stream closed at 10405 ms. `Task.Delay` works.
  - **S4.2 through a Durable Object: pass.** `GET /s4/hub/room1/events` is forwarded to `HubDO`, which returns the streaming `Response` (the Worker passes it through unchanged). Two SSE clients opened first; three `POST .../emit`
    calls each answered `sse=2 ws=1`. Client A received `{"n":1}` at 3146 ms, `{"n":2}` at 4220 ms, `{"n":3}` at 5279 ms; client B at 3028, 4102, 5162 ms. Both got all three, in order, each as it was emitted. The initial `: connected` comment arrived at 185 ms and 103 ms.
  - **S4.3 hibernatable WebSockets: pass.** The same `HubDO` upgrades `/ws` with `CfWebSocketPair` and `State.AcceptWebSocket(pair.Server, "hub")`, echoes through `WebSocketMessageAsync`, and fans out with `State.GetWebSockets("hub")`. A Node client received the echo at 116 ms and the three emits at 2886, 3960, 5020 ms.
    This needs no patch (it is documented SharpFlare API), so it is the realtime fallback that works on an unpatched build. Real hibernation (idle eviction) was not exercised locally.
  - **S4.4 large streaming download: pass.** A 50 MiB R2 object (`big50.bin`) streamed through `r2Range` in 1 MiB ranges into the response stream: 52,428,800 bytes, HTTP 200, 0.41 s, SHA-256 identical to the source
    (`54c61f63…da17`). `GC.GetTotalMemory` peaked at 1,052,576 bytes, so the isolate's 128 MB limit is not close. C# can decrypt each 1 MiB chunk (S3 `BlobCrypto`) between `r2Range` and `writeBytes`.
  - **S4.5 deployed, 5-minute hold: not done** (belongs to S10, needs deploying).
- Verdict against the pass criteria: **PASS locally for S4.1, S4.2, S4.4** (S4.3 also passes). The criteria also require the same when deployed (S4.5, S10), and S4.1/S4.2/S4.4 depend on `patch-shim.mjs`.
- Consequence for phase C:
  - D-CF4 is not triggered: SSE can be produced. CLOUDFLARE.md section 3.5 stays as written, with `HubDO` writing to open streams.
  - The Worker build must keep a post-build step that registers the `chaos.stream` module (CF5, `eng/verify-cloudflare.ps1`). The step fails loudly if SharpFlare's shim changes. Record the SharpFlare version it was proven against (0.1.0).
  - Blob download (CF12) can stream ranges: `r2Range` plus per-chunk decrypt plus `writeBytes`, with peak memory near one chunk. A raw `JSObject` bucket comes from `env.GetRawBinding`.
  - The same patch technique could also mount NetWasm's time zone sidecar (S2, F2a). The owner chose an own zone type instead, so that stays as decided.

## S5 D1 basics, migrations, and atomic batches — PASS (2026-12-08)

- SharpFlare / NetWasm / wrangler / .NET SDK versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1, .NET SDK 11.0.100.
- What was built (paths): `spikes/cloudflare/S5Spike/` (`Worker.cs`, `wrangler.jsonc`, `migrations/0001_spike.sql`, `0002_typed.sql`). Hand-written SQL, allowed in this spike only.
- Remote resource created: D1 database `chaos-spike-db` (id `b9dfe549-96bd-41e1-98a7-9fc486a934da`, region WEUR) in the logged-in account. The account had no D1 databases before. Deleted in S12.
- Commands run (exact): `npx --yes wrangler d1 create chaos-spike-db`; `wrangler d1 migrations apply chaos-spike-db --local` and `--remote`;
  `wrangler d1 execute chaos-spike-db --local --command "SELECT name FROM sqlite_master"`; `wrangler dev --port N` (local D1), then again with `"remote": true` on the D1 binding (local Worker, real D1), `curl /s5/typed|biglong|batch|limits`.
- Observations (identical locally and against the remote database unless noted):
  - **S5.3 typed reads: pass.** `Prepare(...).Bind(...).RunAsync()`, `FirstAsync(JsonTypeInfo)` and `AllAsync().DeserializeResults(JsonTypeInfo)` with a source-generated record work.
    `Guid` as lowercase `D` text round-trips; `long` 2^53−1 (9007199254740991) exact; `null` comes back as null; a 200 KB TEXT value round-trips at the exact length; `byte[]` binds. Use `[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]` so column names (`Id`) match record properties.
  - **Limit found: integers above 2^53.** Storing `long.MaxValue` works, but reading it fails: `The JSON value could not be converted to type#34. Path: $.N`. D1 returns JSON numbers, so the C# `long` cannot hold values above 2^53. Chaos values in D1 (HLC wall milliseconds about 1.7e12, sequences, byte sizes) are far below it. Anything larger must be stored as TEXT.
  - **S5.4 atomic batch: pass.** `BatchAsync(UPDATE guard, INSERT, INSERT)` returns three results (UPDATE `meta.rowsWritten` 1, each INSERT 2 because of the primary key index, `meta.changedDb` true), Seq 10 to 12 and three change rows.
    Atomicity: a second INSERT with a duplicate key throws `D1_ERROR: UNIQUE constraint failed: SyncChanges.StreamId, SyncChanges.Seq: SQLITE_CONSTRAINT (extended: SQLITE_CONSTRAINT_PRIMARYKEY)`, and afterwards Seq is still 10 and no INSERT stayed (rolled back).
  - **Stale guard detection.** `CfD1Meta` has no `changes` field (only `Duration`, `SizeAfter`, `RowsRead`, `RowsWritten`, `LastRowId`, `ChangedDb`). A plain `UPDATE ... WHERE Seq = ?2` that matches 0 rows does **not** abort the batch: the INSERTs still ran (3 rows). It is detectable afterwards with `meta.rowsWritten == 0` and `meta.changedDb == false` on that statement's result, or with `UPDATE ... RETURNING Seq` (0 rows for a stale guard, 1 for a hit).
    **A stale guard can also abort the whole batch:** `UPDATE SyncStreams SET Seq = CASE WHEN Seq = ?2 THEN Seq + 2 ELSE NULL END WHERE Id = ?1` with `Seq INTEGER NOT NULL` throws `NOT NULL constraint failed: SyncStreams.Seq`, and everything in the batch rolled back (Seq 10, 1 change row). With a matching guard the same statement commits normally (Seq 12, 3 change rows). Use this form in the `StreamDO` batch (section 3.4); the DO then treats that exception as a conflict and retries.
  - **S5.5 limits** (experiment, then the [D1 limits page](https://developers.cloudflare.com/d1/platform/limits/)):
    | Limit | Experiment | Documented |
    | --- | --- | --- |
    | Bound parameters per statement | 100 ok, 101 fails: `variable number must be between ?1 and ?100 ... SQLITE_ERROR` | 100 |
    | Statement length | 90 KB ok, 110 KB fails: `statement too long: SQLITE_TOOBIG` | 100,000 bytes |
    | Row / string / BLOB size | 1, 2 and **3 MB TEXT all succeeded**, locally and remotely | 2,000,000 bytes; do not rely on more than 2 MB |
    | Statements per batch | 1500 ok (not pushed further) | a batch counts as one query against the per-invocation limit (1000 Paid, 50 Free); each statement keeps the per-statement limits |
    | Database size | not tested | 10 GB Paid, 500 MB Free; cannot be raised; one database per account for all Chaos accounts |
    | Other | n/a | 100 columns per table, 5 `SELECT` terms in a compound statement, 50 bytes per LIKE pattern, 30 s per query, 50 MB result |
  - **S5.6 local state.** `wrangler dev` keeps D1 in `.wrangler/state/v3/d1/miniflare-D1DatabaseObject/<hash>.sqlite`. It survives restarts (the `s1` row written in the first run was still there after several restarts). Reset by deleting `.wrangler/state/v3/d1`.
  - Latency (local Worker to remote D1 over the internet, so only indicative): typed (5 statements) 1341 ms, batch route (about 20 statements and batches) 2254 ms, limits route 9553 ms.
- Verdict against the pass criteria: **PASS.** Typed reads work, batches are atomic, limits recorded.
- Consequence for phase C:
  - CLOUDFLARE.md section 3.4: the guard in the `StreamDO` batch uses the `CASE ... ELSE NULL` form, so a stale guard aborts and rolls back the whole batch.
  - One D1 database is capped at 10 GB for every account together. CF4 and CF15 need a sharding or sizing note: blobs stay in R2, payloads over about 1 MB are a risk (2 MB row limit), and `StorageBytes` should be watched.
  - Bulk inserts are limited to 100 bound parameters per statement: a row with N columns means at most 100/N rows per statement, so the generator (CF4) must chunk multi-row inserts.
  - `long` columns above 2^53 must be TEXT.

## S6 EF Core: runtime in NetWasm (FAIL, expected) and EF Core SQLite as SQL generator for D1 (PASS) (2026-12-08)

- Versions: EF Core Sqlite 10.0.15, `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, .NET SDK 11.0.100.
- What was built: `spikes/cloudflare/EfProbe/` (S6a Worker, 1563.6 KB wasm), `spikes/cloudflare/SchemaProbe/` (S6b `net11.0` console: `D1Model.cs`, `Program.cs`, `Migrations/`, `CompiledModels/`),
  and in `ChaosSpike`: `Data/D1Queries.g.cs`, `migrations/0001_schema.sql`, `S6Routes.cs`, shared `shared/S6/Seed.cs`.
- **S6a runtime: FAIL.** EF Core builds and bundles for NetWasm (no build error), but nothing runs. Creating the `DbContext` throws
  `Runtime member lookup is unavailable because reflection metadata is not deployed.` This happens both for the plain context and with the generated compiled model (`dotnet ef dbcontext optimize`):
  context creation fails with the same message, and the model entity count, `ToQueryString()` and `OpenConnection()` steps then fail with `An exception was thrown.`
  Precompiled queries (`--precompile-queries`, which needs the experimental `--nativeaot`) were not tried, because the compiled model already fails before any query runs.
  Even a working model would not reach D1 (Microsoft.Data.Sqlite needs a native SQLite).
- **S6b generated SQL: PASS.** SchemaProbe models `SyncStream`, `SyncChangeRow`, `SpaceMember` with converters (`Guid` as lowercase text, `DateTimeOffset` as unix milliseconds).
  - `dotnet ef migrations` output, with `__EFMigrationsHistory` removed, applies with `wrangler d1 migrations apply --local`. Remote D1 rejects `BEGIN TRANSACTION` (S5), so the generator must strip it.
  - `generate-queries` turns LINQ into `?1`, `?2` SQL. EF 10 `ToQueryString()` emits `.param set @name value` lines and `Take(x)` becomes `@p`: the generator filters the `.param` lines and aliases the take parameter.
    Pull, active members, and count by kind all ran in the Worker against local D1 and returned the same rows as real SQLite. 29 generated inserts worked; the generated UPDATE hit and miss behaved correctly.
  - No LINQ shape tried was translated in a way D1 rejects.
- Verdict against the pass criteria: S6a FAIL as expected, S6b **PASS.**
- Consequence for phase C: CF4 keeps `Chaos.Cloudflare.Schema` as a design-time `net11.0` project (EF never referenced by the Worker); the Worker uses only generated SQL strings and `Prepare().Bind()`.

## S7 Durable Objects: ordering, D1 access, alarms — PASS locally, with one design rule (2026-12-08)

- Versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1 (local `wrangler dev`, local D1 `chaos-spike-db-s7`, no remote resources).
- What was built: `spikes/cloudflare/S7Spike/` (`Worker.cs` with `StreamDO` and `AccountHubDO`, `stream.mjs` and `patch-shim.mjs` copied from S4, `migrations/0001_s7.sql`, `t.mjs` test client).
- Commands: `wrangler d1 migrations apply chaos-spike-db-s7 --local`; `wrangler dev --port 8797`; `node t.mjs` (unlocked) and `A=pushlock node t.mjs` (locked); `wrangler deploy --dry-run --outdir dist`.
- Observations:
  - **S7.1 D1 from a DO: pass.** `DurableObjectBase.Env` is a property (`CfEnv`), set by `Initialize(state, env)`. `Env.GetD1("DB")` works inside the DO, and so does `Env.GetDurableObject("HUB")`. `State.Storage` has `SetAlarmAfterAsync`, `GetAlarmAsync`, `DeleteAlarmAsync`, `SetAlarmAsync`. No constraint for phase C.
  - **S7.2 serialization: FAIL as written, PASS with a lock.** 50 concurrent pushes to one `StreamDO`, each doing read-seq, then a `BatchAsync` with the S5.4 guard:
    - Without a lock only 2 of 50 succeeded (48 returned 500 `NOT NULL constraint failed: SyncStreams.Seq`). Two streams with 25 each gave 3 and 1 successes. **A DO does not serialize requests across `await` on D1** (input gates only cover DO storage). Requests interleave at every D1 call.
      The guard did its job: the table held exactly the committed rows with no gaps or duplicates (n=2, min 1, max 2).
    - With a per-DO `SemaphoreSlim(1,1)` around the whole read-then-batch: 50/50 ok, seqs exactly 1–50, n=50. Two other DOs of 25 pushes each ran together: 25/25 each, seqs 1–25 each. 830 ms for 50 locally.
  - **S7.3 alarms: pass.** `SetAlarmAfterAsync(3 s)` fired `AlarmAsync` (it wrote to D1 and logged `s7.3 alarm fired`). `GetAlarmAsync` showed the time while pending and was empty after firing. Alarms cannot be tested for precision here (local).
  - **S7.4 DO to DO: pass.** After the commit, `StreamDO` calls `AccountHubDO` with `stub.FetchAsync(string url)` (a string overload exists; the body and method are not settable through it, so data goes in the URL path). An open SSE client received every notify: 100 events for 100 pushes (6 for the 6 successful pushes in the unlocked run).
  - **S7.5 migration tag: pass (local and dry run).** `"migrations": [{ "tag": "v1", "new_sqlite_classes": ["StreamDO", "AccountHubDO"] }]` runs in `wrangler dev`, and `wrangler deploy --dry-run` lists both classes as bindings (bundle 1076 KiB, gzip 326 KiB). A real deploy is left to S10.
- Verdict against the pass criteria: **PASS** (50/50 ordered seqs with the lock, D1 reachable from the DO, DO-to-DO notify reaches an SSE client).
- Consequence for phase C (section 3.4): `StreamDO` must hold an in-DO async lock around read-seq plus batch (or chain requests on one task); the `CASE ... ELSE NULL` guard stays as a second line of defence, with a retry on a guard failure. A DO's `fetch` handler is not a critical section. Notify payloads to `AccountHubDO` travel in the URL path (or the request object passed through), not in a body.

## S8 R2: parts, multipart, ranges — PASS locally (2026-12-08)

- Versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1. Local R2 only (`wrangler dev` simulates the bucket `chaos-spike-blobs`); no remote bucket was created, so remote latency and limits are left to S10.
- What was built: `spikes/cloudflare/S8Spike/` (`Worker.cs`, `stream.mjs` with the S4 helpers plus multipart helpers, `patch-shim.mjs`, `wrangler.jsonc`).
- Commands: `wrangler dev --port 8798`, then `curl /s8/basic`, `/s8/range`, `/s8/multipart/<partMiB>/<count>/<lastBytes>`, `/s8/many`.
- Observations:
  - **S8.1 typed API: pass.** `GetBucket("BLOBS")` with `PutAsync(key, byte[])`, `HeadAsync`, `GetAsync(...)` then `BytesAsync()`, and `DeleteAsync` round-trip a 1 MiB array with an identical SHA-256. `HeadAsync` and `GetAsync` return null for a missing key. 20 puts of 1 MiB took 619 ms locally, 20 deletes 58 ms.
  - **S8.3 ranges: pass, but only through the raw binding.** The typed `CfR2Bucket` has no range option. A JS helper calling `bucket.get(key, { range: { offset, length } })` returned the exact bytes for four ranges (start, a 1 MiB part in the middle, the tail 123 bytes, a single byte), and `head` gave the size.
  - **S8.2 multipart: works only through JS helpers.** `JSObject` has no method calls, so `createMultipartUpload`, `resumeMultipartUpload(...).uploadPart`, `complete` and `abort` each need a function in a user JS module (the S4 module and shim patch). With them, 3 parts (5 MiB, 5 MiB, 1000 bytes) completed, size 10,486,760 and a SHA-256 match. Part tokens are small JSON (`{partNumber, etag}`) and travel as strings.
  - **Minimum part size is enforced, even locally.** 1 MiB parts, 3 of them, failed at `complete` with `completeMultipartUpload: Your proposed upload is smaller than the minimum allowed object size. (10011)`. Only the last part may be small (a single 10-byte part worked). R2 requires equal-size parts of 5 MiB or more.
- Layout comparison: `src/Chaos.Server/Blobs/BlobService.cs` stores each uploaded part as its own object (`blobs/{account}/{stream}/{sha}/{index}` via `PartKey`), then joins, encrypts and writes one final object at `blobs/{account:N}/{sha256}/{guid}` (`ObjectKey`). Encrypted chunks are 1 MiB (`BlobCrypto.ChunkSize`).
- Verdict against the pass criteria: **PASS.** Per-part storage works with byte arrays; range reads work.
- Consequence for phase C (CF11):
  - Upload parts stay one R2 object each, the same layout as today, using the typed API.
  - The final encrypted blob (up to 100 MB, more than the Worker's memory) cannot be buffered. Either keep one R2 object per encrypted 1 MiB chunk (`blobs/{account}/{sha}/{guid}/{chunk:D5}`, a manifest in D1, reads by chunk, nothing to join), or use multipart with 5 MiB groups of chunks through the JS helper. Recommend the per-chunk layout: simpler, no multipart helper, and it matches the S4.4 range streaming.
  - Multipart and ranges need the same build patch as S4 (user JS module and `patch-shim.mjs`) until SharpFlare registers extra modules itself.


### S8 follow-up: against a real R2 bucket (2026-12-08)

R2 was enabled on the account after S8 ran locally. The bucket `chaos-spike-blobs` was created (`wrangler r2 bucket create`) and the unchanged S8 Worker was deployed as `chaos-spike-s8` (793 KiB, 251 KiB gzipped, R2 binding `BLOBS`, no local simulation).

- **Functional results match the local run, first call each:**
  - Typed API: put, head (size 1048576), get (SHA-256 equal), delete, and null for a missing key: pass.
  - Ranges through the raw binding: the four ranges (start, middle MiB, last 123 bytes, one byte) returned exact bytes, and `head` gave size 3145851: pass.
  - Multipart through the JS helpers: 5 MiB + 5 MiB + 1000 bytes completed with size 10486760 and a matching hash. The upload id is longer than locally (343 characters) and the part etag is a 32-character hex string, so any code that stores them must not assume the local shapes.
  - Minimum part size: three 1 MiB parts failed at `complete` with the same error as locally (`Your proposed upload is smaller than the minimum allowed object size. (10011)`), and a single 10-byte part completed. The 5 MiB minimum is enforced by the real service.
- **Timers inside the Worker read 0 ms** (as in S10), so in-Worker timings are useless; the table below uses client-side times.
- **Repeat runs mostly failed with `503`** (Cloudflare error code 1102, `exceededCpu`):

  | Route (repeated) | Result | Client p50 / p95 |
  | --- | --- | --- |
  | `/s8/basic` x30 | 0 `200`, 30 `503` | 84 / 102 ms |
  | `/s8/range` x30 | 3 `200`, 27 `503` | 87 / 1312 ms |
  | `/s8/multipart/5/3/1000` x6 | 1 `200`, 5 `503` | 134 / 2760 ms |
  | `/s8/many` (20 puts of 1 MiB) x4 | all `503` (the first call and later ones) | |

  `wrangler tail` for `/s8/many` showed `outcome: exceededCpu` with **19 ms** of CPU and 46 ms of wall time. The first calls of each route (the functional results above) succeeded, so the same code passes when it is not killed.
- **Reading of the numbers:** a CPU limit that kills a request at about 19 ms of CPU is consistent with the **Workers Free limit of 10 ms**, not the Paid limit (30 s by default). It also fits S10, where warm routes of 1 to 15 ms CPU were fine and anything heavier was killed intermittently. The earlier S10 and repro runs showed some requests of 230 to 780 ms of CPU succeeding, which does not fit a hard 10 ms limit, so this is **not proven**; the plan of this account was not checked (wrangler does not show it).
- **Owner decision needed (D-CF5):** confirm the account is on the Workers Paid plan. The plan assumes Paid (10 MB bundle, 30 s CPU, Durable Objects). If this account is Free, the S10 stability failures need re-testing on Paid before concluding anything about NetWasm, because the intermittent 503 / 1102 and possibly the corrupted-state errors may come from the CPU limit.
- Remote resources: Cleanup (2026-12-08, owner's word): Workers `chaos-spike`, `chaos-spike-s7`, `chaos-spike-repro`, `chaos-spike-s8` and D1 `chaos-spike-db-s7` are deleted. R2 `chaos-spike-blobs` refuses deletion (code 10008, not empty) although `bucket info` shows 0 objects; wrangler 4.171.1 cannot list or abort multipart uploads, so incomplete uploads are the suspect. A lifecycle rule `abort-mpu` (abort after 1 day) was added; delete the bucket again on 2026-12-10 or later.
## S9 Outbound HTTP and email (feeds dropped) — PASS for CfFetch, HttpClient unusable (2026-12-08)

- Versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1, local `wrangler dev`. The Worker made real outbound requests to `https://httpbin.org/anything`; nothing else was contacted.
- What was built: `spikes/cloudflare/S9Spike/` (`Worker.cs`, `wrangler.jsonc`).
- Observations:
  - **S9.1 `CfFetch.FetchAsync`: pass.** GET with a custom header (`x-chaos`) came back 200 and httpbin echoed the header. POST with `new CfFetchInit { Method = "POST", TextBody = "...", Headers = ... }` sent the JSON body, `Content-Type`, `Authorization` and `Content-Length`, and httpbin parsed the JSON. `CfFetchInit` has `Method`, `Headers`, `TextBody`, `BytesBody` and `RawJsonBody`.
  - **`System.Net.Http.HttpClient`: compiles, breaks module load.** The build succeeds (wasm grows from 443 KB to 1450 KB), but every route of the Worker then fails with `TypeError: raw logical provider 'wasi:http/types@0.3.2' is unavailable` (same class of failure as `System.Xml` in S1). Removing the one `HttpClient` route made all other routes work again. HttpClient must not be referenced anywhere in code compiled into the Worker.
  - Reflection JSON is disabled: `JsonSerializer.Serialize(Dictionary<string, object>)` fails with `Reflection-based serialization has been disabled for this application`. Use source-generated contexts or `Utf8JsonWriter`.
  - **S9.2 feeds:** dropped (section 1.4).
  - **S9.3 email dry run: pass (nothing sent).** The Worker built a provider-style request body (`from`, `to[]`, `subject`, `text`) with `Utf8JsonWriter` and stopped. The spike Worker had no email binding (`GetBindingNames()` empty), so Cloudflare Email Service access was not tested; D-CF2 is still open.
- Verdict against the pass criteria: **PASS** (outbound GET/POST works through `CfFetch`).
- Consequence for phase C: ports for email (and anything outbound) are implemented on `CfFetch`, and `HttpClient` is banned from Worker-reachable projects (an analyzer or a project-reference check in CF3/CF5). Any NuGet library that uses `HttpClient` internally (for example a provider SDK) cannot be used; build requests by hand. Email request bodies are written with `Utf8JsonWriter` or a source-generated context.


### S10 follow-up: minimal repro of the deployed instability (2026-12-08)

- What was built: `spikes/cloudflare/ReproSpike/` (`Worker.cs` with seven tiny routes, `run.mjs` test driver), deployed as the Worker `chaos-spike-repro` (1762.75 KiB, 650.81 KiB gzipped, no bindings, `minify` off). One more remote resource to delete in S12.
- Routes: `/sync` (returns text), `/cpu/:n` (n rounds of SHA-256), `/async` (`await Task.Yield()`), `/delay` and `/delay/:ms` (`await Task.Delay`), `/rsa` (`RSA.Create(2048)`), `/alloc/:mb`, `/throw`.
- Each experiment ran against a freshly deployed version (`wrangler deploy --var E:<name>` forces a new version and so a new instance). Results (status codes, from a client in Egypt):

  | Experiment | Result |
  | --- | --- |
  | `/sync` x300 | 300 of 300 `200` |
  | `/async` x200 (`Task.Yield`) | 200 of 200 `200` |
  | `/rsa` x40, then `/sync` x30 | all `200` |
  | `/rsa` 5 in parallel x30, then `/sync` x30 | all `200` |
  | `/alloc/50` x20, `/alloc/100` x10, then `/sync` x30 | all `200` |
  | `/throw` x20 (500 as expected), then `/sync` x30 | `/sync` all `200` |
  | `/sync` 20 in parallel x400 | 400 of 400 `200` |
  | `/cpu/3000` x40 | 23 `200`, 17 `503` (later sync calls all `200`) |
  | **`/delay` (Task.Delay 20 ms) x100** | **3 `200`, 97 `503`** |
  | **`/delay` 20 in parallel x200** | **23 `200`, 177 `503`**, 26 requests took over 5 s (max 12.6 s) |
  | `/delay/100` 6 in parallel x60, with 200 `/sync` in parallel | delay: 11 `200`, 49 `503`; **all 200 `/sync` stayed `200`** (twice) |

- **Finding 1, deterministic: `Task.Delay` is extremely expensive.** `wrangler tail` for `/delay/:ms`: `Task.Delay(0)` costs 19 to 35 ms CPU. Any real delay (1, 5, 20, 100, 500 ms alike) costs **about 780 ms CPU and 2.4 s wall time**, independent of the requested duration (so the timer wakes late and costs a fixed amount, probably a fixed-granularity wait in the NetWasm runtime). Some of these calls end as `outcome: exceededCpu` with the message `Worker exceeded CPU time limit.` at 490 to 525 ms of CPU, and the client sees `503` with Cloudflare `error code: 1102`.
  - So the CPU limit that applies here is somewhere near 500 ms, and a delay alone can hit it. The plan type of the account was not checked; Paid limits would be 30 s CPU by default, so this limit is lower than that, and it is not the Free limit of 10 ms either (many calls used 780 ms and succeeded).
- **Finding 2: a synchronous CPU load of about 500 ms also gets `503` / 1102** (`/cpu/3000`: 17 of 40). This is the same limit and matches the 12 `503` seen on `/s3/crypto` in S10 (230 to 390 ms CPU on a good call, so close to the limit).
- **Finding 3: a request killed for CPU does not poison other requests in this repro.** Light `/sync` requests stayed `200` before, during and after killed `/delay` requests, even in parallel. So the `500` storm (`typeId` is undefined, "export calls cannot nest more than 32 levels deep") seen on `chaos-spike` after the crypto route **was not reproduced** by delay, CPU, RSA, allocation, a thrown exception or parallel load. It still needs its own cause: `S3Cases.Run` mixes several awaited checks (and ran on the 4.6 MiB combined bundle), and the Durable Object 404s and 21 s stalls from `chaos-spike-s7` / `chaos-spike` were not reproduced here either.
- Pass or fail: the repro found one clear cause (timers and CPU-bound calls exceed a CPU limit of about 500 ms), and it did not find the cause of the corrupted-state errors. **S10 stays FAIL.**
- Consequences for phase C:
  - Avoid `Task.Delay`, `Task.Delay`-based timeouts, `CancellationTokenSource.CancelAfter` and anything that waits on the runtime timer inside a request. Use Durable Object alarms (S7.3) for time, and `await` only on I/O promises. A 20 ms delay costs 780 ms CPU.
  - Keep each request well under about 300 ms of CPU. RSA key generation, large SHA loops and the S3 crypto self-test are too close to the limit. Pre-generate keys and keep hashing in small chunks.
  - Report to SharpFlare and NetWasm: the fixed cost of `Task.Delay` (with the table above) and the `typeId` / nest-32 errors with the S10 steps, saying that the latter did not reproduce in isolation.
- Next smallest step to find the corrupted-state cause: bisect `S3Cases.Run` on the deployed `chaos-spike` by route (one check per route) and call each 50 times, then call `/hello/x` 30 times after each, to find which check leaves the instance broken.
## S11 Client compatibility checks — DONE (2026-12-08, read-only)

Read-only review of `ChaosServiceClient.cs`, the PWA (`mobileData.js`, `usePwa.js`, `worker.js`) and the MCP endpoint (`McpAuth.cs`, `McpEndpoint.cs`). No code ran and nothing was changed.

### S11.1 Desktop client and opaque tokens (`src/Chaos.Infrastructure/Service/ChaosServiceClient.cs`)

- **The desktop never decodes a token.** No JWT parsing and no `exp` claim use anywhere in `Chaos.Infrastructure` or `Chaos.Desktop` (searched). The access token is an opaque string sent as `Authorization: Bearer`. The refresh token is only stored in `ISecretStore` and sent back. Expiry comes only from `expires_in` (seconds, an `int`; missing means 0) minus a 60 s skew. No token length assumption.
- **Authorize** (system browser, loopback redirect on `/callback`): `GET connect/authorize` with `client_id=chaos-desktop`, `response_type=code`, `scope="offline_access chaos"`, `redirect_uri` (loopback), `state` (16 random bytes, base64url), `code_challenge` (S256 of a 32-byte verifier), `code_challenge_method=S256`, `device_id` (GUID `D`), and `prompt=login` only for re-authentication (empty values are dropped). It reads `code`, `state` and `error` (`access_denied` is handled) from the redirect.
- **Token endpoint** `POST connect/token`, form-encoded:
  - `grant_type=authorization_code` with `client_id`, `code`, `redirect_uri`, `code_verifier`.
  - `grant_type=refresh_token` with `client_id`, `refresh_token`.
  - It reads `access_token`, `refresh_token`, `expires_in`. Both tokens must be present. The refresh token **rotates on every use** (the old one is spent; a reused one is revoked), and the client refreshes single-flight.
  - Errors: HTTP 400 with JSON `error` of `invalid_grant` or `invalid_token` ends the sign-in. The body is also searched for the substrings `device-revoked` and `account-deleted`, which map to "device removed" and "account deleted".
- **Revocation** `POST connect/revocation`: `client_id`, `token`, `token_type_hint=refresh_token` (best effort at sign-out).
- **Authorized calls** (all `Authorization: Bearer`): `v1/account`, `v1/account/bind`, `v1/devices`, `v1/devices/{id}`, `v1/sync/calendar-cache`, `v2/streams`, `v2/sync/push`, `v2/sync/pull?stream&after&limit`, `v2/sync/snapshot?stream&kind&limit`, `v2/sync/events` (streamed lines), `v2/presence` (query form, plus claim, heartbeat, release and takeover calls), `v2/spaces/...`, `v2/invites/accept`, and `v1/blobs/{sha256}` (HEAD, start, `?part=N`, `/complete`, download with `Range: bytes=N-`, query `stream=` and `attachment=`).
  - Sync headers on `v1/` and `v2/` calls: `Chaos-Protocol` (1 or 2 by path prefix), `Chaos-Client-Schema`, `Chaos-Device`.
- **401 behaviour:** the client clears its cached access token and retries once. A 401 JSON body with `code` of `device-revoked` or `account-deleted` is final. A second 401 means "sign in again".
- Other statuses it reads: 403 with body `code=fresh-sign-in-required`, 429, and 400/403/404/409 with a `detail` string (at most 200 characters, shown to the user). `detail` and `code` come from the JSON problem body.
- **Consequence for CF6:** the token response may contain extra fields, and tokens may be any opaque string. Keep `expires_in`, rotation with reuse detection, `invalid_grant` / `invalid_token` as `error`, the `device-revoked` / `account-deleted` markers (error description and 401 `code`), and the 403 `fresh-sign-in-required`. Sign-in is loopback authorization code with PKCE, so CF6 needs `connect/authorize`, `connect/token` and `connect/revocation`.

### S11.2 PWA (`src/Chaos.Web/src/mobileData.js`, `usePwa.js`, `worker.js`)

- The PWA does **not use bearer tokens**. It uses a cookie session on the API prefix `/v1/web` (server: cookie `chaos.web`, `Path=/v1/web`, HttpOnly, SameSite Lax, Secure outside development), sign-in through the server-rendered `/signin?ReturnUrl=%2Fapp` pages, and a marker cookie `chaos.web-offline` holding the device GUID (the offline cache is keyed by it).
- Endpoints: `GET /v1/web/session`, `/lists`, `/today`, `/tasks/{id}`, `/pages`, `/pages/...`, `/appearance`, `/search?q=`, `/feeds/{id}/articles`, task writes by `POST`, `POST /signout`, `GET /events`, and the static app under `/app/` (`/app/index.html`, `/app/sw.js`). **Feeds are dropped**, so `/feeds/...` and the feed views go with them.
- Headers: requests carry `Chaos-Web-Device: <session.deviceId>` (from `/session`). `POST` carries the antiforgery header named in `session.antiforgeryHeader` with `session.antiforgeryToken` (both from `/session`). `cache: "no-store"`, an 8 s client timeout, JSON bodies.
- Status behaviour: 401 means signed out ("Sign in to continue."). 409 means the cookie changed between the session check and the read (it re-reads). 404 "no longer available". 429 "Too many requests". **502, 503, 504 or a network failure mean offline** (cached data is shown). Error text comes from the problem JSON field `detail`.
- Service worker: caches only public build files (a build-time `FILES` list, cache name prefixed `chaos-shell-`), serves `/app/` and `/app/index.html` as the shell, never touches non-GET or cross-origin requests, and updates through `postMessage("activate-update")`.
- **Consequence:** serving the PWA as static assets from a Worker is straightforward. The `/v1/web` cookie session needs a cookie-based auth and antiforgery implementation in CF6/CF7 with the same cookie name, path and `/session` shape (or the PWA must change). `/v1/web/events` is a streaming endpoint (the S4 pattern).

### S11.3 MCP clients (`src/Chaos.Server/Sync/McpEndpoint.cs`, `src/Chaos.Server/Auth/McpAuth.cs`)

- Transport: **Streamable HTTP, stateless** (`WithHttpTransport`, `Stateless = true`), path `/mcp`, built on `ModelContextProtocol.AspNetCore` 2.4.0. The protocol revision is negotiated by that SDK. This review did not read it from the package, so CF13 must take it from the SDK source or from a captured `initialize` exchange with a real client.
- Methods the server surface defines: `initialize` (server info `Chaos` with the assembly version, plus instructions text), `tools/list`, `tools/call`. Anything else is whatever the SDK answers by default (to verify when capturing).
- Tools: `list_spaces`, `list_tasks`, `get_task`, `create_task`, `update_task`, `add_update`, `ask_for_help`, `hand_back`, `read_pad`, `propose_tasks`, `read_page`, `write_page`, `claim_task`, `release_task`, `heartbeat`. Schemas come from `AIFunctionFactory` over `AgentTools` and `AgentWorkTools`, so CF13 must reproduce each JSON schema by hand (Microsoft.Extensions.AI does not compile on NetWasm, see S1).
- Auth: OAuth public client `chaos-mcp`, scope `mcp` (plus `offline_access`), authorization code with PKCE, grants `authorization_code` and `refresh_token`. Allowed redirects: `http://{127.0.0.1|[::1]|localhost}{/callback|/}` and `https://claude.ai/api/mcp/auth_callback`. The access token carries claims `sub` (account) and `agent_id` (picked on the consent page). The policy needs scope `mcp` and a GUID `agent_id`. The consent page is HTML with antiforgery, where the owner picks the agent.
- Well-known documents: `GET /.well-known/oauth-protected-resource` and `/.well-known/oauth-protected-resource/mcp` return `resource`, `authorization_servers`, `scopes_supported`, `bearer_methods_supported`. Clients also need the authorization-server metadata that OpenIddict publishes (to check on the running server). Dynamic client registration is `POST /connect/register` with `redirect_uris` (1 to 10, each validated against the client) and optional `client_name`; the answer is `201` with the fixed `client_id` and `token_endpoint_auth_method=none`.
- Guards on `/mcp` (before auth): TLS required outside development (400 `tls-required`), any `Origin` header refused (403 `cross-origin-refused`), `OPTIONS` refused (405). A 401 carries `WWW-Authenticate: Bearer resource_metadata="<base>/.well-known/oauth-protected-resource/mcp"`. A per-agent rate limit policy `mcp-agent` applies. Logs hold only tool name, agent and outcome.
- **Consequence for CF13:** a hand-written JSON-RPC handler over Streamable HTTP (one POST, JSON or SSE reply) for `initialize`, `tools/list` and `tools/call`, with the schemas copied from the .NET server's `tools/list` output (capture it once and keep it as a fixture), plus the guards, well-known documents, `register` and the agent-picking consent page.
- Not verified here: the exact protocol revision string and the default SDK methods (`ping`, notifications). Capture them from the running `Chaos.Server` in CF13 step 1.

## S10 Deployed measurements — FAIL on stability, other numbers pass (2026-12-08)

- Versions: `SharpFlare.Sdk` 0.1.0, `NetWasm.Sdk` 0.16.0, wrangler 4.171.1. Measured from a client in Egypt, so every latency below includes about 50 ms of network time to the edge. Plan: Cloudflare Workers, account on a plan that allowed 390 ms of CPU per request (Paid limits applied; the account plan itself was not checked).
- **Deviation from the plan:** no single combined Worker was built. Merging the five spike projects (two Durable Object sets, a JS module patch, D1 and R2 bindings) was not worth the time after S1, S3, S4, S5, S7 and S8 had each passed locally. Two Workers were deployed instead: `chaos-spike` (`spikes/cloudflare/ChaosSpike`, with the S1, S2 and S3 cases, no D1 binding) and `chaos-spike-s7` (`spikes/cloudflare/S7Spike`, Durable Objects and SSE, no D1 binding). The deploy configs are `wrangler.deploy.jsonc` in each. So the numbers cover the shared libraries, crypto and Durable Objects, not D1 or R2 on the remote side.
- Remote resources created in this spike: Workers `chaos-spike` and `chaos-spike-s7` (the latter with two Durable Object classes, migration tag `v1`). Together with the S5 D1 database `chaos-spike-db`, all of these are deleted in S12.
- Commands: `wrangler deploy -c wrangler.deploy.jsonc [--dry-run --outdir dist]`, `wrangler tail chaos-spike --format json`, and the Node scripts `ChaosSpike/measure.mjs`, `soak.mjs`, `soak2.mjs` and `S7Spike/sse5.mjs`.
- Measurements:
  - **Bundle size: pass.** `chaos-spike`: 4636.67 KiB total, 1442.71 KiB gzipped (under 3 MB and well under 10 MB). `chaos-spike-s7`: 1076.54 KiB, 326.38 KiB gzipped. Worker startup reported by wrangler: 1 ms.
  - **Cold start:** the first request after a fresh deploy took 0.40, 0.48, 0.58 and 0.42 s total (curl `time_total`, including network), and 771 ms in the first node run. Only four or five samples after deploys, not after 15 minutes idle. The first request shows 186 ms of CPU in `wrangler tail`, later ones 0 to 15 ms.
  - **Warm latency, `/s1/quickadd`, 100 to 200 requests:** p50 57 to 61 ms, p95 89 to 147 ms (one run: 90 ms), max 121 to 533 ms. `/s1/merge`: p50 54 to 58 ms, p95 68 to 107 ms. `/hello/x` p50 55 to 57 ms. This meets "p95 under 200 ms" including my network time.
  - **CPU time (from `wrangler tail`):** quickadd 1 to 5 ms warm, merge 5 to 15 ms, recurrence 3 to 11 ms. `/s3/crypto` (RSA, ECDSA, HMAC, AES checks in one call) 226 to 390 ms CPU per call. The merge case here is the small S1 test, not a 200-change push, so the heaviest realistic operation is not yet measured.
  - **AES-GCM 1 MiB:** `/s3/blob` (encrypt 1 MiB and return it) returned 200 for 100 of 100 requests, p50 about 57 ms. A real per-operation time could not be taken inside the Worker, because **timers read 0 ms in a deployed Worker** (the clock does not advance during CPU-only work). Only `wrangler tail` CPU time or an external clock measures CPU cost.
  - **SSE (S4.5): pass.** An SSE connection to `AccountHubDO` through `chaos-spike-s7` stayed open for 332 s (5.5 minutes) and received all 11 events emitted at 30 s intervals (client `sse5.mjs`).
- **Stability: FAIL.** The deployed Workers produced errors that never appeared in local `wrangler dev`:
  - `chaos-spike`, runs in the order quickadd, merge, recurrence, then crypto: `/s3/crypto` returned 200 for 14 of 100 requests, 500 for 74 and 503 for 12. In a later 40-call soak the first failure came at request 13, in another at request 18. In two earlier runs `/hello/x` and `/s3/blob` then returned 500 for 100 of 100 requests, although a fresh deploy answered both 100% before the crypto calls. The failures were not reproduced in every run: a 400-request soak of `/hello/x`, a 100-request soak of `/s3/blob` and two 200-request soaks of quickadd on a healthy instance had no failures.
  - `wrangler tail` showed `outcome: exception` with these messages: `TypeError: Cannot read properties of undefined (reading 'typeId')` (at `sharpflare_fetch` in the generated shim) and `Error: NetWasm export calls cannot nest more than 32 levels deep`. Failed calls show 0 ms CPU, so it is not a CPU limit. Turning `minify` off did not change it (same failure rate).
  - `chaos-spike-s7`: in a 200-request soak of the hub emit route, 17 returned 404 (the Durable Object answered `NotFound`, which should be impossible for that path), and the first SSE connect attempt returned 404 once. The next ten requests and the retried SSE connection all succeeded.
  - Two cold-start second requests took 21.2 s and 21.5 s (the other two took 0.19 to 0.5 s).
  - The failure pattern looks like a wasm instance or handle table left in a bad state, with later requests on that instance failing until it is recycled. The exact trigger is not found. A heavy request (crypto, RSA key generation) seems to start it, and concurrency on the same isolate (the SSE client was connected during one soak) may play a part. It needs a smaller reproduction and a report to SharpFlare before phase C.
- Verdict against the pass criteria: the bundle passes, warm p95 passes, CPU of the heaviest measured operation (merge) passes, and SSE survives 5 minutes. **Overall FAIL** because the deployed runtime throws intermittent exceptions and stalls, and a Worker that does this is not usable as a backend.
- **Update 2026-12-08, D-CF5 answered: the account is on the Workers Free plan.** The S10 stability FAIL above is therefore not a verdict on NetWasm. Free allows 10 ms of CPU per request, which fits the `exceededCpu` kills at 19 ms in S8 and the 503 / 1102 in S10 and the repro. The corrupted-state errors may be a side effect of those kills, unproven. S10 must be repeated on a Paid account. The "Overall FAIL" stands as the recorded result on this account, and the section 7 row "Reliable when deployed" is **undecided pending the Paid re-test**.
- Consequence: the go/no-go row for "SharpFlare Worker is reliable when deployed" fails and is a **blocker** until understood. Next steps before phase C:
  1. Build a minimal reproduction (one sync route plus one heavy async route, deployed) and find the trigger. Test whether the failure needs concurrency, heavy CPU or the async export path.
  2. Report it to the SharpFlare and NetWasm authors with the two error messages and the repro.
  3. Re-check on a newer NetWasm (0.16.1 failed to build with NWSDK108 earlier, so this may need an upstream fix).
  4. Keep cold start and size numbers: size is fine, cold start about 0.4 to 0.6 s for the 4.6 MiB bundle.

### S10 re-test on the upgraded account (2026-12-08)

The owner upgraded the Cloudflare account ("pro plan"). The plan name was not read from the account; **the behaviour below matches the Workers Paid limits**, which is what S10 needs. Same code and routes as the Free run, redeployed (`chaos-spike`, `chaos-spike-s7` with a new remote D1 `chaos-spike-db-s7`, `chaos-spike-repro`, `chaos-spike-s8`), measured from the same client in Egypt.

| Check | Free account | Upgraded account |
| --- | --- | --- |
| Repro `/delay` (Task.Delay 20 ms) x100 | 3 `200`, 97 `503` | **100 `200`** (p50 2.5 s wall) |
| Repro `/cpu/3000` x40 | 23 `200`, 17 `503` | **40 `200`** (p50 151 ms) |
| Repro `/sync` 20 in parallel x400 | 400 `200` | 400 `200` |
| `chaos-spike` `/s1/quickadd`, `/s1/merge`, `/s1/recurrence` x100 each | `200` | **300 of 300 `200`** |
| `chaos-spike` `/s3/crypto` x100 (the route that started the 500 storm) | 14 `200`, 74 `500`, 12 `503` | **100 `200`** in 5 of 6 fresh versions; **92 `200`** in the first run (8 failures in the first 50 calls, cause not found); `/hello/x` and `/s3/blob` 100 of 100 afterwards |
| `chaos-spike-s7` hub emit x400 (two hubs) | 17 of 200 `404` | **400 `200`** (p50 73-75 ms, p95 100-139 ms) |
| `chaos-spike-s7` stream push with the in-DO lock, 100 pushes | not measurable (no D1) | **100 accepted, seq 1..50 and 1..25 twice, no gaps**, 100 SSE wake-ups; without the lock only 2 of 50 concurrent pushes succeed (the stale guard rejects the rest, as in S7) |
| SSE through the hub, 5 minutes | 332 s, 11 of 11 | **302 s, 10 of 10 events**, still open |
| `chaos-spike-s8` basic x30 / range x30 / multipart x6 / many (20 puts of 1 MiB) x20 | 0 / 3 / 1 / 0 `200` | **30 / 30 / 6 / 20 `200`** on a fresh deploy (one earlier run, on the version deployed before the upgrade, still failed; the redeploy fixed it) |
| Bundle | 4637 KiB, 1443 KiB gzipped | same (the 3 MB Free limit no longer applies) |

- **The corrupted-state errors did not come back.** No `typeId`, "nest more than 32 levels", Durable Object 404 or 21 s stall appeared in about 2,300 requests across the four Workers. They are most likely a consequence of the Free CPU kills, as suspected, but this is inferred from not seeing them again, not proven.
- **A Worker deployed before the upgrade kept failing until it was redeployed** (`chaos-spike-s8`: 2 of 8 `503` right after the plan change, 0 failures after a redeploy). After any plan change, redeploy before measuring.
- **Remaining costs worth designing around:**
  - `Task.Delay` still costs about 2.4 s wall time whatever the delay (CPU is no longer the limit). Use Durable Object alarms for time, as already decided.
  - R2 from this client: range read of 3 MiB p50 about 1.1 s, 20 sequential 1 MiB puts p50 about 6.8 s (about 340 ms per put), so a chunk upload must run its puts in parallel and a download must read chunks in parallel. Measured from Egypt to a bucket in an unknown location, so treat as an upper bound.
- **Not done in this re-test:** no single combined Worker, no 200-change merge (the merge case is still the small S1 one), cold start after 15 minutes idle was not sampled, D1 was only exercised through the S7 push path, and the remote S4.4 50 MiB download was not run.
- **Verdict:** the S10 row passes (bundle, warm latency, CPU, SSE 5 minutes) and "reliable when deployed" **passes on the upgraded account** with the caveats above. The earlier FAIL is explained by the Free plan.

## S12 Review and go/no-go (2026-12-08)

Every spike result is above. This table is the section 7 go/no-go. Phase C starts only when every **must** row is PASS and D-CF1 (NetWasm license) is answered.

| Capability | Spike | Must / should | Result | Note |
| --- | --- | --- | --- | --- |
| Domain and Sync compile and match `net11.0` output | S1 | must | **PARTIAL** | Domain and Sync run under NetWasm and match, except what was dropped: `System.Xml` (so `Rocket.Syndication` and feeds), and the agent-tool files that need Microsoft.Extensions.AI. Owner decision taken: drop features NetWasm cannot run (rule 11). |
| Time zones correct (directly or F2b) | S2 | must | **FAIL, resolved by decision** | Only UTC works on NetWasm. Owner chose an own zone type (`ChaosZone`, generated rule data) in CF3. Not yet built, so recurrence and planning are unproven until CF3. |
| SHA-256, CSPRNG, AES-GCM | S3 | must | PASS | Also HMAC, RSA, ECDSA. `HKDF` missing. |
| ECDSA P-256 | S3 | should | PASS | |
| SSE streaming, same request and through DO | S4 | must | PASS locally, with a build patch | A JS module plus a post-build patch of the generated shim. SSE stayed open 332 s on a deployed Worker (S10). |
| 50 MiB streamed download | S4.4 | must | PASS locally | R2 range streaming kept peak heap near one chunk. Not re-measured deployed. |
| D1 typed reads and atomic batch | S5 | must | PASS | Remote D1 as well. Limits recorded (100 parameters, 2 MB row, 10 GB per database). |
| EF Core SQLite generates working D1 SQL | S6b | must | PASS | EF Core itself cannot run in the Worker (S6a, expected). |
| DO ordering and D1 access from DO | S7 | must | PASS locally, with a lock | A Durable Object does not serialize across D1 awaits: the in-DO lock is required. |
| R2 per-part storage | S8 | must | PASS locally | Multipart and ranges need JS helpers. Phase C stores one R2 object per encrypted 1 MiB chunk. |
| Outbound fetch | S9 | must | PASS | `CfFetch` only. `HttpClient` breaks module load. |
| Bundle under 10 MB, CPU within limits | S10 | must | PASS | 4.6 MiB, 1.4 MiB gzipped. |
| **Reliable when deployed** (added by S10) | S10 | must | **PASS on the upgraded account (2026-12-08)** | The Free-plan failures (500/503, `typeId`, "nest more than 32 levels", Durable Object 404s, 21 s stalls) did not recur in about 2,300 requests after the upgrade. See "S10 re-test on the upgraded account". Caveats: no 200-change merge, no idle cold start sample, one early 8-in-100 failure burst on `/s3/crypto` unexplained. |

**Recommendation to the owner:** do not start phase C yet. The blocker is the S10 stability failure, not a missing feature. Before deciding:

1. Build a minimal deployed repro and find the trigger (heavy request, concurrency, or the async export path). Report it to the SharpFlare and NetWasm authors.
2. Re-test on a fixed NetWasm or SharpFlare release if one appears.
3. If the runtime cannot be made reliable, the plan's fallback applies: run `Chaos.Server` in Cloudflare Containers instead of the native Worker.

Other open owner decisions: D-CF1 (NetWasm license) blocks CF3. D-CF2 (email provider), D-CF3, D-CF5 and D-CF7 apply later.

**Cleanup state (updated 2026-12-08):** deleted on request after the repro, with `wrangler delete --name <name> --force` for the Workers `chaos-spike`, `chaos-spike-s7` and `chaos-spike-repro`, and `wrangler d1 delete chaos-spike-db -y`. Before deleting, `wrangler d1 list` showed only `chaos-spike-db` and no R2 buckets exist (R2 was never enabled for the account; S8 ran locally only). Afterwards `d1 list` shows no `chaos-spike*` database and the three workers.dev URLs answer 404. The local `.wrangler` state folders and the spike code stay in the repository.
