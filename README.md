# chaos
A feeble attempt to organize modern life

Chaos is a personal planner for Windows that works without an account or a network: capture a
task in any of six languages, plan the week, choose today's work, get reminders, and keep your
data in a local SQLite database you can back up, export and restore. `SPEC.md` describes the
product and `PLAN.md` the Phase 1 implementation.

## Run it

Requirements: Windows 10 2004 or later (Windows 11 recommended), the .NET SDK pinned in
`global.json` (11.0.100), Node 26 and the WebView2 Runtime.

```powershell
dotnet tool restore
dotnet restore Chaos.slnx --locked-mode
dotnet run --project src/Chaos.Desktop -c Release -- --data-dir .\local-data
```

Without `--data-dir`, data lives in `%LOCALAPPDATA%\Chaos`. A second start with the same data
folder hands its request to the running window (`--capture` focuses quick add, `--pad` opens a
new pad note).

## Check it

Enable the formatting check before each push (once per checkout):

```powershell
pwsh -File eng/install-git-hooks.ps1
```

The push hook runs `npm run format:check` for both frontends, using their installed
dependencies. Build the desktop project first to generate its client and install its
dependencies; run `npm ci` in `src/Chaos.Web` for the web frontend. If formatting fails,
run `npm run format` in the reported frontend, commit the fixes and push again. Commit
or stash frontend edits before pushing so the check covers the committed version.
Git hook settings are local, so each new checkout needs the setup command above.

```powershell
pwsh -File eng/verify.ps1
```

Locked restore, Release build (which also type-checks and bundles the frontend), every TUnit
project and Slopwatch. Frontend component tests run with `npm test` in
`src/Chaos.Desktop/frontend` after a build.

## Cloudflare backend

Besides `src/Chaos.Server` (ASP.NET Core and PostgreSQL), the same HTTP API runs as a Cloudflare Worker, `src/Chaos.Cloudflare`
(C# compiled to WebAssembly with SharpFlare and NetWasm; D1 for data, R2 for blobs, Durable Objects for push, realtime and presence). Both share
the host-agnostic `Chaos.Server.Core` and are held to the same black-box suite, `tests/Chaos.Api.Conformance`. The Worker is not part of
`Chaos.slnx`. Feeds are served too: the shared `Chaos.Feeds` parser (XmlEssentials, no `System.Xml`) runs in the Worker. `CLOUDFLARE.md` is the plan and its progress notes;
`src/Chaos.Cloudflare/README.md` covers the code rules, environments, secrets, deploy and operations.

```powershell
pwsh -File eng/verify-cloudflare.ps1      # builds the PWA and the Worker, applies the migrations to an empty local D1, dry-run deploy
pwsh -File eng/conformance-worker.ps1     # the conformance suite against `cf dev`
pwsh -File eng/conformance-server.ps1     # the same suite against Chaos.Server
```

`eng/verify.ps1` does not call these. They are separate gates, and the Worker build alone takes several minutes.

## Package it

```powershell
pwsh -File eng/package-msix.ps1
```

Builds `artifacts/msix/Chaos_<version>_x64.msix`. Signing, installing and the desktop acceptance
checklist are in `docs/acceptance.md`. Only the installed package delivers Windows notifications
after Chaos exits; a plain run shows reminders inside the app.

## Documents

- [Mobile web](docs/mobile-web.md) covers building Chaos.Server or the Cloudflare Worker and installing the PWA from `/app`.
- `docs/acceptance.md`: recorded checks and the interactive release checklist
- `docs/desktop-support.md`: what the Windows shell does and its limits
- `docs/data-transfer.md`: backup, export and import formats
- `docs/decisions.md`: implementation decisions
- `docs/dependency-versions.md`: pinned versions
