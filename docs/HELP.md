# Writing and keeping the in-app help

CMX has in-app help in English and Arabic from 0.43.0: a "?" on every screen, the help centre at `/help`, help on the phone at `/tech/help`
that works offline, and What's new for each release. This page is for the people who write the guides, take the pictures and release.
Users never see it. The design is in
[docs/superpowers/specs/2026-12-05-in-app-help-0.43.0-0.44.0-design.md](superpowers/specs/2026-12-05-in-app-help-0.43.0-0.44.0-design.md).

## 1. Where help lives

Everything is under `web/src/help/`.

| What | Where |
|---|---|
| Guides, one JSON file each with both languages | `guides/<area>/<id>.json` (areas: Help 1 `start`, `help`, `tech`; Help 2 the desktop areas, see part 8) |
| The guide file's schema, for editors | `guide.schema.json` (the build checks with `format.ts`, not with the schema) |
| Modules: title, text and icon of each module of the help centre | `modules.json` |
| The role paths (Technician, Engineer, Store keeper, Administrator), in reading order | `paths.json` |
| Words that search treats as the same ("wo", "work order", "أمر عمل") | `synonyms.json` |
| Screens with no guide, each with a reason | `allowlist.json` |
| What's new, one file per release | `whats-new/<X.Y.Z>.json` |
| Picture manifests (version, clock, size, boxes) | `shots/en.json`, `shots/ar.json` |
| Pictures | `shots/<lang>/<device>/<guide id>/<shot id>.webp` |
| The help screens' own words (search, Do it now, the hints) | `words/en.json`, `words/ar.json`, added under `help.` when help loads |
| The few help words the first load needs ("Help and guides", "Help for this screen", What's new, the Sync rows) | `help.*` keys in `web/src/locales/en.json` and `ar.json` |
| The guard, the file checks and the anchor scanner | `guard.ts`, `format.ts`, `anchors.ts`, `arabic.ts`, run by `help.test.ts`, `shots.test.ts` and `catalogue.test.ts` |

**Per-language modules.** The Vite plugin `helpContent()` (`web/src/build/helpContent.ts`) reads all of the above, checks it (the build stops
naming the file and field), and serves three modules:

- `virtual:cmx-help/en` and `virtual:cmx-help/ar`: one language's text, the other language's titles and keywords (so search finds a guide
  whichever language you type in), the boxes, and one `import` per picture of that language. An English user never downloads the Arabic.
- `virtual:cmx-help/meta`: only `latest`, the newest What's new version, so the "?" dot works without loading help.

Pictures become hashed files under `assets/help/`, so an unchanged picture keeps its address and stays cached across releases. The phone's
precache leaves `assets/help/` out; the phone fetches the pictures itself after a sync (see [TECHNICIAN_APP.md](TECHNICIAN_APP.md#help-on-the-phone-0430)).

**Where the Arabic lives.**
- A guide's Arabic sits next to its English in the same file: `title.ar`, `summary.ar`, `keywords.ar`, `steps[].text.ar`.
- Module texts are in `modules.json`; What's new is in `whats-new/<X.Y.Z>.json`.
- The help screens' own words are in `words/ar.json` and the `help.*` keys of `web/src/locales/ar.json`.
- Nothing is machine-translated when the app runs. The builder writes the Arabic natively; the owner checks it after each release from the
  "help to check" file (part 6).

## 2. Writing a guide

### The format

This is a real guide, `guides/tech/tech-start-job.json` (the design's example, as it shipped):

```json
{
  "schema": 1,
  "id": "tech-start-job",
  "kind": "task",
  "device": "phone",
  "module": "work-orders",
  "roles": ["technician"],
  "since": "0.43.0",
  "routes": ["/tech/jobs/:id"],
  "permissions": ["workorders.execute"],
  "offline": true,
  "title": { "en": "Start a job", "ar": "ابدأ عملًا" },
  "summary": {
    "en": "Mark a job as started when you begin, so the office sees it in progress. It works without signal too.",
    "ar": "علّم العمل بأنه بدأ حين تشرع فيه، ليراه المكتب قيد التنفيذ. ويمكنك ذلك دون شبكة أيضًا."
  },
  "keywords": {
    "en": ["start", "start work", "begin", "in progress", "start a job", "status"],
    "ar": ["ابدأ", "بدء العمل", "قيد التنفيذ", "بدء الشغل", "البداية", "الحالة", "شغلانة"]
  },
  "steps": [
    { "shot": "before", "anchor": "tech.job.start",
      "text": { "en": "Tap **[[tech.startWork]]** at the bottom of the job when you begin.",
                "ar": "اضغط **[[tech.startWork]]** أسفل شاشة العمل عندما تبدأ." } },
    { "shot": "before", "anchor": "tech.job.start", "note": "warning",
      "text": { "en": "Answer any safety steps first, and have any permit or lock in place. Until then, the job does not start.",
                "ar": "أجب أولًا عن خطوات السلامة إن وُجدت، وتأكّد من جاهزية أي تصريح أو قفل مطلوب؛ فلن يبدأ العمل قبل ذلك." } },
    { "shot": "after", "anchor": "tech.job.status", "note": "info",
      "text": { "en": "The status changes to **[[woStatus.InProgress]]**. The change is saved on the phone and syncs later.",
                "ar": "تتغيّر الحالة إلى **[[woStatus.InProgress]]**، ويُحفظ التغيير على الهاتف ويُرسل لاحقًا." } },
    { "shot": "after", "anchor": "tech.job.finish",
      "text": { "en": "Tap **[[tech.finishJob]]** at the bottom when the work is done.",
                "ar": "اضغط **[[tech.finishJob]]** أسفل الشاشة عند انتهاء العمل." } }
  ],
  "related": ["tech-hold-job", "tech-open-job", "tech-checklist", "tech-safety-steps", "tech-offline"],
  "capture": {
    "user": "technician",
    "fixtures": { "job": "tech-start-job-wo" },
    "start": "/tech",
    "shots": [
      { "id": "before", "do": [["goto", "/tech/jobs/{job}"], ["wait", "tech.job.start"]] },
      { "id": "after", "do": [["click", "tech.job.start"], ["wait", "tech.job.finish"]] }
    ]
  }
}
```

### The fields

- **`id`**: lower-case words joined by hyphens (`^[a-z]+(-[a-z0-9]+){1,5}$`), at most 40 characters, the same as the file name, never reused.
  The folder (`start`, `help`, `tech`, and Help 2's desktop areas) is only for people; the id is what links use.
- **`kind`**: `start` (a role's day, 5–7 screens), `learn` (what a screen is for and what each part shows) or `task` (one job done).
- **`device`**: `phone` or `desktop`, the device of the pictures. A phone guide read on the desktop says "Open this on your phone" instead of
  Do it now.
- **`module`**: a key of `modules.json`. Phone guides take the module of their subject (`work-orders`, `inventory`, `permits`…); the
  getting-going guides use `tech`.
- **`roles`**: one or more of `technician`, `engineer`, `storekeeper`, `admin`, `requester`. They decide which path a guide belongs to and
  which What's new items come first.
- **`since`**: the version the guide first shipped. The owner's check list includes every guide whose `since` is the release.
- **`routes`**: the screens the guide is about, written exactly as in `App.tsx` or `TechApp.tsx` (`/tech/jobs/:id`, `/settings/users`,
  `/pm/review`; `:tab` routes written out). "This screen" in the drawer shows the guides of the best-matching route only, so `/work-orders/new`
  does not show the `/work-orders/:id` guides. `routes: []` is allowed only with `capture.user: "none"` (the sign-in guide).
- **`permissions`**: the permission codes the steps need. Users who lack one see "Needs: <name>" (named as Settings › Roles names it) and a
  disabled Do it now. Never write a code in the text (rule 9).
- **`doItNow`** (optional): the route Do it now opens. Without it, Do it now uses the first route. Parameters (`:id`) come from the screen the
  guide was opened on; with no record open, a record route goes to its list with a hint such as "Open a job first" (`doItNow.ts`
  `RECORD_HINTS`; Help 2 adds entries).
- **`offline`**: `true` on phone guides only. Their pictures are stored on the phone after a sync.
- **`title`**, **`summary`**, **`keywords`**: both languages each. Keywords may add shop-floor words (شغلانة، عطل، اوفلاين) that search should find.
- **`steps`**: each has `text` (both languages), `anchor` (the control to highlight; left out for a step that only explains), `shot` (a shot
  id of this guide) and an optional `note`: `info`, `tip` or `warning`. A step may use `"shot": null` only with `"noShot": "<reason>"` (15 or
  more characters, with a space) for what a browser cannot show: the Android fingerprint prompt, the system camera permission, push
  notifications.
- **`related`**: up to 5 guide ids, closing the page. A later guide adds itself to an earlier guide's `related` as its "Next".
- **`capture`**: how the pictures are taken (part 4).

### Limits

| Field | Limit |
|---|---|
| steps | 1 to 7 |
| title | 60 characters in English, 70 in Arabic |
| summary | 180 characters |
| step text | 220 characters |
| keywords | 12 per language |
| related | 5 |
| What's new | 8 items; item title 70, item text 240; `/help/new` shows the latest 6 releases |

### Markup

Only two marks, and no line breaks, HTML, links or images:

- **`[[key]]`** inserts the app's own label from `en.json` / `ar.json`: `[[tech.startWork]]` becomes "Start work" / "ابدأ العمل". The guide
  always says what the button says, and follows it when the label is renamed. The key must be in both locale files (or in `words/*.json`
  under `help.`) and must not hold a `{{placeholder}}`.
- **`**bold**`** for control names, always in pairs.

### The writing rules

These are the design's part 12, word for word. The guard checks what it can (the words, the warnings, the languages); the rest is for the
writer and the reviewer.

1. **Technician first.** Phone guides come first and use short sentences (≤ 20 words), one action per step, verb first: "Tap **Start**." / "اضغط **بدء**."
2. **Use the app's words.** Every control is named with a `[[key]]` token, never retyped. A screen is named as its title shows it.
3. **Plain words.**
   - English: on the phone "Tap"; on desktop "Select" for menus, tabs and lists and "Press" for buttons. Never "click", "simply", "just", "easy", "obviously" or "please".
   - Arabic: "اضغط" for buttons, "اختر" for menus and lists. Never "انقر".
4. **At most 7 steps.** A longer task is split into guides joined by `related` ("Next: Complete a job").
5. **Lead with the result.**
   - A task's title is the task ("Start a job"). The summary says what the user gets and when to use it.
   - A learn guide says what the screen is for and what each part shows, in at most 7 steps.
   - A start guide walks through the 5–7 screens of a role's day.
6. **Safety first.**
   - Every permit, lock-out and hazard step carries a `warning` note.
   - Guides explain why something is blocked ("Start stays off until the permit is issued") and never suggest a way round a block.
7. **Arabic is written natively, never word for word.**
   - It is Modern Standard Arabic in a plain style, as `ar.json` speaks: the same terms (أمر عمل، الصيانة الوقائية، قطع، المخزن، العزل، التصريح) and the imperative the app's buttons use.
   - Sentences are built from the meaning in natural Arabic order, with Arabic punctuation (، ؛ ؟) and Western digits as the app shows them.
   - Keywords may add shop-floor words (شغلانة، عطل، اوفلاين), so search finds what people say. The text stays standard.
8. **Use the screenshots' numbers.** Examples (record numbers, people, quantities) come from Demo Suit data, so text and pictures agree.
9. **No permission codes in text.** Name permissions as Settings › Roles shows them; the chip does this automatically.
10. **Say what happens offline.** A phone step that saves something says, in one short `info` note, that it syncs later.

Two more from the builds so far:
- Arabic steps do not quote English record names or codes. Name the control with `[[key]]`, say "the asset", "the part" or "the job" in
  Arabic, and leave the record's name to the picture.
- The Arabic must be at least 70 % Arabic letters. Label tokens, `**` and the kept-Latin words (CMX, QR, PM, KPI, AI, GPS, PDF, API, LOTO,
  PTW, the units kW, V, bar, mm, km, kg…; the list is `arabic.ts` `KEPT_LATIN`) are left out before counting.

### Adding a guide, step by step

1. Add its row to `catalogue.test.ts` (Help 1) or the Help 2 catalogue, and see the test fail.
2. Add the anchors the steps need (part 3).
3. Write the file: English first, then the Arabic from the meaning.
4. Add it to `paths.json` where it belongs, and to an earlier guide's `related` as its "Next".
5. Give its capture its own fixtures if it changes data (part 4).
6. Remove the screen's allowlist entry if the guide covers it (the guard fails while the stale entry stays).
7. Run the guard and the help tests in Docker (npm never runs on the Mac). On the owner's Mac that is
   `WT=<worktree> ~/Projects/cmx-helpers/cmx-web "src/help/catalogue src/help/help.test src/build/helpContent"`, where `WT` is the path of
   the repository checkout (or worktree) to test and `~/Projects/cmx-helpers` is the owner's own helper folder, outside the repository,
   whose `cmx-web` installs the packages and runs `npx vitest run` with those filters in a `node:22` container. Elsewhere, run the same
   `npx vitest run …` in the `web` folder of any machine or container with Node.
8. Take its pictures with `scripts/help-shots.sh X.Y.Z --only <id>` once a full capture of that version exists.

## 3. Anchors

An anchor is a `data-help` attribute on the real control: `<Button data-help="tech.job.start">`. It names `area.screen.control`, matches
`^[a-z][a-z0-9]*(\.[a-z0-9-]+){1,4}$`, and goes on stable controls, not table rows. Mantine passes `data-*` props to the root element.

The scanner (`anchors.ts`) reads the source; there is no registry. It accepts exactly four literal forms:

| Form | Use |
|---|---|
| `data-help="x"` (or `'x'`) | the usual case |
| `data-help={'x'}` | the same, in braces |
| `'data-help': 'x'` | an object key, for a conditional anchor (a button that is Start work or Finish the job) |
| `helpFirst(index, 'x')` | a list row: `{...helpFirst(marks.ok, 'tech.checklist.first-ok')}` puts the attribute on the row whose index is 0 only (`web/src/help/shell/anchor.ts`) |

Anything else (`data-help={name}`, a template string) fails the guard: "data-help must be a literal string."

**Each anchor appears once in the whole source** (tests, `src/test/` and the guide files are not scanned). When two screens share a
component, the anchor names the component (for example `wo.parts.add`), not a screen.

**When a flow changes**, list the anchors of the changed files, in all four forms, and compare them with the guides' anchors:

```bash
git diff --name-only --diff-filter=d <last tag> -- web/src \
  | xargs grep -hoE "data-help=[{\"']+[a-z0-9.-]+|'data-help': '[a-z0-9.-]+'|helpFirst\([^,]+, '[a-z0-9.-]+'" \
  | sed -E "s/'\$//; s/.*[\"'{]//" | sort -u
```

`--diff-filter=d` leaves out deleted files, which grep could not open. The `sed` keeps only the anchor names.

Read each guide that uses one of them against the new behaviour, and update its text and its `capture` actions.

## 4. Pictures

### The command

```bash
scripts/help-shots.sh X.Y.Z                 # every guide, both languages
scripts/help-shots.sh X.Y.Z --only id1,id2  # only these guides; the other pictures and entries stay
```

`--only` needs both manifests already at X.Y.Z ("Run the full capture first."). Exit codes: 0 done, 1 failed (the guide, step and anchor are
named), 2 wrong arguments, 3 too many pictures changed.

**What it starts.** A separate copy of CMX in Docker, compose project `cmx-help`:
- the app image built from the working tree, plus a thin `datefudge` layer (`scripts/help-shots/app.Dockerfile`);
- SQL Server with a fresh volume, and Mailpit for the sign-up e-mails;
- the `capture` service (`scripts/help-shots/Dockerfile`: the Playwright image pinned by digest, plus WebP tools; `npm ci` runs inside it,
  never on the Mac), sharing the app's network and opening `http://localhost:8080`.

Everything sits on one internal network with no host ports (`ports: !reset []`, so Docker Compose 2.24 or newer). The script also sets its
own ports (14339, 18089, 18029) in case a reset is ignored. The database password and the 20 user passwords are made at random each run,
kept in memory and the compose environment only, and never printed or written to a file. **It never touches the dev stack, the 8081
throwaway, the live site, a customer copy or a real password.** When it ends, for any reason, the copy and its volumes are removed.

**How long.** About 20 minutes, unattended. The four organizations (`en-1`, `en-2`, `ar-1`, `ar-2`, each a "Demo Suit" with an
administrator, an engineer, a technician, a store keeper and a requester) are set up and captured one after another.

**What it does.** For each organization: sign up through the public page (the confirmation read from Mailpit), load the sample data, set the
Africa/Cairo time zone and the language, switch AI and maps on, add the five users, then resolve the fixtures. Each guide goes to one of its
language's two organizations by a stable hash of its id and is captured in id order, so record numbers are the same every run. For each shot
it runs the actions, waits for fonts, the network and the anchor, and for the page to stand still, measures the box of each anchor a step names,
and takes the crop. When the page scrolled or changed height while it was measured and taken, it takes the shot again; three times in a row
fails ("… the page kept moving while the picture was taken").

**The version line is hidden.** The sign-in pages and the account menu print the build's release number ("Version 0.43.0"). The runner's
capture CSS hides every element marked `data-help-mask`, and both places carry it (`AuthFrame` in `AuthPages.tsx`, `TrustFrame`, and
`AccountMenu.tsx`; each has a test). Without it a release would change those pictures by a few pixels: too few to pass the rewrite
threshold below, so the old number would stay in the picture until something else changed it. Put `data-help-mask` on any new element that
prints the version, a build time or anything else that changes with every release.

**The summary** it prints at the end has this shape:

```
Pictures: <n> kept, <n> rewritten, <n> added, <n> deleted.
Written: <x> MB (a warning above 15 MB, a stop above 40 MB). Total: <x> MB of 60 MB.
Help search: p50 <x> ms, p95 <x> ms at 4x throttling (<n> searches).
```

Possibly also "Map files not recorded, answered empty (n): …" and "Refused requests to other hosts: …". Both mean the guide reached for
something outside the copy; look at them before committing. Commit the changed pictures and both manifests.

### Budgets and the keep rule

- An old picture is kept when the new one has the same raw pixels (sha256), or when fewer than 0.2 % of pixels changed (pixelmatch, threshold
  0.1). A time string that moved by a minute does not rewrite a picture.
- Pictures are WebP (quality 75, stepping down to 50 if needed), at most 150 KB each.
- **Rewritten:** a warning above 15 MB; above 40 MB the run stops with exit code 3 and writes nothing: "Look at why, or run again with
  `HELP_SHOTS_ALLOW_CHURN=1`." A theme or font change is the usual reason; set the variable only when the change is meant.
- **Total:** 60 MB (20 MB in 0.43.0). Above it, the summary says "Release finding" and the guard fails ("Help pictures total … MB; the budget is 60 MB.").
- **Search speed:** the probe types 12 fixed queries (6 English, 6 Arabic) as the engineer with 4× CPU throttling. A p95 above 80 ms is a
  release finding.

### Fixtures

Records come from `scripts/help-shots/fixtures.json` (its `"//"` header has the full grammar), resolved per organization in file order:

- **A lookup** reads a list in the API's own order: `{ "lookup": "<GET path>", "as": "<user>", "in", "where", "sort", "pick": "first" | n,
  "field": "id" }`. `pick` takes the first record or the n-th (1-based), so two guides that search or scan can take different records of one list.
- **A create** makes a record: `{ "create": "<POST path>", "as", "body", "then": [{ "post" | "put": "<path with {id}>", "body" }], "field" }`.
  A `then` step may send a multipart form with a canned signature.
- Values may be `{ "en": …, "ar": … }`, and may name other fixtures as `{name}`.
- **A guide that changes data** (any `click`, `fill`, `select`, `check`, `sign`, `scan`, `press`, or a script) uses only fixtures named
  `<guide-id>-…`. The shared lookups are for read-only guides. The runner refuses a run in which two guides would change the same record.

### Actions

`goto(path)`, `click(anchor)`, `fill(anchor, text)`, `select(anchor, optionText)`, `check(anchor)`, `press(key)`, `wait(anchor)`,
`gone(anchor)` (wait until it has gone), `scroll(anchor)`, `offline(bool)`, `sign(anchor)` (draws a fixed signature once the pad
stands still, and fails when no line landed on it), `scan(code)`, `tab(value)`, `open(anchor)` (opens a menu, sheet or modal without saving)
and `back()`. `fill` may use `{email}` and `{password}`, which the
runner fills from memory, `{password}` only into a password field. `scroll` waits up to 2 s for a closing dialog to go (unless the
anchor is in a dialog), then brings the anchor into view and clear of the bars
that stay on the screen (the phone's header and No-signal strip, its Pause / Finish bar and its tabs, the desktop header), and a step's box
is cut to the part not under such a bar; a step whose anchor is wholly under one fails ("… is under a bar that stays on the screen; scroll
to it first."). Crops: `main` (default on desktop), `page`, `drawer`, `modal` and
`region:<anchor>` (the anchor's card plus 24 px). Phone shots are the full 360 × 780 screen at twice the pixels.

### The scenario hatch

A guide that needs more than the actions can name `"script": "scenarios/<id>.mjs"`. The script gets `page`, `context`, `shot`, `fixtures`,
`lang`, `device`, `act` (run one action) and `camera` (the `fake-camera/` folder). Nine exist: Help 1's `tech-fingerprint` (the Android
fingerprint bridge, faked on its page only), `tech-nameplate` and `tech-photos`, and Help 2's six (part 8). **Keep it to
10 or fewer**; more is a builder finding. Nothing counts them for you: `ls scripts/help-shots/scenarios`.

### The fake camera

Chromium starts with a fake camera. A guide with a `scan(code)` action gets its own browser whose camera shows a QR picture of that code (one
`scan` action per guide: the capture refuses a second). Photo and nameplate steps choose files from `scripts/help-shots/fake-camera/` (`nameplate.png`, `pump.jpg`) through the file
chooser, in their scenarios.

### Map files

The capture never reaches the map server. It answers the style, sprites, glyphs and tiles of the CAI, ALX and DXB demo sites (and the
phone's My jobs map: its Today jobs at ALX and CAI, and the tech-map job alone) from
`scripts/help-shots/tiles/`, which is git-ignored (about 70 MB). On a new machine, record them once, with a network:

```bash
docker run --rm -v "$WT/scripts/help-shots":/w -w /w node:22 node record-tiles.mjs
```

Without them `help-shots.sh` stops: "Map files are missing: run scripts/help-shots/record-tiles.mjs first (see its header)." A second run of
`record-tiles.mjs` only adds what is missing.

### AI answers

The copy has a placeholder AI key, so the AI buttons show, and nothing can reach an AI service. The browser answers AI calls from
`scripts/help-shots/ai/*.json` (`{ "route": "**/api/ai/report", "body": … }`). One file per endpoint: a second file for the same route would
shadow the first.

### The clock

The app starts at Tue 12 May 2026 07:00 UTC through `datefudge` (`compose.yml` runs the API as `datefudge "2026-05-12 07:00:00" dotnet
FourC.Cmms.Api.dll`), and the browser's clock follows the app's `Date` header, so "today", due dates and health are the same every run.
`datefudge` fixes its offset when it starts, so the clock starts at that instant and runs on; timers and monotonic time are untouched. The runner and its Chromium also run under `datefudge` at the same instant (`entrypoint` of the `capture` service), because the app's cookies expire 12 h after its own clock and would otherwise already be expired in real time. Before
anything is made, the capture checks the app's clock and stops with "The app's clock is not frozen (datefudge): it says …" when it is not.

The LD_PRELOAD clock library tried first was dropped: on .NET 10 it made SqlClient connections and commands time out, so the app never started, and a
frozen clock hung the same way.

**The fallback (C17), not automated.** If a picture shows a real date, some time source is not covered by `datefudge` (it fakes `time()`,
`gettimeofday()` and `clock_gettime(CLOCK_REALTIME)` only). Find that source and handle it; the serverTime check and the repeatability run
catch the problem. Do not commit pictures taken without a fixed clock.

## 5. The guard

`web/src/help/help.test.ts` runs the guard (`guard.ts`) over the real content on every Vitest run, CI included; `shots.test.ts` checks the
pictures, and `catalogue.test.ts` pins the guide list. Each message, and what to do:

| Message | What to do |
|---|---|
| `guides/tech/x.json: steps has 8 entries; the limit is 7` (and the other file checks: id, file name, lengths, markup, the lists of roles, kinds, notes and actions) | Fix the field it names. The build stops on the same message. |
| `Screen /x has no guide. Add one, or an allowlist entry with a reason.` | Write a guide whose `routes` holds the screen, or add an allowlist entry. |
| `Allowlist entry /x is stale: the screen has a guide now.` | Delete the entry. |
| `Allowlist entry /x is stale: the screen no longer exists.` | Delete the entry. |
| `Allowlist entry /x needs a reason of at least 15 characters with a space.` | Write a real reason. |
| `<guide>: route /x is not a screen.` | Fix the route to match `App.tsx` / `TechApp.tsx` exactly. |
| `<guide>: doItNow /x matches no screen.` / `capture start … matches no screen.` / `… goto /x matches no screen.` | The same. |
| `<guide> step n: anchor a is not in the source.` (also for capture actions and `region:` crops) | Add the anchor to the control, or fix the name. |
| `<guide> steps 2 and 3: shot s boxes anchor a for each of them; box each step's own control, or name no anchor on a step that only explains.` | Give each step the anchor of the control it names (add one with `data-help` if there is none), or leave the anchor off a step that only explains, such as a note. Steps on different shots may name the same anchor. |
| `Anchor a appears n times in the source (files); each anchor must be unique.` | Rename one, or name the shared component instead. |
| `<file:line>: data-help must be a literal string.` | Use one of the four literal forms. |
| `<owner>: English missing in <field>.` / `Arabic missing in …` | Write the missing language. |
| `<where>: the Arabic is mostly English (n % Arabic letters).` | Rewrite in Arabic; leave record names to the picture. |
| `<where>: the English contains Arabic letters.` | Remove them (say "Arabic", not the Arabic word). |
| `<where>: label k is not in en.json.` / `ar.json` | Fix the key, or add the label to both locale files. |
| `<where>: label k has a placeholder, which a label token cannot fill.` | Use another label, or write the words. |
| `<where>: phone English says "click"; use "Tap".` / `English says "click"; use "Select" or "Press".` / `English says "tap"; use "Select" or "Press".` (a desktop guide) | As it says. |
| `<where>: "just" is not used in guides.` (also simply, easy, obviously, please) | Drop the word. |
| `<where>: Arabic phone text says "انقر"; use "اضغط".` / `Arabic text says "انقر"; use "اضغط" or "اختر".` | As it says. |
| `<guide> step n: a permit, lock-out or safety step needs a warning note.` | Add `"note": "warning"`. Every step of a `permits` guide, and every step whose anchor has a segment starting with permit, lockout, lock-out or safety, needs one. |
| `<guide>: related guide x does not exist.` / `paths.json role: guide x does not exist.` / `What's new v item n: guide x does not exist.` | Fix the id. |
| `Role r has no start guide.` | Every role but requester has a `start` guide. |
| `Module m is neither a menu module nor an extra.` / `<guide>: module m is not in modules.json.` | Fix the key. |
| `<guide>: fixture f is not in fixtures.json.` | Add the fixture, or fix its name. |
| `<guide> step n: shot s has no picture in en.` / `picture … is missing.` / `picture … has no box for anchor a.` | Run the capture for the guide. |
| `Picture … is n KB; the limit is 150 KB.` / `Help pictures total n MB; the budget is 60 MB.` | Crop tighter (`region:`), or raise it with the owner. |
| `Manifest en entry g/s is used by no guide.` | Run the capture; it deletes unused pictures. |
| What's new: `whats-new/X.json: …` from the file check | Fix the file name, `version`, date, items, roles or lengths it names. |
| `What's new v item n title: the English has "**", which What's new shows as typed; write plain text.` (also `text`, the Arabic, and `"[["`) | Remove the `**` and `[[key]]` marks; write control names in quotes (see §6). |

**Which screens count.** Every route inside the `AppLayout` of `App.tsx` and every route of `TechApp.tsx`, joined to its parent path, with the
`:tab` routes and Settings tabs expanded. Pages outside the `AppLayout` (sign-in, print pages, `/labels`, the QR redirect, the `*` fallbacks)
are not screens here (the scan skips `*` routes), so they need no entry.

**The allowlist** (`allowlist.json`, kept sorted) has two kinds of entries:
- permanent: `/login` and `/register` ("A signed-in redirect to the page asked for; it has nothing to explain.") and `/soon/:module`
  ("A placeholder for modules not built yet; it has nothing to explain.");
- in 0.43.0, every desktop screen, with "Help 2 (0.44.0) writes the guide for this screen." 0.46.0 deleted them all, so only the three
  permanent entries remain (part 8, item 5).

**The stale rule.** An entry whose screen has a guide now, or no longer exists, fails the guard. Adding a guide therefore means deleting its
entry in the same change.

## 6. What's new and the release

**What's new.** Each release, patch releases too, has `web/src/help/whats-new/X.Y.Z.json`, written with the CHANGELOG section:

```json
{
  "version": "0.43.0",
  "date": "2026-12-08",
  "items": [
    { "roles": ["technician", "storekeeper"],
      "title": { "en": "Help on the phone, also without signal", "ar": "المساعدة على الهاتف، حتى دون شبكة" },
      "text": { "en": "…", "ar": "…" },
      "guide": "tech-help" }
  ]
}
```

- At most 8 items, each with its roles, both languages and, where a guide fits, its `guide`. The date is the CHANGELOG section's.
- Plain words for users, not administrators: no migrations, stack parameters, endpoints or permission codes.
- **Plain text only.** What's new shows `title` and `text` as they are, so `**` and `[[key]]` would show as typed. Write control names in
  quotes: “My tools” / «أدواتي». The guard fails an item whose title or text, in either language, holds `**` or `[[`.
- A patch release may have one item ("Fixes: …").
- The "?" and the menu item show a dot while the user has not opened What's new since the newest file. Nothing is stored on the server.

**`release.sh` checks**, before it changes `VERSION`:
- `web/src/help/whats-new/X.Y.Z.json` exists with that `version`; otherwise "add web/src/help/whats-new/X.Y.Z.json (What's new in English and
  Arabic) first."
- Both manifests say `"version": "X.Y.Z"`; otherwise "the help screenshots are for … (English) and … (Arabic); run scripts/help-shots.sh
  X.Y.Z and commit them first."

**`--no-shots`**, for a patch release with no screen change: `scripts/release.sh X.Y.Z --no-shots` skips the manifest check. It is refused for
a `.0` release, and the CHANGELOG section must then hold exactly this line:

```
Help screenshots: unchanged from X.Y.(Z-1).
```

**The owner's check.** `release.sh` writes "CMX X.Y.Z help to check.md" into the release's Drive folder (`Releases/vX.Y.Z`). It lists every
guide that is new in the release or changed since the last tag (id, English title, Arabic title, `/help/<id>`), and the items of every What's
new file new or changed since the tag. The owner checks the Arabic from it after release; fixes go into the next patch.

The release routine is in [VERSIONING.md, "Definition of done: help"](VERSIONING.md#definition-of-done-help).

## 7. Costs to watch

- **Repository size.** Pictures are committed (WebP, not Git LFS and not S3; C15). The repository grew by about 13 MB at 0.43.0 and by the
  figure in part 8, item 4 at 0.46.0, then 2–8 MB per release. Note `git count-objects -vH` in the release notes.
- **CI time.** CI's security job checks out with `fetch-depth: 0` (for gitleaks), so it fetches every picture ever committed on each run.
  Watch its time after Help 2 (0.46.0). The other jobs check out one commit only.
- **The first load.** Help must not enter the first download: only `web/src/help/shell/**` and `virtual:cmx-help/meta` may be imported
  outside `src/help/`. The build's budgets are in part 8, item 4.

## 8. Desktop help (Help 2, 0.46.0)

0.46.0 adds 123 desktop guides, in 20 new areas under `guides/` (`home`, `dash`, `acct`, `loc`, `map`, `asset`, `health`, `fmea`, `req`, `wo`,
`wg`, `permit`, `plan`, `pm`, `inv`, `pur`, `con`, `rep`, `ppl`, `adm` beside Help 1's `start`, `help` and `tech`; an id starts with its
folder's name). They follow parts 2 to 7. What is different on the desktop:

1. **Desktop words.**
   - English: "Select" for menu items, tabs, list rows and options; "Press" for buttons. Arabic: "اختر" and "اضغط".
   - The guard refuses three things in a desktop guide: Help 1's two messages, English "click" (`English says "click"; use "Select" or
     "Press".`) and Arabic "انقر" (`Arabic text says "انقر"; use "اضغط" or "اختر".`), and the new one for "tap" (`English says "tap"; use
     "Select" or "Press".`). A phone guide keeps "Tap" and "اضغط", and its own "click" and "انقر" messages.
2. **Desktop anchors.**
   - `DESKTOP_ANCHORS` in `web/src/help/desktopAnchors.test.ts` lists the desktop anchors added from 0.46.0 on, one array per area (`shell`, `home`, `dash`,
     `account`, `loc`, `map`, `asset`, `health`, `fmea`, `req`, `wo`, `wg`, `permit`, `plan`, `pm`, `inv`, `pur`, `appr`, `con`, `rep`,
     `ppl`, `settings`). Help 1's own anchors are not repeated there: `TECH_ANCHORS` in `anchors.test.ts` lists them, with the ones Help 1 put on desktop controls (such as `account.two-step.start`). Its test asserts, as theirs does, that each anchor is in the
     source exactly once.
   - **Naming:** `<area>.<screen>.<control>`, using those areas. A control that shows in two places (an empty state and a header) carries one
     literal through a shared props object (the object-key form of part 3). A list row uses `helpFirst`.
   - **Safety segments:** only permit, lock-out and safety controls have a segment that starts with `permit`, `lockout`, `lock-out` or `safety`: `permit.*`,
     `wo.safety.*`, `asset.safety.*`, `wo.tab.safety`, `asset.tab.safety` and `settings.safety.*`. The guard asks for a warning note on
     any step whose anchor has one, so a stray segment would force a false warning.
   - **Shared components** carry one anchor for all their uses: `LookupTable` (symptoms, remedies, cancel reasons, availability types,
     contract types), `Attachments` (files on assets, work orders, orders and contracts), `ListTools` (views on every list) and
     `StockTxModal` (every stock movement). Guides on different screens name the same anchor.
3. **Desktop capture.**
   - **Crops:** the default is `main`. Menus, an app's record drawers and print pages use `page`; `drawer` is the help centre's own;
     dialogs use `modal`; `region:<anchor>` pictures one card.
   - **Nothing that changes what everyone sees is saved.** A guide fills in and shows the form, its last step's anchor is the unpressed
     Save, and the text tells the reader to press it. This holds for the organization (with numbering and maps), notifications, security,
     lists, inventory settings, asset health, stock optimisation, the bulletin, print layouts, purchasing approval levels, contract
     settings, custom fields and permit types, and for starting a PM generation, posting a count list and saving a work-order view. A
     guide that adds an entry of its own to a list (a category, a code, a request type, a role, a cost centre, a unit, a team, a person,
     a store and the like) saves it, and names it with a fixture of its own.
   - **No secret in a picture.** `adm-api-keys` stops before Make key and its key step has no picture; `acct-security` shows the
     change-password form empty; no guide opens recovery codes.
   - **No drag, no download, no print dialog.** `plan-board` and `plan-crew` picture the job and its target and the text says to drag;
     `plan-map` draws its area in a scenario script. An export, a template, a PDF or a print step shows the button and the text says what
     it gives.
   - **`fill` and `select`** take a string or `{ "en": …, "ar": … }`. Inside the text, `[[a.b.c]]` is a label of the app, taken from the
     capture's language file (an unknown key stops the run: "Unknown label a.b.c in <guide>."), and `{name}` is a fixture value. A record
     shown by name in a picker comes from the guide's own lookup fixture, whose `field` is `{ "en": "name", "ar": "<the Arabic field>" }`.
     Codes and numbers that read the same in both languages (`WP-9`, `4.2`) stay plain strings.
   - **The Store keeper role** of the capture is `storeKeeperPermissions` in `scripts/help-shots/lib.mjs`: the inventory, purchasing,
     supplier, report, dashboard, location, asset and work order view permissions the store guides need. It never holds `workorders.edit`,
     `workorders.execute` or `users.manage`, so the suggested path stays the Store keeper path.
   - **Scenario scripts: nine of the ten allowed.** Help 1's `tech-fingerprint`, `tech-nameplate` and `tech-photos`; Help 2's
     `asset-specs`, `asset-parts-files`, `fmea-ai`, `fmea-manual`, `adm-import` and `plan-map`. The files they choose are in
     `scripts/help-shots/files/`: `pump-datasheet.pdf` and `pump-manual.pdf` (a one-page PDF about "Water pump WP-9", written by hand,
     with no real maker, site or person) and `adm-import-assets.csv` (three fictional assets, with latitude and longitude). Real
     documents never go in.
   - **AI work that runs as a background job** (`fmea-ai`, `fmea-manual`) is pictured up to the queued notice. The capture's job runner is
     off, so the draft never arrives and its step has no picture.
   - **New help words** live in `web/src/help/words/en.json` and `ar.json`.
4. **Budgets.**
   - Pictures: 60 MB in all, 150 KB each. The capture's own total is `TOTAL_BUDGET_MB` in `lib.mjs` and the guard's is
     `PICTURE_BUDGET_MB`; both are 60.
   - Each language module: 110 KB gzip (`HELP_BUDGETS.languageKb`; 112.6 kB in the build's decimal figures). Help code: 25 KB gzip.
   - Help's own first-load code: at most +4 KB gzip against 0.43.0. The `data-help` attributes that 0.46.0 put on desktop controls are
     in the first download too; they are measured and reported beside that figure (about +7 kB), not inside it.
   - **The first 0.46.0 capture** added about 25 MB of desktop pictures. `budgetCheck` counts added and rewritten pictures together, so the run may stop at 40 MB (exit code 3). Look at
     the summary first: the Help 1 pictures rewritten must be 15 MB or less, otherwise find the cause. Only then run again with
     `HELP_SHOTS_ALLOW_CHURN=1`. The repository grew by about 25 MB at 0.46.0 (836 pictures); the CHANGELOG has the figure.
5. **The allowlist.** From 0.46.0 on, it holds permanent entries only (a reason that is true for good, like the three of part 5). A new
   screen gets a guide in its own release, or an entry with a permanent reason. `release.sh` refuses an allowlist with an entry whose
   reason starts "Help 1 " or "Help 2 " (`allowlist_clean` in `scripts/release-lib.sh`), and prints those screens.
6. **Paths.** `paths.json` lists, for each role, the spec's guides first. Then come "the rest": every other 0.46.0 guide that holds the
   role, in the order of `modules.json`, then of the guide's number in the spec. The Store keeper path ends with Help 1's phone guides in
   their current order; the Technician path is unchanged. A path lists only guides of its role: a test in `catalogue.test.ts` ("lists every desktop guide in the path of each
   role it holds, and no guide of another role") ties the paths to the guides' roles, so a guide that gains or loses a role moves in
   `paths.json` in the same change.

## 9. Later

**Ask CMX** (0.35.0, parked) will read the same guides as its help source. Its `search_help(query)` will read the guide JSON, either copied
into the API image or as a `help-index.json` the Vite plugin writes (kept out of the phone's precache), and can reuse the search's
normalization rules. Answers can quote the Arabic guide and link `/help/<id>`. Nothing in 0.43.0 or 0.46.0 builds this.
