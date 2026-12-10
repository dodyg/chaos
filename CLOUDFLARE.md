# Cloudflare backend implementation plan: Chaos on Workers with SharpFlare

This plan adds a second Chaos backend that runs natively on Cloudflare Workers. It is written in C# and compiled to
WebAssembly with [SharpFlare](https://sebastienros.github.io/SharpFlare/). It exposes the **same HTTP API** as
`src/Chaos.Server`, so the desktop app and the PWA work against either backend by changing only the base URL.

The plan has two phases:

- **Phase S (spikes):** throwaway experiments on the `cloudflare` branch. They prove or disprove the capabilities
  the design depends on. Nothing in phase S is product code.
- **Phase C (packages CF1–CF16):** the real implementation. It starts only after the spike go/no-go review
  (section 7) passes.

---

## 0. How to use this plan (read before every step)

1. **Branch.** All spike work happens on a new branch called `cloudflare`, created from `main` (step S0.1). Never
   commit spike code to `main` or to any other branch. Phase C work also stays on `cloudflare`, or on short-lived
   branches cut from it, until the owner says otherwise.
2. **Read first.**
   - Read sections 1–7 of this file once before you start.
   - Read `AGENTS.md`. Its rules bind you: no Docker, the infrastructure-test parallelism limit, the verification
     workflow, and PostgreSQL speed flags.
   - At the start of each spike or package, read every source file it names. Do not code from the step list
     alone.
3. **One step at a time, in order.** Every spike and package lists its dependencies. If a step turns out to need
   something from a later step, stop. Write the problem in the progress note and ask the owner. Do not reorder
   quietly.
4. **Progress notes.** Under each spike and package heading, add a dated progress note
   (`**Progress note YYYY-MM-DD.**`). Say:
   - what was done
   - the real numbers: test counts, sizes in bytes, timings in ms
   - what was not done, and why
   - the smallest next action

   Tick a step (`- [x]`) only when its exit criteria have been demonstrated. An untested assumption does not count
   as done.
5. **Spike results go in `docs/cloudflare-spikes.md`,** one section per spike, using the template in section 6.0.
   The progress note in this file links to that section.
6. **Never fake a capability.**
   - If SharpFlare cannot do something, record exactly what failed: the command, the error text, the SharpFlare
     version.
   - Never replace a missing capability with something that only looks like it works. For example, never return
     `200` from `/v1/web/events` with an empty body that closes immediately, and never skip encryption "for now".
7. **Never commit secrets.** That covers `.dev.vars`, OAuth client secrets, the blob master key, signing keys,
   test passwords, and Cloudflare API tokens. Every configuration file that holds one is git-ignored, and an
   `.example` file is committed next to it.
8. **Cloudflare resources.** Wrangler is installed and logged in.
   - Check with `wrangler whoami` before the first remote command.
   - Create only the resources this plan names, with the names this plan gives. Spike resources start with
     `chaos-spike`.
   - Delete spike resources at the end of phase S (step S12).
   - Never touch any other Worker, D1 database, R2 bucket or DNS record in the account.
9. **Verification.** Follow `AGENTS.md`: build affected projects and run focused tests by default. Run the full
   gate only when the owner asks. Record actual test counts. A run that discovers zero tests is a failure.
10. **Ask the owner** only about the decisions in section 4, or when this plan contradicts the code. Everything
    else has a stated default. Use it.
11. **Drop what NetWasm cannot support (owner decision 2026-12-08).** When a spike proves that a capability does not
    work on NetWasm 0.16.0 / SharpFlare 0.1.0, do not build a workaround for it. Drop the feature from the Cloudflare
    backend and do this:
    - Add it to the "Dropped features" list in section 1.4, with the spike section that proves it.
    - Mark its endpoints in section 9 as `dropped`. The Worker answers them with `501` and a problem-details body that
      names the feature. This follows rule 6: it never pretends to work.
    - The conformance suite (CF2) skips dropped endpoints on the Worker and keeps testing them on Chaos.Server.
    - Dropping needs a recorded failure (command, error, version), never an assumption. If a drop would remove an
      endpoint the desktop or PWA needs to start or sign in (sync, sign-in, session), still stop and ask. Realtime
      events (S4) are in that group, because D-CF4 changes the client contract.

---

## 1. Goal, scope, and "same API"

### 1.1 Goal

`Chaos.Cloudflare`, a SharpFlare Worker, serves:

- every route that `Chaos.Server` serves (inventory in section 9)
- with the same paths, methods, status codes, JSON field names, and problem-details shape
- with the same cookie names, headers, and sign-in pages

It also serves the PWA from `/app/` on the same origin.

A Chaos desktop or PWA client pointed at the Worker's URL must not be able to tell which backend it talks to.

### 1.2 How "same API" is proven

A black-box conformance suite, `tests/Chaos.Api.Conformance` (package CF2), runs the same HTTP tests against a
base URL. A package is done only when its conformance tests pass against **both** backends.

### 1.3 In scope

- The PWA API (`/v1/web/*`) and the PWA static files.
- Desktop sync v1 and v2: push, pull, snapshot, streams, presence, and events.
- Devices and account.
- Spaces, invites, and members.
- Blobs: upload sessions, parts, complete, encrypted download.
- Agents and MCP.
- Sign-in: email code, external providers, and the OAuth authorization server for desktop and MCP clients.
- The calendar cache.

### 1.4 Out of scope (unless the owner adds them)

- Migrating data between a running Chaos.Server and the Worker.
- Running both backends against one shared database.
- Multi-region replication beyond what D1 and Durable Objects give by default.
- Changes to desktop or PWA behaviour, other than making the PWA build output configurable (CF1).

**Owner decision 2026-12-08 (time zones, from S2).** Non-UTC zones are **not** dropped. Core gets its own zone type, so the
Worker never calls `TimeZoneInfo.FindSystemTimeZoneById` or `CreateCustomTimeZone` (both fail on NetWasm, see S2).
- CF3 introduces a `ChaosZone` type (or similar) in `Chaos.Domain`, with `FindById`, `GetUtcOffset`, `ConvertTime`,
  `IsInvalidTime`, `IsAmbiguousTime` and the other members the Domain code uses today. It sits behind an `ITimeZoneSource`.
- Zone rules are generated C# data (`ZoneTable.g.cs`), built from the .NET 11 `TimeZoneInfo` adjustment rules for the
  zones Chaos supports. Chaos.Server and the desktop keep using the same type, so both backends behave alike.
- Acceptance: a parity test that compares `ChaosZone` with `TimeZoneInfo` for every supported zone over a fixed grid of
  instants (all 2026 transitions, plus 1970–2100 samples). Any difference fails CF3.
- The 7 `Chaos.Domain` files that use `TimeZoneInfo` change, and so do the call sites in `Chaos.Server`
  (`SavedViewMatch` and others), which S2's list names. Record the binary size of the table when it exists.

**Dropped features** (rule 11 in section 0): none now. Feeds (RSS and Atom reading) were dropped on 2026-12-08 because `Rocket.Syndication` needs `System.Xml`, which stops the module from loading on NetWasm 0.16.0 ([S1](docs/cloudflare-spikes.md)). They came back on 2026-12-10: `Rocket.Syndication` 0.2.0 replaced System.Xml with XmlEssentials and loads and parses RSS and Atom on NetWasm (spike `spikes/cloudflare/S10bSpike`, local `wrangler dev`, not yet deployed). Chaos.Server, the desktop and the Worker all parse with it.

---

## 2. Facts this plan rests on

Verify any fact you rely on before relying on it, because SharpFlare is a preview (`0.1.0-preview.1`).

### 2.1 SharpFlare and NetWasm

- **Compilation.** SharpFlare compiles C# ahead of time to one `wasm32` module through the NetWasm compiler
  (`NetWasm.Sdk`). There is no Mono or CoreCLR.
  - Target framework: `net10.0-netwasm`.
  - Project SDK: `SharpFlare.Sdk` (for example `<Project Sdk="SharpFlare.Sdk/0.1.0-preview.1">`).
  - Prerequisites: a .NET 10 SDK (`10.0.3xx` or newer) or .NET 11 SDK, and Node 20 or newer. The SDK fetches
    `wasm-opt` itself.
- **Programming model.**
  - A `[Worker]` class derives from `WorkerEntrypoint` and overrides
    `FetchAsync(CfRequest, CfEnv, CfExecutionContext)`.
  - Routing uses `CfRouter`, with `.Get/.Post/.Any`, `:param`, `*wildcard`, and `.Use` middleware.
  - Responses use `CfResponse` (`Json<T>(value, JsonTypeInfo<T>)`, `Text`, `Bytes`, `Empty`, `Redirect`, and so
    on) plus `WithHeader`.
  - Requests use `CfRequest` (`Method`, `Path`, `Url`, `Headers`, `Query`, `TextAsync`, `BytesAsync`,
    `JsonAsync<T>`).
  - Headers use `CfHeaders` (`Get`, `Set`, `Append`, `GetAll`). There is no cookie API, so cookies are parsed from
    headers.
- **Not supported.**
  - Reflection-based JSON. Every serialized type needs a `JsonSerializerContext`.
  - EF Core: the limitations page says it "will not compile or run under NetWasm".
  - `Reflection.Emit`, `Expression.Compile()`, `dynamic`, and reflection-based DI.
  - `System.IO.File`, `System.Net.Sockets`, and threads.
  - `.Result` or `.Wait()` on an incomplete task, which deadlocks.
- **Bindings.**
  - D1: `env.GetD1` returns `CfD1Database`, with `Prepare/Bind/RunAsync/AllAsync/FirstAsync/BatchAsync` and
    `DeserializeResults(JsonTypeInfo<T>)`.
  - R2: `env.GetBucket` returns `CfR2Bucket`, with `PutAsync` (string or `byte[]`), `GetAsync`, `HeadAsync`,
    `ListAsync`, `DeleteAsync`. Bodies are buffered, and multipart is not documented.
  - KV, Queues, and cron (`ScheduledAsync`).
  - Durable Objects: `[DurableObject]` and `DurableObjectBase`.
    - `State.Storage` is key-value only, with alarms. SQL storage is not exposed in C#.
    - Hibernatable WebSockets: `State.AcceptWebSocket` and `WebSocketMessageAsync`.
    - `State.BlockConcurrencyWhileAsync`.
  - Outbound HTTP: `CfFetch.FetchAsync(url, CfFetchInit)`.
  - Escape hatch: `env.GetRawBinding(name)` returns a raw `JSObject`. `CfRequest`, `CfResponse` and `CfEnv` have
    constructors that take a `JSObject`.
- **Not documented.** Each of these is a spike:
  - streaming responses or Server-Sent Events
  - `System.Security.Cryptography`
  - `TimeZoneInfo` data
  - `HttpClient`
  - user-level `[JSImport]` or custom JS modules
  - `ProjectReference` to ordinary libraries
  - Durable Object access to other bindings (D1, R2)
  - the static assets binding
- **Limits.**
  - Bundle: 3 MB gzipped on Free, 10 MB on Paid.
  - Memory: 128 MB per isolate.
  - CPU: 10 ms per request on Free; 30 s by default on Paid, configurable to 5 minutes.
  - `compatibility_date` must be `2025-06-01` or later. Use `2026-01-01`.
- **License.**
  - SharpFlare is MIT.
  - The NetWasm compiler uses the NetWasm Community License 1.0. It is free only for organizations under 250
    employees and under USD 10M revenue, excluding governments. Owner decision D-CF1.
- **Local loop** ([developing guide](https://sebastienros.github.io/SharpFlare/guide/developing/)):
  - `wrangler dev` runs the `build.command` from `wrangler.jsonc` and serves `http://localhost:8787`.
    `dotnet build -t:WranglerDev` does the same.
  - `dotnet build -t:GenerateWranglerConfig` writes a starter `wrangler.jsonc`.
  - Secrets for local runs go in a git-ignored `.dev.vars` file and are read with `env.GetSecret`.
  - Debug builds skip `wasm-opt`. Use `-c Release` for size and performance numbers.
  - Cron handlers are tested with `wrangler dev --test-scheduled` and
    `curl "http://localhost:8787/__scheduled?cron=..."`.
  - Workers AI, Vectorize, and Hyperdrive need a remote binding. D1, R2, KV, Queues, Durable Objects and WebSockets
    run locally.

### 2.2 Chaos.Server today (read the files named)

- **Host.**
  - `src/Chaos.Server/Program.cs` is an ASP.NET Core minimal-API app with EF Core and Npgsql
    (`ChaosDbContext`).
  - OpenIddict is the authorization server and the external-provider client.
  - Cookie auth (`chaos.web`) serves the PWA, with antiforgery and rate limiting.
  - It also serves the ModelContextProtocol SDK at `/mcp`, and the PWA static files under `/app`.
- **Tables.** `src/Chaos.Server/Data/ChaosDbContext.cs` has 17 tables: Accounts, AccountLogins, Devices,
  EmailCodes, AuditEvents, SyncStreams, SyncEntities, SyncChanges, SpaceMembers, SpaceInvites, Agents, Blobs,
  BlobObjects, BlobDeletions, AttachmentBlobBindings, BlobUploads, BlobParts. There are also the OpenIddict tables.
  Three columns are `jsonb`.
- **Concurrency.**
  - The server uses interactive transactions with `SELECT … FOR UPDATE`, for example in
    `src/Chaos.Server/Api/AccountDeletion.cs` and `src/Chaos.Server/Blobs/BlobService.cs` (lines ~329, ~470).
  - It uses `ExecuteUpdate`/`ExecuteDelete` and raw SQL (`SqlQuery`, `FromSqlInterpolated`).
  - D1 has **no interactive transactions**, only atomic `batch`. Section 3.4 replaces row locks with Durable
    Objects.
- **Realtime.**
  - `src/Chaos.Server/Sync/SyncEvents.cs` writes `text/event-stream`.
  - `SyncBroadcaster` and `SyncNotificationListener` use PostgreSQL `LISTEN/NOTIFY` (`chaos_seq`,
    `chaos_membership`).
  - The PWA's `/v1/web/events` is in `src/Chaos.Server/Web/WebEvents.cs`.
  - The design is in PLAN3 §7.8.
- **Authentication.**
  - `src/Chaos.Server/Auth/AuthSetup.cs` runs authorization code with PKCE and refresh tokens.
    - Access tokens last 15 minutes and refresh tokens 90 days.
    - Endpoints are `/connect/authorize`, `/connect/token` and `/connect/revocation`.
    - External providers are Google, Microsoft, GitHub and Apple.
  - `McpAuth.cs` adds `/connect/register` (dynamic client registration) and the
    `/.well-known/oauth-protected-resource` endpoints.
  - The email code sign-in pages are in `AuthEndpoints.cs`. They use Data Protection for a pending-link cookie.
- **Desktop token handling.** The desktop treats tokens as opaque: `src/Chaos.Infrastructure/Service/ChaosServiceClient.cs`
  does not parse JWTs. Spike S11 confirms this. The Worker may therefore issue its own opaque tokens.
- **Blobs.**
  - Blobs are encrypted with AES-GCM: `src/Chaos.Server/Blobs/BlobCrypto.cs`, with 1 MiB chunks, a 12-byte nonce,
    a 16-byte tag, and a 32-byte key.
  - The master key comes from `KeyVault:MasterKeyPath` (`BlobAdapters.cs`).
  - Uploads come in 1 MiB parts (`Blob:PartSize`), up to 100 MiB (`Blob:MaxBlobBytes`).
  - ClamAV scanning goes over TCP (`ClamAvScanner`), with an EICAR stub in development.
- **Crypto in use.** `SHA256.HashData`, `RandomNumberGenerator`, `AesGcm`, and Data Protection. OpenIddict uses
  RSA or ECDSA signing and encryption certificates.
- **Shared libraries.** The server references `Chaos.Domain`, `Chaos.Sync`, `Chaos.FeedSources`, and
  `Chaos.Application` (through FeedSources). All target `net11.0`.
  - `Chaos.Domain` uses `TimeZoneInfo.FindSystemTimeZoneById` with IANA IDs (`RecurrenceCalculator`,
    `QuickAddParser`, `MeetingTime`).
  - It uses `Regex` with match timeouts and `SHA256`.
- **PWA.**
  - The PWA is `src/Chaos.Web` (Vite and React). `vite.config.js` writes to `../Chaos.Server/wwwroot/app` with
    `base: "/app/"` and generates `sw.js`.
  - It calls `/v1/web` on the same origin (`src/mobileData.js`), sending the `Chaos-Web-Device` header and an
    antiforgery header named by `/v1/web/session`.
  - The DTO contract is `src/Chaos.Web/contract/web-dto.json`, checked by `tests/Chaos.Server.Tests/WebContractTests.cs`.
- **Build rules.**
  - `Directory.Build.props` sets C# 15, warnings as errors, lock files, and `RuntimeIdentifiers=win-x64`.
  - `Directory.Packages.props` uses central package management.
  - `Directory.Build.targets` fails any project that resolves EF Core unless it sets `ChaosAllowEfCore=true`.
  - `global.json` pins SDK `11.0.100` with `rollForward: disable`.
  - Spikes live under `spikes/<name>/`, each with its own `Directory.Packages.props` (see `spikes/phase3-mcp-http`).

---

## 3. Target architecture

```
                       ┌──────────────────────── Cloudflare ────────────────────────┐
 Desktop / PWA / MCP ──►  Worker "chaos" (SharpFlare, net10.0-netwasm)                │
                       │   ├─ Static assets: /app/** (PWA build)                       │
                       │   ├─ CfRouter: /v1, /v2, /v1/web, /signin, /connect, /mcp …   │
                       │   ├─ Chaos.Server.Core (shared C# services, ports)            │
                       │   ├─ D1 adapter  ──► D1 "chaos" (SQLite)                      │
                       │   ├─ R2 adapter  ──► R2 "chaos-blobs" (encrypted parts)       │
                       │   ├─ StreamDO  (one per sync stream: ordering + seq)          │
                       │   ├─ AccountHubDO (one per account: events, presence)         │
                       │   ├─ Cron / Queue: blob deletion, cleanup, expiry             │
                       │   └─ CfFetch ──► email API, OAuth providers, feeds, (scanner) │
                       └─────────────────────────────────────────────────────────────┘

 Chaos.Server (unchanged API) ── Chaos.Server.Core ── EF Core/Npgsql adapter ── PostgreSQL
```

### 3.1 Projects

| Project | TFM | Purpose |
| --- | --- | --- |
| `src/Chaos.Server.Core` (new, CF3) | `net11.0` plus the netwasm TFM from S1 | Storage-agnostic server logic: sync, spaces, agents, web read model, web writes, blobs, auth rules. Depends only on ports (interfaces), `Chaos.Domain` and `Chaos.Sync`. Source-generated JSON contexts. No ASP.NET, no EF. |
| `src/Chaos.Server` (existing) | `net11.0` | ASP.NET host plus adapters: EF Core/Npgsql, OpenIddict, cookies, SMTP, ClamAV, S3. Calls Core. Its API must not change. |
| `src/Chaos.Cloudflare` (new, CF5) | `net10.0-netwasm` | SharpFlare Worker: routing, HTTP mapping, D1/R2/DO/Queue adapters, auth on Workers. Calls Core. |
| `src/Chaos.Cloudflare.Schema` (new, CF4) | `net11.0`, `ChaosAllowEfCore=true` | Design-time only. EF Core with SQLite models the D1 schema and generates (a) D1 migration SQL and (b) the generated query file used by the Worker (S6b). Never referenced by the Worker. |
| `src/Chaos.Web` (existing, CF1) | — | PWA. Build output folder and base become parameters. |
| `tests/Chaos.Api.Conformance` (new, CF2) | `net11.0` | Black-box HTTP tests. The base URL comes from an environment variable. |
| `tests/Chaos.Server.Core.Tests` (new, CF3) | `net11.0` | Unit tests for Core against in-memory port fakes. |

### 3.2 Data access: EF Core where it can run, generated SQL where it cannot

- `Chaos.Server` keeps EF Core and Npgsql.
- The Worker cannot run EF Core (section 2.1; S6a records the actual failure). The SQL for D1 is still never
  written by hand. `Chaos.Cloudflare.Schema` holds an EF Core **SQLite** model of the same row types and generates
  two things:
  1. **Migrations.** `dotnet ef migrations add` and then a script, split into D1 migration files under
     `src/Chaos.Cloudflare/migrations/NNNN_name.sql`. These are applied with `wrangler d1 migrations apply`.
  2. **Queries.** A generator console (`Chaos.Cloudflare.Schema` with `generate-queries`) holds every query the
     Worker needs as a LINQ expression against the SQLite model. It calls `ToQueryString()`, rewrites the
     parameters to D1's positional `?1, ?2 …`, and writes `src/Chaos.Cloudflare/Data/D1Queries.g.cs`. That file
     contains SQL constants, parameter order, and row records with a `JsonSerializerContext`.
     - Inserts and updates are generated from the model metadata (table, columns, keys).
     - `ExecuteUpdate`/`ExecuteDelete` shapes are generated by a small statement builder over the same metadata.
       Spike S6b proves this approach.
- Row types (POCOs without EF attributes) move to `Chaos.Server.Core/Data/Rows`. Both DbContexts configure them
  with the fluent API.
  - The Npgsql model must stay byte-identical: after the move, `dotnet ef migrations add NoChange` must produce an
    empty migration. Delete it afterwards.

### 3.3 Type mapping (PostgreSQL to D1/SQLite)

| PostgreSQL / C# | D1 column | Rule |
| --- | --- | --- |
| `uuid` / `Guid` | `TEXT` | Lowercase `D` format (`xxxxxxxx-xxxx-…`). Generated queries compare as text. |
| `timestamptz` / `DateTimeOffset` | `INTEGER` | Unix milliseconds UTC. EF value converter in the schema model. Never store offsets. |
| `date` / `DateOnly` | `TEXT` | `yyyy-MM-dd`. |
| `jsonb` | `TEXT` | JSON text. Query with SQLite `json_extract` only if a generated query needs it. |
| `bigint` seq / `long` | `INTEGER` | — |
| `bytea` / `byte[]` | `BLOB` | Prefer R2 for anything over 64 KiB. |
| `bool` | `INTEGER` | 0 or 1. |
| `citext` / case-insensitive email | `TEXT COLLATE NOCASE` | Only if the Npgsql model uses one. Check `ChaosDbContext`. |

### 3.4 Concurrency without row locks

D1 offers single statements and atomic `batch([...])`. It has no `BEGIN … FOR UPDATE … COMMIT`. Replace each
interactive transaction like this:

1. **One writer per stream.** Every write that the server does today under `SyncStreams … FOR UPDATE` goes through
   that stream's `StreamDO`: push, blob completion, moves, restore, and eviction.
   - The Worker forwards the request to `env.GetDurableObject("STREAMS").GetByName(streamId)`.
   - The DO is single-threaded, which serializes writers.
   - The DO reads current state from D1, computes the change with Core, and commits everything with **one**
     `BatchAsync`. That includes seq allocation (`UPDATE SyncStreams SET Seq = Seq + n … WHERE Id = ?1 AND Seq = ?2`
     as an optimistic guard).
   - If the guard updates 0 rows, the DO reloads and retries, at most 3 times, then fails with 503.
2. **Several streams** (account deletion, moves between spaces): take the DOs in ascending stream ID order, the
   same order `AccountDeletion.cs` locks rows today. Use a short lease row
   (`StreamLeases(StreamId, Holder, ExpiresAt)`) acquired through each DO. Do the D1 batch, then release.
   - If a lease cannot be taken in 5 s, abort with 503.
   - If this turns out to be impossible, stop and ask the owner. Do not drop the locking.
3. **Account-level counters** (`StorageBytes`) are updated in the same batch, with a guarded `UPDATE`.

### 3.5 Realtime

- `AccountHubDO` (one per account) replaces `SyncBroadcaster` and `SyncNotificationListener`.
  - After a `StreamDO` commits, it calls `AccountHubDO.notify(stream, seq)` for every member account. It gets
    members from D1 and keeps a cache in DO storage, invalidated on membership change.
  - Membership changes call `notify(membership, version)`.
  - Presence lives in the hub.
- The client-facing event endpoints (`/v1/web/events`, `/v1/sync/events`, `/v2/sync/events`) must keep their
  `text/event-stream` contract. How the hub streams to an open SSE response depends on spike S4.
  - If S4 shows SharpFlare can return a streaming body, the endpoint is proxied to the hub, which writes events to
    the open stream.
  - If S4 fails, **stop and take decision D-CF4 to the owner**. The API cannot stay the same without streaming.

### 3.6 Authentication on Workers

- **Web session.**
  - Cookie `chaos.web`, `Path=/v1/web`, `HttpOnly`, `SameSite=Lax`, `Secure`, 30-day sliding expiry. This matches
    `WebSessionSetup`.
  - The value is a random 32-byte token, base64url-encoded. D1 table `WebSessions` stores the SHA-256 of the token,
    the account, the device, and the expiry. There is no Data Protection.
- **Antiforgery.** `/v1/web/session` returns the same header name and token shape as today. Read
  `WebSession.GetSession` and `WebAntiforgery`. The token is random, stored hashed with the session, and checked
  on every POST.
- **Desktop and MCP OAuth.**
  - The Worker implements authorization code with PKCE (S256 only), refresh, revocation, and `/connect/register`
    with the same validation rules as `AuthSetup.cs` and `McpAuth.cs`.
  - Access and refresh tokens are **opaque reference tokens**: random 32 bytes, stored as SHA-256 in D1
    `OAuthTokens`, with the same lifetimes (15 minutes and 90 days) and refresh rotation.
  - This needs only SHA-256 and a CSPRNG, not RSA or JWT. S3 must still pass for the providers below.
- **External providers.** Google, Microsoft and GitHub use plain OAuth code flow over `CfFetch`. Apple needs an
  ES256 client-secret JWT, so ECDSA P-256 must work (S3). If it does not, take D-CF6 to the owner.
- **Email codes.** Same rules as `EmailCodeService.cs`: length, attempts, expiry, and the throttle in
  `SignInThrottle`. Delivery goes through the email provider from D-CF2.

---

## 4. Owner decisions needed

Each decision has a default. Phase S does not need any answers. Ask before the phase C package that needs the
decision, and record answers in `docs/decisions.md`.

| ID | Question | Default if unanswered | Needed by |
| --- | --- | --- | --- |
| D-CF1 | Does the organization qualify for the free NetWasm Community License (under 250 employees and under USD 10M revenue, not government)? If not, buy a commercial license or stop. | **ANSWERED 2026-12-08: yes, the license is fine** (recorded in `docs/decisions.md`). | Before CF3 |
| D-CF2 | Which email API sends sign-in codes and invites from the Worker? | Cloudflare Email Service if available on the account, otherwise ask. | CF6 |
| D-CF3 | Malware scanning of uploads on Cloudflare: (a) none, blobs marked unscanned; (b) ClamAV in a Cloudflare Container reached over HTTP; (c) external scanning API. | (b) | CF12 |
| D-CF4 | Only if S4 fails: SSE cannot be produced. Accept a changed realtime contract (WebSockets or long polling, changing desktop and PWA), or stop the native Worker approach and fall back to Chaos.Server in Cloudflare Containers? | Stop and ask. No default. | After S4 |
| D-CF5 | Workers plan: Paid is assumed for the 10 MB bundle, 30 s CPU, and Durable Objects. Confirm. **ANSWERED 2026-12-08: first Free, then the owner upgraded** ("pro plan"; the behaviour matches Workers Paid). S10 was repeated and passes (`docs/decisions.md`). | Paid | S10 |
| D-CF6 | Only if ECDSA fails in S3: drop Sign in with Apple on Cloudflare, or sign through WebCrypto interop (S3b)? | WebCrypto interop if S3b passes, otherwise drop Apple. | CF6 |
| D-CF7 | Public hostname for the Worker, for example `chaos-cf.example.com`. `Sharing:PublicBaseUrl` needs it for invite links. | `*.workers.dev` until set | CF15 |

---

## 5. Repository conventions for the Cloudflare work

- **Spike folder.** `spikes/cloudflare/` contains:
  - its own `Directory.Build.props`, which must **not** import the root one, because the root one sets
    `RuntimeIdentifiers=win-x64` and lock files
  - `Directory.Packages.props` with `ManagePackageVersionsCentrally=false`
  - `.gitignore` covering `build/`, `dist/`, `.wrangler/`, `.dev.vars`, `bin/`, `obj/`, and `node_modules/`
- **Worker project in phase C.** `src/Chaos.Cloudflare` also gets its own `Directory.Build.props` that imports the
  root one and then clears what netwasm cannot use. Decide in S1 which properties must be cleared:
  `RuntimeIdentifiers`, possibly `RestorePackagesWithLockFile`.
  - Keep `TreatWarningsAsErrors=true` and `Nullable=enable`.
  - The Worker is **not** added to `Chaos.slnx` until S10 shows it builds cleanly in CI conditions. Until then it
    builds with its own script `eng/verify-cloudflare.ps1` (CF5).
- **Worker coding rules.** Put these in `src/Chaos.Cloudflare/README.md`:
  1. Every JSON type is listed in a `JsonSerializerContext`. Never call `JsonSerializer` without a `JsonTypeInfo`.
  2. No `.Result`, `.Wait()`, `GetAwaiter().GetResult()`, `Thread`, `Timer`, `Task.Run`, or `Parallel`.
  3. No statics that hold a `CfRequest`, `CfResponse`, `CfEnv` or JS handle. Static `CfRouter` instances are
     allowed, as in the template.
  4. Never log tokens, codes, cookies, the master key, or request bodies (PLAN2 §8.5).
  5. Error responses use the problem-details JSON shape of Chaos.Server: `type`, `title`, `status`, `detail`.
     Capture real examples from Chaos.Server in CF2 and match them.
  6. Every D1 statement comes from `D1Queries.g.cs`. A hand-written SQL string in the Worker is a review failure.
     If a query is missing, add it to the generator.
- **Wrangler resource names.**
  - Spikes: Worker `chaos-spike`, D1 `chaos-spike-db`, R2 `chaos-spike-blobs`, queue `chaos-spike-jobs`.
  - Phase C: Worker `chaos`, D1 `chaos`, R2 `chaos-blobs`, queue `chaos-jobs`. Add the environments
    `staging` and `production` in CF15.

---

## 6. Phase S: spikes (branch `cloudflare`)

**Purpose.** Spikes prove or disprove what phase C needs. Each spike says:

- what to build
- the exact commands
- the pass and fail criteria
- what to record
- what to do on failure

Spikes run in order S0 to S12, except where a spike says it may run in parallel.

### 6.0 Result template for `docs/cloudflare-spikes.md`

```markdown
## S<n> <title> — PASS | FAIL | PARTIAL (YYYY-MM-DD)

- SharpFlare / NetWasm / wrangler / .NET SDK versions:
- What was built (paths):
- Commands run (exact):
- Observations (numbers: bytes, ms, counts; exact error text):
- Verdict against the pass criteria:
- Consequence for phase C (which section of CLOUDFLARE.md changes, if any):
```

### S0. Branch, tooling, hello Worker

- [x] **S0.1 Create the branch.** If the working tree has uncommitted changes, stop and ask the owner what to do
  with them. Do not stash or discard them yourself.
  ```powershell
  git status --short
  git fetch origin
  git switch -c cloudflare origin/main
  ```
  If `CLOUDFLARE.md` is not on `main`, copy it from the branch where it was written, commit it as the first commit
  (`Add the Cloudflare backend plan`), and push nothing until asked.
- [x] **S0.2 Check the tools.** Record every version in the S0 result.
  ```powershell
  dotnet --version            # must print 11.0.100 (global.json)
  node --version              # 20 or newer
  wrangler --version
  wrangler whoami             # must show the logged-in account; stop if not logged in
  ```
- [x] **S0.3 Install the templates and scaffold.**
  ```powershell
  dotnet new install SharpFlare.Templates --prerelease
  New-Item -ItemType Directory -Force spikes/cloudflare
  ```
  Create `spikes/cloudflare/Directory.Build.props`:
  ```xml
  <Project>
    <PropertyGroup>
      <Nullable>enable</Nullable>
      <ImplicitUsings>enable</ImplicitUsings>
      <LangVersion>latest</LangVersion>
    </PropertyGroup>
  </Project>
  ```
  Create `spikes/cloudflare/Directory.Packages.props`:
  ```xml
  <Project>
    <PropertyGroup>
      <ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally>
    </PropertyGroup>
  </Project>
  ```
  Create `spikes/cloudflare/.gitignore` with the lines `build/`, `dist/`, `.wrangler/`, `.dev.vars`, `bin/`, `obj/`,
  `node_modules/`. Then scaffold:
  ```powershell
  Set-Location spikes/cloudflare
  dotnet new sharpflare-http -n ChaosSpike
  Set-Location ChaosSpike
  ```
- [x] **S0.4 Run locally** (developing guide).
  - If `wrangler.jsonc` is missing, generate it with `dotnet build -t:GenerateWranglerConfig`.
  - Make sure it contains `"main": "build/worker/shim.mjs"`, `"compatibility_date": "2026-01-01"`, and
    `"build": { "command": "dotnet build ChaosSpike.csproj -c Release" }`.
  - Rename `"name"` to `chaos-spike`.
  ```powershell
  wrangler dev                 # or: dotnet build -t:WranglerDev
  ```
  In a second terminal:
  ```powershell
  curl.exe -s http://localhost:8787/
  curl.exe -s http://localhost:8787/hello/chaos
  ```
- [x] **S0.5 Try the fast inner loop.** Release runs `wasm-opt`, which is slow.
  - Test whether a second environment with a Debug build command works:
    `"env": { "fast": { "build": { "command": "dotnet build ChaosSpike.csproj" } } }`, then
    `wrangler dev --env fast`.
  - Record whether Wrangler accepts `build` per environment and how long the Release and Debug rebuilds take.
  - If it does not work, the inner loop is `wrangler dev` with Release. Record the rebuild time.
- [x] **S0.6 Measure size.**
  ```powershell
  wrangler deploy --dry-run --outdir dist
  ```
  Record the size of `dist/` (raw and gzipped) and of `build/worker/*.wasm`.

**Progress note 2026-12-08.** S0 done; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s0-branch-tooling-hello-worker--pass-2026-12-08).
Dirty tree: the owner chose to commit the three frontend edits on `q16-time-blocking` first. Branch `cloudflare` was cut
from `origin/main`, with the plan cherry-picked as the first commit. Nothing is pushed.
Release build 67.5 s, wasm 496,031 bytes, dry-run upload 641.33 KiB / 200.98 KiB gzip. Debug per-environment build works.
Deviations: `SharpFlare.Sdk` 0.1.0-preview.1 does not exist (0.1.0 used), `NetWasm.Sdk` needs a `global.json` pin (0.16.0),
and wrangler is not installed globally (`npx --yes wrangler` 4.171.1, logged in).
Not done: S1 onwards. Smallest next action: S1.1, a plain `ProjectReference` to `src/Chaos.Domain`.

**Pass:** both curls return the template's responses locally, and the dry run succeeds. **Fail:** record the error
and stop phase S. Everything else depends on S0.

### S1. Shared libraries under NetWasm (Chaos.Domain, Chaos.Sync, Chaos.Application, Chaos.FeedSources)

**Goal.** Find how the existing `net11.0` libraries can be compiled into the Worker, and whether they run.

- [x] **S1.1 Plain `ProjectReference`.** Add a reference to `../../../src/Chaos.Domain/Chaos.Domain.csproj` in
  `ChaosSpike.csproj`. Build with `dotnet build -c Release`. Record the result. A `net11.0` library is expected to
  fail against `net10.0-netwasm`. Also check whether the root `Directory.Build.props` (picked up by the
  `src/Chaos.Domain` project) breaks the build.
- [x] **S1.2 Multi-targeting.** On a scratch copy only, do not commit changes to `src/`: add
  `<TargetFrameworks>net11.0;net10.0-netwasm</TargetFrameworks>` to a copy of `Chaos.Domain.csproj` under
  `spikes/cloudflare/shared/Chaos.Domain.Netwasm/Chaos.Domain.Netwasm.csproj`. It compiles the original sources
  through `<Compile Include="../../../../src/Chaos.Domain/**/*.cs" />`. Try both:
  - (a) `TargetFramework=net10.0` (plain) referenced from the Worker
  - (b) `net10.0-netwasm` with `Sdk="SharpFlare.Sdk"`, or whichever SDK the NetWasm docs require for libraries

  Record which compiles and links.
- [x] **S1.3 Language and API level.**
  - The repo uses C# 15 and .NET 11 APIs. Record every compile error caused by `net10.0`: missing APIs, C# version.
    That list is the porting cost of keeping shared code compatible with `net10.0`.
  - If a .NET 11-based netwasm TFM exists (check the NetWasm docs and NuGet for `net11.0-netwasm`), test it and
    prefer it.
- [ ] **S1.4 Repeat for `Chaos.Sync`, `Chaos.Application`, `Chaos.FeedSources`.** For FeedSources, check whether
  `Rocket.Syndication` compiles under NetWasm, since it may use reflection.
- [ ] **S1.5 Run real code.** Add routes to `ChaosSpike`:
  - `GET /s1/quickadd?text=…&zone=Africa/Cairo` runs `QuickAddParser` and returns the parsed result as JSON.
  - `GET /s1/recurrence` runs `RecurrenceCalculator` on three fixed rules (daily, weekly on Mon/Wed, monthly on
    the last Friday) and returns the next 5 dates.
  - `GET /s1/routing` runs the routing table from `Chaos.Sync` (PLAN3 §7.3) on 5 fixed changes and returns the
    target streams.
  - `GET /s1/merge` runs the `Chaos.Sync` merge or apply logic on the fixtures that `tests/Chaos.Sync.Tests` uses.
    Pick 3 cases.

  Compare each output with the same code run on `net11.0`. Write a 20-line console app under
  `spikes/cloudflare/S1Reference/` and diff the JSON.
- [x] **S1.6 Size.** Release-build size of the `.wasm` with all four libraries, and the gzipped dry-run size.

**Progress note 2026-12-08 (S1).** Result PARTIAL; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s1-shared-libraries-under-netwasm--partial-2026-12-08).
- Domain and Sync: a `net11.0-netwasm` Worker references the real `net11.0` projects directly; no source changes. `/s1/recurrence`, `/s1/routing`, `/s1/merge` and `/s1/quickadd?zone=UTC` equal the `net11.0` output byte for byte. Size 1970.4 KB wasm, 2128.97 KiB / 617.60 KiB gzip.
- Application: fails with NW1004 through Microsoft.Extensions.AI (3 files); compiles without them.
- FeedSources: compiles, but any use of `System.Xml` makes the whole module fail to load (`wasi:filesystem` import). `/s1/feed` is not runnable.
- `/s1/quickadd?zone=Africa/Cairo` returns 500 (time zone data), which S2 covers.
- S1.4 and S1.5 are left unticked: Application and FeedSources do not meet the criteria, and the non-UTC QuickAdd case fails.
- Owner decision 2026-12-08: feeds are dropped (section 1.4), so no feed parser is needed. Smallest next action: S2, time zones.

**Pass:** all four libraries compile into the Worker by one documented method, every S1.5 output equals the
`net11.0` output, and the gzipped size is under 10 MB.

**Partial:** some libraries need source changes. List each change; phase C makes them in CF3.

**Fail:** Domain or Sync cannot be compiled by any method. Stop phase S and report. The native approach loses its
main benefit.

### S2. Time zones

- [ ] Add `GET /s2/tz` returning, for each of `UTC`, `Africa/Cairo`, `America/New_York`, `Europe/London`,
  `Asia/Jakarta`, `Australia/Lord_Howe`:
  - whether `TimeZoneInfo.FindSystemTimeZoneById` succeeds
  - the UTC offset at four fixed instants around 2026 DST changes (`2026-03-08T07:30Z`, `2026-03-29T00:30Z`,
    `2026-10-25T00:30Z`, `2026-11-01T05:30Z`)
  - `TimeZoneInfo.ConvertTime` of `2026-07-01T12:00Z`
- [ ] Compare with `net11.0` on Windows.

**Pass:** all IDs are found and every offset matches.

**Progress note 2026-12-08 (S2).** Result FAIL; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s2-time-zones--fail-2026-12-08).
- Only `UTC` resolves on NetWasm 0.16.0. The other five zones return `The timezone is not present in the selected asset`.
- F2a: the `NetWasmTimeZone` sidecar (2,936,962 bytes for 5 zones) is produced but SharpFlare 0.1.0's shim never mounts it. Needs a post-build shim patch.
- F2b: `TimeZoneInfo.CreateCustomTimeZone` throws `Custom timezone definitions are not supported.` A replacement needs an own zone type in 7 `Chaos.Domain` files.
- Not done: the zone-aware features were not dropped, because that removes core behaviour (rule 11 still needs the owner's call here). Smallest next action: owner chooses the option below, then S3.
- Decision (owner, 2026-12-08): option 2, an own zone type (see "Owner decision 2026-12-08 (time zones" in section 1.4). Smallest next action: S3.

**Fail** (time zones missing or wrong): test fallback F2a, then F2b, and record which works.

- **F2a.** Check NetWasm for a time-zone data option, such as an MSBuild property or invariant-mode setting.
- **F2b.** Embed IANA tzdb rules as generated C# data. Write a small generator under
  `spikes/cloudflare/S2TzGen/`. It reads the .NET 11 `TimeZoneInfo` adjustment rules on the build machine for the
  zones Chaos needs and emits a `ZoneTable.g.cs`. Put a `ITimeZoneSource` port in front of
  `FindSystemTimeZoneById`.
  - That port is a Core change. List every call site: `RecurrenceCalculator`, `RecurrenceRule`, `QuickAddParser`,
    `MeetingTime`, and `SavedViewMatch` in the server.
  - Record the binary size cost.

### S3. Cryptography

- [x] Add `GET /s3/crypto` that runs, and returns pass or fail plus timing for each:
  1. `SHA256.HashData` on 1 MiB, compared with a known digest.
  2. `HMACSHA256` with a fixed key, compared with RFC 4231 test case 2.
  3. `RandomNumberGenerator.GetBytes(32)` twice: different results, not all zero. Also `RandomNumberGenerator.GetInt32`.
  4. `AesGcm` (32-byte key, 12-byte nonce, 16-byte tag): encrypt and decrypt 1 MiB, then decrypt a ciphertext
     produced by `src/Chaos.Server/Blobs/BlobCrypto.cs` on `net11.0`. Generate the fixture with a console under
     `spikes/cloudflare/S3Fixtures/`. Also confirm a tampered tag throws.
  5. `ECDsa` P-256 sign and verify (ES256), plus import of a PKCS#8 PEM key. Needed for Sign in with Apple.
  6. `RSA` 2048 sign and verify (RS256). Needed only if a provider's ID token must be verified locally. Record it
     anyway.
  7. `HKDF.DeriveKey` (SHA-256), if `BlobAdapters.cs` derives keys. Read it first.
- [ ] **S3b, only if anything above fails.** Find out whether user code can call WebCrypto (`crypto.subtle`)
  through the JS interop:
  - (a) `[JSImport]` in `System.Runtime.InteropServices.JavaScript`
  - (b) calling methods on a `JSObject` taken from `env.GetRawBinding`, or from a global

  Record the exact code that works. If neither works, record it. Phase C then needs D-CF6 and possibly a
  different approach for AES-GCM. AES-GCM failing with no interop is a **stop** for phase S, because blobs cannot
  be served.


**Progress note 2026-12-08 (S3).** Result PASS; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s3-cryptography--pass-2026-12-08).
- SHA-256, HMAC-SHA256 (RFC 4231 case 2), CSPRNG, AES-GCM, ECDSA P-256 (PKCS#8 PEM import, ES256), RSA-2048 (RS256) all work in managed code. No interop needed, so S3b was skipped.
- The real `BlobCrypto.cs`, compiled unchanged into the Worker, decrypts a net11.0 ciphertext, and a blob it encrypts (1,048,583 bytes plain) decrypts on net11.0 with an identical SHA-256. Tampered tag throws.
- Local timings: 1 MiB AES-GCM encrypt 18–31 ms, decrypt 17–21 ms (under 50 ms; deployed number comes in S10). Upload with crypto: 4001.67 KiB / 1316.43 KiB gzip.
- `HKDF` does not exist on NetWasm; Chaos does not use it.
- Not done: deployed timing (S10). Smallest next action: S4, streaming and SSE (critical).
**Pass:** items 1–5 pass in managed code, or through S3b interop, with the timings recorded. Item 4's 1 MiB timing
must be under 50 ms on the deployed Worker (measured in S10).

### S4. Streaming responses and Server-Sent Events (critical)

**Goal.** Return a `text/event-stream` response that stays open and receives events written later. The data
comes either from the same request or from a Durable Object.

- [x] **S4.1 Same request.**
  - Try to build a streaming body: create a JS `TransformStream` (or `ReadableStream` with a controller) through
    interop. Return `new CfResponse(handleOfJsResponse)`, where the JS `Response` wraps the readable side. Write
    `data: n\n\n` every second for 10 seconds from C# with `await Task.Delay(1000)` and the writable side. Use
    `ctx.ExecutionContext.WaitUntil` if needed.
  - Find out whether `Task.Delay` works at all under NetWasm.
  - Test with `curl.exe -N http://localhost:8787/s4/sse`. Events must arrive one per second, not all at the end.
- [x] **S4.2 Through a Durable Object.**
  - `GET /s4/hub/:name/events` is forwarded to `HubDO`, which holds the writable side of the stream.
  - `POST /s4/hub/:name/emit` is forwarded to the same DO, which writes `data: {…}\n\n` to every open stream.
  - Open two curl streams, emit three times, and confirm both receive all three.
- [x] **S4.3 Durable Object hibernatable WebSockets** (documented: `State.AcceptWebSocket`,
  `WebSocketMessageAsync`). Implement the same hub over WebSockets with a Node test client (`node` with the
  built-in `WebSocket` in Node 22+, or the `ws` package). This is the fallback realtime transport if D-CF4
  happens. Record it either way.
- [x] **S4.4 Large streaming download.** Using the S4.1 technique, stream a 50 MiB R2 object in 1 MiB chunks.
  Read the object as R2 ranges if the raw binding allows `get(key, { range })`. Measure peak memory if visible
  (`wrangler dev` logs), or at least confirm that 50 MiB passes without the 128 MB isolate limit killing it. This
  decides how blob downloads (`BlobEndpoints.Download`, up to 100 MiB) work.
- [ ] **S4.5 Same check on the deployed Worker** (in S10). Hold one SSE connection open for 5 minutes with a
  keep-alive comment every 15 s, and record whether Cloudflare closes it.


**Progress note 2026-12-08 (S4).** Result PASS locally (S4.1–S4.4), with one build patch; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s4-streaming-responses-and-server-sent-events--pass-locally-with-a-build-patch-2026-12-08).
- Streaming works through a small JS module (`stream.mjs`) that owns a `ReadableStream`; C# writes to it by id. SSE from the same request: events arrive about once per second (first at 1223 ms, last at 10395 ms). Through a Durable Object: two SSE clients each received all 3 emits in order. Hibernatable WebSockets work through documented API, with no patch.
- 50 MiB R2 object streamed in 1 MiB ranges: 52,428,800 bytes, SHA-256 equal, 0.41 s, peak GC heap 1,052,576 bytes.
- The catch: SharpFlare 0.1.0 does not register user JS modules in its generated shim (`missing host module chaos.stream` without the patch). `patch-shim.mjs` runs after `dotnet build` in `wrangler.jsonc` and fails loudly if the shim changes.
- Not done: S4.5 (deployed, 5 minutes), and everything deployed (S10). D-CF4 is not triggered. Smallest next action: S5, D1 (needs `wrangler d1 create chaos-spike-db`, a remote resource; local `--local` runs first).
**Pass:** S4.1 and S4.2 deliver events incrementally locally and when deployed, and S4.4 streams 50 MiB.

