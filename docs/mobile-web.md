# Mobile web (PWA) plan

The PWA ships with Chaos.Server. The first four phases cover editing, planning, completion,
collaboration, capture, saved views, and shared reading. See the [phased implementation plan](#phased-implementation-plan)
for scope and verification. Physical iPhone and Android acceptance is pending.

## Run and install

Build or publish `src/Chaos.Server` with the .NET SDK and Node.js 22.12 or newer available on the
build machine. The server build restores the locked Vite/React dependencies and bundles the app
under `wwwroot/app`. The published server serves those files directly.

Join the account from Chaos desktop and let it sync the Inbox. On your phone, open `/app` on the
same trusted HTTPS origin and sign in with the same account. Use **Add to Home Screen** from the
browser menu. Open My Day or a list while connected to save it for offline viewing.

Use the existing Chaos.Server deployment. Persist its ASP.NET Core Data Protection key ring across
releases and share it across replicas so they can validate the same web session cookies. The web
app listens for account sync events while open and refreshes the active view when changes arrive.
It also refreshes every ten seconds while visible as a fallback, and on reconnect or return to the
foreground. Desktop clients receive sync events through the existing service. The app keeps My Day, the list picker and the last opened
list in the browser. The active desktop appearance and My Day color or built-in scene sync to the
web app and are cached for offline use. Custom desktop background images remain on that computer.
Task notes, saved view results, and reference material are fetched while connected. Signing out clears
the browser's offline task data. Lists of the shared spaces you belong to appear below Personal,
grouped by space with your role there.

Open **Calendar** from My Day to see 14 days of planned tasks, deadlines, and meetings. Use the
space picker to narrow the agenda, and tap a task to edit its dates if you have permission.
Meetings come from calendars synced by desktop and appear in All spaces and Personal for the
signed-in user. The agenda requires a connection.

Either backend can serve the PWA. On the Cloudflare Worker (`src/Chaos.Cloudflare`, see `CLOUDFLARE.md`) the app is built with
`npm run build:cloudflare` in `src/Chaos.Web` and served from the Worker's static assets at `/app`, with the same security headers; the API
routes run in the Worker. Sign in, installation and offline use are the same. Differences: no feeds (the Feeds view gets a 501) and, until an
email provider is chosen (D-CF2), email sign-in only works where the dev outbox is on.

## Goal

Open your tasks on a phone through a URL, with no app store. Installable with "Add to Home Screen".
Online actions only. The last-read list is cached so the app opens with no signal, but edits need a
connection.

## Decisions this rests on

- **No offline edits.** The server is the only place changes are merged, so the browser needs no
  merge code. That is why no WASM (NetWasm) and no TypeScript port of `Chaos.Sync` are needed.
- **Same origin.** `Chaos.Server` serves the PWA's static files, so CORS stays off (PLAN2 8.5).
- **A web change is a sync change.** The server turns each web action into a normal change and
  pushes it through the existing `SyncService` push path. The desktop receives it by pull and SSE
  like any other device's change. Conflict rules are unchanged.
- **Cookie session, not tokens in JS.** The web app uses an HttpOnly, SameSite=Lax cookie issued
  after the existing sign-in pages. No access or refresh token reaches the page. Writes need an
  anti-forgery token. (Alternative: OpenIddict public client with PKCE. More code, no benefit here.)

## Decisions

| ID | Question | Decision |
| --- | --- | --- |
| D1 | Where does mobile web fit in PLAN2? | A follow-on work package after P16, recorded in `docs/decisions.md`. |
| D2 | How does a phone reach the server? | The server's trusted HTTPS URL. Deployment can use a public host or private HTTPS through Tailscale. |
| W1 | Which screens are in the first release? | My Day, list picker, lists and task detail, with task capture, complete, reopen and My Day membership. |

## Shared spaces

The app reads the account stream and the stream of every shared space the person belongs to (PLAN3 Q21).

- **Lists are grouped by space.** `GET /v1/web/lists` returns Personal first, then each shared space by name,
  with the caller's role. The list picker shows each space as its own group, and a shared list's screen names
  its space and says, once, "You are a viewer of this space" (or owner, or editor).
- **The same rules as the desktop.** Every web write is pushed through `SyncService` with protocol 2, so a
  change to a shared task is routed to the space stream and checked against the member's role on the server.
  Owners and editors add tasks to the space's lists and complete or reopen its tasks. A viewer's write is
  refused with 403 and a plain message; the app disables the check box and the complete button with
  "Viewers cannot change tasks". The server's `canChange` on each task and space is what the app reflects.
- **Assignees and authors are shown.** Shared tasks carry their assignees' names (the signed-in person is
  "You") in list rows and in the task's details. The task detail lists the task's updates and comments with
  their authors; an entry an owner removed keeps a "Removed by an owner" placeholder.
