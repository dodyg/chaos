# Chaos.Cloudflare

The Chaos Worker (CLOUDFLARE.md): the same HTTP API as `src/Chaos.Server` on Cloudflare Workers, built with SharpFlare for `net11.0-netwasm`.
It is not in `Chaos.slnx`; build and check it with `pwsh eng/verify-cloudflare.ps1`. Run it with `npx wrangler dev --local` in this folder
(build the PWA first: `npm run build:cloudflare` in `src/Chaos.Web`).

## Coding rules

1. Every JSON type is listed in a `JsonSerializerContext`. Never call `JsonSerializer` without a `JsonTypeInfo`.
2. No `.Result`, `.Wait()`, `GetAwaiter().GetResult()`, `Thread`, `Timer`, `Task.Run` or `Parallel`.
3. No statics that hold a `CfRequest`, `CfResponse`, `CfEnv` or JS handle. Static `CfRouter` instances are allowed.
4. Never log tokens, codes, cookies, the master key or request bodies.
5. Error responses use the problem-details JSON shape of Chaos.Server: `type`, `title`, `status`, `detail`, plus `code`.
6. Every D1 statement comes from `Data/D1Queries.g.cs`. A hand-written SQL string is a review failure; add the query to
   `src/Chaos.Cloudflare.Schema` and regenerate (`eng/cloudflare-schema.ps1`).

## Layout

- `Worker.cs`: entry point and routes. The last route is the empty 404 that Chaos.Server gives unknown paths.
- `SecurityHeaders.cs`: the headers of `Chaos.Server.Web.SecurityHeaders`. `public/_headers` carries the same for the static PWA.
- `wrangler.jsonc`: `run_worker_first` lists the paths the Worker owns; everything else (`/app/*`) is static assets.
- `Data/`: generated D1 statements and the Worker-only row classes. `migrations/`: generated D1 migrations.