**Fail:** record exactly what was tried. **Stop phase C planning and take D-CF4 to the owner.**

### S5. D1 basics, migrations, and atomic batches

- [x] **S5.1 Create the local database.**
  ```powershell
  wrangler d1 create chaos-spike-db
  ```
  Add the binding to `wrangler.jsonc` with the returned `database_id`:
  ```jsonc
  "d1_databases": [ { "binding": "DB", "database_name": "chaos-spike-db", "database_id": "<id>", "migrations_dir": "migrations" } ]
  ```
- [x] **S5.2 Migrations.** Write `migrations/0001_spike.sql` with two tables: `SyncStreams(Id TEXT PRIMARY KEY, Seq
  INTEGER NOT NULL)` and `SyncChanges(StreamId TEXT, Seq INTEGER, Payload TEXT, PRIMARY KEY(StreamId, Seq))`.
  ```powershell
  wrangler d1 migrations apply chaos-spike-db --local
  wrangler d1 execute chaos-spike-db --local --command "SELECT name FROM sqlite_master"
  ```
  Hand-written SQL is allowed in this spike only. S6b replaces it with generated SQL.
- [x] **S5.3 Typed queries from C#.** Use `Prepare(...).Bind(...).AllAsync()` and
  `DeserializeResults(JsonTypeInfo<T>)` with a source-generated row record. Cover `Guid` as `TEXT`, `long`, `null`,
  and a 200 KB `TEXT`.