- **Personal choices stay personal.** Adding a shared task to My Day is an overlay in the account stream, so a
  viewer can do it too.
- **Live changes and removal.** `/v1/web/events` wakes the app for any stream the person can read and for a
  membership change, so a change in a shared list, or the person's removal from the space, refreshes the open
  view at once. After a removal, the space's lists and tasks answer 404.
- **Search and readers.** Search includes tasks, pad notes, and pages from Personal and accessible
  spaces. The Pad and Pages screens group entries by space. Open a parent page to browse its subpages.
  Daily pages have their own section. Membership changes refresh search and
  open readers. An attachment is available while its owning content is available to the account.
- **Saved views.** Lists links to desktop-authored saved views. A shared view runs in its owning
  space. A Personal view can include results from the spaces the member can read.
- **Standard views.** Lists also opens Today, Upcoming, Overdue, Waiting, Recently completed,
  Assigned to me, and Delegated by me. Today shows open work planned or due on the profile date.
  My Day opens the personal day plan from the main navigation.
- **Feeds.** Follow or unfollow RSS and Atom feeds on desktop. The subscription address and title
  sync to your account. The PWA's Feeds tab requests recent articles from the publisher when you
  open a feed. The desktop's downloaded articles, refresh settings, and fetch state stay on that
  device. The PWA reader is online and supports feeds reachable on public HTTP or HTTPS addresses.
- **Completion respects the task's rules.** Editors can complete a recurring occurrence. An assigned
  editor or owner can record their own completion on a task that requires each assignee to finish.
  The detail shows the remaining assignees and, when the series continues, the next occurrence and host.
  Shared pad and page editing and task field history remain desktop workflows.

## Sync mapping

- A change to a task in a shared space is routed to the space's stream and checked against the member's role
  like any device's change; My Day items and other personal overlays go to the account stream whatever the
  task's space.
- Capture writes the task's `create`, `title`, `notes`, `status`, `place`, `position`, `priority`,
  `estimate`, `category`, `planned`, `due` and `deleted` groups. The account's Inbox is the default, and a
  list chosen in the picker may be a shared one.
- Complete and reopen write the `status` group and its terminal timestamps. Ordinary reopening resets
  the status to **Not started**. Completion leaves existing subtasks in their current state.
- Completing a recurring task closes the occurrence and writes its successor, if any, in the same
  transaction. Desktop and the server use the same recurrence calculation and deterministic IDs. If
  concurrent completions pick different timed slots, sync retires the competing occurrence and its task.
  Recurring reopen, series editing, and rotation setup use the desktop controls.
- **My part complete** writes the caller's `task_assignee.done` group. The task closes when the last
  live assignee completes their part, using the latest completion timestamp. Repeated requests report
  the current state without recording another completion.
- My Day shows open and finished tasks from the synced day plan in its saved order. It uses the
  synced profile time zone, with UTC as the fallback before a profile arrives.
- If the day plan has not been initialized, My Day shows open tasks assigned to the date in the
  confirmed week. Editing membership or completing a task from that initial plan saves the plan.
- Adding to or removing from My Day writes day-plan membership through sync. Planned and due dates
  belong to the task and are independent of membership.

## Phased implementation plan

