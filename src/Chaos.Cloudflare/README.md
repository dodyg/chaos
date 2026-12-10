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

## Environments

`wrangler.jsonc` has three: the top level (local development, `wrangler dev --local`), `staging` and `production`. Wrangler does not
inherit bindings, so each repeats them. Proposed names, none created yet (CLOUDFLARE.md CF15 waits for the owner to confirm them):

| | Worker | D1 | R2 |
| --- | --- | --- | --- |
| local | `chaos` | `chaos` (local only) | `chaos-blobs` |
| staging | `chaos-staging` | `chaos-staging` | `chaos-blobs-staging` |
| production | `chaos-production` | `chaos-production` | `chaos-blobs-production` |

There is no queue: the deletion queue of blobs is the `BlobDeletions` table and every job below runs from a cron trigger. Production has no
`CHAOS_BLOB_SCAN`, so uploads are refused there until a scanner is chosen (D-CF3).

### Create and deploy (staging; production only on the owner's instruction)

```powershell
cd src/Chaos.Cloudflare
wrangler d1 create chaos-staging          # copy the id into env.staging.d1_databases in wrangler.jsonc
wrangler r2 bucket create chaos-blobs-staging
wrangler secret put CHAOS_COOKIE_KEY --env staging
wrangler secret put CHAOS_BLOB_MASTER_KEY --env staging
wrangler d1 migrations apply chaos-staging --remote --env staging
wrangler deploy --env staging
```

Then run the conformance suite against the staging URL (`CHAOS_CONFORMANCE_BASE_URL`, see `eng/conformance-worker.ps1`). The
mail outbox of the tests (`CHAOS_CONFORMANCE_MAILBOX`) and `CHAOS_DEV_OUTBOX` exist only for local runs: staging has no real mail
until D-CF2 is answered, so the sign-in tests cannot run there yet.

### Secrets and variables

| Name | Kind | What |
| --- | --- | --- |
| `CHAOS_COOKIE_KEY` | secret | Signs the sign-in and antiforgery cookies. Any long random string. Changing it signs everyone out. |
| `CHAOS_BLOB_MASTER_KEY` | secret | Base64 of 32 random bytes; wraps each blob's data key. **Losing it makes every stored blob unreadable**: keep a copy outside Cloudflare. |
| `CHAOS_BLOB_SCAN` | var | `none` accepts uploads unscanned (staging, until D-CF3). Absent or any other value: uploads are refused. |
| `CHAOS_PUBLIC_BASE_URL` | var | The public address (D-CF7), for invite links and the OAuth metadata. Absent: the address of the request. |
| `CHAOS_SIGNIN_IP_PER_HOUR`, `CHAOS_INVITE_IP_PER_HOUR`, `CHAOS_INVITE_ACCOUNT_PER_HOUR` | var | Limits per hour for sign-in form posts per address, invite accepts per address and invite accepts per account (default 20 each; counted in D1, `RateCounters`). Raise them only for the conformance suite. |
| `CHAOS_EMAIL_API_TOKEN` | secret | A Cloudflare API token with the Email Sending permission, for the account in `CHAOS_MAIL_ACCOUNT_ID`. Without it (and without `CHAOS_DEV_OUTBOX`) no mail is sent. |
| `CHAOS_MAIL_ACCOUNT_ID`, `CHAOS_MAIL_FROM`, `CHAOS_MAIL_FROM_NAME` | var | The Cloudflare account id, the sender address (its domain must be onboarded under Email Service, Email Sending; staging and production use `noreply@chaos.dabd.xyz`) and the sender name (default `Chaos`). Mail goes through the Email Service REST API (D-CF2). |
| `CHAOS_DEV_OUTBOX` | var | `1` writes mail to the `DevOutbox` table and serves `/__dev/outbox`. Local only; never set it in staging or production. |
| `CHAOS_ENV` | var | A label (`staging`, `production`). |

Not yet used, and added by the work that needs them: the OAuth provider secrets (external sign-in) and the
Apple key (D-CF6).

### Scheduled jobs

Two cron triggers run what Chaos.Server runs as background services (`Jobs/CronJobs.cs`): every minute, claim expiry; every
fifteen minutes, the blob sweep (unreferenced blobs, the deletion queue, unfinished uploads), the purge of spaces past their restore window,
the pruning of the change log, and the removal of expired email codes, OAuth tokens and unused grants, web sessions, pending links,
stream leases and the deleted-account token hashes. Presence needs no job (its Durable Object expires reports itself). Test one locally with
`wrangler dev --test-scheduled` and `curl "http://localhost:8787/__scheduled?cron=*/15+*+*+*+*"`.

### Backups and restore

- **D1:** Time Travel keeps point-in-time history (30 days on the paid plan). Restore with
  `wrangler d1 time-travel restore chaos-production --timestamp=<ISO time> --env production`; look first with
  `wrangler d1 time-travel info chaos-production --env production`. A restore replaces the whole database, so the blobs and the metadata can
  disagree afterwards: the blob sweep removes objects that no row names, but a row whose object is missing is not repaired (see R2 below).
  Export a copy before a risky migration: `wrangler d1 export chaos-production --remote --output backup.sql`.
- **R2:** there is no versioning or point-in-time restore. A deleted object is gone; the service deletes objects only through the
  `BlobDeletions` queue, a day or more after the last reference went. Keep the master key safe: without it a copy of the bucket is useless.
  Replicate the bucket (`rclone`) if a copy is wanted.

### Observability

`wrangler tail --env staging` streams the logs and Workers Logs keeps them (`observability` is on in staging and production). The Worker
logs no tokens, codes, cookies or request bodies: only job names and counts, hub failures by exception type, and the status of requests.
Check this before a release: run the conformance suite against staging while `wrangler tail --env staging --format json` writes to a file, then
search the file for the bearer tokens, codes and cookies the suite used.