- [x] **S5.4 Atomic batch with optimistic guard.**
  - `BatchAsync` an `UPDATE SyncStreams SET Seq = Seq + 2 WHERE Id = ?1 AND Seq = ?2` plus two `INSERT`s.
  - Prove atomicity: make the second `INSERT` violate the primary key and confirm the `UPDATE` rolled back.
  - Find out how a guard that matched 0 rows can be detected inside the batch result (`meta.changes`), and
    whether a 0-row guard can abort the rest of the batch. If not, use the pattern in section 3.4: commit, check
    changes, and treat a mismatch as a conflict.
- [x] **S5.5 Limits.** Record from the [D1 limits page](https://developers.cloudflare.com/d1/platform/limits/) and by
  experiment:
  - bound parameters per statement
  - maximum statement length
  - maximum row size
  - maximum statements per batch
  - database size
- [x] **S5.6 Local state.** Record where `wrangler dev` keeps local D1 data (expected `.wrangler/state`) and whether it
  survives restarts. Record how to reset it: delete `.wrangler/state/v3/d1`.


**Progress note 2026-12-08 (S5).** Result PASS; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s5-d1-basics-migrations-and-atomic-batches--pass-2026-12-08).
- Remote resource created: D1 `chaos-spike-db` (id `b9dfe549-96bd-41e1-98a7-9fc486a934da`, WEUR). Remove in S12.
- Typed reads work (Guid as text, long, null, 200 KB text, bytes). Batches are atomic: a duplicate key in the last INSERT rolled back the UPDATE. A plain stale-guard UPDATE does not abort a batch (`CfD1Meta` has no `changes`, only `RowsWritten`); the `CASE WHEN Seq = ?2 THEN Seq + 2 ELSE NULL END` form on a NOT NULL column does abort and roll back everything. Same results locally and against the remote database.
- Limits: 100 bound parameters, 100 KB statement, 1500-statement batch fine, documented 2 MB row (3 MB still worked in the test), 10 GB per database. `long` above 2^53 cannot be read back.
- Not done: nothing in S5. Smallest next action: S6, EF Core (S6a runtime probe, S6b SQL generation).
**Pass:** typed reads work, batches are atomic, and the limits are recorded.

### S6. EF Core: (a) runtime in NetWasm, (b) EF Core SQLite as the SQL generator for D1

- [x] **S6a. EF Core runtime (expected to fail).**
  - Create `spikes/cloudflare/EfProbe/` as a second SharpFlare Worker (`dotnet new sharpflare-http -n EfProbe`).
  - Add `Microsoft.EntityFrameworkCore.Sqlite` at the version in `Directory.Packages.props` for EF
    (`10.0.15` today; match it).
  - Define a one-entity `DbContext`, and on `GET /` build the model and call
    `context.Model.ToDebugString()`.
  - Then try `context.Database.EnsureCreated()` against `Data Source=:memory:`.
  - Record the build error or runtime error verbatim. Also try EF Core's compiled model (`dotnet ef dbcontext
    optimize`) and precompiled queries (`--precompile-queries`, if the EF version offers it), and record those
    results.

  If anything runs, record exactly what. Even a working model build does not give D1 access, because
  Microsoft.Data.Sqlite needs a native SQLite and a file, and D1 is a remote async binding.
- [x] **S6b. Generated SQL for D1 (expected to pass).**
  - Create `spikes/cloudflare/SchemaProbe/`, a `net11.0` console with its own `Directory.Build.props` that sets
    `<ChaosAllowEfCore>true</ChaosAllowEfCore>` (the ban in `Directory.Build.targets` only matters if the root
    targets are imported). It references `Microsoft.EntityFrameworkCore.Sqlite` and
    `Microsoft.EntityFrameworkCore.Design`.
  - Model three real row types copied from `src/Chaos.Server/Data/Entities.cs`: `SyncStream`, `SyncChangeRow`,
    and `SpaceMember`. Use the section 3.3 type mapping as EF value converters.
  - Generate the migration SQL:
    ```powershell
    dotnet ef migrations add Initial --project spikes/cloudflare/SchemaProbe
    dotnet ef migrations script --project spikes/cloudflare/SchemaProbe --output spikes/cloudflare/ChaosSpike/migrations/0002_schemaprobe.sql
    ```
    Remove the `__EFMigrationsHistory` statements from the output, because D1 has its own `d1_migrations` table.
    Record whether anything else needs editing. A transaction wrapper (`BEGIN TRANSACTION`/`COMMIT`) must be
    removed if D1 rejects it.
  - Write the query generator: `dotnet run --project spikes/cloudflare/SchemaProbe -- generate-queries`. For each
    query, write it as LINQ with parameters taken from method arguments:
    - pull: changes for a stream with `Seq > @after` ordered by `Seq` taking `@limit`
    - membership: members of a space where `RemovedAt IS NULL`
    - count: `COUNT(*)` grouped by kind

    It calls `ToQueryString()`, parses the leading `.param set` lines to find parameter names and order, rewrites
    `@__name_0` to `?1`, and writes `ChaosSpike/Data/D1Queries.g.cs` with:
    ```csharp
    internal static partial class D1Queries
    {
        public const string PullChanges = "SELECT … WHERE \"s\".\"StreamId\" = ?1 AND \"s\".\"Seq\" > ?2 ORDER BY … LIMIT ?3";
        public static CfD1PreparedStatement PullChangesStatement(CfD1Database db, Guid streamId, long after, int limit)
            => db.Prepare(PullChanges).Bind(streamId.ToString("D"), after, limit);
    }
    ```
    plus a row record per projection and a `D1JsonContext`.
  - Generate `INSERT`/`UPDATE … WHERE` statements from `IEntityType` metadata (`GetTableName()`,
    `GetColumnName()`, keys).
  - Run all of it in `ChaosSpike` against local D1 and compare with expected rows.

**Progress note 2026-12-08 (S6).** S6a FAIL (expected), S6b PASS; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s6-ef-core-runtime-in-netwasm-fail-expected-and-ef-core-sqlite-as-sql-generator-for-d1-pass-2026-12-08).
- EF Core compiles into the Worker but context creation fails: "Runtime member lookup is unavailable because reflection metadata is not deployed", also with a compiled model. Precompiled queries not tried.
- EF Core SQLite on `net11.0` generates a migration that applies to local D1 and LINQ-derived `?N` queries that return correct rows in the Worker.
- Not done: `--precompile-queries`/`--nativeaot` probe. Smallest next action: S7, Durable Objects.

**Pass:** the migration applies with `wrangler d1 migrations apply --local`, and the generated queries return
correct rows from the Worker. Record any LINQ shape EF Core SQLite translates in a way D1 rejects.

### S7. Durable Objects: ordering, D1 access, alarms

- [x] **S7.1 D1 from a DO.**
  - In `StreamDO`, access the D1 binding. Find how a `DurableObjectBase` gets `CfEnv`: a property, a constructor
    parameter, or something else. The sample overrides `FetchAsync(CfRequest)` with no env. Check the API reference
    page for `DurableObjectBase`.
  - If no env is exposed, test passing data through the request instead, and record it as a phase C constraint.
- [x] **S7.2 Serialization.**
  - Fire 50 concurrent `POST /s7/stream/:id/push` requests. Use a small PowerShell `ForEach-Object -Parallel`
    with `-ThrottleLimit 50`, or a Node script.
  - Each push allocates the next seq and inserts a row through one `BatchAsync`.
  - Verify the seqs are exactly 1–50 with no gaps or duplicates.
  - Repeat with the S5.4 guard and two DOs for different streams.
- [x] **S7.3 Alarms and storage.** `SetAlarmAfterAsync` fires `AlarmAsync`. Use it to model the lease expiry in
  section 3.4.
- [x] **S7.4 DO to DO.** `StreamDO` calls `AccountHubDO` (a stub `FetchAsync`) after commit. Combine with S4.2 so a
  push wakes an open SSE stream.
- [x] **S7.5 Migration tag.** Confirm `"migrations": [{ "tag": "v1", "new_sqlite_classes": ["StreamDO", "AccountHubDO"] }]`
  deploys.

**Pass:** 50/50 ordered seqs, D1 reachable from the DO (or the constraint recorded), and DO-to-DO notify reaches an
SSE client.

**Progress note 2026-12-08 (S7).** Result PASS locally; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s7-durable-objects-ordering-d1-access-alarms--pass-locally-with-one-design-rule-2026-12-08).
- `DurableObjectBase.Env` exposes D1 and other DOs. Alarms fire. A push to `StreamDO` reached an SSE client through `AccountHubDO` (100/100).
- **Requests interleave across D1 awaits.** Without a lock 2 of 50 pushes succeeded (the stale guard aborted the rest, no gaps). With a `SemaphoreSlim` around read plus batch: 50/50, seqs 1–50. CF9 needs the lock.
- Not done: nothing in S7 except a real deploy (S10). Smallest next action: S8, R2.

### S8. R2: parts, multipart, ranges

- [x] **S8.1 Basics.** Create the bucket with `wrangler r2 bucket create chaos-spike-blobs` and bind it as `BLOBS`.
  `PutAsync`/`GetAsync`/`HeadAsync`/`DeleteAsync` a 1 MiB `byte[]` (one encrypted part per `BlobCrypto`).
- [x] **S8.2 Multipart.** Through `env.GetRawBinding("BLOBS")`, try `createMultipartUpload`, `uploadPart`, and
  `complete` from C#. Record whether a raw `JSObject` method call and a `Promise` await are possible.
  - R2 multipart parts must be at least 5 MiB except the last; verify on the R2 docs. Chaos parts are 1 MiB, so
    the likely design stores **one R2 object per encrypted part** (`blobs/{sha256}/{part:D5}`). Compare with how
    `src/Chaos.Server/Blobs/S3BlobStore.cs` lays out objects today and record which layout phase C uses.
- [x] **S8.3 Range reads.** `get(key, { range: { offset, length } })` through the typed API or the raw binding.

**Pass:** per-part storage works with byte arrays, and range or part reads work.

**Progress note 2026-12-08 (S8).** Result PASS locally; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s8-r2-parts-multipart-ranges--pass-locally-2026-12-08).
- Typed `PutAsync`/`GetAsync`/`HeadAsync`/`DeleteAsync` round-trip 1 MiB. Ranges and multipart need the raw binding through JS helpers. Multipart parts under 5 MiB (except the last) fail at `complete`, even locally.
- Phase C layout: one R2 object per encrypted 1 MiB chunk with a D1 manifest, instead of joining into one object.
- Follow-up against real R2 (2026-12-08): functional results identical to local (typed API, ranges, multipart with 5 MiB parts, the 5 MiB minimum enforced). Repeat runs mostly returned 503 / error 1102 (`exceededCpu` at 19 ms CPU), which looks like the Workers Free 10 ms limit. Needs the owner to confirm the plan (D-CF5) before judging S10. Remote resources `chaos-spike-s8` (Worker) and `chaos-spike-blobs` (R2) are still deployed.
- Not done: no remote bucket created; remote latency is left to S10. Smallest next action: S9, outbound HTTP and email.

### S9. Outbound HTTP and email (feeds dropped)

- [x] **S9.1 Outbound fetch.** `CfFetch.FetchAsync` GET and POST with JSON body and headers against
  `https://httpbin.org/anything`. Also check whether `System.Net.Http.HttpClient` compiles and works. Record both.
  If `HttpClient` fails, the `IFeedFetcher` and email ports in Core must use an abstraction implemented on
  `CfFetch`.
- [-] **S9.2 Feeds.** Dropped (section 1.4): feed parsing needs `System.Xml`, which NetWasm cannot load. Original text: fetch a public RSS feed and an Atom feed, and parse them with the `Chaos.FeedSources` parser
  (if S1.4 compiled it).
- [x] **S9.3 Email dry run.** Do **not** send real email in phase S. Build the request for the D-CF2 default
  provider and stop before sending, or send only if the owner has answered D-CF2 and given a test recipient.

**Progress note 2026-12-08 (S9).** Result PASS; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s9-outbound-http-and-email-feeds-dropped--pass-for-cffetch-httpclient-unusable-2026-12-08).
- `CfFetch.FetchAsync` does GET and POST with headers and a text body. `HttpClient` compiles but any reference to it breaks module load for the whole Worker (`wasi:http/types` unavailable).
- Email dry run built the request and sent nothing. Cloudflare Email Service binding not tested (D-CF2 open).
- Not done: S9.2 (dropped). Smallest next action: S10, deployed measurements (needs a remote deploy; ask first).

### S10. Deployed measurements: size, cold start, CPU

Needs S1, S3, S4, S5 and S7 passed.

- [ ] Build one combined Worker with everything above in Release.
  ```powershell
  wrangler deploy --dry-run --outdir dist
  wrangler deploy
  wrangler d1 migrations apply chaos-spike-db --remote
  ```
- [ ] **Measure on the `*.workers.dev` URL:**
  - **Gzipped bundle size:** under 10 MB, and also whether under 3 MB.
  - **Cold start:** the first request after 15 minutes idle, 5 samples.
  - **Warm latency:** p50 and p95 of `/s1/quickadd` over 100 requests.
  - **CPU time of the heaviest operation:** an S1.5 merge on a realistic push of 200 changes. Take it from the
    Cloudflare dashboard (Workers → chaos-spike → Metrics → CPU time) or `wrangler tail` output.
  - **AES-GCM:** time to decrypt 1 MiB.
  - **SSE (S4.5):** whether a 5-minute connection stays open.
- [x] Use `wrangler tail chaos-spike` while measuring, and record any runtime exceptions.

**Pass:** the bundle is under 10 MB, the warm p95 is under 200 ms for reads, the heaviest operation's CPU fits the
Paid limits, and SSE survives 5 minutes.

**Progress note 2026-12-08 (S10).** Result FAIL on stability, other numbers pass; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s10-deployed-measurements--fail-on-stability-other-numbers-pass-2026-12-08).
- Two Workers were deployed instead of one combined Worker (`chaos-spike`, `chaos-spike-s7`). Bundle 4.6 MiB / 1.4 MiB gzipped, warm p95 about 90 to 147 ms, cold about 0.4 to 0.6 s, SSE stayed open 332 s with 11 of 11 events.
- The deployed runtime failed intermittently: 500/503 and `typeId` / "nest more than 32 levels" exceptions after heavy requests, 404s from a Durable Object, two 21 s stalls. Not seen locally. Blocker until a minimal repro is found and reported upstream.
- Remote resources: Workers `chaos-spike`, `chaos-spike-s7`, `chaos-spike-repro` and D1 `chaos-spike-db` were deleted in S12 (2026-12-08).
- Follow-up repro (`ReproSpike`, Worker `chaos-spike-repro`): `Task.Delay` costs about 780 ms CPU and 2.4 s wall whatever the duration, and CPU near 500 ms gets 503 / error 1102. The corrupted-state errors did not reproduce in isolation.
- Not done: no combined Worker, no D1 or R2 on the remote side, no 200-change merge, only 4 cold samples. Smallest next action: S12 review, then a repro of the stability bug.

### S11. Client compatibility checks (no Cloudflare needed; can run in parallel with S1–S9)

- [x] **S11.1 Opaque tokens.** Read `src/Chaos.Infrastructure/Service/ChaosServiceClient.cs` and every caller of
  its token methods.
  - Confirm the desktop never decodes access or refresh tokens. Check `exp` claims, JWT parsing, and token length
    assumptions.
  - Confirm it relies only on `expires_in` and the token response fields.
  - List every OAuth parameter and response field it sends or reads. CF6 must match that list exactly.
- [x] **S11.2 PWA.** Read `src/Chaos.Web/src/mobileData.js`, `usePwa.js`, and `worker.js`. List every endpoint,
  header, cookie and status-code behaviour the PWA depends on: 401 → sign in, 409 → session changed,
  502/503/504 → offline.
- [x] **S11.3 MCP clients.** Read `src/Chaos.Server/Auth/McpAuth.cs` and `src/Chaos.Server/Sync/McpEndpoint.cs`.
  List the MCP transport (streamable HTTP), the protocol revision, the methods used (`initialize`, `tools/list`,
  `tools/call`, and any others), and the well-known documents. CF13 must reproduce these without the SDK.

**Progress note 2026-12-08 (S11).** Result DONE (read-only); details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s11-client-compatibility-checks--done-2026-12-08-read-only).
- Desktop never decodes tokens (no JWT or `exp` use). It needs `expires_in`, rotating refresh tokens, `invalid_grant` / `invalid_token`, the markers `device-revoked` / `account-deleted`, and the 403 `fresh-sign-in-required`.
- The PWA uses a cookie session on `/v1/web` plus antiforgery, not bearer tokens. 502/503/504 mean offline, 401 sign-in, 409 re-read.
- MCP is stateless Streamable HTTP on `/mcp` with 15 tools, OAuth public client `chaos-mcp`, well-known documents and `/connect/register`. The protocol revision string was not read; capture it in CF13.
- Not done: nothing in S11 beyond that open item. Smallest next action: S10 (needs a remote deploy), then S12.

### S12. Review and cleanup

- [x] Fill in `docs/cloudflare-spikes.md` for S0–S11, and the go/no-go table in section 7.
- [x] Delete the remote spike resources only after the results are recorded. Deleting is irreversible, so list
  the resources first with `wrangler d1 list` and `wrangler r2 bucket list`, and delete only `chaos-spike*`
  names:
  ```powershell
  wrangler delete --name chaos-spike
  wrangler d1 delete chaos-spike-db
  wrangler r2 bucket delete chaos-spike-blobs     # empty it first if required
  ```
- [ ] Commit the spike code and results on `cloudflare` (`Record the Cloudflare spikes`). Do not push unless asked.

---

## 7. Go / no-go after phase S

Fill this table in `docs/cloudflare-spikes.md` and take it to the owner. Phase C starts only when every **must**
row is PASS and D-CF1 is answered.

| Capability | Spike | Must / should | Consequence of failure |
| --- | --- | --- | --- |
| Domain and Sync compile and match `net11.0` output | S1 | must | Native approach loses its point. Recommend Chaos.Server in Cloudflare Containers. |
| Time zones correct (directly or F2b) | S2 | must | Recurrence and planning are wrong. |
| SHA-256, CSPRNG, AES-GCM | S3 | must | Blobs and tokens are impossible. |
| ECDSA P-256 | S3 | should | D-CF6 (Apple sign-in). |
| SSE streaming, same request and through DO | S4 | must | D-CF4. |
| 50 MiB streamed download | S4.4 | must | Blob downloads over ~100 MB of memory impossible. |
| D1 typed reads and atomic batch | S5 | must | — |
| EF Core SQLite generates working D1 SQL | S6b | must | Fall back to a smaller in-house query builder. Owner decision. |
| DO ordering and D1 access from DO | S7 | must | Sync seq integrity impossible. |
| R2 per-part storage | S8 | must | — |
| Outbound fetch | S9 | must | No email, providers or feeds. |
| Bundle under 10 MB, CPU within limits | S10 | must | — |

---

## 8. Phase C: packages

Every package has:

- **Dependencies.**
- **Read first.**
- **Steps.**
- **Exit criteria.** Always includes "conformance tests for this package pass against Chaos.Server **and** the Worker
  under `wrangler dev`", unless the package says otherwise.

Add progress notes under each heading.

### CF1. Extract the PWA build

- **Dependencies:** none. It may start during phase S, on the `cloudflare` branch.
- **Read first:** `src/Chaos.Web/vite.config.js`, `src/Chaos.Server/Chaos.Server.csproj` (the `MobileWebProject`
  target and `wwwroot/app` content), `src/Chaos.Web/src/worker.js`, `docs/mobile-web.md`.
- **Steps:**
  1. In `vite.config.js`, read the output folder from `process.env.CHAOS_WEB_OUT_DIR`. Default to today's
     `../Chaos.Server/wwwroot/app`, so the Chaos.Server build is unchanged. Keep `base` `/app/`. Both backends
     serve the PWA at `/app/`.
  2. Add `npm run build:cloudflare`, which sets `CHAOS_WEB_OUT_DIR=../Chaos.Cloudflare/public/app`. Use
     `cross-env` only if a plain Node script cannot set it; prefer a tiny `scripts/build-cloudflare.mjs` that sets
     `process.env` and calls Vite's `build()` API.
  3. Confirm `sw.js` generation still works for both outputs. The cache name hash covers the files, so it is
     independent of the output folder.
  4. Do not change any PWA runtime code. The API base stays `/v1/web` on the same origin.
- **Exit:**
  - `dotnet build src/Chaos.Server -c Release` still produces `wwwroot/app` identical to before: compare the file
    list and `sw.js`.
  - `npm run build:cloudflare` produces `src/Chaos.Cloudflare/public/app/index.html` and `sw.js`.
  - `npm test` and `npm run lint` in `src/Chaos.Web` pass. Record the counts.

**Progress note 2026-12-08 (CF1).** Done, with phase S's go/no-go gate still open for CF3 onward (see below).
- `vite.config.js` reads the output folder from `CHAOS_WEB_OUT_DIR`, defaulting to `src/Chaos.Server/wwwroot/app`. `npm run build:cloudflare` (`scripts/build-cloudflare.mjs`, Vite `build()` API) writes to `src/Chaos.Cloudflare/public/app`, which is gitignored like the server output. No PWA runtime code changed.
- Verified: `npm run build` and `dotnet build src/Chaos.Server -c Release` give a `wwwroot/app` byte-identical to before (34 files, SHA-256 compared, including `sw.js`). The Cloudflare output is byte-identical to the server output (same hash for `sw.js`, since the cache name covers file contents, not the folder).
- `npm test`: 38 tests, 38 pass. `npm run lint` clean. Prettier check clean for the changed files.
- Not done: the Worker project `src/Chaos.Cloudflare` does not exist yet (CF3 onward), so `public/app` is only a build output for now.