The aim is to run a normal day from the phone. Today the PWA already supports My Day, personal and shared
lists, capture, ordinary completion and reopening, search, and reading personal pad notes, drawings and
pages. Shared task details already show assignees and authored updates. Build on those screens first.

Phase 1 is the first release cut. Phase 2 extends completion through shared rules callable from Chaos.Server.
Phase 3 adds a weekly agenda, shared-work responses, and quick capture. Phase 4 builds on the existing readers.

### Phase 1 — Edit tasks and run My Day

The phone can edit task details and use profile-local date shortcuts. My Day has move-up and move-down
controls for open tasks. **Carry unfinished tasks** defaults to yesterday and accepts an earlier date.
Carrying copies open tasks to today without removing them from the source day. List and search rows offer
a direct **Add to My Day** action.

- **W8 · Task detail.** Allow online edits to title, notes, status, planned date and due date. Add **Plan today**,
  **Plan tomorrow** and **Clear planned date**, using the profile time zone. Send only changed fields.
  Route terminal status changes through the existing completion and reopen actions so the editor respects
  recurrence and per-assignee rules. Keep unsaved text in the open editor after a failed save and offer retry.
- **W9 · My Day.** Add reorder controls, carry unfinished tasks from a prior day into today, and add to My Day
  directly from list and search results. Use the personal day plan for membership and order, including for
  tasks in a shared space.

**Acceptance criteria**

1. On a physical iPhone and Android phone, install the PWA, capture a task, edit its notes, plan it for tomorrow
   and put it third in My Day. Desktop shows the same text, date and position. Clearing its planned date
   preserves its deadline and My Day membership. A desktop edit appears in the open phone view.
2. Carry an unfinished task forward twice. Today contains one entry. A shared-space viewer can reorder it in
   their own day. The server refuses the viewer's edits to the shared task, and a teammate's day order is unchanged.
3. Interrupt a note save. The editor retains the text and reports the unconfirmed save. Reconnect and retry,
   then reopen on desktop and verify the text. Opening cached My Day offline shows its last refresh time.

**Verification on 2026-12-04**

- PostgreSQL web tests passed 14/14. They exercised desktop sync, deadline and time preservation,
  My Day ordering and repeat carry-forward, and the separation between shared-task permissions and
  each member's personal day plan.
- PWA component and contract tests passed 24/24, including retrying an unconfirmed note save with
  the draft intact. Web lint and formatting checks passed.
- The full gate passed the Release build and the Domain (337), Application (146), Infrastructure (875),
  and Sync (85) suites. Server finished 260/261 with an existing permission-matrix mismatch. The gate
  stopped there. Separate Desktop runs passed 114/114 .NET tests and 402/402 frontend tests. The separate
  Slopwatch run flagged an existing empty catch in the feed parser.
- Installing on physical iPhone and Android devices and repeating the online and offline scenarios
  above remains pending because neither device was available in the verification workspace.

### Phase 2 — Complete recurring and individually assigned work

- **W7 · Shared completion rules.** Make the desktop recurrence and per-assignee decisions callable from
  server-side web commands. Use the same occurrence identity, rotation and completion side effects. Replace
  the desktop-only prompt for supported actions with **Complete occurrence** or **My part complete**.
  Show the successor or remaining assignees after the server confirms the action. Series and rotation setup
  stay on desktop. The new occurrence copies template subtasks, available tags, and relative reminders.
  If another member completes the occurrence, the reminder owner's desktop restores their private relative
  rules on sync.

**Acceptance criteria**

1. Complete an occurrence from the phone while desktop is closed. On the next sync, desktop shows the same
   successor, date and rotation assignee. Repeat with a retried request and simultaneous desktop completion.
   Each scenario produces exactly one successor.
2. With two required assignees, the first person's completion leaves the task open and shows who remains.
   Retrying it adds no second completion. The last required person's completion closes the task on both clients.
   A viewer cannot complete the task through either the UI or a direct web request.

**Verification on 2026-12-05**

- Four PostgreSQL scenarios exercised the web commands and real desktop sync. A phone-only completion,
  a retry, and races with desktop on both fixed and completion-relative schedules converged on one active
  successor, with the same date and rotation host on both clients. The timed race used `Africa/Cairo`.
  The successor copied the template subtask, and the reminder owner's desktop restored the relative rule.