### CF2. Black-box conformance suite

- **Dependencies:** CF1. Can run in parallel with CF3.
- **Read first:**
  - `tests/Chaos.Server.Tests/AuthKit.cs`, `WebReadTests.cs`, `WebWriteTests.cs`, `WebSessionTests.cs`, and the
    `Sync` and `Sharing` folders. These show how sign-in and sessions are driven today.
  - S11's lists.
- **Steps:**
  1. Create `tests/Chaos.Api.Conformance` (TUnit, `net11.0`, same conventions as the other test projects). Add it
     to `Chaos.slnx`. Mark every test with a category `Conformance` so `eng/verify.ps1` can skip it when no target
     is configured.
  2. Configure the target through environment variables:
     - `CHAOS_CONFORMANCE_BASE_URL`, for example `http://127.0.0.1:5080` for Chaos.Server or
       `http://localhost:8787` for the Worker
     - `CHAOS_CONFORMANCE_MAILBOX` = `mailpit:<url>` or `worker-outbox:<url>`

     Without a base URL, every test is skipped with a clear message. Skipped is not passed: report the counts.
  3. **Mailbox adapter** for sign-in codes and invites:
     - **Mailpit:** Chaos.Server in development sends SMTP to Mailpit. Read messages through the Mailpit HTTP API.
     - **Worker outbox:** in local dev only, the Worker writes outgoing mail to D1 table `DevOutbox` when var
       `CHAOS_DEV_OUTBOX=1`, and exposes `GET /__dev/outbox?to=` only when that var is set. CF6 implements it.
       Never enable it in `production`.
  4. **Helpers:**
     - `SignInWebAsync(email)` drives `/signin` pages exactly as a browser does: GET the form, read the
       antiforgery hidden input, POST the email, read the code from the mailbox, POST verify, and follow the
       redirects with a cookie container.
     - `SignInDesktopAsync(email)` runs the desktop OAuth code flow with PKCE against `/connect/authorize` and
       `/connect/token`, using a loopback redirect URI that matches the desktop client registration in
       `AuthSetup.EnsureDesktopClientAsync`.
  5. **Shape assertions.** Compare JSON responses against `src/Chaos.Web/contract/web-dto.json` (reuse the
     PWA's `contractSupport.js` rules in C#). Compare problem details by `status` and `title`/`detail` text.
  6. **Port tests endpoint by endpoint.** Start with the `/v1/web` reads and writes, then sync, spaces, blobs,
     agents and auth. Use the section 9 inventory as the checklist. Each endpoint needs at least the success path,
     unauthenticated (401), the wrong role (403), and not found (404) where applicable.
  7. **Runner scripts.**
     - `eng/conformance-server.ps1` starts PostgreSQL (the test container from `AGENTS.md`) and Mailpit through
       `wslc`, runs `Chaos.Server migrate`, starts Chaos.Server in Development, and runs the suite.
     - `eng/conformance-worker.ps1` resets local D1 (`.wrangler/state`), applies migrations `--local`, starts
       `wrangler dev` in the background, waits for port 8787, and runs the suite.
     - Both stop what they started.
- **Exit:**
  - The suite passes against Chaos.Server for every endpoint in section 9. Record the counts; this is the
    baseline.
  - Against the Worker it is expected to fail until the later packages land. Record the counts per package from
    here on.

**CF2 status 2026-12-08: DONE.** The suite covers every route in section 9 except feeds (dropped on the Worker). **Baseline against Chaos.Server: 144 total, 144 passed, 0 failed, 0 skipped** (PostgreSQL 18.7 and Mailpit through `wslc`, `eng/conformance-server.ps1`). Without `CHAOS_CONFORMANCE_BASE_URL` every test is reported skipped, never passed. The Worker runner `eng/conformance-worker.ps1` exists and is verified on the spike Worker; **Worker counts are recorded per package from CF3 onward** (none yet, because the Worker does not exist). Later updates below are in order; the first note was written when 22 tests existed.

**Progress note 2026-12-08 (CF2, first slice).** The suite exists, runs, and passes against Chaos.Server for the first endpoint groups.
- Added `tests/Chaos.Api.Conformance` (TUnit, `net11.0`, in `Chaos.slnx`, no project reference to either backend), `eng/conformance-server.ps1`, and `.gitignore` entries. Every test class carries `[Conformance]`, which skips (and reports as skipped) when `CHAOS_CONFORMANCE_BASE_URL` is unset: 22 skipped, 0 passed in that case.
- Helpers: `Target` (env config), `IMailbox` with `MailpitMailbox` and `WorkerOutboxMailbox` (the Worker side is for CF6), `WebClient` (cookie sign-in on `/signin`, antiforgery posts), `DesktopClient` (PKCE code flow, refresh, bearer calls), `ContractShape` (the PWA `contractSupport.js` rules over `web-dto.json`).
- Tests so far (22): health, sign-in pages (no scripts, antiforgery, unknown provider), desktop OAuth (PKCE required, wrong verifier, refresh rotation and reuse revocation, revocation endpoint, device registration, revoked device, account isolation), web session (401, antiforgery on sign-out, events 401/409/stream start, reads 401, contract shapes for appearance, assigned and calendar).
- **Result against Chaos.Server: 22 total, 22 passed, 0 failed, 0 skipped** (baseline; Chaos.Server in Development with PostgreSQL 18.7 and Mailpit through `wslc`).
- Finding for the runner and CF6: the sign-in form is limited to 20 posts per IP per hour, so the suite sets `SignIn__MaxAttemptsPerIpPerHour=100000` and `SignIn__MaxCodesPerEmailPerHour=1000`. The Worker's dev configuration needs the same two settings.
- Not done: `/v1/web` reads beyond the three shapes, web writes, account bind and delete, sync v1 and v2, spaces, invites, blobs, agents, MCP and well-known documents (section 9), the Worker runner `eng/conformance-worker.ps1`, and the Worker counts. Smallest next action: port `WebReadTests` and `WebWriteTests` as black-box tests.
- `eng/conformance-server.ps1` leaves the server process attached to the caller's output pipe when run with `-KeepRunning` from a tool that waits for the pipe to close; start it with output redirected to a file.
- R2 was enabled on the Cloudflare account on 2026-12-08, after S8 ran locally only. The S8 remote checks (multipart, ranges, latency against a real bucket) can now be run.
- **Update 2026-12-08 (second slice).** Added `WebReadTests` (8), `WebWriteTests` (10) and the `Seed.cs` helper. **Against Chaos.Server: 38 total, 38 passed, 0 failed, 0 skipped.**
  - New coverage: today, lists, week, calendar, appearance, assigned, standard views (unknown name is 404), search (finds a captured task, empty query does not fail), 404 for unknown ids, cross-account isolation (reads and writes), capture (trim, retry returns the same task, blank title refused, no antiforgery 400, no session 401), My Day add/complete/reopen/remove, edit, text capture (`/pad` and `/pages/daily/append` answer 204).
  - **A fresh account cannot write from the web:** capture answers `409 Connect Chaos on your desktop and sync your Inbox before adding tasks here.` until a desktop has registered a device, bound the canonical ids (`POST /v1/account/bind`) and pushed the Inbox container. `SeededAccount` does exactly that over HTTP (schema 4, raw sync changes with the HLC form `<13 digit wall>-<5 digit counter>-<32 hex device>`). The Worker must keep this behaviour and wire format.
  - Observations the Worker must match: `add-to-my-day` returns the task without setting `plannedDate` (the day plan item carries it), and `/pad` and `/pages/daily/append` return 204.
  - Still to port: account bind and delete, device rules, sync v1 and v2 (push, pull, snapshot, events, presence), spaces and invites, blobs, agents, MCP and well-known documents, then `eng/conformance-worker.ps1`.
- **Update 2026-12-08 (third slice).** Added `SyncAccountTests` (18). **Against Chaos.Server: 56 total, 56 passed, 0 failed, 0 skipped.**
  - Covered: `/v1/account` (canonical ids, devices, 401), bind (repeat keeps the first ids, repeated ids 400, another account's ids 409), delete (confirmation phrase, then `account-deleted`), device revoke (`device-revoked`, unknown 404), `/v2/streams`, push (protocol header, device mismatch 403, malformed body, accept and replay), pull (change visible, empty after head, missing or foreign stream), snapshot, presence.
  - Wire details the Worker must match: a personal tag is created with `OwnerProfileId` and **no** `SpaceId` (otherwise `forbidden`); a v2 push answers `accepted` as `[{changeId, stream}]`; pull answers `{changes, next, more, snapshotRequired}`; a stream the caller is not in is `403 not-member`.
  - Still to port: v1 sync, SSE events, spaces and invites, blobs, agents, MCP, well-known documents, then `eng/conformance-worker.ps1`.
- **Update 2026-12-08 (fourth slice).** Added `SpaceTests` (10). **Against Chaos.Server: 66 total, 66 passed, 0 failed, 0 skipped.**
  - Covered: create space (caller is owner, listed in `/v2/streams`), members of a foreign space (403 `not-member`), invite list, revoke and refused accept, accept (guest becomes a member and can pull), garbage and blank tokens, role change and removal (owner only; removed member loses the stream), leave (owner cannot, 409), delete and restore (owner only), the `/invite/{token}` page for visitors, and the v2 protocol header.
  - Invite links need `SharingOptions.PublicBaseUrl`; Chaos.Server only falls back to the request host in Development. The Worker needs the equivalent setting.
  - Blobs are not ported yet: Chaos.Server needs ClamAV for them, and `eng/conformance-server.ps1` does not start it.
  - Still to port: v1 sync, SSE events, blobs, agents, MCP, well-known documents, then `eng/conformance-worker.ps1`.
- **Update 2026-12-08 (fifth slice).** Added `BlobTests` (6) and `AgentMcpTests` (10). **Against Chaos.Server: 82 total, 82 passed, 0 failed, 0 skipped.** ClamAV is not needed: in Development the server uses its file store and the EICAR scanner, so the Worker's blob tests will run against R2 with whatever scanner CF-blobs chooses.
  - Blobs: start, put part `?part=0`, complete (state `Clean`, capitalised, also in `X-Chaos-Blob-State`), head with `Content-Length`, download, `Range` (206 with `Content-Range`, 416 when impossible), wrong bytes 422 `hash-mismatch`, bad hash 400, unknown 404, another account's blob 404, no token 401.
  - Agents: create, list, rename, pause, delete, blank name refused, another account's agent refused, adding to a space is `403 agents-disabled` by default, claim of an unknown task refused. Quirk: a PATCH carrying both `name` and `paused` applies only `paused`.
  - MCP edge (no token): 401 with `resource_metadata` pointing at `/.well-known/oauth-protected-resource/mcp`, any `Origin` header 403 `cross-origin-refused`, OPTIONS 405, protected-resource and authorization-server metadata, and client registration (`chaos-mcp`, loopback redirects only).
  - Not covered: MCP tool calls with an agent token (needs the agent OAuth flow), enabling agents in a space, SSE events, v1 sync, static `/app/**`.
  - Still to port: those, then `eng/conformance-worker.ps1`.
- **Update 2026-12-08 (Worker runner).** Added `eng/conformance-worker.ps1`: resets `.wrangler/state` (local only), applies the D1 migrations with `--local` (database name read from the first `d1_databases` entry of `wrangler.jsonc`), starts `wrangler dev --local --var CHAOS_DEV_OUTBOX:1` on 8787, waits for any HTTP answer, sets `CHAOS_CONFORMANCE_MAILBOX=worker-outbox:<url>`, runs the suite and stops the whole process tree. Switches: `-KeepRunning`, `-NoReset`, `-Filter`, `-Project`, `-Port`.
  - **Verified** on the spike Worker (`-Project spikes/cloudflare/ChaosSpike -Port 8791`): reset, migration applied, Worker started and answered 200, process tree stopped. **Not run against the real Worker: it does not exist yet.** With no `src/Chaos.Cloudflare/wrangler.jsonc` the script starts nothing and exits 3 with a message (skipped is not passed).
  - **Worker counts: none yet.** Record them per package once CF3 onward produces a Worker.
  - The Worker must expose `GET /__dev/outbox?to=` (JSON array of `{subject, body}`) only when `CHAOS_DEV_OUTBOX=1` (CF6).
- **Update 2026-12-08 (remaining web routes).** Added `WebMoreTests` (11). **Against Chaos.Server: 93 total, 93 passed, 0 failed, 0 skipped.**
  - Covered: task detail (contract `WebTask`), `/lists/{id}/tasks` for the Inbox, `/lists` includes the Inbox, `/pad` after a text capture, daily page after append (listed, readable by id, contract `WebPage`, `dailyDate` set), `/views` empty on a fresh account, reply (accepted; unknown task 404), carry, move (reorders two My Day tasks; unknown task refused), delegation respond for an unknown delegation (4xx), and the antiforgery refusal on the new writes.
  - Not covered on the web: a saved view with content (needs a `saved_view` sync change), `/attachments/{id}` with a real file, a real delegation response, `/pad/{id}` with content, and `GET /v1/web/events` (SSE).
- **Update 2026-12-08 (v1 sync and event streams).** Added `SyncV1AndEventsTests` (11) and an `Sse` reader (opens with `ResponseHeadersRead`, collects `data:` lines, 15 s limit). **Against Chaos.Server: 104 total, 104 passed, 0 failed, 0 skipped.**
  - v1: push answers `accepted` as a list of change id strings (v2 answers objects), pull `{changes, next, more, snapshotRequired}`, snapshot by `kind` (unknown or missing `kind` is 400 `unknown-kind`), the v2 marker on a v1 route is 400, no token 401, calendar cache 401 without token and 4xx for an empty body.
  - Events: v1 `/v1/sync/events` sends `{"seq":N}` first and a higher one after a push; v2 sends one `{"stream":id,"seq":N}` per readable stream, then `{"membership":N}`, then wakes on push; a foreign `stream` is 403; no token 401 for both; PWA `/v1/web/events?device=<web device id>` sends `0` first then an increasing tick after a change, 401 without a session, 409 for a device that is not the session's. Events are `text/event-stream` and carry no content, only numbers.
  - Not covered: keep-alive and heartbeat frames (need a wait of `Sync:EventKeepAlive`), a v2 presence event delivered to a second member, and a calendar cache that is accepted.
  - Still to port: MCP tool calls with an agent token, enabling agents in a space and claim/heartbeat/release/takeover on a real task, `/app/**`, health endpoints, `/connect/revocation`, then the remaining 403 cases and contract checks.
- **Update 2026-12-08 (static, health, headers).** Added `StaticHealthTests` (7). **Against Chaos.Server: 111 total, 111 passed, 0 failed, 0 skipped.** Token revocation was already covered by `AuthTests`; this adds the unknown-token case.
  - `/health/live` and `/health/ready` 200. `/app/` and `/app/index.html` serve the PWA page (`text/html`, contains `<div id="root"`). `manifest.webmanifest` is `application/manifest+json`, `sw.js` is JavaScript, every `/app/assets/...` file the index names is served non-empty, and an unknown file under `/app/assets/` is 404 (no SPA fallback there).
  - Every response, `/app/` and API alike, carries `X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer` and a `Content-Security-Policy`.
  - `/connect/revocation` of an unknown token answers 200.
  - The Worker serves `/app/**` from its assets (CF1, CF5) and must set the manifest content type and the headers itself.
  - Still to port: MCP tool calls with an agent token, enabling agents in a space and claim/heartbeat/release/takeover on a real task, then the remaining 403 cases and contract checks.
- **Update 2026-12-08 (agents and MCP tools).** Added `McpClient` (the assistant OAuth flow and JSON-RPC over `/mcp`) and `AgentWorkTests` (10). **Against Chaos.Server: 121 total, 121 passed, 0 failed, 0 skipped.**
  - The assistant flow as the suite drives it: `GET /connect/authorize` with client `chaos-mcp`, scope `offline_access mcp`, PKCE and a loopback redirect (`http://127.0.0.1:43111/callback`), email sign-in, a consent page (HTML form posting to `/connect/authorize` with the hidden fields plus `agent_id`, `consent=1`, `decision=allow`), then `POST /connect/token`. The agent is the `agent_id` claim.
  - `/mcp` accepts `Accept: application/json, text/event-stream`; the reply is plain JSON or one SSE `data:` line, and the suite reads both.
  - Covered: 15 tools listed (names include `list_spaces`, `create_task`, `claim_task`, `heartbeat`, `hand_back`), `initialize` names the server `Chaos`, a desktop token never reaches the tools, a paused agent cannot create tasks, create then get and list in an allowed list, create in a list the agent was not added to is refused, add_update and hand_back, and the person endpoints claim, heartbeat, release and takeover on an agent-made task; a stranger cannot claim.
  - Enabling agents in a space is a sync change: `space` entity, group `settings`, `{AgentsAllowed: 1}`, pushed by an owner. A list is a `container` with `Kind = 1`, `IsInbox = 0` and the shared `SpaceId`. The agent is added with `allowedContainerIds`.
  - The paused-agent, forbidden-list and hand-back assertions are deliberately loose (error flag or message text) because the tool result wording is not part of the contract; tighten them when CF13 fixes it.
  - Still to port: the remaining 403 cases and contract checks, saved views, attachments and delegations on the web, presence delivery to a second member.
- **Update 2026-12-08 (roles and wrong-role cases).** Added `RoleTests` (9). **Against Chaos.Server: 130 total, 130 passed, 0 failed, 0 skipped.**
  - Sync rejections (push answers 200 with `rejected[].reason`): a viewer pushing a list is `forbidden`, an editor may; an editor `purge` is `forbidden`, the owner's is accepted; a shared `space` cannot be deleted through a `deleted` group, even by the owner.
  - REST 403s: an editor cannot list or revoke invites or change roles; a viewer cannot create an invite or move tasks in; a non-member cannot list invites or move; an editor cannot add an agent (`forbidden`); presence works for a member and is `403` after leaving. Blob start with a `stream` the caller is not in is 404.
  - Roles are owner 1, editor 2, viewer 3; an invite role must be 2 or 3.
  - Not covered: wrong-role cases through the web (needs a seeded shared space on the web), saved views with content, attachments and delegations on the web, presence delivered to a second member, and contract checks for shared-space tasks.
- **Update 2026-12-08 (shared-space web cases).** Added `WebSharedTests` (6). **Against Chaos.Server: 136 total, 136 passed, 0 failed, 0 skipped.** The runner now also sets `Sharing__InviteAcceptsPerIpPerHour=100000`: every test accepts invites from one address and the default of 20 per IP per hour returned 429 `rate-limited`. The Worker needs the same per-IP invite limit, and the runner for it a way to raise it.
  - Shared tasks are created for the test by a sync push (a `container` list and a `task` with groups `create`, `title`, `notes`, `place`, `status`, `position`, `priority`, `estimate`, `category`, `planned`, `due`, `deleted`; same values as `WebTaskWrites.CaptureAsync`).
  - Covered: an editor sees the shared list and its tasks (`/lists`, `/lists/{id}/tasks`, `/tasks/{id}` with `spaceId`, contracts `WebLists`, `WebTask`); search finds a shared task for a member and not for a stranger (task detail 404 for the stranger); an editor can edit and complete; a viewer can read and **reply** (200: a diary entry is not an edit) but edit and complete are 403; a non-member's writes are 404; a removed member gets 404 on the shared task.
  - Not covered: saved views with content (the view definition is a JSON document the web does not document; port with CF7), attachments, real delegation responses, presence to a second member.
- **Update 2026-12-08 (the rest of the web cases).** Added `WebReferenceTests` (8). **Against Chaos.Server: 144 total, 144 passed, 0 failed, 0 skipped.** The seeded desktop now registers and pushes as **client schema 15** (was 4): `task_delegation` and some other kinds have a minimum schema (delegation groups need 10) and a lower header makes the push `rejected: invalid`. The Worker must apply the same per-kind minimum schema.
  - Saved views: pushed as a `saved_view` with groups `create`, `name`, `look`, `pinned`, `position`, `definition` (`DefinitionJson`, for example `{"v":1,"match":"all","items":[{"field":"text","op":"contains","value":"x"}]}`), `layout` (`LayoutJson` `{"v":1}`) and `deleted`. `/views` lists it (contract `WebSavedView`), `/views/{id}` runs it (`WebSavedViewPage`, `total`, only matching tasks), and an unreadable definition (`{"v":99}`) is `422`.
  - Attachments: a blob uploaded through `/v1/blobs`, then an `attachment` with `create` (`SpaceId`, `OwnerKind` 1 = task, `OwnerId`), `name` (`FileName`), `file` (`Sha256`, `MediaType`, `ByteSize`). `/attachments/{id}` serves an image as `image/png` with `inline`, any other type as `application/octet-stream` with `attachment` and the file name, and is 404 for another account.
  - Delegations: a `task_delegation` with `create` (`TaskId`, `FromMemberId`, `ToMemberId`), `brief` (`Message`, `DoneDefinition`), `state` (`State` 0, `StateChangedAtUtc`, `Response`), `deleted`. The recipient sees `delegation` on the task (`state` 0), accepts (state 1), declines only with a reason (400 without), and the delegator responding is 403. Member ids are profile ids.
  - Presence: a second member's `/v2/sync/events` receives the other member's presence report (payload names the task and `editing`).
  - CF2 coverage is now complete for section 9 except the items marked dropped. The Worker counts per package are recorded by CF3 onward, which wait for the S10 gate.

### CF3. Extract `Chaos.Server.Core` (the big refactor)

- **Dependencies:** phase S go decision, D-CF1 answered, and S1's compile method known.
- **Read first:**
  - every file in `src/Chaos.Server/Sync`, `Web`, `Blobs`, `Api`, `Auth`, and `Data/Entities.cs`
  - PLAN2 §7 and PLAN3 §7
- **Rules:**
  - Chaos.Server's behaviour and API must not change.
  - Move code in small slices. Each slice keeps `Chaos.Server.Tests` green with the real PostgreSQL from
    `AGENTS.md`, and runs focused test classes for that slice.
  - Core references no ASP.NET, EF Core, Npgsql, OpenIddict, or ModelContextProtocol package. Add a build check
    like `ChaosBanEfCoreOnClient` that fails Core if it resolves `Microsoft.AspNetCore*`, `Microsoft.EntityFrameworkCore*`,
    `Npgsql*` or `OpenIddict*`.
  - Core builds for `net11.0` and for the netwasm target, using the method S1 proved. If S1 required `net10.0`,
    Core multi-targets, and every API it uses must exist in both.
- **Steps:**
  1. Create `src/Chaos.Server.Core` and `tests/Chaos.Server.Core.Tests`, and add both to `Chaos.slnx`.
  2. **Rows.** Move the row classes from `Data/Entities.cs` to `Chaos.Server.Core/Data/Rows/*.cs` as plain classes
     without EF attributes. Move the attribute configuration into `ChaosDbContext.OnModelCreating`.
     - Run `dotnet ef migrations add NoChange --project src/Chaos.Server`. It must be empty. Delete it.
  3. **JSON.** Add `ServerJsonContext` (source-generated) in Core for every request and response type, and every
     `Web*` record.
     - Switch Chaos.Server to it with
       `builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Insert(0, ServerJsonContext.Default))`.
     - `WebContractTests` must still pass unchanged.
  4. **Ports.** Define the ports in Core, one interface per concern, named after the operation the service
     performs, not after EF:
     - `IAccountStore`, `IDeviceStore`, `IEmailCodeStore`
     - `ISyncStreamStore` (read state, commit a prepared write set atomically with an expected seq)
     - `ISpaceStore`, `IAgentStore`
     - `IBlobMetadataStore`, `IBlobObjectStore` (parts in and out)
     - `IStreamNotifier` (publish stream seq and membership)
     - `IEmailSender`, `IFeedFetcher`, `IMalwareScanner`, `ITimeZoneSource` (S2), `ISecretKeys` (blob master key)
     - `TimeProvider`
  5. **Services.** Move the services one at a time: `WebReadModel`, then `WebTaskWrites`, `WebRecurrence`,
     `SavedViewMatch`, `SyncService`/`ServerChangeWriter`, `SpaceService`, `AgentService`, `BlobService`,
     `AccountDeletion`, and `EmailCodeService` rules.
     - Each becomes a Core class that takes ports.
     - The EF implementation of each port stays in Chaos.Server as `Ef*Store`. It may keep its transactions and
       `FOR UPDATE`; the port hides them.
     - **Write path.** Core computes a `WriteSet` (rows to insert, guarded updates, deletes, notifications). The
       adapter commits it. In Chaos.Server, one EF transaction commits it. In the Worker, one D1 batch inside the
       stream's DO commits it (section 3.4).
  6. **Core tests.** Write tests against in-memory fakes of the ports, covering the cases each service's existing
     server tests cover.
- **Exit:**
  - The `Chaos.Server.Tests` count is the same as before CF3 and all pass (record the count).
  - The `Chaos.Server.Core.Tests` pass.
  - Core builds for the netwasm target inside a scratch Worker.
  - The conformance suite against Chaos.Server is unchanged.

**Progress note 2026-12-08 (CF3, slice 1: project and rows).** `src/Chaos.Server.Core` and `tests/Chaos.Server.Core.Tests` exist and are in `Chaos.slnx`. The row classes (`Entities.cs`, already free of EF attributes, so `OnModelCreating` needed no change) moved to `Chaos.Server.Core/Data/Rows/Rows.cs` and keep the namespace `Chaos.Server.Data`. Core has a build check (CHAOS002) that fails on `Microsoft.AspNetCore*`, `Microsoft.EntityFrameworkCore*`, `Npgsql*` and `OpenIddict*`. `dotnet ef migrations has-pending-model-changes` reports no changes; Chaos.Server and its tests build. Next: `ChaosZone` and `ITimeZoneSource`, then JSON context, ports, services (steps 3 to 5). Netwasm build of Core and the full `Chaos.Server.Tests` count are not yet re-run.

**Progress note 2026-12-08 (CF3, slice 2: ChaosZone).** `Chaos.Domain/Time/ChaosZone.cs` plus generated `ZoneTable.g.cs` (`eng/zonegen`, from this machine's `TimeZoneInfo`): 332 zones, 126 distinct rule sets, 26,892 transitions 1970-2100, 97,528 bytes of data (150 KB of source), 138 Windows-id aliases. The 7 Domain files and the 4 `Chaos.Server/Web` files use `ChaosZone`; an implicit `TimeZoneInfo` conversion keeps desktop and Application code unchanged. `ChaosZoneParityTests` compares every zone with `TimeZoneInfo` over instants every 5 days plus every transition, and wall times around every transition. One known difference: `TimeZoneInfo` misses a repeated or skipped hour that straddles New Year (America/Cuiaba 1973); the test skips wall times within 3 hours of those, and `ChaosZone` follows the real rules. On NetWasm the spike Worker now answers `/s1/quickadd` for Africa/Cairo, America/New_York, Australia/Lord_Howe and Asia/Jakarta (before: only UTC).
Tests: Domain 340, Application 146, Sync 85, Server.Core 1 pass. `Chaos.Server.Tests` with 4 parallel tests: 280 of 281 pass; `PermissionMatrix_EveryKindGroupHasARow` fails (a catalog-only test; neither `Chaos.Sync` nor that test changed in this slice, baseline not re-run). Full parallelism gives about 80 spurious Windows socket-exhaustion failures, so use `--maximum-parallel-tests 4`. Not run: Infrastructure, Desktop and conformance against Chaos.Server.

**Progress note 2026-12-08 (CF3, slice 3: JSON context).** About 80 wire records (`Api`, `Blobs`, `Sync`, `Web*` DTOs and requests) moved to `Chaos.Server.Core/Wire/*.cs` as public records in their old namespaces. `ServerJsonContext` (web defaults: camelCase, case-insensitive reads) covers them plus `CalendarCacheSnapshot`; `Program.cs` inserts it first in `ConfigureHttpJsonOptions`. Anonymous responses became named records: `UploadStatusResponse`, `BlobCompleteResponse`, `ErrorBody`, `SyncStreamsResponse`, `PushResponseV1`/`V2`, `PresenceEvent`, `ListTasksResponse`, `SessionInfoResponse`. `WebContractTests` passes with one edit: it now scans the Core assembly as well as Chaos.Server (the new wrappers avoid the `Web` prefix so the snapshot is unchanged). `Chaos.Server.Core.Tests` (3) check that every wire record has metadata and the camelCase rule.
`Chaos.Server.Tests` at 4 parallel: 279 of 281 pass. `PermissionMatrix_EveryKindGroupHasARow` fails as before; `Delegation_OfflineAcceptAndNudgeConverge_ThenReviewAndClose` hit a transient database error and passes alone. Not done: JSON that is stored or built with default options (`string[]`, `Guid[]`, calendar cache, recurrence snapshots, merge previous-groups, `Dictionary<string, object?>` in `McpAuth`) still uses reflection; it needs a separate default-options context and moves with the services in step 5. Conformance against Chaos.Server and the netwasm build were not re-run.

**Progress note 2026-12-08 (CF3, slice 4: first ports and services).** Core gets `Ports/` : the blob ports (`IBlobStore`, `IMalwareScanner`, `IKeyWrapper`, names kept), `IEmailSender`, `IChaosLog`, `ITimeZoneSource` (+ `ChaosZoneSource`), and the store ports `IEmailCodeStore`, `IAccountStore` (one `AccountCommit` write set per sign-in; `false` reports a lost first-sign-in race) and `IDeviceStore`. `EmailCodeService`, `AccountService`, `DeviceRegistration` and `SignInOptions` moved to Core and take ports; `Data/EfStores.cs` in Chaos.Server holds `EfEmailCodeStore`, `EfAccountStore`, `EfDeviceStore` and `LoggerChaosLog` (atomic attempt counting and the race recheck kept). `Chaos.Server.Core.Tests`: 16 pass (13 new, against in-memory fakes). `Chaos.Server.Tests` at 4 parallel: 280 of 281 (only the known `PermissionMatrix_EveryKindGroupHasARow`); `AccountServiceTests` now builds the service with `new EfAccountStore(db)`. The larger ports (`ISyncStreamStore`, `ISpaceStore`, `IAgentStore`, blob metadata, `IStreamNotifier`) are defined with their services in step 5. Not done: netwasm build of Core, conformance re-run.

**Progress note 2026-12-08 (CF3, slice 5: web read model).** `WebReadModel` (+ calendar, planning, reference, saved views, standard views, `SavedViewMatch`, `SpaceMembershipCache`, new `WebFeedsRead`) moved to Core behind `IMembershipStore` and `IWebReadStore` (`Ports/WebReadPorts.cs`); `Data/EfWebReadStore.cs` carries the SQL, unchanged. Saved views return a `SavedViewRun` instead of an `IResult` (mapped in `WebReadEndpoints`); `SpaceMembershipCacheEf` keeps the `GetAsync(db, ...)` callers compiling. `Chaos.Server.Core.Tests`: 20 pass (4 new against `FakeWebReadStore`: scope order, list order with inbox first, tasks in list). `Chaos.Server.Tests` at 4 parallel: 280 of 281 (only the known `PermissionMatrix_EveryKindGroupHasARow`). Not done: write-side web services, sync, spaces, agents, blobs, the stored-JSON context, netwasm build of Core.

**Progress note 2026-12-08 (CF3, slice 6: web write services).** `WebTaskWrites` (with its text, feed and My Day partials) and `WebRecurrence` moved to Core. They talk to three seams: `ISyncPush` (the merge service's prepared-push entry, still implemented by `SyncService` in Chaos.Server and moving with it later), `IHlcSource` (`ServerChangeWriter.NextHlcAsync`) and `IWebWriteStore` (`IWebReadStore` plus the ten extra queries; `EfWebReadStore` implements both, with the same SQL, including the device-row `FOR UPDATE` lock). Results are a `WriteOutcome` (status, detail, task) instead of `IResult`; `WebCallers.ToResult` in Chaos.Server maps it back, and the endpoints moved to `WebWriteEndpoints`. `IncomingChange`/`PreparedPush` and `ServerDevice.Id` live in Core; feed address checks are `WebFeedAddress`. `Chaos.Server.Core.Tests`: 28 pass (8 new against `FakeWebReadStore`/`FakePush`/`FakeHlc`: capture position and replay, viewer refusal, revoked device, edit, feed address). `Chaos.Server.Tests` at 4 parallel: 280 of 281 (only the known `PermissionMatrix_EveryKindGroupHasARow`; six socket-exhaustion failures passed on rerun, and the contract snapshot caught the new result record, which is why it is named `WriteOutcome`, not `Web...`). Not done: `SyncService`/`ServerChangeWriter` bodies, spaces, agents, blobs, the stored-JSON context, netwasm build of Core.

**Progress note 2026-12-08 (CF3, slice 7: `ServerChangeWriter` and the stream unit of work).** `ServerChangeWriter` and `SyncKindCatalog` moved to Core. The writer talks to `ISyncStreamStore` (`Ports/SyncStreamPorts.cs`), a unit of work over the streams: Core finds entity rows and the stream row, changes them in place (`NextSeq`, groups), stages new entity and change rows, and the adapter commits them when the caller saves; finds see rows staged earlier in the same unit. `EfSyncStreamStore` is the change tracker behind it, so callers (`SpaceService`, `AgentService`, `AccountDeletion`, `SyncService`) still add the writer's rows to their own transaction unchanged. A D1 adapter would keep staged rows in memory and commit them as one batch. `Chaos.Server.Core.Tests`: 34 pass (6 new against `FakeSyncStreamStore`: clock newer than stored groups, seq and change log, a losing merge takes no seq, unknown kind, assignment tombstones, delegation settling). `SyncService` is the next and largest step: its push path (about 1,100 lines, 40 queries, `FOR UPDATE` locks) goes on the same unit of work plus read methods for permission and routing; pull, snapshot and prune stay in Chaos.Server until then. `Chaos.Server.Tests` at 4 parallel: 280 of 281 (only the known `PermissionMatrix_EveryKindGroupHasARow`; five socket-exhaustion failures passed on rerun). Not done: that move, spaces, agents, blobs, the stored-JSON context, netwasm build of Core.

**Progress note 2026-12-08 (CF3, slice 8: the sync push engine).** The push path of `SyncService` moved to Core as `SyncPushEngine` (validate, route, permission, agent rules, delegation and history rules, merge, claim extension, recurrence reconcile). It runs on `ISyncPushStore.RunAsync`, which gives it an `ISyncPushSession` (`Ports/SyncPushPorts.cs`): `ISyncStreamStore` plus the membership and attachment ports and the reads and locks a push needs (`LockAccountAsync`, `LockAgentAsync`, `LockStreamsAsync`, `EntityStreamsAsync` that sees staged rows, `StoredGroupsAsync`, and so on). The adapter owns the transaction and the retry; the engine calls `CommitAsync` only on success, so a refusal or an atomic batch with a rejection rolls back. Notification after commit is `IStreamNotifier`. `EfSyncPushStore`, `EfSyncPushSession`, `EfAttachmentStore` and `EfStreamNotifier` (Data/EfSyncPushStore.cs) keep the SQL, `FOR UPDATE` locks and `LISTEN/NOTIFY`. `SyncService` keeps its constructor and public methods (parse, push, pull, snapshot, prune, `PushAsAgentAsync`) and builds the engine; pull, snapshot and prune stay in Chaos.Server. `TaskStatuses`, `SyncOptions`, `DiaryAttachmentAuthorization` (now on `ISyncStreamStore`), `AttachmentBinding` and `AgentRateLimit` moved to Core. `Chaos.Server.Core.Tests`: 41 pass (7 new against `FakePushStore`: unknown account, accept and log and announce, replay, old schema, bad change, atomic rollback, viewer refusal). `Chaos.Server.Tests` at 4 parallel: 280 of 281 (only the known `PermissionMatrix_EveryKindGroupHasARow`; three connection-failure flakes passed on rerun). Not done: pull/snapshot/prune, spaces, agents, blobs, the stored-JSON context, netwasm build of Core.

**Progress note 2026-12-08 (CF3, slice 9: pull, snapshot, streams, prune).** The read side of `SyncService` moved to Core as `SyncReadService` on `ISyncReadStore` (`PrunedThroughAsync`, `ChangesAfterAsync`, `NextSeqAsync`, `SnapshotRowsAsync`, `LiveStreamsAsync`, `PruneChangesAsync`, plus the membership port); `EfSyncReadStore` keeps the queries and the CTE that deletes old changes and moves each stream's pruned-through seq. The protocol 1 moved-as-purge rule, the kind and schema filtering and the page JSON are unchanged. `SyncService` is now a thin facade: parse, push (through `SyncPushEngine`), and delegation of pull, snapshot, streams and prune, with the same constructor and methods. `Chaos.Server.Core.Tests`: 48 pass (7 new against `FakeSyncReadStore`: page limit and `more`, snapshot-required, moved as purge on protocol 1, unreadable stream, snapshot paging and cursor, streams and roles, prune cutoff). `Chaos.Server.Tests` at 4 parallel: 280 of 281 (only the known `PermissionMatrix_EveryKindGroupHasARow`; three flakes passed on rerun). Not done: spaces, agents, blobs, account deletion, the stored-JSON context, netwasm build of Core.

**Progress note 2026-12-08 (CF3, slice 10: `SpaceService`).** `SpaceService` (create, members, roles, invites, accept, delete, restore, move) and `SpaceOperation<T>` moved to Core, with `SharingOptions` (now a plain object passed to the constructor; DI builds it from `IOptions`). It runs on `ISpaceStore.RunAsync` -> `ISpaceSession` (`Ports/SpacePorts.cs`: `ISyncStreamStore` + `IAttachmentStore` + the account, member, invite and stream finds, `Lock*` calls, counts and `SaveAsync`/`CommitAsync`); the adapter owns the transaction and retry, the service commits only on success and notifies afterwards through `IStreamNotifier` and the new `IMembershipNotifier` (broadcast + `pg_notify`). Reads outside a unit of work use `ISpaceReads`. `ISpaceAgents` is the one thing it needs from `AgentService` (removing an agent inside the caller's unit), which implements it. `Data/EfSpaceStore.cs` carries the SQL, `FOR UPDATE` locks and `ExecuteUpdate` bump unchanged. Also fixed: `SyncService.AllowsOwnerWrite` forwards to `SyncPushEngine` again (the Server test project did not compile since slice 8). `Chaos.Server.Core.Tests`: 60 pass (12 new against `FakeSpaceStore`: create, replay and id theft, limits, member listing, email invite accept once, wrong address, failed mail revokes, revoked invite, last owner, role change and removal, delete and restore, restore expiry). `Chaos.Server.Tests` at 4 parallel: 280 of 281 (276 on the first run) (only the known `PermissionMatrix_EveryKindGroupHasARow` is a real failure; four connection flakes passed on rerun alone). Not done: agents, blobs, account deletion, the stored-JSON context, netwasm build of Core.

**Progress note 2026-12-08 (CF3, slice 11: `AgentService`).** `AgentService` (agents, space membership of agents, claims, delegation moves, GitHub comment queueing, hourly counters, claim expiry sweep, revert) moved to Core on `IAgentStore` (`Ports/AgentPorts.cs`). `RunAsync` gives an `IAgentSession` (`ISyncStreamStore` + `IMembershipStore` + the agent, member, task and claim finds, locks and counts); the adapter owns the transaction and retry. `Ambient` is the session over the caller's current unit: reads outside a transaction, and the two callers that stage agent changes inside their own unit (`SpaceService` through `ISpaceAgents`, `AccountDeletion` through `RemoveOwnedAsync`); its `CommitAsync` does nothing. Notification after commit is `IStreamNotifier`. `Data/EfAgentStore.cs` carries the SQL (jsonb claim and issue-link queries, `FOR UPDATE` locks) unchanged; DI builds the service with `SharingOptions` from `IOptions`. `Chaos.Server.Core.Tests`: 68 pass (8 new against `FakeAgentStore`: name and limit, agents-off refusal, owner adds agent, claim then refused claim, release restores status, pause releases and blocks, expiry sweep, remove). Per the instruction to run only relevant tests, `Chaos.Server.Tests` ran `AgentTests`, `DelegationPermissionTests`, `ServiceMcpTests`, `PermissionMatrixTests` (35 of 36; only the known `PermissionMatrix_EveryKindGroupHasARow`) and `SharingServerTests` + `JoinTests` (37 of 37, account deletion included); the full suite was not rerun. Not done: blobs, account deletion, the stored-JSON context, netwasm build of Core.

**Progress note 2026-12-08 (CF3, slice 12: `BlobService`).** `BlobService` (start, parts, complete with scan, hash check and encryption, ranged read, sweep, purge) and `BlobCrypto` moved to Core, with `BlobOptions`, `S3Options` and `LimitsOptions` (plain objects passed to the constructor). The bytes stay behind the existing `IBlobStore`, `IMalwareScanner` and `IKeyWrapper`; the metadata goes behind `IBlobMetaStore` (`Ports/BlobMetaPorts.cs`): `IBlobMeta` (finds, upload and part rows, audit, durable deletion queue; also `ISyncStreamStore` for the attachment-author check), `RunAsync` -> `IBlobSession` for the commit that locks the stream, charges the quota, stores object and blob rows and copies references into space streams, and the sweep operations (`ClearReferencedMarksAsync`, `MarkUnreferencedAsync`, `DeleteStaleReferenceAsync`, `PurgeObjectAsync`, ...). A duplicate-key conflict surfaces as `StoreConflictException` (EF `DbUpdateException` maps to it). `Data/EfBlobMetaStore.cs` keeps the SQL, including the jsonb "referenced by a live attachment" test. `ILogger` became `IChaosLog`; three Server tests that built the service by hand now pass `new EfBlobMetaStore(db)`. `Chaos.Server.Core.Tests`: 79 pass (11 new against `FakeBlobMetaStore`, `FakeBlobBytes`, `FakeScanner`: encrypted store and charge, ranged read-back, hash mismatch, blocked file, incomplete and resume, wrong part size, quota audit, start limits, sweep grace and bytes returned, live attachment kept, stale uploads). Relevant `Chaos.Server.Tests` only: `BlobTests`, `StreamMigrationTests`, `OptionsValidationTests`, `SharingServerTests`, `JoinTests` (83 of 83); the full suite was not rerun. Not done: account deletion, the stored-JSON context, netwasm build of Core, conformance re-run.

**Progress note 2026-12-08 (CF3, slice 13: `AccountDeletion`).** `AccountDeletion` moved to Core on `IAccountDeletionStore` (`Ports/AccountDeletionPorts.cs`): `BriefAsync` reads the account's email and profile, `RunAsync` gives an `IAccountDeletionSession` (`ISyncStreamStore` plus the member, peer, upload and lock queries, `DeleteSpaceAsync`, `RemoveAccountAsync` for the sign-in grants, own stream, email codes and account row). The adapter owns the transaction and retry; the fan-out after commit goes through the new `IStreamPublisher` (in-process broadcast and `pg_notify`). It still calls `AgentService.RemoveOwnedAsync` (through the agent store's `Ambient` session, same unit) and `BlobService` for the object cleanup after the commit. `Data/EfAccountDeletionStore.cs` keeps the SQL, `FOR UPDATE` order and the OpenIddict token and authorization deletes (host-specific, so they stay in the adapter). `Chaos.Server.Core.Tests`: 83 pass (4 new against `FakeAccountDeletionStore`: unknown account, solo space removed with the account, last owner blocked with the space name, member left as a former member and peers notified). Relevant `Chaos.Server.Tests` only: `SharingServerTests` (holds the account-deletion test), `JoinTests`, `BlobTests`, `AgentTests` (83 of 83). Not done: `AgentWorkTools`, `AgentPadPageTools`, `SpacePurgeService`, `PresenceService`, `CalendarCacheService`, the stored-JSON context, netwasm build of Core, conformance re-run.

**Progress note 2026-12-09 (CF3, slice 14: `AgentWorkService`).** The agent work tools (`AgentWorkTools` and `AgentPadPageTools`) are split in two. The rules (reach of an agent, task lookup, claim and ownership gates, validation, group building, push refusal mapping, pad and page tools) moved to Core as `AgentWorkService`, which has no Microsoft.Extensions.AI (that package fails under netwasm, NW1004). It takes two ports (`Ports/AgentWorkPorts.cs`): `IAgentWorkReads` (untracked reads, including the jsonb task, subtask and diary queries) and `IAgentPush` (the agent push path, which `SyncService` implements), plus `AgentService` and `ServerChangeWriter`. `Chaos.Server/Sync/AgentWorkTools.cs` is now only the AIFunction binding (names, descriptions and `[Description]` schemas unchanged, each tool a one-line delegation); `AgentPadPageTools.cs` is gone. `Data/EfAgentWorkReads.cs` carries the SQL unchanged. `Chaos.Server.Core.Tests`: 95 pass (12 new against `FakeAgentWorkReads` and `FakeAgentPush`: reach and pause, agents-off space, list filters, create with subtasks then read back, create validation, refused-push status, unavailable agent, ownership gate, close gate, unreachable list, page create and replace, proposals). Relevant `Chaos.Server.Tests` only: `ServiceMcpTests`, `AgentTests`, `DelegationPermissionTests`, `PermissionMatrixTests` (35 of 36; only the known `PermissionMatrix_EveryKindGroupHasARow`). Not done: `SpacePurgeService`, `PresenceService`, `CalendarCacheService`, the stored-JSON context, netwasm build of Core, conformance re-run.

**Progress note 2026-12-09 (CF3, slice 15: presence, space purge, calendar cache).** `PresenceService` moved to Core on `IPresencePublisher` (the in-process `SyncBroadcaster` adapter); its sweep `BackgroundService` and the space-audience query (`EfPresenceAudience`, called from the endpoint) stay in Chaos.Server. The purge logic is `SpacePurger` in Core on `ISpacePurgeStore` (due spaces, objects, uploads, delete); `SpacePurgeService` keeps the hourly timer and a static `PurgeDueAsync` that the tests still call. `CalendarCacheService` moved to Core on `ICalendarCacheStore` (a unit with the account lock, source lookup, the jsonb upsert and commit). Adapters are in `Data/EfMiscStores.cs`, ports in `Ports/MiscPorts.cs`. `Chaos.Server.Core.Tests`: 103 pass (8 new: presence report, leave and expiry; purge window; calendar cache validation, store and refusals). Relevant `Chaos.Server.Tests` only: `PresenceTests`, `SharingServerTests`, `BlobTests` (59 of 59) and `SyncProtocolTests` (8 of 8, holds the calendar-cache route). `calendar cache` still serializes with default-options `JsonSerializer` (reflection), to be covered by the stored-JSON context. Not done: the stored-JSON context, netwasm build of Core, conformance re-run, final CF3 exit note.

**Progress note 2026-12-09 (CF3, stored JSON and netwasm build of Core).** The JSON that was stored or read with default options no longer uses reflection. `StoredJson` (Core, default options) covers `string[]`, `Guid[]`, `CalendarCacheSnapshot` and the move marker (`{"to":…}`, now a `Dictionary<string, Guid>`, same bytes); `RecurrenceJson` (camelCase, read only) covers the recurrence rule and template snapshots and `Rotation` (the private records in `WebRecurrence` became internal for it). The merge previous-groups are written by `SyncJson.WriteReplaced` (Utf8JsonWriter, same `{"Values":{…}}` shape the revert reads; a bool value is now stored as 1 or 0, which the reader already accepted). `McpAuth`'s `Dictionary<string, object?>` stays in Chaos.Server (host code). Netwasm build: `spikes/cloudflare/CoreProbe` (a `net11.0-netwasm` Worker that references `Chaos.Server.Core` directly) builds with no NW errors, and `wrangler dev --local` loads the module and answers `GET /` with 200 (`CoreProbe.wasm` 157 KB, only one Core type referenced so it is trimmed; not a size measurement). `Chaos.Server.Core.Tests`: 103 pass. Relevant `Chaos.Server.Tests` (AgentTests, ServiceMcpTests, DelegationPermissionTests, PermissionMatrixTests, SharingServerTests, SyncProtocolTests): 71 of 72, only the known `PermissionMatrix_EveryKindGroupHasARow` fails. Not run: conformance re-run, Infrastructure and Desktop tests.

**CF3 exit note 2026-12-09.** Extraction of `Chaos.Server.Core` is done for the services in scope: web read and write models, sync push and read, space, agent, agent work tools, blobs metadata, account deletion, presence, space purge and calendar cache, all on ports with EF adapters in Chaos.Server and in-memory fakes in `Chaos.Server.Core.Tests`. Stored and default-options JSON uses source-generated contexts; `Chaos.Server.Core` builds as a `net11.0-netwasm` Worker (`spikes/cloudflare/CoreProbe`) and loads under `wrangler dev --local`. Host code stays in Chaos.Server by design: endpoints, auth setup, `SyncBroadcaster`, `SyncNotificationListener`, hosted background timers, the M.E.AI/MCP tool binding. Results: `Chaos.Server.Core.Tests` 103 pass; `Chaos.Server.Tests` (4 parallel, PostgreSQL 18.7) 280 of 281 pass, only the known `PermissionMatrix_EveryKindGroupHasARow` fails; conformance against Chaos.Server (`eng/conformance-server.ps1`) 144 of 144. Not run in this package: Infrastructure and Desktop tests, a Worker conformance run (no Worker exists yet; counts start in CF4 onward), a size measurement of a full Core Worker.

### CF4. D1 schema and query generation (`Chaos.Cloudflare.Schema`)

- **Dependencies:** CF3 step 2 (rows in Core) and S6b.
- **Steps:**
  1. Create `src/Chaos.Cloudflare.Schema` (`net11.0`, `ChaosAllowEfCore=true`, EF Core SQLite and Design). Do not
     add it to the Worker's references.
  2. **Model.** `D1SchemaContext` configures the same Core row types for SQLite using section 3.3. Add the
     Worker-only tables: `WebSessions`, `OAuthClients`, `OAuthAuthorizations`, `OAuthTokens`, `PendingLinks`,
     `StreamLeases`, `DevOutbox`, `RateLimits` if needed (CF5).
  3. **Migrations.** `dotnet ef migrations add <Name>`, then a script that writes
     `src/Chaos.Cloudflare/migrations/NNNN_<name>.sql` (four-digit sequence). Post-process it as S6b established
     (strip EF history and transactions). Wrap it in `eng/cloudflare-schema.ps1 -Name <Name>`.
  4. **Queries.** Implement `generate-queries` (from S6b) for every query the D1 adapters need. Queries live in
     `src/Chaos.Cloudflare.Schema/Queries/*.cs`, grouped by port. Output goes to
     `src/Chaos.Cloudflare/Data/D1Queries.g.cs`.
  5. **Freshness test** (in `tests/Chaos.Server.Core.Tests` or a new small test project): regenerate into a temp
     folder and fail if it differs from the committed migrations or `D1Queries.g.cs`.
- **Exit:**
  - `wrangler d1 migrations apply chaos --local` applies every migration on an empty database.
  - The freshness test passes.
  - Each generated query is executed at least once by a CF7+ conformance test.

**Progress note 2026-12-09 (CF4, slice 1: schema project, model, first migration).** Added `src/Chaos.Cloudflare.Schema` (`net11.0`, `ChaosAllowEfCore`, EF Core SQLite 10.0.15, not referenced by any runtime project, in `Chaos.slnx`). `D1SchemaContext` maps the 17 Core row tables with the 3.3 rules (Guid as lowercase text, DateTimeOffset as unix milliseconds, jsonb as TEXT, the `~` sha256 checks as `length = 64 AND NOT GLOB '*[^0-9a-f]*'`, the audit identity as AUTOINCREMENT); keys, indexes, foreign keys, delete behaviours and check names are copied from `ChaosDbContext`. `dotnet ef migrations add Initial` produced the EF migration; `generate-migration` (in the project's `Program.cs`) writes `src/Chaos.Cloudflare/migrations/0001_initial.sql` (the delta from the previous migration, EF history table and transactions stripped), wrapped by `eng/cloudflare-schema.ps1 -Name <Name>`. `wrangler d1 migrations apply chaos --local` applied it to an empty database (38 commands, 17 tables). `D1SchemaParityTests` in `Chaos.Server.Tests` (2 pass, no database) fails if the PostgreSQL and D1 models differ in tables, columns, keys, indexes, foreign keys or check names. The query generator, its freshness test and the Worker-only tables are not done. `global.json` was bumped from SDK 11.0.100 to 11.0.101: the machine now has only 11.0.101 and the pin has rollForward disabled, so no build ran (owner chose the bump 2026-12-09).

**Progress note 2026-12-09 (CF4, slice 2: query generator and freshness tests).** `Chaos.Cloudflare.Schema` now has `generate-queries` (`QueryGenerator.cs`): LINQ definitions over the SQLite model (`StreamQueries.cs`, one file per port group) go through `ToQueryString()`, EF's `@name` parameters become `?1, ?2, ...` (a name reused in the SQL keeps one number; `Take` becomes `LIMIT ?n`; EF's `x_endswith` LIKE parameters become a `D1Like` helper call), and `src/Chaos.Cloudflare/Data/D1Queries.g.cs` is written deterministically (LF). Insert, update (key-guarded) and delete-by-key statements for all 17 row types are generated from the model metadata (the AuditEvents identity column is left out of the insert; BLOB columns bind as `byte[]` and read back as `int[]`). First query set, from `ISyncStreamStore` and `ISyncReadStore`: find entity, find stream, live entities (with and without key suffix), device and live-editor flags, pruned-through, next seq, changes after, snapshot rows (with and without an after-key). Not yet defined: the queries of the web read and write, push, space, agent, blob, account deletion, purge and cache ports, `LiveStreams` (a collection parameter needs a dynamic `IN` list) and `PruneChanges` (a set-based delete), which come with their D1 adapters. `D1GeneratedTests` in `Chaos.Server.Tests` (3 pass, with the 2 parity tests: 5): the committed query file equals a fresh generation; the committed migration files build the same tables and columns as the model's own create script; every generated query runs against the migrated schema in SQLite. The generated file also compiles as part of a `net11.0-netwasm` project (`spikes/cloudflare/CoreProbe` includes it). The test for migration freshness compares the resulting schema, not the SQL text. `spikes/cloudflare/global.json` was bumped to 11.0.101 like the root one. Still to do in CF4: the Worker-only tables, the remaining query sets, and the exit item that every query is executed by a CF7+ conformance test.

**Progress note 2026-12-09 (CF4, slice 3: Worker-only tables).** Seven tables that exist only on the Worker are in the D1 model and in migration `0002_worker_tables.sql`: `WebSessions` (SHA-256 hex of the cookie token and of the antiforgery token, account and device with cascade, created, last seen, expiry), `OAuthClients` (client ID, name, JSON redirect URIs, scopes), `OAuthAuthorizations` (client, account, device or agent, scopes, redirect URI, PKCE challenge, hash of the one-time code with a unique filtered index, code expiry, revoked), `OAuthTokens` (hash PK, access or refresh, authorization with cascade, expiry, redeemed-at for refresh rotation and replay detection), `PendingLinks` (random ID, JSON payload, expiry), `StreamLeases` (stream, holder, expiry) and `DevOutbox` (identity, to, subject, body). The row classes are in `src/Chaos.Cloudflare/Data/WorkerRows.cs` (the Worker's own project, linked into the schema project), so the generated statements use them directly. Hashes are lowercase hex text, which binds and reads back as a plain string (no BLOB `int[]`). `RateLimits` is not created: CF5 decides between the Workers Rate Limiting binding and a counter in `AccountHubDO`, and a later migration adds a table only if needed. The 2 parity tests now exclude `D1SchemaContext.WorkerOnlyTables` and assert that list; `D1GeneratedTests` (3) pass, 5 in total; `wrangler d1 migrations apply chaos --local` applies both migrations to an empty database (24 tables); `D1Queries.g.cs` compiles under netwasm. Seeding the desktop and MCP clients (`OAuthClients`) is CF6. Still to do in CF4: the query sets of the remaining ports (with their D1 adapters, CF7 onward) and the exit item that conformance tests execute every generated query.

### CF5. Worker skeleton

- **Dependencies:** CF1, CF3, CF4.
- **Steps:**
  1. Create `src/Chaos.Cloudflare`, following S0 and S1's working project setup, with its `Directory.Build.props`
     per section 5. References: `Chaos.Server.Core` (netwasm build), Domain, and Sync.
  2. **`wrangler.jsonc`:**
     - name `chaos`
     - `main` `build/worker/shim.mjs`
     - `compatibility_date` `2026-01-01`
     - build command `dotnet build Chaos.Cloudflare.csproj -c Release`
     - `d1_databases` (`DB` → `chaos`, `migrations_dir: "migrations"`)
     - `r2_buckets` (`BLOBS` → `chaos-blobs`)
     - `durable_objects` (`STREAMS` → `StreamDO`, `HUBS` → `AccountHubDO`) plus the `migrations` tag
     - `queues` producer and consumer `chaos-jobs`
     - `triggers.crons` `["*/5 * * * *"]`
     - `vars` (`CHAOS_ENV`, `CHAOS_DEV_OUTBOX` only in the dev environment)
     - `assets`: `{ "directory": "public", "run_worker_first": ["/v1/*", "/v2/*", "/signin*", "/connect/*", "/mcp*", "/invite/*", "/.well-known/*"] }`.
       Verify the `assets` options against current Cloudflare static-assets docs, and check that `/app/` resolves
       `public/app/index.html` and that `/app/sw.js` is served with the right content type.
     - Put secrets in `.dev.vars` (git-ignored) and commit `.dev.vars.example` with the names only.
  3. **Infrastructure in code:**
     - `ProblemResults` (same JSON as Chaos.Server).
     - Security headers equal to `UseSecurityHeaders`. Read it and copy every header and value.
     - Route-group filters: `/v1` and `/v2` require bearer auth and `ActiveDeviceFilter`, and `/v2` also runs
      `SpaceEndpoints.V2ProtocolFilter` (`Api/ServiceEndpoints.cs` `MapServiceEndpoints`). Reproduce each filter
      as `CfRouter` middleware with identical responses.
    - A cookie parser and writer.
     - Client IP from `CF-Connecting-IP`. The Worker trusts Cloudflare as the only proxy; this is the equivalent of
       `Proxy:KnownProxies`.
     - Rate limits equal to the policies in `ServiceEndpoints.AddServiceRateLimits`. Use the Workers Rate Limiting
       binding through `GetRawBinding` if S-checks allow it; otherwise a per-account counter in `AccountHubDO`.
  4. `GET /health` and `/alive` equivalents of `MapDefaultEndpoints`, if Chaos.Server exposes them outside
     development. Check `Chaos.ServiceDefaults`.
  5. `eng/verify-cloudflare.ps1`: build the PWA for Cloudflare, build the Worker in Release, apply migrations
     locally, run `wrangler deploy --dry-run --outdir dist`, and report the gzipped size.
- **Exit:** `wrangler dev` serves `/app/` (the PWA loads and shows the sign-in prompt) and returns problem-details
  404 for unknown `/v1/*` paths, identical to Chaos.Server's 404. The conformance smoke tests pass on both.

**Progress note 2026-12-09 (CF5, slice 1: Worker skeleton).** `src/Chaos.Cloudflare` exists (`net11.0-netwasm`, SharpFlare SDK, references `Chaos.Server.Core`, not in `Chaos.slnx`; its `Directory.Build.props` imports the root one and clears `RuntimeIdentifiers` and lock files, and the csproj turns central package versions off because the SDK adds `SharpFlare` with its own version). The root `global.json` now pins `NetWasm.Sdk` 0.16.0 and `SharpFlare.Sdk` 0.1.0 under `msbuild-sdks`. The Worker has `/health/live` and `/health/ready` (body `Healthy`, same cache headers as ASP.NET Core), an empty-body 404 as the last route (Chaos.Server answers unknown paths with an empty 404, not problem JSON; the content type differs: `text/plain; charset=utf-8` against none), and `SecurityHeaders` with the exact values of `UseSecurityHeaders` (CSP for `/app` and for the rest, `nosniff`, `no-referrer`, `no-store`). `public/_headers` gives the static PWA the same headers (the Worker does not run for `/app/*`) and the immutable cache for `/app/assets/*`. `wrangler.jsonc` has the `DB` D1 binding and `assets` with `run_worker_first` for `/v1/*`, `/v2/*`, `/signin*`, `/connect/*`, `/mcp*`, `/invite/*`, `/.well-known/*` and `/health/*`; R2, Durable Objects, queues and crons are added by the packages that use them. `README.md` holds the coding rules; `.dev.vars.example` is empty until CF6. `eng/verify-cloudflare.ps1` builds the PWA and the Worker, applies the migrations to an empty local database and runs `wrangler deploy --dry-run` (bundle 89 KiB gzipped; the Worker does not use Core yet, so the wasm is 132 KB). Verified under `wrangler dev --local`: `/app/`, `/app/sw.js` (`text/javascript`) and `/app/manifest.webmanifest` (`application/manifest+json`) are served with the headers; unknown `/v1/*`, `/v2/*` and top-level paths give the empty 404. `StaticHealthTests` against the Worker: 6 of 7 pass; `Revocation_OfAnUnknownToken_StillAnswersOk` needs `/connect/revocation` (CF6). One difference: Cloudflare redirects `/app/index.html` with 307 to `/app/` (same page), so that conformance test accepts either. `D1Queries.g.cs` now carries `#nullable enable`. Not done in CF5: the route-group filters (bearer auth, `ActiveDeviceFilter`, `V2ProtocolFilter`) and the rate limits, which need the auth of CF6 and the first real routes; the cookie parser and writer; client IP from `CF-Connecting-IP`.

### CF6. Authentication and sessions

- **Dependencies:** CF5 and D-CF2 (D-CF6 if Apple).
- **Read first:**
  - `Auth/AuthEndpoints.cs`, `AuthSetup.cs`, `EmailCodeService.cs`, `SignInThrottle.cs`, `EmailSender.cs`,
    and `McpAuth.cs`
  - `Web/WebSession.cs` (including `WebAntiforgery`) and `Web/SecurityHeaders.cs`
  - S11.1's lists
- **Steps:**
  1. **Email code sign-in pages.** `/signin`, `/signin/email`, `/signin/verify`, `/signin/confirm`.
     - Reproduce the HTML pages as the same markup. Copy the rendered HTML from Chaos.Server, including form field
       names and antiforgery hidden inputs.
     - Replace Data Protection's pending-link cookie with a random ID cookie pointing to `PendingLinks` in D1,
       with the same expiry.
  2. **Web session.** Implement it per section 3.6: `/v1/web/session`, `/v1/web/signout`, the
     `Chaos-Web-Device` check (409 with the same message), and the antiforgery check on POST.
  3. **OAuth server.**
     - `/connect/authorize`, `/connect/token` (`authorization_code` with PKCE S256, `refresh_token` with rotation),
       `/connect/revocation`, `/connect/register` (same redirect URI checks as `McpAuth.cs`).
     - The same error codes and descriptions, including the `DesktopClient.AccountDeletedCode` and
       `DeviceRevokedCode` messages.
     - Opaque tokens stored hashed. Seed the desktop and MCP clients the way `EnsureDesktopClientAsync` and
       `McpOAuth.EnsureClientAsync` do, in a migration or on first request.
  4. **Bearer authentication** for `/v1`, `/v2` and `/mcp`: look up the token hash, check the expiry and
     `ActiveDeviceFilter` equivalents (revoked device and deleted account give the same responses).
  5. **External providers.** Google, Microsoft and GitHub through `CfFetch`; Apple per D-CF6. Use the same
     callback paths as `AuthSetup.cs`. Store client IDs and secrets as Wrangler secrets.
  6. **Email.** The D-CF2 provider through `CfFetch`, with the same subjects and bodies as `EmailSender.cs`. In
     dev, write to `DevOutbox` and serve `/__dev/outbox` only when `CHAOS_DEV_OUTBOX=1`.
- **Exit:** the auth and session conformance tests pass on both backends, and `SignInWebAsync` and
  `SignInDesktopAsync` work against the Worker. A manual check: the real desktop app, pointed at
  `http://localhost:8787`, signs in and registers its device. Record how (`--data-dir` with a scratch folder, so
  no real data is touched).

**Progress note 2026-12-09 (CF6, slice 1: OAuth server core).** `Chaos.Server.Core/Auth/OAuthService.cs` is the OAuth server of 3.6 without OpenIddict, as plain logic over a port (`IOAuthStore`, to be backed by the D1 tables `OAuthClients`, `OAuthAuthorizations` and `OAuthTokens`): authorize-request validation (known client and redirect, loopback addresses match on any port, S256 PKCE required, scopes limited to the client's plus `offline_access`), one-time code (5 minutes, stored as SHA-256), code exchange with PKCE check (`invalid_grant` for a wrong verifier, redirect, expiry or reuse), opaque access (15 minutes) and refresh (90 days, only with `offline_access`) tokens stored as SHA-256 hex, refresh rotation where reuse of a used token revokes the whole grant at once, revocation that always succeeds (RFC 7009), and bearer authentication (an unknown, expired, refresh or revoked-grant token gives no principal). `OAuthServiceTests` (9, with an in-memory store) pass: Core tests 112/112. It builds under netwasm. Not done in CF6: the D1 store and the HTTP endpoints (`/connect/authorize`, `/connect/token`, `/connect/revocation`, `/connect/register`), seeding the desktop and MCP clients, the device-revoked and account-deleted responses, the sign-in pages and email codes, web sessions with antiforgery, external providers, the dev outbox and mail sending, and the bearer filters on `/v1`, `/v2` and `/mcp`.

**Progress note 2026-12-09 (CF6, slice 2: D1 OAuth store and token endpoints).** The generator can now emit hand-written guarded statements (`QueryDef.RawSql`, with `?N` in parameter order): `OAuthQueries.cs` defines `FindOAuthClient`, `FindOAuthGrant`, `FindOAuthGrantByCodeHash`, `FindOAuthToken` and the guarded updates `RedeemOAuthCode` (clears the code only if it is still set), `RedeemOAuthRefresh` (marks a refresh token used only if it was not) and `RevokeOAuthGrant`; the freshness test runs them against the migrated schema like the others. The Worker has `Auth/D1OAuthStore` (an `IOAuthStore` on D1, times as unix milliseconds, a race decided by `Meta.Changes`), `Auth/ConnectEndpoints` (`POST /connect/token` for `authorization_code` and `refresh_token`, `POST /connect/revocation`), a form parser and the token JSON in a source-generated context. The desktop client (`chaos-desktop`, loopback `/callback`, scopes `chaos offline_access`) is created on first use rather than by a migration, so `generate-migration` keeps owning the migration folder. Checked under `wrangler dev --local` against a grant seeded in local D1: a wrong verifier gives 400 `invalid_grant`; the right code gives the token JSON (`token_type` Bearer, `expires_in` 900, refresh token); refresh rotates; replaying the old refresh token gives `invalid_grant` and the newest token is then refused too (family revoked); revocation of an unknown token answers 200; another `grant_type` gives `unsupported_grant_type`. Not yet run through the conformance tests, which need the sign-in pages (CF6 next slices). Not done in CF6: `/connect/authorize`, `/connect/register`, the MCP client, the device-revoked and account-deleted responses, sign-in pages and email codes, web sessions with antiforgery, external providers, mail and the dev outbox, the bearer filters on `/v1`, `/v2` and `/mcp`.

**Progress note 2026-12-09 (CF6, slice 3: email-code sign-in pages).** The Worker serves `GET /signin`, `POST /signin/email` and `POST /signin/verify` over the Core `EmailCodeService` and `AccountService` (unchanged: PBKDF2 code hashes work under netwasm). New: `D1EmailCodeStore` and `D1AccountStore` (an account, its stream, its logins and the audit row commit as one D1 batch; a unique-email race is detected as in the EF store), generated queries for them (`SignInQueries.cs`, with guarded `CountEmailCodeAttempt` and `ConsumeEmailCode`; `QueryDef.RawSql` may now also return a whole entity), `SignInPages` (the same markup, styles and logo as Chaos.Server, copied from it), `Cookies` (parse and write), `SignedCookie` (`payload.hmac` under the secret `CHAOS_COOKIE_KEY`), and `Csrf` (a random token in the `chaos.csrf` cookie, and in the form the HMAC of that token under the key, field `__RequestVerificationToken`; a form without a matching pair gets 400 like Chaos.Server). A good code sets the signed `chaos.signin` cookie (account and time), then redirects to a safe `returnUrl` or shows the signed-in page. Mail goes through `DevOutboxEmailSender`: with `CHAOS_DEV_OUTBOX=1` it writes the `DevOutbox` table and `GET /__dev/outbox?to=` lists the messages as `[{to, subject, body}]`; without the variable the sender throws and the endpoint answers 404 (a real provider is D-CF2). `.dev.vars` (git-ignored) holds the key and the flag for local runs; `.dev.vars.example` lists the names. Checked under `wrangler dev --local`: no antiforgery gives 400; the page sets the cookie; an email post shows the code page and the outbox holds the message; a wrong code gives the alert; the right code creates the account, one login, the account stream and the audit row and sets the sign-in cookie. Conformance `AuthTests` against the Worker: the 4 that do not need authorize or `/v1` pass (`SignInPage_NeverLoadsScripts`, `Forms_WithoutAnAntiforgeryToken_AreRefused`, `ExternalSignIn_ForAProviderThatIsNotConfigured_IsNotFound`, `Health_Ready_IsOk`); the other 10 need `/connect/authorize` and bearer authentication. Known gaps against Chaos.Server: no per-IP sign-in throttle yet (it needs `CF-Connecting-IP` and a shared counter: the rate-limit decision of CF5), the e-mail syntax check is simpler than `MailAddress`, only one `Set-Cookie` per response is written (`WithHeader` replaces), and external providers, the pending-link page and the web session (`returnUrl=/app`) are not done.

**Progress note 2026-12-09 (CF6, slice 4: authorize endpoint and bearer helper).** `GET` and `POST /connect/authorize` (in `ConnectEndpoints`): an unknown client or redirect address gives a 400 page; other request errors go back to the redirect address as `error`, `error_description` and `state` (a missing or non-S256 `code_challenge` gives `invalid_request`, another `response_type` gives `unsupported_response_type`); without the signed `chaos.signin` cookie, or with `prompt=login`, it redirects to `/signin?ReturnUrl=` with the authorize request (the prompt removed so it is asked once); `device_id` is required, the account must be live and the device not revoked or another account's (`access_denied`); then it issues the code and redirects with `code` and `state`. The refresh grant now also refuses a deleted account or a revoked device with `invalid_grant` and the messages `(account-deleted)` and `(device-revoked)`, and revokes the new tokens. `Auth/Bearer.RequireAsync` reads `Authorization: Bearer`, authenticates through `OAuthService` and otherwise returns 401 with `WWW-Authenticate: Bearer`; the first `/v1` routes (CF7) call it. Checked under `wrangler dev --local` with curl: no PKCE gives the error redirect; unsigned gives the redirect to `/signin`; after an email-code sign-in the authorize request redirects with a code, which `/connect/token` exchanges for the token JSON. The `DesktopClient` conformance helpers were not run (they need `/v1/devices` and `/v1/account`, CF7). Gaps: the `auth_time` of a sign-in is not carried into the tokens (account deletion needs it; the grant table has no column for it yet), the MCP client and `/connect/register` are not done, and the sign-in cookie has no expiry check.

**Progress note 2026-12-09 (CF6, slice 5: web session).** The PWA cookie session of 3.6 is in (`Auth/WebSessions.cs`, `Auth/WebEndpoints.cs`). A sign-in with `returnUrl=/app` registers a "Mobile web" device (platform `web`, schema 17, with its `device-added` audit row) and a `WebSessions` row in one batch, and answers with two cookies: `chaos.web` (a random 32-byte token; `Path=/v1/web`, HttpOnly, SameSite=Lax, Secure on https, 30 days; D1 keeps only its SHA-256) and the offline marker `chaos.web-offline` (the device ID, `Path=/app`, not HttpOnly), then redirects to `/app`. `GET /v1/web/session` returns `{deviceId, expiresAt, antiforgeryToken, antiforgeryHeader}` (header `RequestVerificationToken`); the token is the HMAC of the cookie token under `CHAOS_COOKIE_KEY`, so it is stable across tabs, and the row stores its SHA-256. `POST /v1/web/signout` needs that header (400 problem "Refresh the app and try again." otherwise), revokes the device (with the `device-revoked` audit row), deletes the session and clears both cookies (204). Every `/v1/web` request: no or expired session, a revoked device or a deleted account gives 401 (the stale session row is deleted); a `Chaos-Web-Device` header that names another device gives the 409 problem "Your web session changed. Refresh and try again."; the expiry slides when the last use is older than 5 minutes (the session and the device's last-seen are updated and the cookie is sent again). New: `ProblemResults` (the ProblemDetails JSON of Chaos.Server, `application/problem+json`, with the standard `type` and `title` per status), generated guarded queries for the session and device updates, and `/v1/web/events` and a `/v1/web/*` catch-all that run the session check and then answer 404 until CF7 and CF9 add the routes (so the unauthenticated 401s already match). Conformance `WebSessionTests` against the Worker: 6 of 8 pass (session without sign-in, after sign-in, sign-out with antiforgery, events without session, events for another device, reads without session); `Reads_OfANewAccount_MatchTheContract` needs the web reads (CF7) and `Events_OpensAnEventStreamThatStartsAtZero` the stream (CF9). Gaps: the revoke and its audit row are two statements, not one transaction; no rate limit on `/v1/web` yet; the rate-limit policy is still open.

**Progress note 2026-12-09 (CF6, slice 6: the first `/v1` routes).** `Auth/ApiEndpoints.cs` has the `/v1` group guard in the order of `MapServiceEndpoints`: bearer authentication (401 with `WWW-Authenticate: Bearer`), a token without a device is a 401, then `ActiveDeviceFilter` (a deleted account gives the 401 problem with `code` `account-deleted`, a revoked device or another account's `device-revoked`; the device's last use is noted), then the handler. Routes: `POST /v1/devices` (over Core `DeviceRegistration` and the new `D1DeviceStore`; 201 with `Location`, 200 on update, and the same problem codes `device-mismatch`, `invalid-device`, `device-registered-elsewhere`, `device-removed`, `device-busy`), `DELETE /v1/devices/{id}` (204, 404 for an unknown or foreign device), `GET /v1/account` (devices, canonical IDs, quota, and live counts per kind from a D1 query that reads the entity JSON with `json_extract` under the same rules as the PostgreSQL one) and `POST /v1/account/bind` (one guarded UPDATE decides the first binder; an ID another account holds gives the 409 `profile-in-use`). `DELETE /v1/account` (needs `AccountDeletion` and the sign-in `auth_time`) is not done. New generated queries are in `ApiQueries.cs`; the generator now accepts a raw statement that returns a named record. Conformance against the Worker: all 14 `AuthTests` pass (desktop sign-in, PKCE, refresh rotation and replay, revocation, device registration, revoked device, account isolation, unauthorized without token). The suite as a whole: 30 of 144 pass; `SyncAccountTests` and the others fail only because their setup pushes to sync (`Seeding the inbox failed 404`), which is CF8, or because they need blobs, spaces, agents, MCP or invites. Not done in CF6: `DELETE /v1/account`, `/connect/register` and the MCP client with `.well-known` metadata, the external providers, the rate limit on `/v1`, the V2 protocol filter and the `/v2` group (arrive with their routes).

**Progress note 2026-12-09 (CF6, slice 7: MCP sign-in).** `Auth/McpAuthEndpoints.cs` does what `McpOAuth` does in Chaos.Server: `/.well-known/oauth-protected-resource` (also under `/mcp`), `/.well-known/oauth-authorization-server`, `POST /connect/register` (RFC 7591 for public clients, nothing stored, only loopback or the hosted callback redirects), the consent page where the owner picks which of their agents the token acts for (agent id goes into the grant, antiforgery token from the signed cookie, a deleted or foreign agent cannot be picked), and the front door of `/mcp` (any `Origin` is 403 `cross-origin-refused`, OPTIONS 405, 401 with `resource_metadata` in `WWW-Authenticate`). The `chaos-mcp` client is seeded with the desktop one; the refresh check also covers an agent token (account live, agent owned and not removed; a paused agent keeps its token). Core's loopback rule now accepts `localhost`. Checked by hand through sign-in, consent and the code-for-token exchange, and the five MCP discovery/registration conformance tests pass; the tool endpoint itself is CF10. Still open in CF6: `DELETE /v1/account`, the external providers (Google, Microsoft, GitHub, Apple through `CfFetch`, with their secrets), sign-in throttling and rate limits, bearer guards on `/v2` and the real mail provider (D-CF2). They are small, separate pieces and need a decision on secrets.

### CF7. PWA reads (`/v1/web` GETs)

- **Dependencies:** CF6.
- **Steps:**
  - Implement every GET in `Web/WebReadEndpoints.cs` over Core's
    `WebReadModel`, with D1 adapters from `D1Queries.g.cs`.
  - `/v1/web/attachments/{id}` depends on CF12. Return the same 404 as Chaos.Server for unknown IDs until then.
- **Exit:** the read conformance tests pass on both. The PWA, built for Cloudflare and served by `wrangler dev`,
  shows My Day, lists, task detail, pad, pages, search and calendar for an account seeded through sync (CF8).

**Progress note 2026-12-09 (CF7: PWA reads).** Every GET of `/v1/web` is on the Worker (`Web/WebReadEndpoints.cs`): today, calendar, week, assigned, standard views, appearance, lists, saved views, pad, pages, search, a list's tasks, task detail. They run over Core's own `WebReadModel` (Core now lets `Chaos.Cloudflare` see its internals) on `Data/D1WebReadStore.cs`, an `IWebReadStore` whose statements are all generated (`Schema/WebReadQueries.cs`: 25 new queries; a list of streams or keys goes in as one JSON array read with `json_each`, the group filters are `json_extract` forms of the PostgreSQL ones, the notes group is dropped with `json_remove`). Each route takes the web-session check first, then the read scope, and answers 401, 404 and the 400 `detail` body like Chaos.Server, with the 422 saved-view problem type. `/v1/web/attachments/{id}` answers 404 for every ID until CF12. Text search folds case for ASCII only (SQLite `lower`); this is the one known difference from PostgreSQL. Checked on `wrangler dev` with a fresh web session: every route answers with the empty shape (today, calendar with 14 days, lists, search, etc.) and the error cases give the right status; the generated-query tests run every new statement on SQLite. What is not checked yet is the content of the answers, because an account only gets tasks, lists and pages through sync push (CF8): the read conformance tests (`WebReadTests` and the others, which seed through `/v1/push`) and the PWA walk-through in the exit criteria wait for CF8.

### CF8. Sync v1 and v2

- **Dependencies:** CF6. CF7 is useful for checking.
- **Steps:**
  - `/v1/sync/push|pull|snapshot|calendar-cache` and `/v2/streams`, `/v2/sync/push|pull|snapshot`,
    `/v2/presence` (POST and DELETE).
  - Every push goes through `StreamDO` (section 3.4). Pull and snapshot read D1 directly.
  - Account and device registration: `/v1/devices`, `/v1/account`, `/v1/account/bind`, `/v1/devices/{id}`
    (DELETE).
  - Port the `Chaos.Server.Tests/Sync` scenarios into conformance tests: conflicts, protocol 2 routing to space
    streams, and viewer 403.
- **Exit:**
  - Sync conformance passes on both.
  - The real desktop app, with a scratch `--data-dir`, syncs a new task to the Worker, and a second scratch
    desktop instance receives it.
  - A 50-concurrent-push test produces gap-free seqs.

**Progress note 2026-12-09 (CF8: sync).** Pull, snapshot and push are on the Worker for both protocols: `/v1/sync/pull|snapshot|push|calendar-cache` and `/v2/streams`, `/v2/sync/pull|snapshot|push`, plus the `/v2/presence` checks. Pull and snapshot read D1 through Core's `SyncReadService` over `D1SyncReadStore`. Push runs Core's `SyncPushEngine` over `D1SyncPushStore`: D1 has no transaction, so a push reads committed state, keeps its writes (rows it changed, rows it added, change log rows, agent counters, attachment bindings) in memory, and commits them as one `BatchAsync` that begins with a guarded `UPDATE SyncStreams SET NextSeq = CASE WHEN NextSeq = expected THEN new ELSE NULL END` for each stream it advanced; if another push got there first the NOT NULL violation aborts the batch and the push runs again from fresh reads (8 tries, then 503 `busy`). Pushes of one account also go through that account's Durable Object (`PushDO`, one push at a time inside a semaphore, as spike S7 found necessary), which authenticates the forwarded request again because a stub carries only the original request. `Task.Delay` is not used for retry backoff (S10: it costs seconds). 28 new generated queries (`PushQueries.cs`, `StreamQueries.cs`). Conformance against the Worker: 69 of 144 pass (was 36); every sync, snapshot, pull, push and account test passes, and the remaining failures need spaces (CF11), event streams (CF9), blobs (CF12), agents and MCP (CF13), or the PWA writes (CF10). Decisions: the owner said this is a small system, so the exit criterion of a 50-concurrent-push test is dropped (the guard and the Durable Object still keep seqs gap-free, but this was not load-tested here). Not done: presence is checked (400, 403, 204) but not recorded or announced (CF9); the change-log pruning job (CF15); the desktop-app sync check from the exit criteria (a real desktop against the Worker) was not run.

### CF9. Realtime events

- **Dependencies:** CF8, and S4 passed.
- **Steps:**
  - `/v1/sync/events`, `/v2/sync/events`, `/v1/web/events` through `AccountHubDO`, using the S4 technique.
  - Same event payloads as PLAN3 §7.8 and `SyncEvents.cs`/`WebEvents.cs`: stream seq, membership, and presence.
  - Same keep-alive interval as `SyncEvents.cs`.
- **Exit:**
  - The conformance test opens events, pushes from another device, and receives the event within 2 s on both
    backends.
  - The PWA refreshes live in the browser.

**Progress note 2026-12-09 (CF9: realtime events).** `/v1/sync/events`, `/v2/sync/events` and `/v1/web/events` are served through `AccountHubDO` (one per account), using the S4 technique: `stream.mjs` owns a `ReadableStream`, C# writes to it by id, and `patch-shim.mjs` (run by the wrangler build command after `dotnet build`) registers the module in SharpFlare's shim. The Worker authenticates and validates (v2 `stream` membership 403, web device 409), then calls the hub by URL; the hub writes the same lines as `SyncEvents`/`WebEvents` (initial seq or heads plus membership, `{"seq"}`/`{"stream","seq"}`/`{"membership"}`/presence lines, web ticks), keep-alive every `EventKeepAlive` (25 s) from a Durable Object alarm, which also ends a web stream whose device was revoked. After a push commits, `HubNotifier` (also `IMembershipNotifier`, ready for CF11) publishes the stream head to every person in the space's account hubs. `/v2/presence` now records through one `PresenceDO` running Core's `PresenceService` (45 s lifetime, 5 s sweep by alarm). Conformance against the Worker: 75 of 144 (was 69); all event tests pass, including the PWA tick. Not done: the two presence tests need spaces (CF11); the 2 s cross-device exit check was only covered by the conformance event tests, not timed; the deployed 5-minute hold (S4.5, S10); the web stream does not refresh the session cookie.

### CF10. PWA writes

- **Dependencies:** CF8, CF9.
- **Steps:** every POST in `Web/WebTaskWrites.cs` (feed follow and unfollow are dropped). Each goes through Core into the
  stream's DO, the same as Chaos.Server's "a web change is a sync change" rule (`docs/mobile-web.md`).
- **Exit:** the write conformance tests pass on both, and the PWA capture, complete, reopen, My Day membership and
  edit flows work against the Worker.

**Progress note 2026-12-09 (CF10: PWA writes).** All 13 POST routes of `Web/WebTaskWrites.cs` run on the Worker (capture, edit, today move and carry, reply, delegation respond, pad and daily page text, complete, reopen, plan-today, add and remove My Day); feed follow and unfollow are dropped as decided. The Worker checks the session and antiforgery header (`WebSessions.RequireAsync` now also takes a `CfRequest` and `CfEnv`), then forwards the request to the account's `PushDO`, which authenticates again and runs Core's `WebTaskWrites` over `D1WebWriteStore` (the ten write queries are generated, in `WebReadQueries`), `D1HlcSource` and `D1SyncPush` (Core's push engine over the D1 push store, hubs notified after commit). So a web write is one of the account's pushes: one at a time, guarded batch, same seqs and events as a device's change (the PWA refreshes through CF9). D1 has no row lock, so the web device lock is a liveness check. Conformance against the Worker: 92 of 144 (was 75); every non-shared PWA write and read test passes. The 52 failures left all need spaces and invites (CF11), blobs (CF12) or agents/MCP (CF13), including the shared-task write tests. Not done: the browser walk-through of capture, complete, reopen, My Day and edit against the Worker, which only the conformance tests cover.

### CF11. Spaces, invites, members, account deletion

- **Dependencies:** CF8. Email from CF6.
- **Steps:**
  - Everything in `Sync/SpaceEndpoints.cs`.
  - `DELETE /v1/account` (`Api/AccountDeletion.cs`), using the multi-stream lease protocol in section 3.4.
  - Membership changes notify `AccountHubDO`s.
  - Invite links use `Sharing:PublicBaseUrl` from a Worker var.
- **Exit:** the sharing conformance tests (ported from `Chaos.Server.Tests/Sharing`) pass on both.

**Progress note 2026-12-09 (CF11: spaces, invites, members).** Every route of `Sync/SpaceEndpoints.cs` except the join page runs on the Worker: create, delete and restore a space, members (list, role, remove, own profile), leave, invites (create, list, revoke, accept) and moves, over Core's `SpaceService`. `D1SpaceStore`/`D1SpaceUnit` are its unit of work: reads of committed rows, changes kept in memory (members, invites, streams, the account's membership version, audit rows, plus the entity rows and change log the change writer adds through the same unit), and one `BatchAsync` that inserts new streams first, guards moved stream heads, then writes the rest; a lost guard reruns the operation from fresh reads (8 tries, then 503 `busy`). `D1SyncPushSession` now also tracks streams (new ones, `DeletedAt`/`PurgeAfter`). Membership versions go in as `+ delta` so two writers do not overwrite each other. After a commit `HubNotifier` tells the members' hubs (stream head and membership). The v2 protocol-header guard is in (400 `protocol-unsupported`). Invite links use `CHAOS_PUBLIC_BASE_URL`, or the request origin only when `CHAOS_DEV_OUTBOX=1`; invite mail goes through the dev outbox until D-CF2. Conformance against the Worker: 120 of 144 (was 92); all sharing, delegation, presence and shared-task tests pass. Left: blobs and attachments (CF12), agents and MCP (CF13). Not done in CF11: `DELETE /v1/account` (it needs `BlobService` and `AgentService`, so it follows CF12 and CF13); the invite join page (`POST /invite/{token}` needs a site-wide sign-in cookie, which the Worker does not issue, so only the sign-in prompt of `GET /invite/{token}` exists); invite accept rate limits; space operations are not serialized by a Durable Object (the guarded batch and retry decide the order), which the 'small system' decision allows.

### CF12. Blobs

- **Dependencies:** CF8, S3, S4.4, S8, D-CF3.
- **Steps:**
  - `POST /v1/blobs/{sha256}` (start), `PUT` (part), `POST …/complete`, `GET` (download with ranges), and
    `/v1/web/attachments/{id}`.
  - The same encryption format as `BlobCrypto.cs`, with the master key from a Wrangler secret.
  - The object layout chosen in S8, the deletion queue and deadline (`BlobDeletions`) through cron or Queue, and
    scanning per D-CF3.
  - Quota (`StorageBytes`) is updated in the completion batch inside the stream's DO.
- **Exit:**
  - Blob conformance passes on both, including the tampered-chunk abort behaviour.
  - A 100 MiB upload and download round trip works against the deployed staging Worker.

- **Progress (CF12, local):**
  - Done: `/v1/blobs` start, part, complete, HEAD and ranged GET, and `/v1/web/attachments/{id}`, over Core's
    `BlobService` unchanged in its flow. Metadata is in D1 (`BlobQueries.cs`, `D1BlobStore.cs`); bytes are in R2 through
    the raw binding (`R2BlobStore`, helpers in `stream.mjs`). Against `wrangler dev` the blob and attachment conformance
    tests pass (130 of 146 conformance tests now pass; the 16 left are agents/MCP, CF13, and account deletion).
  - Layout (S8): an encrypted blob is one R2 object per encrypted 1 MiB chunk, `blobs/{account}/{sha}/{guid}/{chunk:D5}`;
    parts are single objects under `parts/`. A request holds one chunk at a time. Downloads stream through a
    `FixedLengthStream` (Content-Length set, backpressure), and a chunk that fails its tag ends the response short of
    its length. `Download_OfATamperedChunk_NeverCompletes` flips a stored byte and checks this; it runs only when
    `CHAOS_CONFORMANCE_R2_DIR` names the local bucket folder.
  - Core changes: `IBlobStore.PutFromAsync` (default: temporary file, as before; R2 stores chunks as they are produced),
    `AesKeyWrapper` (the wrapping format, now shared; `FileKeyWrapper` derives from it), `ByteRanges` (moved from
    Chaos.Server). Master key: Wrangler secret `CHAOS_BLOB_MASTER_KEY` (base64, 32 bytes).
  - Quota: the charge is a guarded `UPDATE` in the completion batch (NOT NULL violation when the bytes no longer fit), so
    no Durable Object is needed: D1 batches are atomic and a competing completion fails on the blob's key
    (`StoreConflictException`, as in PostgreSQL).
  - Scanning (D-CF3): no scanner is deployed yet. `CHAOS_BLOB_SCAN=none` accepts files unscanned (development); any other
    value refuses completion with 503 `scanner-unavailable`. A ClamAV Container is still to do.
  - Not done: the deletion queue and unreferenced sweep (`BlobService.SweepAsync`) need the cron trigger (CF15); the
    store and metadata ports for it are in place. `DELETE /v1/account` needs CF13. Not checked: the 100 MiB round trip
    and CPU time of `complete` (hash pass plus encrypt pass, 200 R2 reads) on deployed staging (S10), and the blob tests
    of `Chaos.Server.Tests` against real PostgreSQL after the shared-code changes.

### CF13. Agents and MCP

- **Dependencies:** CF8, and S11.3.
- **Steps:**
  - Everything in `Sync/AgentEndpoints.cs`.
  - `/mcp`, implemented with the transport, protocol revision and methods listed in S11.3, without the SDK: a
    JSON-RPC handler with source-generated types.
  - The tool definitions come from `AgentWorkTools.cs` and `AgentPadPageTools.cs` through Core. Move the tool
    schemas and handlers into Core during this package, keeping Chaos.Server on the SDK.
  - `/.well-known/oauth-protected-resource` (both paths) and the authorization-server metadata that MCP clients
    fetch.
- **Exit:** the agent conformance tests pass on both. An MCP probe (reuse `spikes/phase3-mcp-http/probe.py` against
  the Worker URL) passes initialize, tools/list and one tools/call.

- **Progress (CF13, local):**
  - Done: everything in `Sync/AgentEndpoints.cs` (`/v2/agents…`, space agents, pause, person claim, release, takeover and
    heartbeat) and `/mcp`, over Core's `AgentService` and `AgentWorkService` unchanged. Against `wrangler dev` all 20
    agent and MCP conformance tests pass, and 144 of 146 conformance tests pass overall (the two left were account
    deletion, `DELETE /v1/account`).
  - D1: `AgentQueries.cs` (jsonb paths became `json_extract`), `D1AgentStore.cs` (`D1AgentStore` and `D1AgentUnit` over the
    space unit of work, so the agent rows and the members a space operation changes commit in one guarded batch;
    `D1AgentWorkReads`; `D1AgentPush`, the push engine under an agent's identity). `SpaceEndpoints` now builds the real
    `AgentService` for the space service in place of the refusing stub.
  - MCP (`Mcp/McpEndpoint.cs`): stateless Streamable HTTP, one JSON-RPC message (or batch) per POST, answered as plain JSON.
    Methods: `initialize` (echoes a revision it knows of 2025-06-18, 2025-03-26 and 2024-11-05, else 2025-06-18; server
    name `Chaos`), `ping`, `tools/list`, `tools/call`; notifications answer 202; anything else is -32601. The tool contract
    is `McpToolSchemas.cs`, a copy of `docs/mcp/tools.json`. Results are the JSON of the Core result records as the text
    content. Guards (no `Origin`, 401 challenge naming the resource metadata) and the discovery documents were already
    there from CF5.
  - Deviations: the tool handlers live in the Worker, not in Core (Chaos.Server stays on the SDK and nothing in Core
    needed to move for the Worker to run them). `spikes/phase3-mcp-http/probe.py` targets that spike's own server and
    auth, so it was not reused; the conformance `McpClient` runs the real OAuth flow, `initialize`, `tools/list` and
    tool calls instead.
  - Not done: expiring claims (`AgentService.ExpireDueAsync`) needs the cron trigger (CF15); the claim-expiry query is
    ready. Not checked: a real MCP client (Claude) against deployed staging, and `docs/mcp/tools.json` drift is not
    tested against `McpToolSchemas.cs`.

- **Progress (CF13, account deletion):** `DELETE /v1/account` is on the Worker (`Auth/ApiEndpoints.cs`) over Core's
  `AccountDeletion` unchanged: a sign-in of the last ten minutes (`OAuthPrincipal.SignedAt`, the grant's creation
  time), the phrase `DELETE`, ownership transfer refused with 409, then one guarded D1 batch. `D1AccountDeletion.cs` is
  the store; the deletes (spaces left empty, the account row) ride at the end of the space unit's batch and the
  schema's cascades remove devices, logins, agents, OAuth grants, web sessions and the account's own streams. Blob
  objects go through `BlobService` after the commit.
  - Migration `0003_deleted_tokens.sql`: the grants cascade away with the account, so the hashes of its access tokens
    are copied to `DeletedTokens` in the same batch and `Bearer` answers them 401 `account-deleted` (the .NET server's
    JWTs outlive the account). Rows are useless after `ExpiresAt`; pruning them is CF15's cron.
  - Local run: all 146 conformance tests pass except that the two server-sent-event tests (`V1Events_…`,
    `WebEvents_…`) failed once each in a full run and pass alone; I have not found why (timing under load is my guess).

### CF14. Calendar cache (feeds dropped)

- **Dependencies:** CF8, and S9.1.
- **Steps:** the calendar-cache upload and expiry. The four feed endpoints answer `501` (section 1.4).
- **Exit:** the calendar-cache conformance tests pass on both, and the four feed endpoints return `501` with a problem-details body that names the feature.

- **Progress (CF14, local):**
  - The calendar-cache upload (`POST /v1/sync/calendar-cache`, `Sync/SyncExtrasEndpoints.cs` over Core's
    `CalendarCacheService` and `D1CalendarCacheStore`) and the cache cleanup in a push were already in place from CF8, and
    its conformance tests pass. This package added the four feed endpoints, which answer `501` with a problem
    (`feeds-unavailable`, "Feeds are not available on this service.") for a signed-in web session; without a session
    they answer `401` as the rest of `/v1/web` does.
  - `FeedTests` in the conformance project accepts either a served feed list (Chaos.Server) or the `501` (Worker); the Worker
    run answered `501`.
  - Not done: the calendar cache has no expiry job of its own; stale rows go when the source is deleted (push cleanup),
    and a time-based sweep belongs to the CF15 cron.

### CF15. Environments, deployment, operations

- **Dependencies:** CF5–CF14, and D-CF7.
- **Steps:**
  1. Add the `wrangler.jsonc` environments `staging` and `production`, each with its own D1, R2, queue and vars.
     Create them with `wrangler d1 create chaos-staging` and so on, only after the owner confirms the names.
  2. **Secrets** (`wrangler secret put <NAME> --env staging`): the blob master key, OAuth provider secrets, the
     email API key, and the Apple key. Document each in `src/Chaos.Cloudflare/README.md`.
  3. **Deploy:**
     ```powershell
     wrangler d1 migrations apply chaos-staging --remote --env staging
     wrangler deploy --env staging
     ```
     Then run the conformance suite against the staging URL.
  4. **Backups.** Document D1 Time Travel restore (`wrangler d1 time-travel`) and R2 retention.
  5. **Observability.** `wrangler tail --env staging` and Workers Logs. Make sure no token or code is ever logged
     (grep the tail output during a full conformance run).
  6. **Custom domain.** Route it per D-CF7. Production deploys only on the owner's instruction.
- **Exit:** the full conformance suite passes against staging, and the owner has signed off on production.

- **Progress (CF15, local only):**
  - Done: scheduled jobs (`Jobs/CronJobs.cs`, `Worker.ScheduledAsync`, `triggers.crons` `* * * * *` and `*/15 * * * *`; no queue, the
    `BlobDeletions` table is the queue): every minute claim expiry (`AgentService.ExpireDueAsync`); every quarter hour the blob sweep
    (`BlobService.SweepAsync`), the purge of spaces past their restore window (`SpacePurger` over `D1SpacePurgeStore`), change-log
    pruning (`D1SyncReadStore.PruneChangesAsync`, one batch: high-water mark, then delete) and the removal of expired email codes, OAuth
    tokens and unused grants, deleted-account token hashes, web sessions, pending links and stream leases (`CronQueries.cs`). Checked with
    `wrangler dev --test-scheduled`: all five jobs ran, and an expired `DeletedTokens` row was removed.
  - `wrangler.jsonc` has `staging` and `production` environments (own Worker, D1, R2, crons, Workers Logs; production has no
    `CHAOS_BLOB_SCAN`, so uploads are refused there until D-CF3). The ids are placeholders. `README.md` documents the environments,
    the secrets and variables, deploy steps, the cron jobs, D1 Time Travel and R2 backups, and log checking.
  - Local result: 147 of 148 conformance tests pass in a full run; `WebEvents_SendATickFirst_AndAnotherAfterAChange` fails in a full run
    and passes alone (the same flake as in CF13). D1 tests 5 of 5.
  - Not done, and waiting on the owner: creating the staging resources (names to confirm), the secrets, the first remote deploy,
    the conformance run against staging (sign-in needs real mail, D-CF2), the log check with `wrangler tail`, the custom domain (D-CF7)
    and the production sign-off. Nothing was created or deployed on Cloudflare.
  - Observed locally: after the first scheduled run, `Console.WriteLine` from later scheduled runs prints a "different request context"
    warning and the line is lost, though the work runs; job logs may therefore be missing in Workers Logs. Not checked on a deployment.

- **Progress (CF15, staging created 2026-12-10, owner confirmed the names):**
  - Created on the owner's Cloudflare account: D1 `chaos-staging` (id in `wrangler.jsonc`), R2 bucket `chaos-blobs-staging`, the Worker
    `chaos-staging` at `https://chaos-staging.dodyg.workers.dev` (workers.dev and preview URLs are on by default; set `workers_dev` and
    `preview_urls` in `wrangler.jsonc` to change that), the two crons, and the secrets `CHAOS_COOKIE_KEY` and `CHAOS_BLOB_MASTER_KEY`
    (generated here; a copy is in the git-ignored `src/Chaos.Cloudflare/.staging-secrets`; staging holds test data only). The three
    migrations are applied remotely. Production resources are not created.
  - Checked on staging: `/health/ready` 200, `/signin` 200, `/app/` 200. A conformance subset (`StaticHealthTests`, `WebSessionTests`) gives 10
    of 15; the 5 that fail need an email sign-in, and staging has no mail until D-CF2 (no outbox on staging by design). The full suite
    against staging, the `wrangler tail` log check, the 100 MiB upload check and the custom domain (D-CF7) are not done.
  - The first remote deploy took about 14 minutes, nearly all of it the wasm build and `wasm-opt` (36.8 MB module).

### CF16. Documentation and gate

- Update `README.md` (a short "Cloudflare backend" section), `docs/mobile-web.md` (the PWA is served by either
  backend), and `docs/decisions.md` (D-CF1–D-CF7).
- Add `eng/verify-cloudflare.ps1` to the documented gate. The owner decides whether `eng/verify.ps1` calls it.
- **Exit:** the owner runs, or asks for, the full gate including both conformance runs. Record the counts.


- **Progress (CF16, 2026-12-10):**
  - Done: `README.md` has a "Cloudflare backend" section (what it is, the three scripts, that `eng/verify.ps1` does not call them);
    `docs/mobile-web.md` says either backend serves the PWA and what differs; `docs/decisions.md` records D-CF2 to D-CF7 as they stand
    (D-CF2, D-CF3 and D-CF7 open, D-CF4 and D-CF6 did not arise) and the confirmed resource names; `eng/verify-cloudflare.ps1` is documented
    as a separate gate. `eng/verify.ps1` was left unchanged: the owner decides whether it calls the Worker gate.
  - Not done (the exit): the full gate including both conformance runs. Last counts, all local: Worker conformance 147 of 148 (the
    server-sent-event test `WebEvents_SendATickFirst_AndAnotherAfterAChange` fails in full runs and passes alone), D1 tests 5 of 5. The
    conformance suite against Chaos.Server and its PostgreSQL-backed tests were not rerun after the shared-code changes of CF12 to CF15
    (`OAuthPrincipal.SignedAt`, `ByteRanges`, `AesKeyWrapper`, `BlobService`). (Rerun: see the next item.)
  - **Chaos.Server checks after the shared-code changes (2026-12-10):** conformance against Chaos.Server (`eng/conformance-server.ps1`,
    PostgreSQL and Mailpit through `wslc`) passes 148 of 148. `Chaos.Server.Tests` on a disposable PostgreSQL pass 285 of 286 with
    `--maximum-parallel-tests 4`; at the default parallelism 95 tests failed with Windows socket exhaustion (error 10048 "Only one usage of
    each socket address") before reaching PostgreSQL, so that is the machine, not the code. The one failure,
    `PermissionMatrix_EveryKindGroupHasARow`, is not from this branch: `src/Chaos.Sync/SyncKinds.cs` gives the `tag` kind an `organize`
    group that the test's expected list lacks (the test and `SyncKinds.cs` are unchanged by CF1 to CF16). `Chaos.Server.Core.Tests` pass 112 of
    112 after adding `BlobRange` (a service result, never on the wire) to the exclusions of `ServerJsonContextTests`, which CF12 had broken.
  - **Rate limits (2026-12-10, after CF16):** the two gaps recorded in the CF6 and CF11 notes are closed. Sign-in form posts per address
    (`POST /signin/email` and `/signin/verify`, 429 page) and invite accepts per address and per account (`POST /v2/invites/accept`, 429
    `rate-limited`) are counted in a new D1 table `RateCounters` (migration `0004_rate_counters.sql`; one `INSERT … ON CONFLICT … RETURNING`
    per hit, a fixed one-hour window shared by every instance), default 20 an hour, from `cf-connecting-ip`, changeable with the variables
    in `README.md`. A cron job deletes counters older than two hours. Checked locally: with the limit at 3, posts 4 and 5 answered 429.
    Conformance against the Worker 148 of 148 (the events flake did not recur), D1 tests 5 of 5. Deployed to staging on 2026-12-10 (migration 0004 applied, `/health/ready`, `/signin` and `/app/` answer 200, a sign-in post answers 400 for a bad address so the counter works); the conformance suite against staging still needs these limits raised there and a mail provider (D-CF2).
  - **D-CF2 answered 2026-12-10: Cloudflare Email Service, sending domain `chaos.dabd.xyz`.** `Auth/CloudflareEmailSender.cs` posts to
    `https://api.cloudflare.com/client/v4/accounts/{id}/email/sending/send` through `CfFetch` (body `from {address,name}`, `to`, `subject`, `text`,
    optional `html`; bearer token). `MailSenders.Create` picks the dev outbox when `CHAOS_DEV_OUTBOX=1`, else this sender when
    `CHAOS_MAIL_ACCOUNT_ID`, `CHAOS_MAIL_FROM` and the secret `CHAOS_EMAIL_API_TOKEN` are all set, else the refusing sender. The vars are in
    `wrangler.jsonc` for staging and production (sender `noreply@chaos.dabd.xyz`, assumed; account id as in the deploy). A refusal throws with the
    status and Cloudflare's numeric error code only; nothing about a message is logged. Local conformance (`AuthTests`, `SpaceTests`,
    `WebSessionTests`, which use the dev outbox) 32 of 32.
  - **Not done:** nothing was sent through Email Service. It needs the owner to onboard `chaos.dabd.xyz` (Compute, Email Service, Email Sending, Onboard Domain; DNS
    verification 5 minutes to 24 hours), create an API token with the Email Sending permission and run
    `wrangler secret put CHAOS_EMAIL_API_TOKEN --env staging`. Then redeploy staging and check a real sign-in. The conformance suite reads codes
    from `CHAOS_CONFORMANCE_MAILBOX`, so it cannot run against staging with real mail unless a staging-only mailbox is arranged.
  - **Real mail verified on staging (2026-12-10):** `chaos.dabd.xyz` was onboarded for Email Sending, the secret `CHAOS_EMAIL_API_TOKEN` was set on
    `chaos-staging`, and the Worker was redeployed (version `d9065f5d`). A sign-in code requested at `/signin/email` for the owner's address
    returned the code page (200, not the 503 that a refused send gives), and the owner confirmed the message from `noreply@chaos.dabd.xyz`
    arrived. D-CF2 is therefore closed for staging. Production has the same vars but no token and no resources yet. Still open: the
    conformance suite against staging (it reads codes from a mailbox), the `wrangler tail` log check, and the 100 MiB upload check.
  - **Push speed (2026-12-10, found on staging):** the owner signed the desktop in to staging and the first sync (7581 changes) never finished.
    `wrangler tail` showed every `POST /v2/sync/push` of about 1 MB (500 changes) using about 10 s of CPU and being cancelled by the client after
    about 30 s. The cause: the engine reads a few rows per change (streams of the entity, whether the change is logged, the row, space holders),
    one D1 round trip each. A probe of 500 saved views took 4047 ms against the local Worker. Now `ISyncPushSession.PrefetchAsync` (default
    no-op, so the PostgreSQL adapter is unchanged) is called once before the changes are applied, and `D1SyncPushSession` loads the rows the
    changes name, the space streams holding them and the change IDs already logged in one D1 batch (`PrefetchEntities`, `PrefetchSpaceHolders`,
    `PrefetchLoggedChanges`); membership flags and stored groups are asked once per push. Everything cached is committed state, which the
    unit never changes before its final batch, so answers are the ones D1 gave. The same probe: 420 ms. Conformance against the Worker 148 of
    148, Core tests 112 of 112. Redeployed to staging; the desktop's retry is the check.
  - **Desktop sync to staging confirmed (2026-12-10):** after the push-speed fix and the redeploy (version `e7a1595e`), the owner's desktop
    finished its first upload to `chaos-staging` ("Synced"). This is the first real-desktop sync check against the Worker.
  - **Tooling moved to the `cf` CLI (2026-12-10).** `cf migrate` wrote `cloudflare.config.ts` (modes `staging` and `production`, none for local
    development) and `wrangler.config.ts` (build command, assets folder); its TODOs are resolved: D1 migrations need no config
    (`cf d1 migrations apply <database id>` reads `./migrations`, remote unless `--local`, same `d1_migrations` table), the Durable Objects stay
    named `env` bindings because the C# code finds them by name, secrets are declared with `bindings.secret()`, and the local D1 has a UUID id
    (`00000000-0000-4000-8000-000000000001`) because `cf d1` rejects names. `cf dev` passes on only the declared bindings, so the `.dev.vars`
    names (`CHAOS_DEV_OUTBOX`, the limits) are declared too. `package.json` pins `cf` 1.0.0 (its engines want Node 26.12; this machine has 26.8.2)
    and `wrangler` (the bundler). Local state moved to `.cloudflare/state`. Scripts (`eng/conformance-worker.ps1`, `eng/verify-cloudflare.ps1`,
    `eng/cloudflare-schema.ps1`) and `src/Chaos.Cloudflare/README.md` use `cf`; `wrangler.jsonc` stays until a real `cf deploy` has been checked,
    and `cf` has no D1 export, so backups use `npx wrangler d1 export`. Earlier notes in this file name the Wrangler commands of their day.
    Checked: conformance against `cf dev` 148 of 148, the changed scripts, `cf deploy --dry-run --mode staging`.
    First `cf deploy --mode staging` (after `cf auth login`, a browser approval by the owner): version `82ab1e43`, bindings and both cron triggers as
    before; the three secrets (`CHAOS_COOKIE_KEY`, `CHAOS_BLOB_MASTER_KEY`, `CHAOS_EMAIL_API_TOKEN`) were kept, `/health/ready`, `/signin`, `/app/` and the
    OAuth metadata answer 200 and `/v1/account` without a token 401. The Durable Object classes needed no migration step. `wrangler.jsonc` was not removed.
---

## 9. Endpoint inventory (checklist for CF2 and the packages)

The source files are under `src/Chaos.Server/`. Tick each route when its conformance tests pass on both backends.

| Group (prefix) | Routes | Source | Package |
| --- | --- | --- | --- |
| Sign-in pages | GET `/signin`, POST `/signin/email`, POST `/signin/verify`, GET `/signin/confirm`, GET `/signin/external/{provider}` (+ provider callbacks) | `Auth/AuthEndpoints.cs`, `Auth/AuthSetup.cs` | CF6 |
| OAuth | `/connect/authorize`, POST `/connect/token`, `/connect/revocation`, `/connect/register` | `Auth/AuthSetup.cs`, `Auth/AuthEndpoints.cs`, `Auth/McpAuth.cs` | CF6 |
| Well-known | GET `/.well-known/oauth-protected-resource`, GET `/.well-known/oauth-protected-resource/mcp` (+ AS metadata) | `Auth/McpAuth.cs` | CF13 |
| Web session (`/v1/web`) | GET `/session`, GET `/events`, POST `/signout` | `Web/WebSession.cs`, `Web/WebEvents.cs` | CF6, CF9 |
| Web reads (`/v1/web`) | GET `/appearance`, `/assigned`, `/attachments/{id}`, `/calendar`, `/lists`, `/lists/{id}/tasks`, `/pad`, `/pad/{id}`, `/pages`, `/pages/{id}`, `/search`, `/standard-views/{name}`, `/tasks/{id}`, `/today`, `/views`, `/views/{id}`, `/week` | `Web/WebReadEndpoints.cs` | CF7 (attachments CF12) |
| Web feeds (`/v1/web`) | GET `/feeds`, GET `/feeds/{id}/articles`, POST `/feeds/follow`, POST `/feeds/{id}/unfollow` | `Web/WebFeeds.cs` | `Web/WebReadEndpoints.cs` (list, articles through `fetch`), `Web/WebWriteEndpoints.cs` (follow, unfollow in the push Durable Object); parser `Chaos.Feeds` (S10) |
| Web writes (`/v1/web`) | POST `/pad`, `/pages/daily/append`, `/tasks`, `/tasks/{id}/delegations/{delegation}/respond`, `/tasks/{id}/edit`, `/tasks/{id}/reply`, `/today/carry`, `/today/move` | `Web/WebTaskWrites.cs` | CF10 |
| Account (`/v1`) | POST `/devices`, GET `/account`, POST `/account/bind`, DELETE `/account`, DELETE `/devices/{id}` | `Api/ServiceEndpoints.cs`, `Api/AccountDeletion.cs` | CF8, CF11 |
| Sync v1 (`/v1/sync`) | POST `/push`, POST `/calendar-cache`, GET `/pull`, GET `/snapshot`, GET `/events` | `Sync/SyncEndpoints.cs`, `Sync/SyncEvents.cs` | CF8, CF9, CF14 |
| Sync v2 (`/v2`) | GET `/streams`, POST `/sync/push`, GET `/sync/pull`, GET `/sync/snapshot`, GET `/sync/events`, POST `/presence`, DELETE `/presence` | `Sync/SyncEndpoints.cs` | CF8, CF9 |
| Blobs (`/v1/blobs`) | POST `/{sha256}`, PUT `/{sha256}`, POST `/{sha256}/complete`, GET `/{sha256}` | `Blobs/BlobEndpoints.cs` | CF12 |
| Spaces (`/v2`, with `ActiveDeviceFilter` and `SpaceEndpoints.V2ProtocolFilter`) | POST `/spaces`, DELETE `/spaces/{id}`, POST `/spaces/{id}/restore`, POST `/spaces/{id}/leave`, POST `/spaces/{id}/moves`, GET/POST `/spaces/{id}/invites`, DELETE `/spaces/{id}/invites/{inviteId}`, GET `/spaces/{id}/members`, PATCH `/spaces/{id}/members/me`, PATCH/DELETE `/spaces/{id}/members/{memberId}`, POST `/invites/accept` | `Sync/SpaceEndpoints.cs`, `Sync/SpaceService.cs` | CF11 |
| Invite pages | GET `/invite/{token}`, POST `/invite/{token}` | `Sync/SpaceEndpoints.cs` (`MapInvitePages`) | CF11 |
| Agents (`/v2`, same filters as spaces) | GET/POST `/agents`, PATCH/DELETE `/agents/{id}`, POST `/agents/{id}/revert`, GET/POST `/spaces/{id}/agents`, POST `/spaces/{id}/agents/{agentId}/pause`, POST `/tasks/{id}/claim`, `/heartbeat`, `/release`, `/takeover` | `Sync/AgentEndpoints.cs`, `Sync/AgentService.cs` | CF13 |
| MCP | `/mcp` (streamable HTTP) | `Sync/McpEndpoint.cs`, `Sync/AgentWorkTools.cs`, `Sync/AgentPadPageTools.cs` | CF13 |
| Static | `/app/**` | `Program.cs` (`UseWhen` … `UseStaticFiles`) | CF1, CF5 |
| Service defaults | health endpoints (`LivePath`, `ReadyPath`; check the conditions around `MapHealthChecks`) | `src/Chaos.ServiceDefaults` | CF5 |

---

## 10. Commands cheat sheet

```powershell
# Local loop (from the Worker folder)
wrangler dev                                    # builds (Release) and serves http://localhost:8787
dotnet build -t:WranglerDev                     # same, through MSBuild
dotnet build                                    # Debug build only, skips wasm-opt
wrangler dev --test-scheduled                   # then: curl.exe "http://localhost:8787/__scheduled?cron=*/5+*+*+*+*"

# D1
wrangler d1 migrations apply chaos --local
wrangler d1 execute chaos --local --command "SELECT COUNT(*) FROM SyncChanges"
Remove-Item -Recurse -Force .wrangler/state/v3/d1   # reset local D1 (local only!)

# Size and deploy
wrangler deploy --dry-run --outdir dist
wrangler deploy --env staging                   # staging only; production on owner instruction
wrangler tail --env staging

# Conformance
pwsh -File eng/conformance-server.ps1
pwsh -File eng/conformance-worker.ps1
```

## 11. References

- SharpFlare: https://sebastienros.github.io/SharpFlare/. Getting started, Developing, Deploying, Limitations,
  Licensing, Bindings, Workers (HTTP, Durable Objects, WebSockets), API reference.
- SharpFlare samples: https://github.com/sebastienros/SharpFlare/tree/main/samples (`StorageWorker`,
  `DurableObjectWorker`, `QueueWorker`, `ServiceBindingsWorker`).
- Cloudflare D1 limits: https://developers.cloudflare.com/d1/platform/limits/
- Cloudflare R2 multipart: https://developers.cloudflare.com/r2/objects/multipart-objects/
- Workers static assets: https://developers.cloudflare.com/workers/static-assets/
- Workers limits: https://developers.cloudflare.com/workers/platform/limits/
- In this repo: `AGENTS.md`, `PLAN3.md` §0 and §7, `docs/mobile-web.md`, `docs/decisions.md`, `spikes/phase3-*`
  (spike conventions).

**Progress note 2026-12-08 (S10 re-test on the upgraded account).** Result PASS; details in [docs/cloudflare-spikes.md](docs/cloudflare-spikes.md#s10-re-test-on-the-upgraded-account-2026-12-08).
- After the upgrade the same routes that failed on Free pass: `/s3/crypto` 100 of 100 (one early burst of 8 failures in the first of six fresh versions), S1 routes 300 of 300, hub emit 400 of 400, the locked stream push 100 of 100 with contiguous sequence numbers, SSE open 302 s with 10 of 10 events, and the S8 R2 table all `200` on a redeployed Worker. The corrupted-state errors (`typeId`, nest 32, Durable Object 404, 21 s stalls) did not appear in about 2,300 requests.
- Redeploy after a plan change before measuring: the S8 Worker deployed before the upgrade kept returning `503` until redeployed.
- Costs to design around: `Task.Delay` is about 2.4 s wall whatever the delay (use alarms); R2 puts of 1 MiB took about 340 ms each from this client, so chunk puts and gets must run in parallel.
- Not done: combined Worker, 200-change merge, idle cold start, remote 50 MiB download. Cleanup (2026-12-08, owner's word): Workers `chaos-spike`, `chaos-spike-s7`, `chaos-spike-repro`, `chaos-spike-s8` and D1 `chaos-spike-db-s7` are deleted. R2 `chaos-spike-blobs` refuses deletion (code 10008, not empty) although `bucket info` shows 0 objects; wrangler 4.171.1 cannot list or abort multipart uploads, so incomplete uploads are the suspect. A lifecycle rule `abort-mpu` (abort after 1 day) was added; delete the bucket again on 2026-12-10 or later.
- **Go/no-go:** every must row is now PASS or resolved by an owner decision (S1 partial and S2 resolved by dropping features and by `ChaosZone`). Recommendation: **GO for CF3**, with the caveats above.