- Two assignees completed in turn. The first completion left the task open and identified the remaining
  assignee. A retry recorded no second mark. The last completion closed the task on both desktops, and
  a viewer's direct request returned 403.
- PWA tests passed 25/25, including the completion controls and successor and assignee feedback.
  Focused SQLite recurrence tests passed 16/16. Web lint and formatting checks passed.
- The full gate passed Release build, Domain (337), Application (146), Infrastructure (875), and
  Sync (85). Server finished 264/265 with the existing permission-matrix mismatch. Separate Desktop
  runs passed 114/114 .NET tests and 402/402 frontend tests. Slopwatch flagged the existing feed-parser
  catch. On the final build, all four Phase 2 scenarios, 14 PostgreSQL web regression tests, and
  16 focused SQLite recurrence tests passed.
- The automated scenarios use the web API and component tests. Repeating them in an installed PWA on
  physical phones is pending.

### Phase 3 — Plan the week, respond and capture

Open **My Week** from My Day and **Assigned to me** from Lists. My Week shows the confirmed week
with separate entries for planned dates and deadlines. A confirmed placement supplies the planned
day when the task has no explicit planned date. Tap an entry to edit its dates or add it to My Day. Assigned to me shows open work across spaces the signed-in person can access.

Task detail accepts authored updates, including comments from viewers. Delegation responses use the
same transition rules as desktop. Declining returns the assignment and resolves the delegator's
private follow-up when their desktop syncs.

The **Capture** button offers tasks, personal pad notes, and entries on today's daily page. Chaos.Server
uses the profile time zone when it first writes a daily entry. Retrying an unconfirmed append with the
same submission ID uses the recorded change in the sync journal, including after midnight.

- **W10 · My Week.** Show the confirmed week as a day-by-day agenda with distinct planned and due dates.
  Open task detail from the agenda and reuse the Phase 1 rescheduling and My Day actions.
- **W11 · Shared work.** Add **Assigned to me** across accessible spaces. From task detail, post an update
  or comment and accept or decline a delegation. Reuse desktop permission and delegation transition rules.
- **W12 · Quick capture.** Extend the capture button with a new personal text pad note and an append to
  today's daily page. Preserve drafts on a failed submission and make retries safe.

**Acceptance criteria**

1. Given a confirmed week containing tasks with different planned and due dates, both clients show the same
   dates. Rescheduling from the phone moves the planned entry and preserves the deadline.
2. Using two accounts, verify the recipient sees their assigned task, can reply, and can accept one delegation
   and decline another. Desktop shows the correct author and outcomes. After space removal the task disappears
   and a direct request to post a reply is refused.
3. Capture a pad note and append to a daily page that already contains text. Retry after a lost response.
   Desktop shows one note and one append under the correct profile date, with the earlier text intact.

**Verification on 2026-12-05**

- Two PostgreSQL and desktop-sync tests covered the three acceptance scenarios. Rescheduling moved the
  planned entry and preserved its deadline. Two accounts verified authorship, acceptance, decline,
  return of the assignment after a role downgrade, and refusal of a reply after removal.
- The pad and daily-page test retried both writes across midnight in `Africa/Cairo`. Desktop received one
  note and one append on the original profile date with its earlier text intact.
- PWA tests passed 27/27, including agenda dates and reuse of a daily draft's request ID after a failed
  submission. Web lint and formatting checks passed. Physical iPhone and Android checks remain pending.

- The full gate passed the Release build, Domain (337), Application (146), Infrastructure (875), and
  Sync (85). Server finished 266/267 with the existing permission-matrix mismatch. Separate Desktop
  runs passed 114/114 .NET tests and 402/402 frontend tests. On the final build, both Phase 3 acceptance
  tests, 14 PostgreSQL web regression tests, and two sync permission tests passed. Slopwatch flagged
  the existing feed-parser catch.

### Phase 4 — Use saved views and shared reference material

- **W13 · Saved views.** Open desktop-authored views as phone lists, preserving their filters, ordering and
  owning-space scope. Reuse shared query semantics and open the existing task detail from each result.
- **W14 · Shared reading.** Extend search and the existing pad, page and attachment readers to content the
  member can access. Resolve attachment access through its owning content. Serve shared reference material
  online for this release. Any later offline cache needs an explicit retention and revocation policy.

**Acceptance criteria**

1. Create a filtered, sorted shared view on desktop with matching tasks in two spaces. The phone returns
   exactly the same task IDs in the same order as desktop and opens the selected task.
2. A member can find a shared note or page and open its attachment. After removal, the open reader clears
   on membership refresh, search omits the content, and direct item and attachment requests deny access.
   Signing out and opening the PWA as another account exposes none of the first account's shared material.

**Implementation**

Saved views use the desktop's persisted filters and sort keys on synced records. The phone presents
results as a paginated task list, including views whose desktop layout is a board or calendar.
The Changed sort uses the latest synced task group clock. Only changes the desktop has synced are
available to the phone.

Pad and page readers use the same membership checks as search. An attachment must have a live owner in
the same stream and pass the existing blob access and scan checks. Supported raster images can open
inline. Other files are downloads. Reference material and saved view results are available online.

**Verification on 2026-12-05**

- A PostgreSQL integration test created a shared view on desktop and matched the desktop result IDs
  and order on the web, with matching tasks in a second space and archived and completed tasks in the
  fixture. It also opened the selected task.
- A second PostgreSQL test opened a shared pad image and downloaded a shared page attachment. It
  confirmed that deleting the owner removed file access, membership removal cleared subsequent
  searches and denied direct reader and file requests, and a second account in the same browser
  session received no shared content.
- Both Phase 4 acceptance tests and all 14 web server regression tests passed against PostgreSQL.
- PWA tests passed 30/30, including saved view order and navigation, attachment links, and removal of
  content after a membership refresh. Web lint and formatting checks passed. Installed iPhone and
  Android acceptance remains pending.
- The Release build and Domain (337), Application (146), Infrastructure (875), and Sync (85) suites
  passed. Server finished 268/269 with the existing permission-matrix mismatch in
  `PermissionMatrix_EveryKindGroupHasARow`. The gate stopped before Desktop and Slopwatch. Separate
  Desktop runs passed 114 .NET tests and 402 frontend tests. A separate Slopwatch run reported the
  existing empty catch in the feed parser.

### Implementation and verification across phases

Keep web writes online through the existing cookie-authenticated, anti-forgery-protected sync path. The browser
owns presentation and recoverable in-editor drafts. Share rules for completion, permissions, dates and query
evaluation wherever both clients must produce the same result. Leave bulk edits, workflow and view design,
calendar and integration setup, backup and restore, and Windows controls on desktop.

For each package, update the web DTO snapshot where the contract changes and exercise the affected frontend
actions and server commands. Use real PostgreSQL for server integration checks and the full gate in
`PLAN3.md` section 0 before handoff. Record actual counts, skipped checks and device results separately.

## Original delivery plan (W0–W6)

### W0 — Spike and decisions (half a day)

- Record D1, D2 and W1.
- Read `SyncKinds.All` and write down the task kind's groups (title, status, planned date, due
  date, list, notes) and which fields My Day uses to decide "today".
- Prove one thing end to end in a test: the server builds a change for an existing task, pushes it
  through `SyncService`, and a second client pulls it.
- Exit: a short note listing the exact groups a web write touches.

### W1 — Web sign-in (1 to 2 days)

- Cookie auth scheme beside OpenIddict. After the existing email-code or provider sign-in, issue the
  cookie and redirect to `/app`.
- Register a `web` device row (`Platform = "web"`) so it shows up in Settings → Account → Devices
  and can be revoked. Revoking invalidates the cookie.
- Sliding expiry, sign-out, anti-forgery on every write.
- Tests: another account's data is unreachable, a revoked device gets 401, no cookie means no data.

### W2 — Read model (2 days)

Endpoints under `/v1/web`, filtered by `AccountId` from the cookie, never from the request:

- `GET /today`: today’s My Day tasks, in the desktop’s saved order.
- `GET /lists` and `GET /lists/{id}/tasks`.
- `GET /tasks/{id}`: title, notes, dates, status.
- Build DTOs from `SyncEntities.Groups` (skip tombstones and purged rows). Keep this in one
  `WebReadModel` class so the field mapping lives in one place.
- Tests: rows with tombstones, rows missing groups, ordering matches the desktop for a fixture set.

### W3 — App shell and screens (3 days)

- `src/Chaos.Web/` (Vite and React, mobile first) builds into `Chaos.Server/wwwroot/app`. It shares
  the desktop's shadcn/ui primitives and default palette and owns its screen layouts.
- Screens: sign-in redirect, My Day, list picker, list view, task detail.
- Manifest, icons, `display: standalone`, theme colour. Light and dark.
- Phone-width checks in the browser preview at 375px.

### W4 — Writes (2 days)

- `POST /tasks` (title, optional list and planned date). Goes to the Inbox by default.
- `POST /tasks/{id}/complete` and `/reopen`.
- `POST /tasks/{id}/add-to-my-day` and `/remove-from-my-day`.
- `POST /tasks/{id}/pin` with `{ "enabled": true|false }` pins a task to the top of its list's page or unpins it. A list
  holds at most six pinned tasks (`TaskPins.MaxPerList`); a seventh answers 409. The pin is the task's `pin` field group
  (`PinnedAtUtc`, sync schema 19) and shows as `pinnedAt` on `WebTask`, so the desktop and the web app share it.
- Each builds a change, gives it the server's HLC and `OriginDevice` = the web device, and calls
  the push path. Return the new task state.
- **Recurring tasks:** completing one creates the next occurrence on the desktop (client logic in
  `Chaos.Application`). Do not reimplement it here. Disable Complete on recurring tasks with the
  text "Complete on desktop" until W7.
- **Each-assignee tasks** (`eachMustComplete`): every live assignee completes their part on the desktop
  (client logic too). Complete answers 409 and the app says "Complete on desktop" the same way.
- Tests: two-client test where the desktop edits the same task concurrently and the merge is
  field-level, last write wins, replaced value kept in history (PLAN2 7.7).

### W5 — Cache and install (1 day)

- Service worker caches the app shell and the last My Day and list responses. Offline shows the cached
  data with a "Last updated" line and disables writes.
- Updates: new service worker waits, then shows "Reload for the new version".
- iOS notes: realtime (SSE) only while the app is open; no push.

### W6 — Hardening and deploy (2 days)

- Rate limits on `/v1/web`, security headers (CSP, frame-ancestors none), cookie flags tested.
- Security review pass on the new endpoints (extends P20).
- Deployment: static files served by the existing container, no new service.
- Acceptance: install on a real iPhone and Android phone, add and complete a task, see it on the
  desktop within seconds, and the reverse.

## Original estimates

| Order | Package | Days | Delivers |
| --- | --- | --- | --- |
| 1 | W0 | 0.5 | Decisions, exact groups |
| 2 | W1 | 1 to 2 | Sign-in from a phone |
| 3 | W2 | 2 | Read API |
| 4 | W3 | 3 | **Read-only app on your phone** (first useful release) |
| 5 | W4 | 2 | Add and complete tasks |
| 6 | W5 | 1 | Installable, opens offline (read only) |
| 7 | W6 | 2 | Safe to expose |

About 12 to 13 days. W3 is the first point where you can look at tasks on a phone. W6 must be done
before the server is reachable from the internet, whatever else is skipped.

## Original delivery risks

- The read model duplicates "what counts as today". Mitigation: W0 writes it down and W2 tests it
  against desktop fixtures.
- Recurring tasks and any completion side effects (history entries, reminders cleared) are client
  logic. Mitigation: W4 limits writes to what the sync groups carry, and disables the rest.
- Exposing the server publicly raises the stakes of every existing endpoint. Mitigation: W6, and
  Tailscale if you want to stay private.
