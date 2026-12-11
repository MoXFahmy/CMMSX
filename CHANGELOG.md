# Changelog

All notable changes to CMX (formerly 4C CMMS) — the cloud app and the Android app share one version number.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/); numbering follows the rules in
[docs/VERSIONING.md](docs/VERSIONING.md): a new feature raises the middle number, a fix or small task the last one.

## [0.46.3] - 2026-12-11

A hotfix for the console's client pages. There is **one migration** (a new index) and **no new permission, setting, secret or stack
parameter**.

### Fixed

- The console opens a client's page again. Since MEG's first copy from 4CSQL (11 Dec 2026, 00:36 UTC) every client page failed after 30
  seconds, so no client could be opened: counting a client's work orders of the last 30 days read the whole WorkOrders table, every
  organization's rows, from a database whose disk allowance was used up. Work orders now have an index on (organization, created), and
  the page's twelve monthly counts are one query instead of twelve.
- The same index serves the daily usage job and the reports, dashboard figures and work order list filter that count work orders by the
  day they were made, so these are quicker in large organizations.

### Known

- The index is built once while the new version starts (SQL Server Express can't build it online). Until it is built, saving a work
  order waits; the build takes seconds to a few minutes on production's work orders.

Help screenshots: unchanged from 0.46.2.

## [0.46.2] - 2026-12-10

CMX moves to its own address, **https://cmx.works**, with its DNS in Amazon Route 53. There is **no migration, and no new permission,
setting, secret or stack parameter**; the deploy settings changed on 10 Dec (GitHub variables `CMMS_DOMAIN`, `CMMS_DOMAIN_CERTIFICATE_ARN`,
`CMMS_MAIL_DOMAIN`, `CMMS_MAIL_FROM_ADDRESS`), and they apply to this and every later deploy.

### Changed

- The Android app opens **https://cmx.works** (its start page, the offline page's "Try again" and the check that a page belongs to the
  app). Earlier apps open cmx.cworks.com.eg, which stopped answering on 10 Dec when that domain's DNS failed, so install 0.46.2 on every
  phone; it updates the installed app in place.
- The cloud app's own address is cmx.works: e-mail links, QR labels printed from now on and new passkeys use it. cmx.cworks.com.eg is no
  longer one of the app's addresses; the CloudFront address (dxvjhwlc6echh.cloudfront.net) still works.
- Notification e-mails come from **notifications@cmx.works**, signed with DKIM on cmx.works, so mail no longer depends on cworks.com.eg's DNS.

### Known

- A passkey added on cmx.cworks.com.eg doesn't work on cmx.works. Sign in with the password and add the passkey again; a person whose only
  two-step was such a passkey needs their organization admin (or CWorks, for a client admin) to reset two-step first.
- QR labels printed with cmx.cworks.com.eg don't open the app until that address is added back; print them again from CMX.

### Security

- The server moves to .NET 10.0.16 (ASP.NET Core, Identity and EF Core packages 10.0.14 → 10.0.16, SqlClient 6.1.7 → 6.1.8; the
  runtime image `aspnet:10.0` is now 10.0.16). It fixes Microsoft's CVE-2026-133289 (GHSA-fq9x-gv3c-8fxr, High), published 10 Dec 2026
  23:34 UTC: costly Unicode normalization in ASP.NET Core Identity let crafted input tie up the server's CPU, without signing in.

### Tests

- A tool-planning test (`ToolPlanTests`) no longer clashes with tests that run the PM scheduler at the same moment: its schedules
  start a month ahead. It failed this release's first two CI runs; the app itself is unchanged.

Help screenshots: unchanged from 0.46.1.

## [0.46.1] - 2026-12-09

A fix release for the 4CSQL link. There is **no migration, and no new permission, setting, secret or stack parameter**; the import
machine's task definition gets a new revision on deploy.

### Fixed

- The import machine starts again. Microsoft withdrew the SQL Server image tag `2022-CU28-ubuntu-22.04` that the machine used since
  0.29.7, so every backup check, import, link test and shadow sync stopped with "CannotPullContainerError" before it began. The machine
  now uses `2022-CU28-GDR1-ubuntu-22.04` (the same CU28 with Microsoft's security update).
- Typing in the console's Live link form no longer blanks the page. Since 0.45.0 the second key in any of its fields threw an error
  and the whole console disappeared, so no link could be saved. The form reads each typed value at once, and a test covers it.

Help screenshots: unchanged from 0.46.0.

## [0.46.0] - 2026-12-09

Help now covers **every desktop screen**. This release has the **123 desktop guides**, in English and Arabic, so the "?" finds guides on every
desktop screen and **"No guide for this screen yet." is gone**. The three **role paths** are complete: the engineer and planner path, the
store keeper path and the administrator path now list every guide of their role, and search knows **20 more groups of words** people use
for the same thing. There is **no migration, and no new permission, setting, secret or stack parameter**. The only changes to the app outside
help are that **`/settings` opens Organization** and that an unknown or hidden **`/settings/<tab>`** address goes to Organization too. The one server change is in the **sample data**: its three permits now look at the other pumps when no centrifugal pump has the work they need, because on some days the sample made only two. Guide for writers: [docs/HELP.md](docs/HELP.md#8-desktop-help-help-2-0460).

### For everyone
- **"?"** in the top bar, or the **?** or **F1** key, now finds guides on every desktop screen: work orders, assets, planning, stores,
  purchasing, preventive maintenance, reports, people and every Settings page.
- The ? key now follows the character you type, on any keyboard layout.
- **Do it now** on a record screen (an asset, a permit, a purchase order, a report and others) now names the record to open first, for
  example "Open a purchase order first" or "Open a permit first", where 0.43.0 named only a few (a work order, a part, a count list).
- **The role paths** are complete. Engineers and planners, store keepers and administrators each have their guides in reading order, with
  the rest of their role's guides after the ones to read first.
- **Search** knows more of the words people say: 20 new groups of words, 50 in all.
- **What's new** has the 0.46.0 items for each role.

### Help
The 123 desktop guides of this release, all new, by group:
- **G1, Home, dashboards, account, locations and maps (9):** `home-overview` Your home page and how to choose it; `dash-make` Make a
  dashboard; `dash-cards` Add, move and resize dashboard cards; `acct-security` Change your password, two-step sign-in and devices;
  `acct-language` Switch language and light or dark mode; `loc-overview` Locations: sites, buildings and areas; `loc-add` Add a site,
  building or area; `map-view` See locations, assets and work on the map; `map-place` Place a location or asset on the map, or import
  positions.
- **G2, Assets (12):** `asset-overview` An asset's page: what each tab shows; `asset-add` Add an asset; `asset-edit-move` Edit an asset
  or move it to another place; `asset-components` Add components under an asset; `asset-specs` Record specifications and read a nameplate;
  `asset-measurements` Record and chart measurements; `asset-downtime` Record downtime and see availability; `asset-history` See an asset's
  work history and costs; `asset-parts-files` List an asset's spare parts and attach files; `asset-compare` Compare assets side by side;
  `asset-labels` Print QR labels; `asset-safety` Build an asset's safety plan.
- **G3, Asset health, failure modes and work requests (10):** `health-read` Read asset health scores and their reasons; `fmea-overview`
  Failure modes (FMEA): what they are for; `fmea-rate` Add a failure mode and rate its risk; `fmea-ai` Draft failure modes with AI;
  `fmea-template` Turn a task into a work template and PMs; `fmea-manual` Read a maker's manual into work templates; `req-overview` Work
  requests: from a problem to a work order; `req-submit` Report a problem (submit a work request); `req-review` Approve a request and make
  a work order; `req-follow` Follow a request and read the requester's feedback.
- **G4, Work orders, part 1 (10):** `wo-overview` Work orders: statuses and tabs; `wo-create` Create a work order; `wo-assign` Assign
  people or a team; `wo-find` Find work with filters and views; `wo-tasks` Add tasks and a checklist; `wo-parts` Plan and issue parts;
  `wo-labor` Record labour hours; `wo-contractors` Record a contractor's work and cost; `wo-costs` Read a work order's costs; `wo-complete`
  Complete and close a work order.
- **G5, Work orders, part 2, and work groups (7):** `wo-hold` Hold, cancel or reopen a work order; `wo-print` Print a work order;
  `wo-safety` Add permits and locks to a work order; `wo-qualifications` Require qualifications and check who can do the job; `wo-tools`
  Plan tools for a work order and check them out; `wg-create` Group work orders for a shutdown; `wg-track` Follow a work group's progress.
- **G6, Permits and planning (11):** `permit-overview` Permits to work: from request to close; `permit-request` Request a permit;
  `permit-issue` Approve and issue a permit; `permit-suspend` Suspend, re-issue or close a permit; `permit-board` Watch live permits on the
  board; `permit-print` Print a permit; `plan-board` Plan work on the planning board; `plan-crew` Give a job to a whole crew;
  `plan-availability` Record time away and extra shifts; `plan-timesheet` Check and correct the timesheet; `plan-map` Select jobs on the
  map and give them out.
- **G7, Preventive maintenance (10):** `pm-overview` Preventive maintenance: templates, schedules and generation; `pm-template` Make a
  work template; `pm-time` Schedule a PM by date; `pm-meter` Schedule a PM by meter reading; `pm-groups` Apply one PM to a group of assets;
  `pm-calendars` Set shared PM calendars; `pm-generate` Generate PM work orders; `pm-forecast` Forecast the PM workload; `pm-review` Review
  PM intervals; `pm-points` Set measurement points and correct meter readings.
- **G8, Stores, part 1 (10):** `inv-overview` Stores and stock: how CMX counts parts; `inv-part` Add a part; `inv-stores` Set up stores,
  bins and units of measure; `inv-receive` Receive stock; `inv-issue` Issue parts to a job and take back what was not used; `inv-transfer`
  Move stock between stores; `inv-shortages` Find shortages; `inv-pick` Prepare a pick list; `inv-count` Count stock with a count list;
  `inv-cycle` Run ABC cycle counts.
- **G9, Stores, part 2, and purchasing, part 1 (10):** `inv-stock-take` Do a full stock take; `inv-levels` Set min, max and reorder
  points; `inv-kits` Make a kit of parts; `inv-units` Track serial-numbered units and repairs; `inv-tools` Lend tools: check out, return,
  mark lost; `inv-undo` Read a stock change and correct a mistake; `pur-overview` Purchasing: from request to receipt; `pur-request` Raise
  a purchase request; `pur-approve` Approve requests and orders; `pur-proposal` Turn the reorder proposal into orders.
- **G10, Purchasing, part 2, and contracts (6):** `pur-order` Create a purchase order; `pur-send` Send or print a purchase order;
  `pur-receive` Receive a purchase order; `pur-suppliers` Add a supplier, its catalogue and categories; `pur-levels` Set approval levels;
  `con-add` Record a service contract and follow its end date.
- **G11, Reports, budgets and people (9):** `rep-overview` Find the right report; `rep-run` Run a report and export it; `rep-schedule`
  E-mail a report on a schedule; `rep-kpis` Read KPI trends; `rep-budgets` Set budgets and cost centres and follow spending;
  `rep-safety-people` Permit register, lock-out log and ending qualifications; `ppl-add` Add a person, their trades and rate; `ppl-teams`
  Make a team with a lead and a crew type; `ppl-qualifications` Record a person's qualifications.
- **G12, Administration, part 1 (10):** `adm-organization` Set up your organization; `adm-users` Invite users, give roles and limit their
  sites; `adm-roles` Make a role and choose its permissions; `adm-categories` Asset categories and custom fields; `adm-codes` Symptoms,
  causes and remedies; `adm-request-types` Request types and cancel reasons; `adm-lists` Lists, brands, asset groups and numbering;
  `adm-notifications` Choose who gets which e-mails; `adm-bulletin` Post a bulletin on everyone's home page; `adm-import` Import your data
  from spreadsheets.
- **G13, Administration, part 2 (9):** `adm-print` Change print layouts; `adm-security` Password rules, two-step sign-in and sign-in
  limits; `adm-activity` The activity log and access reviews; `adm-api-keys` Make an API key; `adm-data` Storage use and a copy of your
  data; `adm-ai` The AI assistant: limits and use; `adm-tuning` Tune asset health and stock optimisation; `adm-permits` Set up permit
  types, hazards and isolation points; `adm-qualifications` Set up qualifications and crew types.
- **Renamed from the design (C34), 4 of 123:** the app does something other than the design's title says, or the title broke the desktop
  words rule, so these guides follow the app. No guide was merged or split.
  - `plan-timesheet`, "Check and approve the timesheet", is **Check and correct the timesheet**: the Timesheet page has no approve control,
    only day and week tabs, add, edit and delete.
  - `plan-map`, "Pick jobs on the map and give them out", is **Select jobs on the map and give them out**: desktop guides say "Select".
  - `pm-time`, "Schedule a PM by calendar", is **Schedule a PM by date**: "calendar" is the name of the shared Calendars tab, which
    `pm-calendars` covers.
  - `pm-calendars`, "Set working calendars and holidays", is **Set shared PM calendars**: a PM calendar is a named set of PM dates, not
    working time or holidays.

### For administrators and developers
- **`release.sh` refuses a temporary allowlist.** From 0.46.0 the help allowlist (`web/src/help/allowlist.json`) holds permanent entries
  only: the three that are left are the sign-in and sign-up redirects and the placeholder for modules not built yet. A release stops, and
  prints the screens, while an entry's reason starts "Help 1 " or "Help 2 ". A new screen gets a guide in its own release.
- **Budgets:** the help pictures may total **60 MB** (was 20 MB) and each language's text **110 KB gzip** (was 40 KB), enforced by the
  build; help code stays at 25 KB gzip. Help's own first-load code may grow by 4 KB gzip at most against 0.43.0; the `data-help` attributes
  on the desktop controls (about 7 kB) are in the first download too, and are reported beside that figure, not inside it.
- **The desktop words rule:** the guard refuses "click", "tap" and "انقر" in a desktop guide. Desktop guides say "Select" for menu items,
  tabs, list rows and options, "Press" for buttons; Arabic "اختر" and "اضغط".
- **Six more scenario scripts** under `scripts/help-shots/scenarios/` (nine of the ten allowed): `asset-specs`, `asset-parts-files`,
  `fmea-ai`, `fmea-manual`, `adm-import` and `plan-map`, with three generated sample files in `scripts/help-shots/files/` (two one-page
  PDFs and a CSV of three fictional assets).
- **`fill` and `select` work in both languages:** a guide's picture action may give `{ "en": …, "ar": … }`, with `[[key]]` for the app's
  own labels and `{name}` for fixture values, so the Arabic pictures show Arabic text and options.
- **The capture's Store keeper role** is a custom role built from `storeKeeperPermissions`; the capture organizations have cycle counting on.
  No picture saves an organization-wide setting, shows a secret (an API key, a password, recovery codes) or performs a drag, download or
  print.
- **Anchors:** 22 areas of desktop `data-help` anchors, listed in `desktopAnchors.test.ts` (`DESKTOP_ANCHORS`); each is in the source once.
- Help screenshots: 123 desktop guides added, 836 pictures (about 25 MB).

### Things to know
- The Arabic of the 123 guides and of What's new was written for this release and is checked by the owner after it; fixes come in the next
  patch.
- Some seeded list values in the sample data (such as brands) have no Arabic name yet, so a few Arabic pictures show them in English.

## [0.45.0] - 2026-12-08

**4CSQL shadow sync.** A client can keep working in 4CSQL for weeks or months while CMX **copies its live 4CSQL database every night** and shows
the same, current data, so people learn CMX on their own data. CMX reads over a private network with a login that can only read, never writes
to 4CSQL, and ends each copy with a **comparison** of 4CSQL's counts and CMX's. Records deleted in 4CSQL are removed from CMX behind a **removal
guard** that holds a kind back when 4CSQL returned nothing, could not be read, or would lose more than 10 % at once. The client's people sign in
and look (the phone app too); a separate **practice copy** is where they try changing things, and it sends nothing. On switch day an Owner runs a
**Final sync** and **Go live**, and the link is removed. **Nothing changes for an organization without shadow sync or a practice mark**: there is
**no new permission (CMX role permission)**, and the first-import and backup paths work as before. The runbook is
[docs/SHADOW_SYNC.md](docs/SHADOW_SYNC.md).

### For CWorks (the console, Owners; Support only sees)
- **Live link** on a client's **Data import**: the 4CSQL server, port, database, login and password, saved in AWS Secrets Manager and never shown
  again (the password is typed again with every save). **Test link** reports SQL Server's version and edition, the database's name and size, the
  4CSQL version and whether snapshot isolation is on, and **refuses any login that can write**. During shadow sync the link takes a new login or
  password but not another server, port or database (stop shadow sync first). Support sees only that a link is saved and when it was last used. Link failures show fixed texts (the server didn't answer, the login was refused, TLS 1.2, the login can change the database),
  never what SQL Server said.
- **Check** and **Import** take the live link as their source instead of a backup. **Start shadow sync** needs a checked link and runs the first
  import; **Sync now**, **Sync now and apply removals** (lets through "4CSQL returned none" and "more than 10 % at once" for that sync only; a
  table that could not be read is never removed, and records other records still use stay), **Final sync** (runs at any hour) and **Stop shadow
  sync**. A sync runs every night in the night window (22:00 to 06:00 Cairo); a large link waits for it. The console lists the newest 30 syncs,
  and the newest 20 checks, imports and link tests.
- **The report** adds what a sync removed, what it left in CMX and why, a **twelve-row comparison** (sites, locations, assets, people, work
  requests, work orders, open work orders, PM schedules, parts, stock on hand, suppliers, purchase orders) and a **stock warning** (4CSQL's
  stored balance against CMX's, listed per part; a warning, not a blocker). **Go live** warns when the last comparison differs and **removes the
  link by itself**; if that removal fails, the operator log says "Legacy link remove failed" and **Remove** finishes it.
- **Practice copy**: an Owner's switch on the client's page, and **Use the link of** another client's own link (the secret is shared). A practice
  copy sends no e-mail (account e-mails included), no phone push and nothing to suppliers; queued e-mails and pushes are marked "Practice copy:
  not sent.", and its banner says so.
- **E-mail**: the Owner who started shadow sync is e-mailed **once per streak** when syncs fail two nights in a row. A sync sends no per-job
  e-mail.
- **The operator log** records the link saved, changed, tested, shared and removed, shadow sync started and stopped, Sync now, Final sync, removals
  let through, and the practice mark.
- **The warning for a skipped 4CSQL table** now gives SQL Server's error number instead of its words (the words can name the database or the
  login).

### For the client
- **A banner** in shadow sync, in English and Arabic: "Your data is copied from 4CSQL every night (last copy: ...). Keep working in 4CSQL; changes
  open in CMX on switch day."
- **Look, not change.** People browse, print, export, run reports and use the phone to look. A change is refused with "Changes open in CMX on
  switch day. Keep working in 4CSQL for now." (a CWorks support visit is told "This client's data comes from 4CSQL until switch day, so work
  data can't be changed here. Add it in 4CSQL."). The client's administrators can still **manage their own
  people**: invite people, change roles and site access, link a login to an employee, manage devices and their own notifications. They see the last
  sync's time and report in Settings > Import and cannot start a sync.

### For technicians
- **The phone app is look-only in shadow sync.** A change is refused at once, "Changes open in CMX on switch day. Keep working in 4CSQL for now.",
  and **nothing waits in the offline queue**, so nothing is replayed on switch day on top of work entered in 4CSQL. See
  [docs/TECHNICIAN_APP.md](docs/TECHNICIAN_APP.md#shadow-sync-0450).

### For administrators and developers
- **Migrations** `ShadowSync0450` (additive: a `LegacyLinks` table, `Tenants.ShadowSince` and `Tenants.Practice`, and on the import jobs `LinkId`,
  `ApplyRemovals` and `Final`; **`BackupId` becomes nullable**, with a check that a job has a backup or a link, not both) and
  `ShadowSyncLegacyRefIndexes` (two filtered indexes on `LegacyRef`, for work order status changes and labour, **page compressed**). Both are applied when the new version starts.
- **New package** `AWSSDK.SecretsManager` in the server project, for the saved links.
- **New console routes** under `/api/operator/clients/{id}/data-import`: `GET`, `PUT` and `DELETE /link`, `PUT /link/shared`, `POST /link/test`,
  `POST /shadow/start`, `POST /shadow/sync` (`{ applyRemovals, final }`) and `POST /shadow/stop`; `/check` and `/import` take `{ fromLink }`;
  and `PUT /api/operator/clients/{id}/practice`. For a client's administrators, `PUT /api/employees/{id}/login` links a login to an employee.
- **Four optional deploy variables**, all four or none: `CMMS_LEGACY_VPC_ID`, `CMMS_LEGACY_VPC_CIDR`, `CMMS_LEGACY_ROUTE_TABLE_ID` and
  `CMMS_LEGACY_SQL_SG_ID`. When set, the next deploy of the `cmms-app` stack creates a VPC peering to the 4CSQL server's network, a route each way
  and one inbound rule (TCP 1433, from the import machine only) on the server's security group. See
  [docs/DEPLOY_AWS.md](docs/DEPLOY_AWS.md#4csql-shadow-sync-0450). The server's Windows firewall must also allow port 1433 from `10.60.0.0/16`.
- **New Secrets Manager permissions** on `cmms/legacy-link/*`: the app (`TaskRole`) may create, replace, delete and describe a link's secret and
  never reads one; the import machine (`ImportTaskRole`) may read it.
- The import machine runs the checks and syncs of a link in the 4CSQL snapshot when the database allows it, and never changes the 4CSQL database or
  its settings.

### Things to know
- **The first deploy after this release creates the network** for the first client (the four variables are already set), as new network
  resources only. To undo, clear the four variables and deploy again.
- A comparison row can differ for a known reason that is not a fault: a record CMX keeps because other records still use it, and one PM schedule
  whose 4CSQL task vanished. Stock on hand is its own warning.
- Go live on a real client removes the link of every practice copy that shares it, so refresh the practice copy before switch day.

## [0.43.0] - 2026-12-08

In-app help, in English and Arabic. Every screen has a **"?"** that opens the guides to that screen, **Help and guides** opens the **help
centre** with **search in both languages**, the phone has **its own help that works offline**, and **What's new** shows what changed in each
release. This release has the **first 49 guides**: the technician's full path on the phone, four "Start here" guides (technician, engineer,
store keeper, administrator) and a guide to help itself. **Desktop screens say "No guide for this screen yet." until 0.44.0**, which writes
their guides. There is **no migration, and no new permission, setting, secret or stack parameter**. The only server change is the **fixed
order in which the sample data reads its lists**, so help pictures repeat from run to run: a Demo Suit seeded from now on may pick different
demo records than before; customer data is untouched. Guide for writers: [docs/HELP.md](docs/HELP.md).

### For everyone
- **Help and guides** in the user menu opens the help centre: a search field, **Start here** cards for each role (yours first, with how many
  of its guides you have read), What's new in this release, and every module with its guides. Modules you cannot open are shown too, marked
  "Not in your role".
- **"?"** in the top bar, or the **?** or **F1** key outside a text field, opens a side panel with the guides to the screen you are on, the
  search and What's new. **Esc** closes it.
- A guide shows its steps beside pictures of the real screen, each step's control outlined and numbered, in English and in Arabic.
- **Do it now** opens the screen a guide explains, with the guide still open beside it. When your role lacks a permission the guide needs,
  the button is off and says so.
- **Read in العربية** / **Read in English** shows the same guide in the other language without changing the app's language.
- **Search** finds a guide whichever language you type in: Arabic with or without diacritics and hamza forms, common shop-floor words, and
  one typo.
- **What's new** lists the last six releases, the items for your role first, and covers 0.40.0, 0.41.0 and 0.42.0 too. A dot on "?" and on
  Help and guides shows until you open it.

### For technicians
- **Help on the phone:** the **"?"** in the header opens the guides to the screen you are on. **Help and guides** and **What's new** are on
  the Sync page, and `/tech/help` has your path with a tick on each guide read, the search and every phone guide by subject. Store keepers
  see the Store keeper path first.
- **Offline:** the text of every guide, in both languages, is always on the phone. The pictures of the phone guides download after each
  sync, in the app's language. The Sync page shows **Help pictures on this phone: … of … (… MB)** with **Download now**. Nothing downloads
  while Data Saver is on. See [docs/TECHNICIAN_APP.md](docs/TECHNICIAN_APP.md#help-on-the-phone-0430).

### Help
The 49 guides of this release, all new:
- **Start here and help (5):** `start-technician` Start here: CMX on your phone; `start-engineer` Start here: engineers and planners;
  `start-storekeeper` Start here: store keepers; `start-admin` Start here: administrators; `help-use-help` Find help, search and see what's new.
- **Getting going on the phone (7):** `tech-sign-in` Install the app and sign in; `tech-fingerprint` Turn on fingerprint unlock and job
  alerts; `tech-two-step` Set up two-step sign-in; `tech-language` Switch the app to Arabic or English; `tech-offline` Work without signal
  and sync later; `tech-shared-phone` Share one phone between technicians; `tech-help` Use help on your phone, also offline.
- **My jobs (16):** `tech-my-jobs` Find today's jobs; `tech-open-job` Open a job and read what to do; `tech-start-job` Start a job;
  `tech-hold-job` Put a job on hold and carry on later; `tech-checklist` Fill in the checklist and readings; `tech-meter` Record a meter
  reading; `tech-photos` Add photos to a job; `tech-comment` Comment on a job; `tech-hours` Log your hours; `tech-downtime` Record when the
  asset stopped and ran again; `tech-ai-fill` Fill the completion sheet with AI; `tech-complete` Complete a job and record the cause;
  `tech-sign-off` Sign the job with the person who asked for it; `tech-cancel` Cancel a job you cannot do; `tech-add-steps` Add steps or a
  checklist to a job; `tech-new-wo` Create a work order on the phone.
- **Parts and stock on the phone (6):** `tech-request-parts` Request parts for a job; `tech-parts-ready` Collect parts that are ready;
  `tech-find-part` Find a part and see its stock; `tech-units` Fit or remove a serial-numbered unit; `tech-receive` Receive delivered parts
  on the phone; `tech-count` Count stock on a count list.
- **Scan, places and my day (4):** `tech-scan` Scan a QR label; `tech-report` Report a problem at an asset or place; `tech-nameplate` Read
  an asset's nameplate with the camera; `tech-my-day` Check your day and your hours.
- **Safety: permits and lock-out (5):** `tech-safety-steps` Do the safety steps before you start; `tech-permit` Check the job's permit
  before work; `tech-lock-apply` Put your lock on (lock-out); `tech-lock-check` Check the isolation before work; `tech-lock-remove` Remove
  your lock and sign off.
- **Qualifications, tools and crews (4):** `tech-my-qualifications` See your qualifications and when they end; `tech-tool-out` Check out a
  tool for a job; `tech-tool-return` Return a tool; `tech-crew-hours` Log hours for your whole crew.
- **Maps (2):** `tech-map` See your jobs on a map and open the nearest; `tech-gps` Save an asset's position from the phone's GPS.
- **Renamed from the design (C34), 3 of 49:** the app does something other than the design's title says, so these guides follow the app.
  - Guide 19, "Add photos and files to a job", is `tech-photos` **Add photos to a job**: the phone adds photos, not files.
  - Guide 20, "Write or dictate a comment", is `tech-comment` **Comment on a job**: the comment box has no dictation of its own; the guide
    points to the microphone on the phone's keyboard.
  - Guide 24, "Complete a job: symptom, cause and remedy", is `tech-complete` **Complete a job and record the cause**: Demo Suit has failure
    codes but no symptom or remedy lists, so the guide shows symptom and remedy as optional.

### For administrators and developers
- **`scripts/help-shots.sh X.Y.Z [--only id,…]`** takes the help pictures in English and Arabic in its own Docker copy of CMX (compose project
  `cmx-help`: a fixed clock, no network, no host ports, passwords made at random each run) in about 20 minutes, and prints what changed,
  the size budgets and the search speed. The pictures are committed as WebP under `web/src/help/shots/`. A new machine records the map
  files once with `scripts/help-shots/record-tiles.mjs`.
- **The guard** (`web/src/help/help.test.ts`, run by CI) fails when a screen has neither a guide nor an allowlist entry with a reason, when a
  guide names a route, anchor, label or guide that does not exist, when a language is missing or the Arabic is mostly English, when a
  writing rule or a safety warning is missing, when a picture is over 150 KB or all of them over 20 MB, or when a What's new item holds
  `**` or `[[` (What's new shows plain text).
- **`release.sh`** refuses a release without `web/src/help/whats-new/X.Y.Z.json` or with help pictures of another version. **`--no-shots`**
  releases a patch with no screen change; its CHANGELOG section must then hold the line "Help screenshots: unchanged from X.Y.(Z-1)."
- **The owner's help check:** `release.sh` writes "CMX X.Y.Z help to check.md" into the release's Drive folder, listing the new and changed
  guides and What's new items with their English and Arabic titles.
- **`docs/HELP.md`** is the guide for writers: the format, the writing rules, anchors, pictures, the guard and the release.
  [docs/VERSIONING.md](docs/VERSIONING.md#definition-of-done-help) has the per-release "Definition of done: help".
- **Repository growth:** the pictures are committed, so the repository grows by about 13 MB with this release and about 45 MB with 0.44.0,
  then 2–8 MB per release. CI's security job fetches the whole history; watch its time after 0.44.0.
- Help stays out of the first download: the "?", the menu item and the keys are in it; the help code and each language's text load when
  help first opens. The phone's offline copy holds the help code and text but not the pictures.
- The sample data reads assets (by number), employees and failure codes (by code), and the sample permits' pump and work orders, in a fixed
  order.

### Fixed
- On a narrow phone, the top bar no longer pushes your account menu off the screen; light and dark is in the account menu there.
- Confirming a new organization's sign-up e-mail now signs in that organization's owner; it could sign in a person of another
  organization (since 0.29.0).
- The planning board keeps jobs that fall on the same day in work-order number order, so cards no longer swap places when you refresh it.

### Things to know
- The read ticks and the What's new dot are kept in the browser, per device, not on the server.
- The Arabic of the guides and of What's new was written for this release and is checked by the owner after it; fixes come in the next patch.

## [0.42.0] - 2026-12-06

Maps and location-based work. CMX can now show **where things are**: assets, places and jobs have a position, a **Map** page shows everything on one screen, a planner can
**give the jobs in an area to a person or a crew**, a defect on a pipeline or a road is placed at its **chainage**, and the phone shows today's jobs on a map with the
nearest first. **Nothing changes for an organization until an administrator switches maps on** (Settings › Organization › Maps): the update adds columns and the switch,
writes the switch **off** for every existing organization, and changes no screen, import file or phone answer while it is off. Guide: [docs/MAPS.md](docs/MAPS.md);
endpoints: [docs/API.md](docs/API.md).

### For administrators
- **No new permission** and no new report. The migration `Maps0420` is additive (new nullable columns on assets, work orders and work requests; on locations the position's source,
  accuracy and time (`PositionSource`, `PositionAccuracyM`, `PositionSetAt`); a table for check-ins; and the phone's version and sync columns) and is applied when the new version
  starts; existing organizations are written off.
- **Two server options**, set in `infra/aws/cmms.yml`: `Maps__StyleUrl` and `Maps__Hosts` (OpenFreeMap by default; no account or key). A value that breaks the rules stops the app from starting.
  The hosts join the content security policy; with the style blank the policy is unchanged. A CloudFront behaviour `/tech/maplibre-gl-worker-*` caches the map's worker.
- **Organizations that start with maps on:** new self sign-ups, and organizations that load the sample data (which also gets positions on its assets and a sample water main with a leak and a
  coating defect). Everyone else switches it on in Settings. A Settings page left open from before the update turns maps off again when saved: reload it first.
- **Settings › Phones and devices** lists every signed-in phone and browser with its app and view version, last sync and the changes still waiting to send.
- **Check-in at jobs** is off until switched on; the distance counted as "there" is 50 to 2,000 m (200 to start).
- **The new Android app is needed for GPS only.** An older app keeps working in every other way.

### For everyone
- **Positions** on sites, locations and assets: type them, pick on the map, or use your device's position. Something with no position of its own shows where its parent, place or site is, marked approximate.
- **The Map page** has assets (by status or health), work (today, this week, overdue) and permits, with clusters and "not on the map" counts, and it only shows what you may see.
- **Select an area** (rectangle or polygon) on the work layer and **give the jobs to a person or a crew**, up to 500 at a time; qualification rules apply. **Right-click the map** to report a problem at that spot.
- **Linear assets** (pipelines, roads, cables) have a start and end in km and a line; jobs and requests carry a **chainage**, and an asset's page shows **Along the line** with every open job.
- **On the phone:** a List | Map switch, **Nearest first**, **Directions**, a round's **Walking order**, **Set to my position**, and an optional **Check in** that records only how far you are from the job.
- **Import files** carry the position columns (latitude, longitude, start and end km, line) while maps are on.

### Things to know
- Positions are never recorded as a trail. CMX keeps a position only when a person saves one, and a check-in keeps the distance, not the position. Accuracy is kept in whole metres, and a phone position worse than 100 m is refused.
- The map background comes from OpenFreeMap; viewing a map sends the browser's address and the area looked at to that service. If it can't load, the list, the points and giving jobs still work on a plain background.
- Offline: jobs and positions are kept on the phone; there are no offline map tiles, and the map program must be opened once online. A position that lost to a newer one is dropped with a message.
- Left for 0.42.x: offline map areas, address search, chainage from GPS, named points along a line, check-in rules, a map on the work order page, blocking old app versions (see [docs/MAPS.md](docs/MAPS.md#what-it-does-not-do)).

## [0.41.0] - 2026-12-06

Qualifications, crews and tools. CMX now keeps **who is licensed or trained to do what**, checks it when people are put on work and on permits, lets a manager add
a **whole team** to a job and log hours for a **whole crew**, and **lends tools out of the crib by the hour**, charging the hours to the job. **Nothing
changes for an organization until it sets this up**: with no qualifications, crew types or tool parts, every screen, list and figure is as in 0.40.0. The
update adds the tables and columns for all of this in the migration `Qualifications0410`, applied when the new version starts. The migration is additive: it
adds no rows, its new columns on existing tables are nullable or default to off (the two flags `AddTeamMembers` and `IsTool` default to false), and nothing is rewritten. There are no new
permissions, no new stack parameters and no new secrets. Guide: [docs/QUALIFICATIONS_CREWS_AND_TOOLS.md](docs/QUALIFICATIONS_CREWS_AND_TOOLS.md); endpoints:
[docs/API.md](docs/API.md#qualifications-crews-and-tools-0410).

### For administrators
- **People › Qualifications** is the catalogue: a code, a name (and in Arabic), a kind (Licence, Certificate or Training), how many months it is valid and how many days
  before the end a person is reminded. Each person has **records** with an issue date, an expiry (the last valid day), a number, who issued it and **files**. A renewal
  is a new record. **People › Crew types** lists the kinds of crew and the qualifications their members should hold. At most 300 qualifications and 100 crew types.
- **A permit type, a work template and a work order can list the qualifications they need** (up to 10). A permit type's list is **required**; the others warn. Someone
  without a required qualification **can't be put on the job**: the work order is not made (or the request is not approved), **and no work order number is used up**. People left off by a PM run or the phone
  are named in a note on the work order. There is no override.
- **Permits.** A permit of a type that needs qualifications is issued only when its holder and everyone on the job hold each one on the day of issue and on the day the
  permit ends. The holder must be picked from your people or a contractor company; contractors are not checked.
- **Teams** have a **lead** and a **crew type**. A work order's **Add the team's members** and the planning board's team drop put the team's active members who work at
  the job's site on the job. A PM schedule can do the same for every work order it makes.
- **Tools.** Mark a serial part as a tool, set its hourly charge, and use **Inventory › Tools** to check units out, return them, mark them lost and change the hours of a
  return. A work template and a work order can **plan tools**; a store chosen on a work order must be at the job's site. CMX warns when a day plans more units at a store than it has.
- **Reminder settings (optional).** A background job sends the qualification and overdue-tool messages. It is on by default and can be changed in the app's
  configuration: `Reminders:AutoRun` (default `true`; `false` turns it off) and `Reminders:IntervalMinutes` (default `15`, at least 1). It starts two minutes
  after the app starts (`Reminders:StartDelaySeconds`, default 120). These are app settings, not stack parameters.
- **Two e-mails, with fixed recipients** (not in the notification settings grid): "Your {qualification} ends on {date}." / "Your {qualification} ended on {date}." to the person's own user, and
  "{tool} ({unit}) was due back at {time}. Please return it." to the holder's user, or the person who checked the tool out when the holder has no user. Each also goes as a phone message.
- **Two new reports:** **Expiring qualifications** and **Tool use**. **Two new bell lines:** qualifications ending, and tools overdue.
- **Demo Suit** now includes four qualifications, three electricians (valid, ending in 10 days, ended), an electrical crew, an insulation tester tool with a returned and an overdue checkout.

### For everyone
- People get an e-mail and a phone message before a qualification ends and after it ended, and the holder of a tool is told when it is overdue.
- On a work order, **Qualifications needed** shows what the job needs and who lacks it. **Crew hours** logs the same hours for several people at once, with a person's own hours in their row when they differ.
- On the phone: **My qualifications**, **My tools**, a job's **Tools**, and **Whole crew** in the hours sheet. Check-outs and returns work offline.

### Things to know
- The Expiring qualifications report and the bell count active people only. Anonymised people are left out.
- Shortage warnings count the work of every site, so they are not limited by your site filter.
- Notes typed on the web when a tool is checked out, returned or marked lost are kept on the checkout (up to 300 characters). The phone has no notes field on tool actions.
- The phone's **My qualifications** and **My tools** buttons, and the web's **Tools** tab and Inventory **Tools** button, appear only once qualifications or tools are set up.
- A lost tool that is found is registered as a new unit with a serial number that differs from the old one, because scrapped serial numbers still count.
- The phone shows tool times in its own time zone until it has been online once. Its due-back picker allows up to 29 days; the server allows 30.

## [0.40.0] - 2026-12-06

Permits to work, lock-out and hazards. CMX now keeps the safety paperwork of a job beside the job: **hazards and their precautions**, **isolation
points** (the breaker, the valve, the lock it takes and how to prove it is safe), **permits to work** (hot work, confined space, electrical work, work
at height, excavation) with gas tests and signatures, and **locks that are applied, checked, removed and signed off** on the web or offline on the
phone. **Work that needs a permit can't start until the permit is issued, and work with locks can't start until the locks are on and checked.** A
permit board shows the live permits by area and warns when two of them rely on the same isolation point. **Nothing changes for an organization until it
sets this up**: the update adds no permit types, hazards or plans to existing organizations, and existing work orders have no permit or lock
requirements, so none of them is held up. The change adds the tables for all of this, one column on the checklist steps, and three new permissions, in
the migration `Permits0400`, and one column on the attachments (which pictures are safety records), in the migration `SafetyRecord0400`; both are applied
when the new version starts. There are no new stack parameters and no new secrets. Guide:
[docs/PERMITS_AND_LOCKOUT.md](docs/PERMITS_AND_LOCKOUT.md); endpoints: [docs/API.md](docs/API.md#permits-and-safety-0400).

### For administrators
- **Three new permissions**, in the group **Permits and safety**: *Set up permit types, hazards, isolation points and safety plans*
  (`permits.manage`), *Approve permits* (`permits.approve`) and *Issue, suspend, close and re-issue permits* (`permits.issue`). The Administrator role
  has them. In existing organizations the update gives them to the roles named **Administrator** or **Maintenance Manager**; **a renamed or custom role
  does not get them until you add them by hand** in Settings > Roles. Technician roles and seat counts are unchanged.
- **Settings > Permits and safety** has three tabs: **Permit types**, **Hazards** and **Isolation points**. New organizations get the standard lists
  (five permit types and the common hazards, in English and Arabic) at sign-up; an existing organization, or one made by a data import, presses **Add
  the standard list**, which only adds what is missing.
- A permit type sets its gas test and readings with limits, its longest validity (1 to 168 hours), whether it needs approval, its questions and its
  extra signatures. Permit numbers are **PTW-00001** and follow the numbering settings.

### For planners and supervisors
- **Safety plans** on work templates (hazards, permit types) and on assets (hazards, isolation points, permit types). A new work order gets its own copy;
  changing a plan later leaves existing work alone, and **Add from the plan** on the work order's **Safety** tab adds what is missing. Points on
  another site than the work order are left out and you are told how many.
- **Permits**: request, approve, issue (questions, gas test, valid until, signatures), suspend, re-issue, close and cancel, with the four-eyes rules
  (the approver is not the requester; the holder neither issues nor closes). The holder can be an employee or a contractor. A permit prints on A4.
- **The start check.** Start and resume are refused, with every reason listed, until each required permit is issued and valid at the time of the
  start and each lock is on and checked. It holds on the web, the phone, bulk and group changes and the automatic start. **Completing** needs each
  required permit to have been issued and every lock to be applied, checked, removed and signed off.
- **On hold, "Waiting for a permit"**: a new hold reason. Running work goes on hold when its permit is suspended, runs out or fails a gas test, and
  when a permit type or lock is added to it or a permit is requested for it (the screen warns first). Finished work reopened without its permit lands on hold instead of being refused.
- **Cancel and delete are guarded**: no cancelling with a lock on or a permit issued or suspended; no deleting work that ever had a lock applied or a
  permit issued; no changing the site of work that has isolation points or a live permit.
- **Permits** in the menu (list, **Board** and each permit), and **Permits waiting for me** in the alert bell.
- **Two new reports**, **Permit register** and **Lock-out log**, in the new **Safety** group; both can go on a dashboard.
- **Two e-mails**, **Permit suspended** and **Permit ends in 30 minutes**, in the reader's language and never to the person who acted.
- **Suggest with AI** proposes hazards, permit types and isolation points for an asset, a template or a work order. Every row is unticked and a
  person adds the ones they accept. It counts against the shared monthly limit.

### For technicians
- On the phone, a job with permits or locks shows its permits and its locks. **Apply** (with the lock number), **Check**, **Remove** and **Sign off** work offline
  and keep the time they really happened. **Start** says what is missing; **Complete** needs the full lock cycle.
- Hazards are safety steps, answered like the others.

### Behaviour worth knowing
- A permit is never trusted to a timer: an expired permit is refused at the start the moment its time passes, and a check every minute then
  suspends it.
- Recording a physical fact is never refused: a lock removal and its sign-off are accepted whatever the work order's status.
- A permit and its locks follow their work order's site and branch limits; the checks that block a start always see all of them.
- **A permit is signed by a person.** An API key can read permits, request them and cancel one before it is issued, but never approves, issues,
  suspends or closes a permit, records a gas test, or puts on, checks, takes off or signs off a lock.
- **Refusals in bulk, group and phone changes list every reason, in the reader's language**, one message after another.
- **A permit type open work still needs can't be deleted** (a work order not yet completed, closed or cancelled requires it, or a permit of the type
  is live): make it inactive instead.
- **Gas test times are checked**: a test can't be dated before its permit was requested or more than 2 minutes ahead, a test sent with an issue must
  pass, a failing test on an issued permit suspends it whenever it was taken, and a test has at most 6 readings besides the type's own.
- **Lock sign-off pictures stay.** A lock's sign-off drawing is kept as "Locks removed — signed by ..." and, like a permit's signatures, can't be
  deleted, also after the lock is put on again for a new cycle.
- **Sample data.** Loading the Demo Suit sample data now also makes the standard lists, two isolation points on the sample pump with a plan, and three
  permits (one requested, one issued with its locks on, one closed). Organizations that already loaded it are unchanged.

## [0.39.0] - 2026-12-05

Failure modes and maintenance strategies. Every **asset category now has an FMEA**: a list of the ways its assets fail, each rated for severity,
occurrence and detection (1 to 10) with a **risk priority number (RPN)**, linked to the **cause codes** your technicians already pick, and with the
**tasks** that should stop it. A task becomes a **work template and its PMs in one step**. **AI can draft** the failure modes of a category and **read a
maker's manual (PDF)** into proposed work templates with the pages they came from. A **PM review** checks each PM against its own last 12 months and
suggests a shorter or longer interval, with the reasons.
**AI only proposes. A person adds every row.** The AI never changes a rating, a link, a work template, a PM or an interval by itself; a person presses
*Add ticked*, *Make template and PMs* or *Apply*. AI answers are in English only; the translate button fills in the Arabic. Nothing changes for an
organization until someone opens the new screens, no existing screen, report or import changes its meaning, nothing is e-mailed and the phone app is
unchanged. The change adds the tables for failure modes, their cause-code links, their tasks and the AI proposals, a new column on the AI call log
(the category), and one new permission, in the migrations `Fmea0390` and `FmeaProposalPoll0390`, applied when the new version starts. **There are no new
stack parameters and no new secrets.** Guide: [docs/FMEA.md](docs/FMEA.md); endpoints:
[docs/API.md](docs/API.md#failure-modes-and-maintenance-strategies-0390).

### For administrators
- **A new permission**, **Manage failure modes and strategies** (`fmea.manage`). The Administrator role has it. In existing organizations the
  migration gives it to the roles named **Administrator** or **Maintenance Manager**; **a renamed or custom role does not get it until you add
  it by hand** in Settings › Roles. Everyone with *View assets* can read the failure modes, proposals and the report. Making templates and PMs from a task,
  and adding the templates of a manual reading, need *Manage PMs* as well. The PM review needs *View PMs*; applying a suggestion needs *Manage PMs*.
- **The Manuals pool.** Reading a manual is the heaviest AI action, so it has its **own monthly allowance**, apart from the shared AI actions and the
  nameplate readings. Settings › Organization › AI assistant has a new **Manual readings a month**: empty uses the server's ceiling `Ai__ManualCeiling`
  (20 a month by default), a number sets your own limit (never above the ceiling), and 0 turns manual readings off. An AI draft of failure modes counts as
  one ordinary AI action. Settings › AI usage shows the manual readings and their cost, and the call log shows both new features
  (**FMEA draft** and **Manual reading**); each call keeps its category, though the page does not show it.
- **Longer AI calls.** A draft and a manual reading may each take up to 10 minutes, so both run in the background and are tried again after 30
  seconds, 2 minutes and 8 minutes if the AI doesn't answer. Other AI features keep their 45 seconds and one retry. **An answer that is cut off is now a
  failure for every AI feature** ("The AI answer was too long and was cut off."; a manual reading says "The AI answer was cut off. Try again, or use a
  shorter part of the manual."): it is logged as failed and does not use up the allowance.
- **Category manuals are PDFs.** A category's attachments accept PDF files only, up to 20 MB. A category's files need *Manage failure modes and
  strategies* to add or remove.

### For planners and reliability engineers
- **Assets › Failure modes** lists the categories with their highest RPN, how many failure modes are High and how many have **Severity 9+**. A
  category's page has the **Failure modes** table (highest RPN first, bands High 200 and over, Medium 100 to 199, Low under 100), **Manuals** and
  **Proposals**.
- **Ratings and history.** Each mode has severity, occurrence and detection, with the scales shown as hints. Link cause codes to a mode and the editor
  shows its **breakdowns in the last 12 months** and the occurrence they suggest (*Use 7*), or "No counted assets in this category yet." when there are
  none to count. The counts are organization-wide numbers; a person on some
  sites never sees another site's records.
- **Tasks and strategies.** Up to 5 tasks per mode (inspect, check condition, service, replace, test, run to failure, redesign) with an interval, trade,
  hours and steps. **Make template and PMs** makes the work template (new or an existing one) and one PM per asset or one round per site (a site over 100
  assets is split into rounds of 100), at most 500 PMs, in one step: if anything is refused, nothing is made. Run to failure and redesign make no PMs.
- **AI draft** and **Read with AI** appear under **Proposals**; each row is checked, ticked and added by a person.
- **The PM review** is a new tab on the PM page: for each active fixed-interval PM, *Get the PMs done first*, *Shorten* (half), *Lengthen* (one and a
  half times) or no change, with the PM's own numbers as the reasons. **Apply** changes only the interval and keeps the next due date.
- **A new report**, **Failure modes (FMEA)**, in the Reliability group.
- **Sample data.** Loading the sample data now also makes an FMEA for its pump category (or MECH, or the first active category). Organizations that already loaded it are unchanged.

## [0.38.0] - 2026-12-05

Stock-level optimisation. CMX now **recommends the four numbers of every store level**: minimum, re-order level, maximum and re-order quantity. They are
worked out from the part's use in the last 12 months (by default), how long its supplier really takes, and a **service level** set by how critical the part is. Every
number can be traced: its page shows the use, the delivery times, the service level and why, and what the new levels do to the **stock value** and the
**stock-outs a year**. A storekeeper **proposes** a batch as a **stock level change**; a manager **approves** it; approving writes the levels.
**CMX never changes a store level by itself.** A nightly calculation only writes recommendations, no screen or report changes its meaning, the re-order
proposal keeps its rules, nothing is e-mailed and the phone app is unchanged. The change adds the tables for the recommendations and the changes, a new
column on the AI call log, and one new permission, in the migration `StockOptimisation0380`, applied when the new version starts. There are no new stack
parameters and no new secrets. Guide: [docs/STOCK_OPTIMISATION.md](docs/STOCK_OPTIMISATION.md); endpoints: [docs/API.md](docs/API.md#stock-level-optimisation-0380).

### For administrators
- **A new permission**, **Approve stock level changes** (`inventory.approveLevels`). The Administrator role has it. In existing organizations the migration
  gives it to the roles named **Administrator** or **Maintenance Manager**; **a renamed or custom role does not get it until you add it by hand** in
  Settings › Roles. A storekeeper with *Manage inventory* proposes and a manager approves.
- **Settings › Stock optimisation** (*settings.manage*): the **service level for each class** (Low 90, Medium 95, High 97.5, Critical 99 by default; each
  one of 90, 95, 97.5, 98, 99, 99.5), months of history (12), default lead time (30 days), order cover (90 days), the optional **cost of placing an order**
  and holding cost (the economic order quantity is used only when the ordering cost is set), **slow-moving days** (180) and **obsolete days** (730), the
  **critical spare minimum** (1), the class of parts linked to no asset (Medium), **Changes need approval** (on) and **Recalculate now**. Saving does not
  recalculate: the new values apply at the next nightly calculation or at *Recalculate now*.
- **Approval can be switched off** for a one-person team: proposing then applies the change at once.
- **The nightly calculation** ("Calculating stock levels", with the other daily jobs) recommends for every active organization. *Recalculate now* answers
  "Stock levels are being calculated. Try again in a minute." while a calculation is running.
- **Sample data** needs nothing new: the calculation runs after a sample load.

### For storekeepers and managers
- **Inventory › Stock levels** is a new tab with four parts: **Recommendations**, **Slow and obsolete**, **Critical spares** and **Changes**.
- **Recommendations.** Filters (site, store, class, kind, critical spares, changes only), cards for the stock value and the stock-outs a year now and
  recommended, the **excess** value and how many levels would change, and the list with an Excel file (up to 5,000 rows). A row opens the **why** in plain
  words, the monthly use, the delivery times and the levels side by side. **Explain** asks the AI assistant for a short explanation, when the organization's AI is on.
- **Use** counts issues, transfers out and kit assembly, less returns, so a store that feeds other stores, or a part used in kits, is not seen as unused.
  Months before a level's first stock movement are not counted, and stock that was bought recently and not used yet is left alone (**New**) instead of being
  recommended down to zero.
- **Lead time** uses every purchase-order delivery in the last 24 months (0 to 365 days) once there are at least 3, how much they vary included; the page shows
  the newest 24. With fewer, it uses the supplier's catalogue lead time, then the part's, then the default.
- **Critical spares.** A part that is flagged critical, or listed on a Critical asset or a Very high risk asset, uses the Critical class and service level
  everywhere. On the sites where it must be held it gets **insurance levels** (minimum n, re-order at n − 1, buy 1, with n set in the settings), is never
  recommended to zero and is never on the slow list. A part flagged critical with no asset list must be held on every site where it has a level. The
  **Critical spares** tab shows each one per site as **OK**, **Below minimum** or **None held**, with the assets it protects.
- **Slow and obsolete.** Stock with no use for 180 days (slow moving) or 730 days (obsolete), with its value and the stores where it is used, 100 lines a
  page with the count and value at risk of the whole list. Each line can **propose stopping re-orders** (through the same approval), **Move** (the usual
  transfer) or **Write off** (the usual adjustment).
- **Changes.** A proposal holds up to 5,000 levels and is numbered `SLC-000001` and up. **Nobody approves or rejects their own change**; the proposer can
  withdraw it. An approver who can't see every line of a change gets 403. A level that was **edited after it was proposed is skipped, not overwritten**
  (and so is one that was removed), and each line shows what happened. A level can be in one waiting change at a time. Waiting changes also show in
  **My approvals**.
- **Two new reports**: **Stock level recommendations** (filtered by site only; the store and kind filters are on the Recommendations screen and its Excel
  file) and **Critical spares**. Both show the first 5,000 rows, with a summary of every row, and work as dashboard widgets, saved reports and scheduled
  e-mails.
- **Scope.** Kits and serial-tracked parts are left out of the recommendations, the slow list and the value totals (serial-tracked critical spares are
  in the critical-spares check). A site-limited person sees only the stores on their sites, while the facts behind each number (delivery times, the stores
  where a part is used, the assets a spare protects) stay organization-wide.
- **The AI only explains.** *Explain* needs *View inventory* and the organization's AI switch (switched off, it answers "The AI assistant is off for this
  organization."), counts as one AI action, and is kept per language until the numbers change. It never sets a number.

### Fixed
- **An expected life of 0 or less no longer gives an end-of-life date** on the asset's Health tab. The "no expected life" check already counted such
  assets as missing (since 0.37.0), so only the date changed.

## [0.37.0] - 2026-12-04

Asset health, criticality and risk. Every asset now gets a **health score from 0 to 100**, built from eight things CMX already records
(age, PM, breakdowns, readings, open work, downtime, cost and checklist answers). The asset's new **Health** tab shows each one with its
facts and the points it took off, so a score can always be traced. A **criticality assessment** (consequence on four axes and the likelihood
of failure) sets the asset's level from a matrix the organization controls, **risk** is shown on a **heat map** and a ranked list, assets can be
**linked** (feeds, drives, backs up) to show what stops when one fails, and two new reports rank risk and compare maintenance cost with
replacement cost.
**Nothing changes for an organization until someone opens it, except a nightly calculation.** Levels stay as they are until an asset is
assessed, no existing screen, report or import changes its meaning, and nothing is e-mailed. The change adds the tables for the current health,
its daily history and the links, and the new columns for ratings and expected life, in the migration `AssetHealth0370`, applied when the new version
starts. There are no new permissions, no new stack parameters and no new secrets. The phone app is unchanged. Guide:
[docs/ASSET_HEALTH.md](docs/ASSET_HEALTH.md); endpoints: [docs/API.md](docs/API.md#asset-health-0370).

### For administrators
- **The nightly calculation** ("Calculating asset health", with the other daily jobs) scores every active organization and keeps 1,100 days
  of history. A refresh after a save never fails the save: if a full recalculation is still busy after 15 seconds, the next run
  catches up. *Calculate now* waits up to 30 seconds, then says a recalculation is already running.
- **Settings › Asset health** (*settings.manage*): the eight **weights** (0 to 10; a weight of 0 turns a contributor off), the **criticality
  matrix** (25 cells, with *Reset to default*), the **maintenance to replacement flag** (default 30%, range 1 to 500) and **Recalculate now**.
  Saving **re-levels every assessed asset** from the matrix (each change in the history log, in the name of the person who saved) and then
  recalculates the organization. If a recalculation is already running, or it fails, the save stands and the recalculation is left to
  that run or the nightly one; *Recalculate now* answers "A recalculation is already running."
- **Expected life** is a new field on the **asset category** (0.5 to 100 years). An asset's own expected life still wins.
- **No new permissions.** Seeing health needs *assets.view*; assessing, health inputs, links and *Calculate now* need *assets.edit*; money
  (maintenance and replacement cost) is shown only to people with *workorders.view*. Everything follows a person's sites, and API keys follow
  the asset endpoints' rules.
- **Sample data** now gives a new sample organization an expected life on every category, ratings on about a quarter of its assets, and feeds,
  drives and backup links, and calculates health once, so a new demo shows scores at once.

### For everyone who looks after assets
- **Health tab** on the asset page: the score and band, the day it was calculated, the risk cell, the contributors with their facts, score,
  weight and points lost (most first, adding up to 100 minus the health), and a 12-month line. An asset with no data shows what is
  missing and links to the matching queue; one added since the last run shows *Calculate now*.
- **Criticality assessment.** Rate safety, production, cost and environment from 1 to 5 and the likelihood of failure; the level comes from the
  matrix. An assessed asset's form shows its level read-only, and an import, a bulk edit or the form keeps the derived level. *Clear* brings the
  hand-set level back. **Assess criticality** on the Assets list does the same for 1 to 500 assets.
- **Health inputs**: replacement cost (0 means no ratio; empty uses the purchase price) and an age adjustment of up to 50 years either way.
  **Effective age** and the **expected end of life** are shown.
- **Asset health page** (Assets › Asset health): a **heat map** (consequence by likelihood, with *not scored* counted apart), a **ranked list**
  (filters, risk band, Excel up to 5,000 rows, unscored assets last), a **trend** of assets per risk band and average health, and five
  **data-quality queues** (no commissioning (install) date, no expected life, not assessed, missing specifications, below what stops). The map's counts equal the
  list's. Disposed assets and spare units are not scored or queued.
- **Links.** *A feeds B* and *A drives B* mean B stops when A fails; *A backs up B* means A takes over. **What stops if this fails** lists the
  assets that would stop with their consequence, and nothing stops when there is a live backup. Up to 50 links per asset; links to deleted assets
  are ignored. A person limited to some sites sees a link only when both assets are on their sites, so a backup on another site is invisible
  to them.
- **Two new reports**: **Asset risk ranking** (the first 5,000 rows, with a summary of every scored asset) and **Maintenance to replacement
  ratio** (the first 5,000 rows; the ratio is capped at 99,999.9). Both work as dashboard widgets, saved reports and scheduled e-mails.

### Fixed
- **An old-system (4CSQL) import no longer fails part way** when the server's hourly due-time pass, or another server starting, runs during
  it. The pass now leaves an organization that is being set up alone, and the import gives its own due dates their due time when it ends
  (since 0.29.7).

## [0.36.0] - 2026-12-04

Dashboards, saved reports and scheduled report e-mails. A maintenance manager can now **build a dashboard** from the cards, reports,
KPI trends and work queues CMX already has, **share it with roles**, and **get it by e-mail every Monday**. Reports can be **saved under
a name** and shared, periods can be **relative** ("Last 30 days"), ten **KPIs are shown month by month**, a **bulletin board** carries
notices for everyone, and a **read-only feed** hands the data to Power BI.
**Nothing changes for an organization until someone uses it.** There are no dashboards, saved reports, bulletin posts or schedules at
first, no e-mail is sent until a schedule exists, and every figure comes from the reports and rules that were already there. The change adds
the tables for saved reports, dashboards, bulletin posts, report schedules and e-mail attachments, and two new permissions, in migrations
applied when the new version starts. There are no new stack parameters and no new secrets. The phone app is unchanged. Guide for the feed:
[docs/API.md](docs/API.md#power-bi-and-other-bi-tools-0360).

### For administrators
- **Two new permissions**: **Build, share and schedule dashboards and saved reports** (`dashboards.manage`) and **Post on the bulletin
  board** (`bulletin.manage`). The Administrator role has them. In existing organizations the migration gives both to the role named
  exactly **Maintenance Manager**; **a renamed or custom role gets neither until you add them by hand** in Settings › Roles. Seeing
  dashboards still needs the existing *dashboard.view*.
- **Scheduled e-mails** are a new e-mail event, `report.scheduled`, so an organization can switch it off and each person can opt out in
  their notification settings, like any other e-mail. The mail follows the existing rules: allowed organizations, disabled events,
  opt-outs and undeliverable addresses.
- **Keys.** `/api/saved-reports`, `/api/dashboards` and `/api/bulletin` can be read with an API key but not changed; `/api/report-schedules`
  is closed to keys. The new feed is read-only and open to keys, including read-only keys (see below).
- **Limits.** 100 saved reports, 30 dashboards (16 widgets each) and 50 scheduled e-mails per person.
- The role home editor (Settings › Roles) offers the dashboards shared with that role, and the new **Dashboard** and **Bulletin** home cards.

### For everyone who reads reports
- **Relative periods.** Every report with a date range offers **Last 7 days, Last 30 days, This month, Last month, Last 90 days, Year to
  date, Last 12 months** and **Last year**, worked out on the organization's own date. Scheduled and saved reports move on with the
  calendar instead of staying on the dates they were made with.
- **Saved reports.** Any of the 25 reports with its choices and chosen columns, in the order you pick, saved under a name with **Save
  as…**. Keep it to yourself or **share it with roles**; it appears under **Saved** on the Reports page. A shared report always shows the
  reader their own sites only, and is hidden from a reader whose role lacks that report's permission.
- **KPI trends** (Reports). Ten KPIs month by month over the last 3 to 24 months, up to 10 on one chart, for all sites or one. Each month's
  figure equals the report's own figure for that month, and the trends have their history from the first day, with nothing to switch on.
  A figure appears only for KPIs the reader may see.
- **Bulletin board.** Short notices for everyone, one site or some roles, with a start and an end, pinned ones first. They show as a home
  card and as a dashboard widget. Someone whose access is limited to some sites can post and change only notices for those sites.

### For managers and office users
- **Dashboards** (new menu item **Dashboards**, *Mine* and *Shared with me*). Add widgets, each half or full width: a home card, a report
  as a chart, table or summary figures, a saved report, KPI trends, a work-order queue (the first 10 rows, with *Open list*), a link
  to a BI page (https only), or the bulletin board. Move, remove and retitle them in Edit mode. Share with roles, or **Copy** a shared one to
  make it your own. A widget the viewer may not see shows "Not available to you" in its place, so the layout does not jump; data always
  comes from the viewer's own sites and permissions.
- **Send by e-mail…** on a saved report or a dashboard: daily, weekly or monthly, on a day and an hour of the organization's day, to up to
  50 people. **Each person gets their own copy**, worked out for them: their own sites, their permissions and their language (Arabic reads
  right to left), with the main figures and up to 25 rows in the mail, an **Excel file** of the data and an **Open in CMX** link. Someone who
  could not open the report or dashboard in CMX is not on the list: saving refuses them by name, and a dashboard schedule needs recipients
  who have *dashboard.view*. A dashboard e-mail leaves out the parts a recipient may not see and says how many.
- **Each run sends once.** A schedule is claimed before anything is built, so a server that was down, or two servers running at once,
  never repeats or bursts a send; after a pause it sends once and moves on. A schedule **pauses itself, with the reason shown**, when its
  report or dashboard is deleted or its owner can no longer schedule. Under **Reports › Scheduled e-mails** each schedule shows its next run,
  its last run and what happened ("Sent to 4", "Skipped 1: no access"). **Send now** tries it on yourself, up to 5 an hour.
- **Attachments.** A file over 5 MB is replaced by a note to open the report in CMX, a run attaches at most 25 MB in all, and files are
  cleared 7 days after the e-mail is sent.

### For BI and integration users
- **The BI feed.** `GET /api/feed` and `GET /api/feed/{dataset}` give nine flat tables as JSON or CSV with an API key, for Power BI
  and similar tools: work orders, work order labour and parts, assets, PM schedules, stock levels, stock transactions, purchase orders and
  monthly KPIs. Each needs its own view permission on top of *reports.view*, and a key limited to some sites reads only those sites. Pages of up to
  5000 rows are walked with `next`; `modifiedSince` reads only what changed in the tables that have a change time. The 120-requests-a-minute
  limit applies. **Columns may be added later but are never renamed or removed.** The Power BI steps and a ready query are in [docs/API.md](docs/API.md#power-bi-and-other-bi-tools-0360).

### Fixes
- The reports endpoint's checks and the 25 reports now run in one place used by the report page, saved reports, dashboards and e-mails,
  so they cannot drift apart; the report page answers exactly as before.
- A report that needs a year (such as the annual PM plan) now defaults to the year of the organization's own date, not UTC's.
- The period error ("Choose a period from the list.") now reads in Arabic.

## [0.34.1] - 2026-12-04

### Fixed

- The header bell shows "Needs attention" and its counts again. Since 0.30.0 it showed "Sign-in alerts" and raw text keys, because the
  web text files held two blocks named "alerts" and the later one (the Settings page's sign-in alerts words) replaced the bell's. The
  Settings page now uses its own block and shows the same words as before.
- A test now catches a key repeated within one object in the web and server text files, so a repeat can no longer drop words silently.
  One such repeat in the server's Arabic file ("Reason: {0}", same text twice) is removed.

## [0.34.0] - 2026-12-04

Kits, ABC classes, cycle counts and staging. The store room gets **kits** (a part made of other parts, assembled into stock and broken
back), **ABC classes** with **cycle counting** (a few lines counted each working day, spread so a store is never flooded), **pick
lists** with a **staging bin** and a "parts ready" push, **shipments** between stores (stock in transit counts in neither store),
**condition** for serial units, and **part requests** from the phone.
**Nothing changes for an organization until an administrator sets it up.** Kits exist only when someone makes one. **Cycle counting is
off by default** and so is **unit condition**; both are switched on in the new Settings › **Inventory** page. Staging changes nothing
until someone stages, and with nothing staged, reservations and the *Short for work* list are exactly as before. Transfers between
two stores of one site still arrive at once by default. The change adds the kit, shipment, part-request and count-list tables, new
columns on parts, stock levels, stores, stock counts, planned parts, work orders and assets, and two new stock move types (kit out and
kit in), in one migration applied when the new version starts. There are no new permissions, no new stack parameters and no new
secrets. **Phones get part requests, parts ready, cycle-count lists and unit condition with the deploy and need nothing installed**; a
phone shows them after its next refresh. Receiving shipments, assembling kits and the pick list are web only. Full guides:
[docs/STORES_AND_KITS.md](docs/STORES_AND_KITS.md), [docs/TECHNICIAN_APP.md](docs/TECHNICIAN_APP.md#part-requests-parts-ready-and-count-lists-0340)
and [docs/SERIAL_PARTS.md](docs/SERIAL_PARTS.md#unit-condition-and-value-0340).

### For administrators
- **Settings › Inventory** (new). **Count stock in cycles** (off), **Class A share** 80 % and **Class B share** 15 % (class C is the
  rest), **Days between counts** A 30, B 90 and C 365, **Lines a day, by store** (empty means what keeps up, shown beside the box),
  **Track the condition of units** (off) with **Refurbished is worth** 80 % and **Used is worth** 50 %, and the **Shipment number
  prefix** (`TR-`). Only *Manage settings* edits it. Switching cycle counting on classes every part and gives it a count date in one
  step: if anything fails, nothing is saved.
- **A staging bin** on each store (Inventory › Stores), shown on the pick list and in the "parts ready" push.
- **Classes.** Calculated from the value issued over the last 12 months, per store, at once when cycle counting is switched on, on the
  from the 1st of each month (in the nightly job), in the organization's time zone, and on **Recalculate classes**. A class can be set by hand and then stays.

### For store keepers and office users
- **Kits.** A part's **Kit** tab: **Make this a kit** with the parts inside, **Assemble** and **Break apart** in a store. Assembling
  is all or nothing and costs one kit at the parts' total cost; breaking returns the value in full. A kit is planned, reserved,
  issued and counted as one line. A short kit shows the parts needed to assemble it on *Short for work*, with an **Assemble** button;
  those parts can go on a purchase request, and kits never appear in the purchase proposal. A kit's parts can't be kits, serial
  parts or shelf-life parts.
- **Cycle counts** (Inventory, when on). Per store: due today, overdue, the next four weeks by class, and the class split. **Count
  today's parts** opens a stock count named `<store code> cycle <yyyy-MM-dd>` with the parts due, overdue first, then A, B and C,
  in bin order, up to the daily number. Its list is fixed when it starts, a store has one open at a time, and it refuses to start
  when nothing is due. Any posted count resets the clock for the parts it counted. The web stock-take now sends every line with a
  count entered, so parts confirmed correct are recorded as counted.
- **Count dates are spread.** Each part has a fixed place in its class's cycle, so switching on, and a full stock-take, never flood a
  store. A date on a day off moves **forward** to one of the next working days, fixed for each part and store, never backwards and
  never before today, so a part may be counted up to about a working week after its exact day.
- **Pick lists** (Inventory). For a store and a day (late jobs marked **Late**) or for one work order, in bin order or by job, with
  **Print**. Tick a row to **stage** it. Staging moves no stock, and staged stock is served first when stock is shared out to jobs.
  **Mark ready** (or **Mark all staged jobs ready**) puts **Parts ready** on the job and pushes the assigned technicians. Issuing
  clears the marks. **To put back** lists staged stock no job needs now.
- **Shipments** (Inventory › **Transfers**). Ship several parts from one store to another: the stock leaves the sender at once and is in
  neither store until it is received, in whole or in part. **Send back** returns what is still in transit, and **Close short**
  writes off a loss with a reason; the sender's balance ends unchanged and the loss shows in its ledger. The transfer form starts on
  **Ship (arrives later)** between sites and **Arrives now** within a site. A keeper limited to one site may ship to any store of the
  organization. Serial parts can't be shipped.
- **In transit in the reports.** Stock valuation has an **In transit** line for each receiving store (valued at the current average
  cost, so shipping and receiving leave the total unchanged). The purchase proposal counts it as on order, and *Short for work* shows
  "n on its way". A part's page shows what is on the way to a store.

### For technicians
- **Request parts** on a job: part, store, quantity and an optional **Needed by**. It works offline, sent twice counts once, and a
  request **adds** to the job's planned parts. The job shows **Requested**, **Ready** and **Used**, and the requester can cancel until
  something is issued. The request shows on the pick list with the technician's name.
- **Parts ready.** A notification, "Parts for WO-123 are ready at MGM-SP, bin STG", opens the job, which shows a **Parts ready** badge.
- **Cycle-count list.** A cycle count's page shows the parts to count in bin order with **To count: 3 of 33 done**.
- **Without permission to issue stock**, *Used* now also records a request for the amount the plan went up by.
- **Receiving shipments is not on the phone in this release.**

### Serial units
- **Condition** (off by default): **New**, **Refurbished** or **Used**, worth 100, 80 and 50 % of the part's value. With it on, a unit
  from a purchase order is New, one back from repair is Refurbished, one removed into a store is Used, and a found unit gets the
  condition chosen when registering. Every unit move posts at the unit's condition value, so a Refurbished unit fitted to a job
  charges the job 80 %. A condition can be set by hand (*Manage inventory*): it is recorded and posts no stock. Every screen that values
  serial stock adds up its units at their rates. It shows on the Units tab, the Serial units list (with a filter), the unit's page and
  the phone's *Fit a unit* picker.

### Fixes
- **A request or "Used" for a part the job already plans from another store** no longer tries to add a second line, which the unique
  index refused: the existing line is raised.
- **Count dates and request dates use the organization's local day**, not UTC: a count posted just after local midnight was dated the
  day before.

## [0.32.0] - 2026-12-03

Nameplates and specifications. An asset's ratings (power, voltage, speed, flow and so on) become proper **specification fields** with
units, and a technician can photograph the plate and let CMX propose the values. They check them and tap Save; nothing is saved
without that tap. Engineers can then find every motor from 15 to 22 kW at 380 V, and compare up to six assets side by side.
**What a client sets up, all optional:** an administrator attaches one of eight starter templates (electric motor, centrifugal pump,
air compressor, fan or blower, gearbox, generator, transformer, conveyor) to the asset categories it fits, in Settings › Custom
fields, and sets the **Mains frequency** (50 Hz unless changed). **Reading a nameplate is off by default.** It works only for an
organization that has switched the AI assistant on and has **Nameplate readings a month** above 0 (empty uses the server's
ceiling of 2,000). Templates, the filter, compare and the specification sheet don't use AI. The new custom-field columns (specification
mark, unit, range, Arabic label and starter key), the asset's "Also on the plate" text, the nameplate-photo mark on attachments,
the new `NameplateReading` table and the new **Record nameplates** permission (added to the existing Technician and Maintenance
Manager roles) come in four migrations (`SpecificationFields0320`, `NameplatePermission0320`, `NameplateReadings0320` and
`NameplateReadingQueueIndex0320`, an index for the reading queue), all applied when the new version starts. The deploy needs the stack's new `AiNameplateCeiling`
parameter (default 2000). **Phones get Read nameplate with the deploy and need nothing installed**; a phone shows the button once
it has refreshed its copy of the jobs. Full guides: [docs/NAMEPLATES_AND_SPECIFICATIONS.md](docs/NAMEPLATES_AND_SPECIFICATIONS.md),
[docs/TECHNICIAN_APP.md](docs/TECHNICIAN_APP.md#read-nameplate-0320), [docs/AI_ASSISTANT.md](docs/AI_ASSISTANT.md#nameplate-readings-0320)
and [docs/LISTS_GROUPS_AND_NUMBERING.md](docs/LISTS_GROUPS_AND_NUMBERING.md#brands-added-from-nameplate-readings-0320).

### For administrators
- **Specification fields.** Tick **Specification** on any custom field and give it a **Unit**, a usual **Min** and **Max** and an
  **Arabic label**. A value outside the range is allowed but marked "outside the usual 0.37–315 kW". Numbers can hold a pair
  ("400/690 V") or a range ("380–415 V"). Through the API, an edit to a custom field that leaves these out keeps them.
- **Specification templates.** Settings › Custom fields › **Add specification template**: pick a starter, the categories and the
  ratings to include. Attaching **copies**: editing the fields never changes the starter. The same rating across starters is one
  field, so "Power" is shared by motors and pumps. Starters carry English and Arabic labels.
- **Mains frequency.** Settings › Organization: 50 or 60 Hz. On a plate with a 50 Hz and a 60 Hz column, ratings come from that
  column and the other goes to "Also on the plate".
- **Record nameplates.** A new permission that lets a person read plates and save the results, and nothing else on the asset.
  Technicians who have it stay on technician seats.
- **The readings allowance.** Settings › Organization › AI assistant › **Nameplate readings a month**: a pool apart from the shared
  300 AI actions. Server ceiling `Ai__NameplateCeiling`. Settings › AI usage shows readings on their own line.
- **Brands and models.** A brand or model read from a plate is matched to the lists ignoring case, punctuation and endings like
  "GmbH". With no match, saving adds it and links the asset. A brand you switched off is linked, not duplicated.

### For technicians
- **Read nameplate** on a job's asset and on the place page a scan opens (and on the web asset page): 1 to 3 photos, shrunk before
  sending (on the phone and on the web), one reading. Offline, the photos wait on the phone and are read when it reconnects; the result is then checked and saved
  offline too.
- **The review screen** shows the photos beside one row each for brand, model, serial number, each rating and **Also on the
  plate**, each with a tick. An unclear value is marked **Check** and a value that differs from the asset's is shown "was 15 →
  plate 18.5". Neither is ticked. A number printed without its unit is never ticked. Editing a value ticks it.
- **Converted units.** "20 hp" is shown as "20 hp → 14.9 kW", rounded to three significant figures. Pairs and ranges convert each
  value. A unit CMX doesn't know is left in "Also on the plate".
- **Changed since the reading.** If someone changed a value on the asset while the reading waited (up to 30 days), saving that
  value is refused with "Changed since the reading: now …", and nothing is saved. Untick it and save the rest.
- **Failed readings** show why, with **Try again**, **Discard** and **Take new photos**. A refused save shows on the Sync page as
  **Not accepted**, never as done.

### For office and asset users
- **Specifications on the asset page**, with the nameplate photo and **Also on the plate** (editable on the asset form).
- **Filter the asset list by rating.** Choose a category, then **Ratings**: from and to for numbers, choices for lists, "contains"
  for text. A pair or range is found when any value falls in the range or the range overlaps it. Specification columns show in
  the list (with the unit in the header) and in its export. Sorting by a rating puts empty and non-numeric values last.
- **Compare.** Select 2 to 6 assets of one category and press **Compare**: brand, model, serial number, every rating, the plate
  text and the photo, with differences marked and a **Show differences only** switch.
- **A reading is the asset's.** One started on the phone can be finished on the web, and the reverse. The asset page says "A
  nameplate reading is waiting to be checked", or "couldn't be read" when it failed.

### Imports
- **Specification sheet.** Settings › Import › **Specification sheet**: download one category's assets and their ratings as an
  Excel sheet, fill it in and upload it. Rows match by asset number and never create assets. Units in cells are converted, pairs
  and ranges are accepted, an empty cell leaves the value and "-" clears it. Out-of-range values are saved and listed in the
  import's notes. Values for fields that don't apply to the asset's category are refused.

### AI and the allowance
- **Photos go to Anthropic only when a person presses Read**, within the organization's AI switch and readings allowance. The trust
  page and [docs/AI_ASSISTANT.md](docs/AI_ASSISTANT.md#what-is-sent) say so. No other AI feature sends photos.
- **A reading that gets no answer** is tried again after 30 seconds, 2 minutes and 8 minutes, then fails. A reading that never
  reached Claude isn't counted. Readings not saved or discarded in 30 days are discarded, with their photos.
- **Photos Claude's API refuses** (too large, say) fail the reading at once, with no retries: "These photos couldn't be sent to
  the AI assistant. Take new photos and read the nameplate again." It isn't counted. The other AI features still answer such a
  refusal with "The AI assistant didn't answer", as before.
- **Plate text stays out of logs.** The activity log records the values that landed on the asset, not what Claude read.

## [0.31.0] - 2026-12-03

Clean failure codes, so the reliability reports can be trusted. Completing work now suggests symptom, cause and remedy codes from the
asset's own history, an organization can require the codes it needs, and a code check flags the doubtful completions on a short
supervisor list ("codes to check"). **What a client sets up, all optional:** tick **Catch-all** on codes like "Other" or "Unknown" in
the three code lists; choose **Required codes** if the organization wants more than a cause on breakdowns; and, once the first two are
done, an administrator can run the **past check** over the last 12 months. **The code check is on by default and looks only at work
completed from now on.** Nothing runs over past work until an administrator starts it, and nothing is ever blocked by the check:
only the organization's own required codes can stop a completion. Two new tables (`WorkOrderCodeCheck` and `CodeCheckRun`), the
setting changes (a **Required codes** group that replaces the single "cause on breakdowns" switch, and the code check switch) and an
`IsCatchAll` column on symptoms, causes and remedies are one migration, applied when the new version starts. **Phones get the
technician-view change with the deploy and need nothing installed**; a phone shows the new chips once it has refreshed its copy of
the jobs. Full guides: [docs/FAILURE_ANALYSIS.md](docs/FAILURE_ANALYSIS.md) and
[docs/TECHNICIAN_APP.md](docs/TECHNICIAN_APP.md#symptom-cause-and-remedy-on-the-completion-sheet-0310).

### For technicians and anyone completing work
- **Suggestions under each code field.** Up to three suggested codes for **Symptom**, **Cause** and **Remedy**, taken from past work
  on the asset, then its model, its category and the whole organization. Each has a confidence: a filled chip is high, an outlined
  chip medium, plain grey text low. The reason ("4 of the last 6 jobs on this asset") shows on hover on the web and on a press on
  the phone. Causes follow the symptom picked and remedies the cause picked. Inactive codes are never suggested. A suggestion only
  fills a field when it is tapped; nothing is filled in for you.
- **Last time on this asset.** The asset's last three finished jobs and their codes, above the codes. On the web each line opens
  the work order; on the phone it is a folded line, "Last time: 3 jobs".
- **Required codes.** Settings › Organization has a **Required codes** group: **Symptom**, **Cause** and **Remedy**, **For these
  kinds of work**, and **Also when the asset was down**. An organization that never saved it keeps its old "cause on breakdown
  work" rule. The web, the phone and the server give the same messages for a missing code.
- **Phone fixes.** The cause list and chips follow the symptom picked on the completion sheet, not the job's original symptom;
  clearing a symptom the job had now clears it; the suggestions and the last jobs come in the phone's offline copy, so they work
  without signal.

### For supervisors
- **The code check.** At completion, Breakdown and Corrective work, and any work where the asset was down, is checked once. A job is
  flagged for one or more of four reasons: **A breakdown without a cause, or a symptom without a remedy** (preventive work isn't counted for this one), **This combination has
  never been recorded on this kind of asset**, **A strong suggestion was passed over** (the top suggestion was high and the code
  chosen was none of those shown), and **A catch-all code was used**.
- **Codes to check.** The work order list has a **Code check** filter (**Flagged**, **Reviewed**, **Flagged or reviewed**) and a
  **Code check** column with the status and the reasons. The list is saved as a view and pinned to the home page like any other.
  Links to it are on the work order, Failure analysis and the Failure tree.
- **Confirm or correct without reopening.** A flagged completed or closed work order shows a **Codes to check** panel with the
  reasons, the suggestions and the asset's last jobs, and the buttons **Codes are right** and **Correct the codes**. **Correct
  codes** is also in the menu of any completed or closed work order. A correction changes only the three codes (status, dates,
  costs and notes stay). Corrections and confirmations ("Codes are right", one job or many) are both recorded in the activity log. On the list filtered to **Flagged**, **Codes are right** confirms
  the selected jobs together. Reviewing needs *Close work orders*.

### For administrators
- **Catch-all tick.** **Catch-all** on symptoms, causes and remedies marks a code like "Other". Work completed with one is flagged.
- **The code check switch.** Settings › Organization › **Code check** › **Flag doubtful codes for supervisors**, on for every
  organization. Off: no new flags, the list filter and report figures show nothing, and the past check can't be started.
  Suggestions and required codes don't depend on it.
- **The past 12 months.** **Check the last 12 months** counts how many jobs would be flagged, per reason, and writes nothing.
  **Flag these jobs** appears after a finished count and flags them. One run at a time; both buttons are off while one runs.
  A re-run only adds jobs and refreshes flags nobody has looked at; jobs a supervisor confirmed or corrected, and jobs flagged at
  completion, are left alone. Needs *Manage settings*.

### Reports
- **Failure analysis** and the **Failure tree** show **Flagged, still to check** and **Checked by a supervisor**, each a link to
  the list of exactly those jobs, and Failure analysis has a **Flagged** column per bar. Flagged work is still counted under its
  recorded code. A help line explains why the column can differ from the figure (the column counts a bar's breakdowns, the figure
  all checked work completed in the period).

### AI
- **Fill with AI** and **Fill from notes** now read the asset's code history (the codes most used on it and on like assets, and its
  last three jobs) and return a confidence for each code, shown as a violet mark in the same three looks as the chips. It is still
  one press, counted as before. The suggestions and the code check are worked out by CMX, not Claude, so nothing automatic spends
  the AI allowance.

### Good to know
- History for suggestions and flags is finished work of the last three years, at most the newest 200 jobs per level. A flag counts
  the work order's own site's history, whoever completed it, so a job is flagged the same on the web and on the phone.
- Flags need history: with fewer than 10 jobs holding both codes of a pair, an unusual pair is never flagged.
- Guides updated: [docs/FAILURE_ANALYSIS.md](docs/FAILURE_ANALYSIS.md), [docs/TECHNICIAN_APP.md](docs/TECHNICIAN_APP.md) and
  [docs/AI_ASSISTANT.md](docs/AI_ASSISTANT.md).

## [0.30.2] - 2026-12-02

CWorks support access, polish. Closes the follow-ups left by 0.30.1 so that no old tab saves under the wrong person, no visit stays
open after it can no longer be used, and the small wrong messages are gone. **Nothing for a client to set up.** One small database
change (a nullable column on visits, one migration), applied when the new version starts. **Phones get the technician-view change
with the deploy and need nothing installed**: the Android app shows the cloud's technician view.

### For everyone
- **An old tab is checked person by person.** Since 0.30.1 a tab left over from another sign-in was refused after Open client. Now
  every client tab, in the office web and in the technician view, also says which person it loaded, and the server refuses it when the
  browser now holds someone else's sign-in (ordinary sign-in to ordinary sign-in too). The tab shows "This tab belongs to another
  sign-in. It will reload." and reloads onto whoever is signed in now. The same person signing in again in another tab changes
  nothing. Tabs still running the 0.30.1 page keep their 0.30.1 protection until they reload.
- **A technician's queued change is only ever sent as the person who made it.** On a phone shared by two people, a change queued
  by the first stays on the Sync page for them, untouched, if the second has signed in since; it is never sent as the second person
  and never lost. The check now happens before the server reads the change.
- **System e-mails no longer say "Change your e-mail settings in CMX."** These are the e-mails that settings can't turn off:
  sign-up confirmation, invitation, password reset, two-step and sign-in notices, access review due, monthly copy ready,
  subscription reminders and the CWorks support visit e-mail. E-mails people can turn off keep the line.

### For CWorks
- **A failed Open client no longer leaves a visit open.** If the sign-in into the client's app does not finish (or the console tab
  is closed meanwhile), the visit ends at once. The Visits list shows it as **Open didn't finish**, and the client's log shows a
  started and an ended line, as for any visit.
- **A visit ends when it can no longer be used.** Suspending a client ends its open visits at once (**Client suspended or deleted**),
  and so does a request on a visit whose sign-in was signed out. Before, these waited for the hourly closing. If ending a visit fails
  after an operator was deactivated or reset, the change still stands and the console no longer shows an error. If it fails after a
  suspension, the suspension still stands and the hourly closing ends the visit.
- **A live visit is no longer ended near the 30-minute mark** because the client's session looked unused for a minute while you
  were using the console.
- **The language stays with the visit.** Every visit opens in the client's default language, a language you pick inside it lasts until
  the visit ends, and it is never saved on the client's shared CWorks support account or passed to the next operator.
- **The console is always English and left to right**, whatever language the browser last used in a client's app. The client app keeps
  its remembered language.
- **No test e-mail in a visit.** **Settings › Notifications** does not offer "Send me a test e-mail" while you are in as CWorks
  support, and the server refuses it ("CWorks support has no e-mail address to send a test to. Ask one of the organization's
  administrators to send it.").

### Good to know
- Look-only during an import (Starting, Running, Stopping) and the strip's **Leave** are now covered by tests; their behaviour is
  unchanged from 0.30.1.
- A request that sends no check headers (API keys and other callers) is not checked, as before.
- **Log out** from an old tab reloads the tab onto whoever is signed in now, instead of signing out (as in 0.30.1).
- Guides updated: [docs/CLIENT_CONSOLE.md](docs/CLIENT_CONSOLE.md#opening-a-client),
  [docs/SECURITY_AND_ACTIVITY.md](docs/SECURITY_AND_ACTIVITY.md#cworks-support-visits) and
  [docs/TECHNICIAN_APP.md](docs/TECHNICIAN_APP.md#sharing-a-phone-and-old-tabs).

## [0.30.1] - 2026-12-02

CWorks support access. CWorks staff can now open a client's organization from the console to help, and the client is told every
time. **Nothing changes for a client until CWorks opens it**, and nothing is set up on the client's side. One database change
(a column on users, a column on sessions and a table of visits, one migration), applied when the new version starts. Full guides:
[docs/CLIENT_CONSOLE.md](docs/CLIENT_CONSOLE.md#opening-a-client) and
[docs/SECURITY_AND_ACTIVITY.md](docs/SECURITY_AND_ACTIVITY.md#cworks-support-visits).

### For CWorks
- **Open client** on each client's page, for **Owners and Support**. The browser goes into the client's app as a hidden account,
  **CWorks support**, with full administrator access on every site. An optional **reason** (up to 200 characters) is shown to the
  client. A strip at the top shows who and where, with **Leave**.
- **Every change shows as "CWorks (your name)"** in the client's activity log and on each record's History.
- **The client page lists the last 20 visits** (who, start, end, how it ended, reason); the operator log records **ClientOpened** and
  **ClientVisitEnded**.
- **Stages.** Active, Ending soon and being set up: full access, except while a 4CSQL import is running into the client (look only).
  Read-only: look only. Suspended, due for deletion or being deleted: cannot open.
- **A visit ends** when you leave, sign out of the console, the console session runs out (8 hours, or 30 minutes without use;
  working in the client counts as use), you are deactivated or reset, you open another client, a request comes from outside CWorks'
  allowed networks, or the client is suspended or deleted. Both logs record how.
- **Opening replaces the browser's own client sign-in**, and CWorks' allowed networks apply to the whole visit. The client's own
  two-step, network, session and password rules do not stop a visit. Saving a client's allowed networks inside a visit needs a tick.
- **Not for the Android app.**

### For client administrators
- A **banner** tells everyone signed in that CWorks support is working in the organization, naming who.
- The activity log has **CWorks support visit started** and **CWorks support visit ended**, and the person filter has **CWorks support**.
- The administrators get **an e-mail, at most once a day**; none while the organization is being set up and none for internal organizations.
- **Settings › Security** says CWorks support can open the organization, with a **See visits** link. The quarterly access review has a
  **CWorks support visits** section.
- The trust page (still hidden until the owner publishes it) has a paragraph on this.

### Good to know
- A client **cannot refuse or end a visit**. They see it and can raise it with CWorks.
- With full administrator access, a CWorks person can set a client person's password and sign in as them; it is logged as "CWorks (name)".
- **Support can do more inside a client than in the console**, for example reset an administrator's two-step or download the
  organization's export. Give Support to people you would trust as a client's administrator.

## [0.30.0] - 2026-12-02

Client security controls. Each organization can now ask for two-step sign-in, limit where office users sign in from, be told about
sign-ins from new devices and countries, shorten sign-ins, review who has access every quarter, have a copy of its data made
every month, and show its clients a public trust page. **Nothing changes for an organization until its administrator sets it
up**: no two-step, no network limit, no alerts, today's session lengths, no reminders. One database change (migration
`ClientSecurity030`), applied when the new version starts. Full guide: [docs/CLIENT_SECURITY.md](docs/CLIENT_SECURITY.md).

### For client administrators
- **Two-step sign-in** (Settings › Security › Rules). Tick who must use it: **Administrators** (anyone who can manage users or
  settings), **Approvers**, **Buyers**, or **Everyone**. Saving shows "12 people will be asked to set up two-step at their next
  sign-in; 3 already use it." People already signed in are not signed out; the security page lists them. Methods: an **authenticator
  app** (6-digit code), **10 one-time recovery codes** (shown once), and **passkeys on the web** (a fingerprint, face or screen lock
  counts as both steps; not in the Android app). A person required to use it sets it up at their next sign-in and cannot skip it.
  Eight wrong codes lock the person for 10 minutes. Anyone may turn it on for themselves. Administrators see a note once a week
  while no group is required.
- **Allowed networks.** A list of public address ranges. **Office users** (anyone whose roles go beyond technician and viewer) can
  sign in and use CMX only from them, on the web and in the Android app; technicians and requesters can sign in from anywhere. Saving
  a list that does not include your own address is refused; private ranges are refused; an address CMX cannot tell counts as not on
  the list. An optional tick also covers API keys. Empty means anywhere.
- **Sign-in alerts.** An e-mail to a person when their account is used from a device they haven't used, or from a country none of
  their last 90 days' sign-ins came from. A person's first device is never reported.
- **Sign-in length** (web only; the Android app keeps its 30 days). Sign out after 15 minutes to 12 hours without use (12 hours today),
  and a longest sign-in of 8 hours to 30 days (none today). Timers the page runs by itself don't count as use. A change reaches people
  already signed in within a minute.
- **Sign out everywhere**, in the person's own Devices dialog, and for an administrator on a person's row in Settings › Users, with
  the options to also reset their two-step and make them choose a new password.
- **The security page** (Settings › Security, Overview): two-step coverage, administrators, API keys (flagged after 90 days), quiet
  accounts (90 days without sign-in, invitations unused for 30) with **Deactivate**, people signed in without the two-step your rule
  asks for, and when the next access review is due. Only administrators who see every site can open it.
- **Quarterly access reviews.** List every person and service account, mark each **Keep**, **Changed** or **Deactivate**, **Sign off**.
  The signed review is a snapshot with a SHA-256 fingerprint and a verification code; download it as JSON or print it. Due 3 months
  after the last sign-off; **reminders start only after the first review is signed off**.
- **A copy of your data every month** (Settings › Your data, off by default). Made on the 1st (organization time zone; **the first
  one on the next 1st**, not the day you switch it on), kept 7 days, administrators e-mailed when ready. A read-only organization may
  switch it on.
- **Last changed by** now shows on each settings page (organization, lists, the site's own settings and the other security pages),
  and a site's settings are logged one setting at a time instead of one block.
- **Public trust page** at `/trust` (English and Arabic), and `/trust/verify` where anyone can check a review or a deletion
  certificate by its code (30 tries per address in 15 minutes). The page is hidden until CWorks publishes it (below).

### For people who sign in
- Two-step set-up and the person's own recovery codes, authenticator and passkeys are under the menu with your name › **Two-step
  sign-in**. The phone app shows the same pages and asks for a code or recovery code.
- Clear messages instead of dead ends: "Sign-in to this organization isn't allowed from your network", "You were signed out after 30
  minutes without use", and a new-password step after the second step when an expired password must be renewed.

### For CWorks
- **Recovery from the console** (Owners): **Reset two-step** for a client administrator (everyone in the Administrators group; ends
  their sign-ins, password unchanged, e-mailed as "CWorks support") and **Clear allowed networks** for a client that locked itself
  out. Both are in the operator log and the client's activity log.
- **Deletion certificate** for every finished deletion, with a verification code: print it, or an Owner e-mails it to an address
  typed at that moment (not kept). **Provisional** until the Ireland purge is marked **and** no file was left behind; "N files could
  not be erased" has no retry yet. Dates in the client's time zone.
- **Master key.** Recovery codes (clients' and operators') are now keyed hashes, and the data-protection key ring is encrypted, with
  keys derived from one master key in Secrets Manager (replicated to Ireland). A rebuild in Ireland must promote the replica and pass
  it as `CMMS_MASTER_KEY_SECRET_ARN` ([docs/SECURITY_AND_BACKUPS.md](docs/SECURITY_AND_BACKUPS.md#14-the-master-key-and-the-key-ring-0300)).
  The key ring finishes moving about a month after the release. Operators whose recovery codes are in the old format see a banner
  and **Make new recovery codes**.
- **Link e-mails** (invitations, password resets, sign-up confirmations, operator setup) no longer keep their one-time link in
  the stored e-mail; it is encrypted and erased after sending. Strangers can trigger at most **50** link e-mails per organization per
  day (`Mail:LinkEmailsPerOrgPerDay`) and one Forgot-password link per person per 5 minutes. Invitations from administrators and
  the console are not capped.
- **Three new alarms**: SES bounce rate 5 %, SES complaint rate 0.1 %, and `cmms-app-link-email-cap-reached`
  ([docs/SECURITY_AND_BACKUPS.md](docs/SECURITY_AND_BACKUPS.md#alarms)).
- **Export copies in Ireland now expire** within 35 days (about five weeks), where before they stayed until the client was deleted
  and purged (closes 0.29.4's follow-up). The zips are tagged when uploaded. **This needs `setup.sh` once** (below).
- The console's idea of a client's "administrators" is now the same as the Administrators group (users or settings managers).

### Left-overs closed
- **0.29.0 set-asides:** keyed recovery-code hashes, the encrypted key ring, no raw tokens in stored e-mails, the per-organization
  e-mail cap, the reset-link cooldown and the SES alarms (all above).
- **0.9.1:** the devices dialog now shows the server's refusal instead of "No devices"; a limited administrator can edit a person whose
  deleted places were all inside their access; outside places are labelled hidden, not "(deleted place)" (proved by a test); the import
  loads asset numbers only to number new ones and reveals none (recorded as by design); a team covering every site stays so after a
  limited person edits it (proved by a test).
- **0.25.0:** *Renew password* is refused when the password has not expired (a person with two-step still goes through the second
  step, signed in by the code, and the typed password is dropped); deleted employees can be anonymised; site settings are logged per
  setting and "Last changed by" is on each settings page; two comments in the audit code are back in order.
- **Live fix (since 0.29.4):** the time zone used for the data export's "one copy every 24 hours" message was that of the first
  organization in the database, not the asking one's, so every client saw that organization's time. Each organization now gets its own
  (the same helper keeps the monthly copy's 1st and the review's due date in the right zone).

### The owner's one-time steps
1. **Deploy at a quiet hour.** Do not set `CMMS_MASTER_KEY_SECRET_ARN` except in a rebuild (see [docs/DEPLOY_AWS.md](docs/DEPLOY_AWS.md#settings)): the stack makes the master key itself. Azure deployments don't get one automatically ([docs/DEPLOY_AZURE.md](docs/DEPLOY_AZURE.md#the-master-key-0300)).
2. **After 0.30.0 is live, run `deploy/aws/setup.sh` once** in CloudShell, in the app's region, after reading its change set. It adds the
   Ireland rule that expires export copies. `deploy/aws/bootstrap.yml` is unchanged: no bootstrap step is needed.
3. **Approve the trust page text** (English and Arabic, ideally with a native reader of Arabic) and check the backups wording matches the
   live `CMMS_IRELAND_DB_COPY` (the text assumes `replication`). Then set **`CMMS_SECURITY_CONTACT`** (an address or a link), and **only
   after that** set **`CMMS_TRUST_PAGE_PUBLISHED`** to `true` and run the workflow again. Until then `/trust` says "coming soon", nothing links
   to it, and `security.txt` is not there ([docs/DEPLOY_AWS.md](docs/DEPLOY_AWS.md#client-security-0300)).
4. Operators: press **Make new recovery codes** when the console asks.

### Good to know
- **Phones:** two-step and the other screens arrive through the web pages the Android app shows, so the app itself has nothing new.
  Phones signed in before the release stay exempt from the new session limits, as the Android app always is.
- **Network rules cover office users on every device**, because the Android app can only be recognised by what it says about itself.
- A local development database that applied an earlier, unreleased `ClientSecurity030` migration needs that row removed from
  `__EFMigrationsHistory` and its tables dropped before the new migration will run (development machines only).
- A person with two-step set up on a phone that is lost, and no recovery codes, needs an administrator (or, for an administrator, a
  CWorks Owner) to reset it. That is by design; see the recovery table in [docs/CLIENT_SECURITY.md](docs/CLIENT_SECURITY.md#if-someone-is-locked-out).

## [0.29.7] - 2026-12-01

Client data import. CWorks staff now move a client's data in from 4CSQL, and run the Excel workbook import for it, from the client
console: upload the customer's backup, check it, import it, and press **Go live** when the customer is happy. Nobody needs a
terminal or AWS access. A MEG-size client (290,000 work orders) works from the start. One database change, applied when the new
version starts (below). No new repository variables, and no `setup.sh` re-run. Full guides:
[docs/LEGACY_MIGRATION.md](docs/LEGACY_MIGRATION.md) and [docs/CLIENT_CONSOLE.md](docs/CLIENT_CONSOLE.md#data-import).

### For CWorks
- **Data import** on each client's page. An Owner uploads a `.bak` of up to 15 GB (the browser sends it straight to S3 in parts; it
  is kept 7 days and never copied to Ireland), runs a **check** (writes nothing to the client; a report of counts, warnings and the
  room it takes) and then an **import**. A stage and progress show while it runs, with **Stop**. The Owner who started it gets an
  e-mail when it ends, even when the client is deleted moments later (a failure's reason is on the client's page, not in the
  e-mail). Support sees the section and the reports and can change nothing. The client list shows **Being set up**.
- **Rehearse, then switch.** Import an early backup into a trial for the client to look through, delete the trial, then on
  switch-over day import a fresh backup into the real organization.
- **The setup stage and Go live.** From its first 4CSQL import until an Owner presses **Go live**, the client's people can look,
  print and export but change nothing (banner in English and Arabic; phone changes wait and are sent after Go live). PM work
  orders, reminders and renewals wait too, and the client's own Settings › Import is refused. Go live ends the stage and closes
  4CSQL imports; each PM schedule that fell due gets one work order, not one per missed occurrence.
- **Large imports run at night.** An import whose check measured more than 200 MB waits for 22:00–06:00 Cairo time and starts by
  itself; smaller ones start at once. One check or import runs at a time across all clients; a run is stopped after 8 hours.
- **A stopped or failed import is finished by running it again**, and ends as if it had run once. "Delete and start again" is
  gone. Records deleted in 4CSQL between two backups stay. **Do not re-import into an organization imported by the old
  command-line tool**: its status history and tasks would be added again (the console refuses it; the command line does not).
- **A `.bak` holding several backups** restores the newest full one, and the report says so; it also says when differential or log
  backups after it in the file were not applied, and asks for a full backup taken after the last change.
- **Excel workbooks from the console:** download the template, check a workbook, import a workbook, with the problems workbook.
- **Deleting a client no longer runs in one request.** It answers at once and finishes in the background in small steps
  (**Deleting… 300 of 1,200 records** in the Deletions list), then writes the usual deletion record. A restart resumes it. A client
  being deleted is treated as gone from the first moment, and the delete is refused while a 4CSQL check or import is waiting or
  running ("Stop this client's check or import first."). Measured on the Mac: a MEG-size trial, **2,272,568 rows, deleted in 2 min
  35 s** (KandilGlass's 145,674 rows in 12 s) while another client saved a work order every 2 seconds. None of those saves failed
  and half took under 14 ms, but 3 of 77 took over a second, the slowest **4.0 s**, while the trial's own work orders were being
  removed (the two clients' rows share pages in two work-order indexes). Delete a large trial when few people are working.
- **Measured on the Mac with the three real backups:** check and import of EGA 77 s and 67 s, KandilGlass 64 s and 65 s, MEG 11 min
  51 s and 11 min 46 s. The check measured MEG at **978 MB**, so plan with about **1 GB per MEG-size client**, not the 0.5 GB the
  design hoped for. Another client saving a work order every 2 seconds waited at most 0.79 s during the MEG import (29 ms
  with nothing running). Attachments are not in a 4CSQL backup (60,740 of MEG's 60,741 links are `C:\` paths), so they do not come
  across.
- The command-line importer still works, with `--dry-run` (command line only). It does not use the setup stage, the night window
  or the room check.

### For client administrators
- While CWorks is moving your data you see "CWorks is moving your data from 4CSQL. You can look around; changes open when CWorks
  finishes." You can sign in, look, print and export. Changes open at Go live.
- **Settings › Import** lists CWorks' runs too: each 4CSQL import as "Moved from 4CSQL" with what was moved and its warnings.
  4CSQL checks don't appear (they wrote nothing).
- The activity log shows one line for each 4CSQL import and one for Go live, not one per record. Imported records show "Imported
  from 4CSQL" in their history.

### For technicians
- During setup the phone shows the same banner, and changes made meanwhile stay queued, marked waiting, and are sent after Go live.

### For whoever runs CMX on AWS
- **A new imports bucket** (`cmms-imports-<account>-<region>`): private, no copy to Ireland, objects deleted after 7 days, unfinished
  uploads after 1 day, CORS `PUT` from the app's address with `ETag` exposed. The app's security policy lets the browser connect to it.
- **A new import machine**, a Fargate task per job: 2 vCPU, 8 GB, 60 GB of disk; SQL Server 2022 Express pinned at CU28 from
  Microsoft's registry, and the importer running as root inside its own task from the app's own image. It has no inbound connections;
  its roles may read the imports bucket only. About $0.13 an hour of a run; a MEG move is minutes of compute. The permissions
  boundary already allows it, so there is no manual AWS step.
- **New settings** (defaults in brackets): `Import:Runner`, `Import:Bucket`, `Import:Cluster`, `Import:TaskDefinition`,
  `Import:Subnets`, `Import:SecurityGroup`, `Import:MachineSql`, `Import:MachineSqlPassword`, `Import:WorkDir`, `Import:SqlWorkDir`
  (set by the template), `Import:DatabaseLimitMb` (9216), `Import:NightStart` (22:00), `Import:NightEnd` (06:00),
  `Import:NightTimeZone` (Africa/Cairo), `Import:LargeImportMb` (200), `Import:MaxRunHours` (8), `Deletion:AutoRun` (true),
  `Deletion:PollMilliseconds` (60000) and `Database:MigrationTimeoutMinutes` (30).
- **The one migration, `ClientDataImport`:** adds the setup stage and go-live dates to organizations, the backup and job tables, the
  deletion progress columns, and rebuilds eight history tables (work orders, activity log, status changes, work order tasks,
  labour, work order assets, work requests, stock transactions) with **page compression**. SQL Server Express rebuilds offline and
  all eight run in one transaction at the new version's start, so each table stays locked until the whole migration commits: **the
  app pauses for the migration's length**, for reading too, including the old version still answering during the rolling deploy
  (seconds on today's data). On AWS the limit that matters is the service's **300-second** health-check grace period, not the
  30-minute command timeout (`Database:MigrationTimeoutMinutes`): **before deploying, size the eight tables**
  ([DEPLOY_AWS.md](docs/DEPLOY_AWS.md#before-deploying-0297-size-the-eight-tables)) and, above about 1 GB, deploy in a quiet hour
  after a word with a developer. A later migration that rebuilds one of these tables must keep the compression (a test checks).
- **Room in the database:** an import is refused when the data would pass `Import:DatabaseLimitMb` (9 GB), next to the 10 GB Express
  cap and the 7 GB alarm. Plan the move to a paid SQL Server edition: about 8 MEG-size clients fit on top of today's data
  ([docs/SECURITY_AND_BACKUPS.md](docs/SECURITY_AND_BACKUPS.md#13-room-in-the-database-and-the-4csql-import-0297)).
- **After deploying, run the first-deploy checklist** in [docs/DEPLOY_AWS.md](docs/DEPLOY_AWS.md#first-deploy-of-0297-the-checklist):
  EGA by day and MEG at night on throwaway clients (delete them afterwards), read the first `import-sql` log stream against the
  0.29.0 log rule (SQL Server's startup lines may include the task's private IP), check the time from Starting to Running against
  the 15-minute limit, confirm the import reaches "Restoring the backup" (the `/backup` volume's ownership), check the 60 GB disk,
  and read the database size before and after.
- The app starts the import machine by its task definition's exact revision, so during a later deploy an app still on the old
  version never starts a newer machine against its older database. When the machine doesn't start, the job's error carries
  the reason ECS gave (or the setting that is missing).
- **Do not delete clients during a deploy.** An older server running mid-deploy would leave the deletion open and the new server
  would complete it too, writing `ClientDeleted` to the operator log twice.
- CI mounts a folder into its SQL Server container so the import machine's restore tests run there.

### Good to know
- After an import, the check line still shows what the check measured against a database that now holds that data, so checking and
  importing the same backup into a second client counts it twice. That is the safe side.
- The screens learn that an import has started within 30 seconds, so a first refused change can come that long after it starts.

## [0.29.6] - 2026-11-30

Three small fixes to the site, location and asset pickers from 0.29.5. No database change and no new settings.
The client data import moves to 0.29.7.

### For office users
- **A form's site can't be emptied.** On work orders, requests, PM schedules and the asset form you can change the site but no longer
  clear it (the filters still can).
- **Assets show their site.** When no site is chosen, each asset in the list shows "Site › Building › Room" so two assets with the same
  name at different sites can be told apart. With a site chosen the line is unchanged.
- **A filter opened from a link waits for the asset's place.** Until CMX knows where the asset is, changing the location keeps the
  asset instead of judging it, and once its place is known the usual rules apply.

## [0.29.5] - 2026-11-30

Site, location and asset now work as one linked group wherever they appear together. A site narrows the locations, a location
narrows the assets (including those in the places below it), and an asset fills in its location and site, in any order. The
server refuses an asset that isn't at the chosen location. No database change and no new settings. Full guide:
[docs/SITES_AND_ACCESS.md](docs/SITES_AND_ACCESS.md).

### For office users
- **One shared picker** on the work order form, the request form, PM schedules (all four targets), the asset form and the
  list filters. Pick a site and the locations narrow; pick a location and the assets narrow, including those in the places
  below it; pick an asset and its location and site fill in. Any order works, and people who see one site start with it filled.
- **Components** are listed under their parent, indented; a typed search shows the parent ("in …"). The asset list shows 30 at a
  time with **Show more**, in tree order once a site or location is chosen (otherwise by asset number), so a place with hundreds of assets can be browsed.
- **Nothing clears silently.** Changing the site clears a location or asset that isn't there; changing the location keeps the
  asset only if it is there or below it. A note says what was cleared.
- **Save check:** "The asset isn't at this location or below it." On create, and on an edit only when the site, location or
  asset changes. Older records keep saving, and approving an old request whose asset has moved still works. A parent asset must
  be at the same site: "The parent asset must be at the same site." Picking a parent fills an empty location.
- **Filters:** requests, PM schedules and the planning board can be filtered by location; requests and PM schedules by asset
  too. The asset filter on work orders and PM schedules now includes components at every level. Picking an asset in a filter
  keeps a location that holds it and never narrows to the asset's own place, so its history from before a move still lists.
  Asset lists can be narrowed by site and location, a report that uses only an asset no longer keeps a hidden site, and a
  serial unit's "fitted to" can be narrowed by site and location.
- **One place line**, asset first: "Asset · Building › Room". It is used on the work order list rows (the site shows there only
  when the order has no location) and on the phone's job and scanned-place pages (there the site, building and room show
  as "Site › Building › Room" under the asset, which is shown separately above). Other screens are unchanged.
- People limited to some sites or branches see only their own in these boxes; no new access rules.

### For technicians
- A job, and a place you scan or open, shows its **site** with the location path.
- A request raised offline goes through the same place check when it syncs.

### For CWorks
- **No database change and no new settings.** Background PM generation and the import don't run the new check.
- The client data import moves to 0.29.6.

## [0.29.4] - 2026-11-30

The client console. CMX can now be run as a subscription service: CWorks staff create each client's organization, set how many
people the client pays for, watch usage, and end access cleanly when a subscription ends. Clients get e-mailed invitations and
"Forgot password". **Public sign-up is closed.** One database change, safe on live data: every organization that exists now
becomes Paid, with no limits and no end date, so nothing changes for it until CWorks sets a plan. Full guide:
[docs/CLIENT_CONSOLE.md](docs/CLIENT_CONSOLE.md).

### For CWorks
- **Sign-up is closed by default** on AWS and Azure, in the templates and in both deploy workflows. The sign-in page no longer
  offers "Create an organization". If a deployment relied on the old default, set `CMMS_ALLOW_REGISTRATION` to `true` to keep it
  open. CWorks creates every organization, trials included.
- **The console** is at `/operator`, for CWorks staff only. Sign-in needs a password of 12 to 128 characters and a 6-digit code
  from an authenticator app, with 10 one-time recovery codes. Five wrong tries lock the account for 15 minutes. A session lasts 8
  hours and ends after 30 minutes idle.
- **First operator:** set the GitHub variable `CMMS_OPERATOR_BOOTSTRAP_EMAIL` and deploy. That address gets a setup link, valid
  24 hours. Two more optional variables: `CMMS_OPERATOR_NOTIFY_EMAIL` (a copy of each client's reminders: 30, 14 and 7 days) and
  `CMMS_OPERATOR_ALLOWED_NETWORKS` (public address ranges the console's API answers to; everyone else gets 404). The deploy
  summary says only whether each is set.
- **Roles:** Owners do everything. Support sees clients and usage, resends an administrator's invitation and signs an
  administrator out everywhere. An Owner can reset another operator's sign-in after a lost phone.
- **Clients:** create an organization with its plan (Trial, Paid or Internal), office-user and technician limits, start and end
  dates, notes, and the first administrator, who is invited by e-mail. See each client's usage (people by type, last 30 days,
  last sign-in, storage, work orders, AI use, 12-month history) and an operator log of every console action. Changes a client
  should know about also show in the client's own activity log as "CWorks".
- **The cycle runs itself:** reminders 30, 14 and 7 days before the end; read-only for 14 days; then suspended (every session on
  every device ends); 90 days later the client is listed as due for deletion. Owners can suspend and reactivate at any time. A
  manual suspension holds until someone presses Reactivate.
- **Export** a client's data: a zip with every record (soft-deleted ones too), the files and a read-me, but no secrets. Downloadable
  for 7 days.
- **Delete** a suspended client, typing its name, after an export from the last 30 days (or a reason for none). Records and files
  go at once. A deletion record keeps the name, dates and counts. Database copies expire after about 12 months, London file
  versions after 90 days. Ireland's copies are removed by the AWS administrator with `deploy/aws/dr-purge-org.sh`; a dry run is
  the default. See [docs/SECURITY_AND_BACKUPS.md](docs/SECURITY_AND_BACKUPS.md).
- **After deploying,** try deleting a throwaway client through CloudFront and the web firewall, since the delete request carries
  a body.
- Known hardening still to do, listed in the security guide: recovery-code hashes are unsalted, the data-protection keys sit
  unencrypted in the database, and invitation and reset e-mails keep their links in stored e-mail bodies.

### For client administrators
- **Invite people by e-mail.** Add a person with a name, e-mail and roles, without a password; they get a link (7 days) to choose
  one. Until then they show as "Invited". The old way, typing a first password, stays for people without e-mail.
- **Forgot password** on the sign-in page, in the web and phone apps. The link works for 1 hour and ends the person's other
  sessions. The answer is the same whether or not the address exists.
- **Limits by type:** office users (anything beyond the technician and viewer roles), technicians (the default Technician and
  Viewer roles' abilities) and requesters (free, unlimited). Adding a person over the limit is refused with "Your plan includes 5
  office users. Ask CWorks to add more." Nobody is ever removed because of a limit. **Settings → Users** shows "4 of 5 office
  users · 12 of 15 technicians · 31 requesters".
- **Reminder e-mails** before the subscription ends, in the organization's language.
- **Read-only from the end date:** a banner says "Your CMX subscription ended on 1 Mar. You can view and export your data until
  15 Mar. Contact CWorks to renew." Everyone can still sign in, look, print and export; changes are refused. Automatic jobs
  that change data (preventive-maintenance work orders, reminders, contract renewals, imports) pause.
- **Export your own data** from your settings while the subscription is active or read-only. One copy can be prepared every 24 hours.
- **After a pause,** preventive-maintenance schedules restart from today instead of creating a work order for every missed
  occurrence; the activity log says how many were skipped.
- Printing labels still works while read-only. Once suspended, every change is refused, even from a session or key that is still open.
- When a subscription is suspended, sign-in says "This organization's CMX subscription has ended. Contact CWorks."

### For technicians
- **"Forgot password"** on the phone's sign-in screen.
- **Read-only banner on the phone** with the same message. Changes made while the subscription is read-only stay queued on the
  phone, marked waiting rather than failed, and are sent after CWorks renews it. Nothing is lost.
- All new messages are in English and Arabic.

## [0.29.3] - 2026-11-29

The "Control Room" look, approved by the owner on 28 November. A new look for the whole web app and the technician phone app, in
light, dark ("night shift") and Arabic. Nothing new to learn and no database change: every page, filter, button, permission and
report works as before; only how they look and where a few of them sit has changed (described below).

### The new look everywhere
- Calm grey screens where colour means something: red for stopped or overdue, orange for a warning or high priority, yellow for
  due, teal for running or in progress, green for done, grey for waiting. Blue is only used for buttons, links and the selected
  row, never for a status.
- Every status is a small chip with an icon and a word (work orders, requests, assets, priorities, purchase orders, stock, units,
  contracts, active/inactive), so it reads in sunlight and for people who don't see colours well.
- New fonts, IBM Plex Sans, IBM Plex Sans Arabic and IBM Plex Mono, served by CMX itself. Codes (work order, request, asset, part
  and purchase order numbers, readings) are in the monospaced font.
- A dark graphite menu on the side, with headings for each group. It can be folded to icons only (the button at its foot); CMX
  remembers the choice on that computer. On a phone the menu opens in full as before.
- Night shift: the moon button in the top bar turns the whole app dark, phone app included, with colours tuned for the dark.
- Charts use calm colours that can be told apart in light and dark; the current month or year stands out in blue. A report's
  round chart shows its five largest parts and puts the rest together as "Other"; the table still lists every row.
- Arabic: labels and table headings are no longer spaced out or in capitals, so Arabic letters stay joined.

### Overview (dashboard)
- Four tiles: open work orders (with how many are late), due soon (with how many were not started in time), completed in the
  last 30 days, and requests waiting. Every number still opens the same filtered list as before.
- "Needs attention" replaces "Highest priority open work": the most urgent work first (the latest first), each with how many days
  late it is and an Open button. Work by site and the asset sections keep their numbers in the new look.

### Work orders list
- The status tabs with their counts come first, then the search, quick filters, More filters, Views, Columns, Export and a new
  row-height button (compact or comfortable, remembered on that computer).
- On a wide screen, clicking a row opens a side panel with the work order's asset, status, due date, people, cost centre and
  planned parts, its next step (assign, start, finish) and "Open full page". The number still opens the full page. On a smaller
  screen a click opens the full page as before.
- The asset now shows under the work order's title; the separate Asset column is hidden by default (it can be shown again under
  Columns), and exports still include the asset.

### Technician phone app
- The job screen follows the new design: the work order number and type at the top, due date and priority chips, the asset
  block, large numbered steps, bigger answer buttons and inputs, and a strip when there is no signal or changes wait on the phone.
- Start, hold, pause and finish sit in a bar at the bottom of the screen, above the menu, where the thumb is. They do exactly what
  the buttons did before (safety steps still come first).
- A night-shift button in the phone's top bar.

### Not included (follow-ups)
- Some things the design mock-ups show need data CMX does not have yet, so they are left out: PM compliance, mean time to repair
  and targets on the overview tiles, the "planned and completed by week" chart, "last failure N days ago" and part stock levels in
  the side panel, "Reading out of limits" in Needs attention, scanning the tag to confirm the asset on the job screen, and a timer
  for work in progress.

## [0.29.2] - 2026-11-27

An Arabic and two-language polish release, from the reviews of 0.6.0 and 0.17.0–0.28.0. Nothing new to learn, and no database
change. In Arabic, screens and exports now read correctly. In English they look as before, except for three things: a safety
note written only in Arabic now shows, the message shown when no free number is found for a new record is worded differently,
and the AI "fill in missing Arabic" window has new states (all three are described below).

### Arabic reading direction
- Pages, tables and print layouts line up from the reading side: number and action columns sit at the end of the line (on the
  right in English, on the left in Arabic), and spacing, borders and the location tree's indents follow the reading side.
- Charts (asset costs, measurements, the home dashboard, reports and AI usage) mirror in Arabic: time and category axes run
  right to left, and the value axis moves to the right.

### Server messages, dates and reports in Arabic
- Messages, labels and warnings that had no Arabic now have it (for example "Person", "Supplier's part number", "Pack" and the
  name clash message). The clash message shows the name as the reader sees it.
- When no free number is found for a new record (a work order, purchase order, asset and so on), the message names the kind of
  record in the reader's language, in English too ("Could not generate a unique work order number…"), instead of the internal
  sequence name.
- Dates inside sentences, the budget report's month rows and the "As of" lines of reports use Arabic month names in Arabic.
- Reports read in Arabic all through: column names (such as the backlog report's "0–7 days" age columns) and the words CMX
  writes in report cells (the stock re-order and open purchase order statuses, "Yes" for a critical part, "(contractor)" after a
  contractor's name). Names, codes and units stay as entered, and English reports are unchanged.
- Three automatic checks keep it that way: a new server message (a text handed to the translator) without Arabic, or with English
  left in its Arabic, fails the build; every report is read in Arabic on sample data, and English left in its names, column
  names or CMX's own words fails the build; and a web check stops new layout fixed to the left or right.

### Exports and history in the app's language
- Exports (lists and reports) are written in the language the screen is in, sheet names and choice words included. The choice
  words in an Arabic export (statuses, types, yes/no) are words the importer accepts, and the importers still accept English.
- Lines CMX writes itself show in the reader's language, old ones too: bulk-change summaries in the activity log and in a
  record's history, work order history notes (such as "Created on the phone" or "Generated from PM …"), the reasons in PM
  generation results, stock movement notes and the note on a request approved automatically. The stored text is unchanged. A
  note someone typed is shown as typed, unless it is worded exactly like one of these lines (for example "Received on site"):
  then CMX's part of it shows in Arabic too.

### Arabic names everywhere
- The PM compliance report, the "used by" lists of PM calendars, measurement points and templates, asset checklist template
  names and the work orders page's symptom, cause and remedy filters show the reader's name. The PM schedule list sorts by the
  shown name for Arabic readers.
- Phone parts and templates can be found by their other-language name, offline too. Each phone downloads its offline parts
  list once again after the update, to pick up those names. The web location picker and the location tree's search match both
  names.
- A safety note is never hidden: each reader sees it in their own language when it is written there, else in the other one.
  This applies on the work order page, the job card, in e-mails and on the phone, so an English reader now sees a safety note
  written only in Arabic.
- The AI "consistency" examples for template steps follow the most recently changed templates.

### Language switch and the AI "fill in missing Arabic" window
- Switching language refreshes every open list and page, so names change at once, also if saving the choice to your account
  failed. What you have typed on an edit page is kept.
- After you save or skip a batch, the window always goes on: to the next batch, then to the list's next text (for example from
  asset names to notes to technicians), and says so when nothing is left. With no row kept, the main button becomes "Skip these
  and go on". When the assistant can't draft a batch it offers Try again, Skip these and go on, or Close. Texts you untick or
  leave blank, and texts it couldn't draft, aren't asked for again (or charged again) while the window stays open; a note says
  how many were left out. Each text counts on its own: an asset whose name you left out still has its notes to technicians
  offered. Closing the window and opening it again offers everything.

### Deploying
- The deploy's tag step names the commit the version tag is on (it used to print the tag's own id and warn wrongly when a tagged
  commit was deployed again). The release test checks the message.

## [0.29.1] - 2026-11-25

A fix release: the privacy, safety and data-loss problems left by the reviews of 0.7.0–0.26.1 (the few items from 0.6.0 and
earlier wait for 0.29.2), plus three small things on the AWS side. Nothing new to learn: screens work as before, with a few clearer messages. One database change (a column that remembers
which work an AI diagnosis was based on) is applied automatically when the new version starts. The logo download's
security headers were already fixed by 0.29.0 and are only pinned by a test now. Registering **phone notifications for people who
have no employee link** needs push code in the full web app, so it moves to 0.39.0 (iOS and phone); the "Request approved"
notification now opens the right page.

### Privacy and access
- **Request answer page:** the public page behind a "how did we do?" link no longer shows the requester's name.
- **Request e-mails and pickers:** the people you can choose to be told about requests are only those who can view requests. E-mails
  about a request still reach everyone chosen, but people who can't open requests get the same text without the link. A person
  chosen earlier who can no longer view requests is shown as "(can't view requests)" so they can be taken off.
- **PM templates:** a work order made from a PM no longer lists the template's documents to people without PM access.
- **PM e-mail recipients:** saving a PM refuses a recipient who can't see the PM's place, with their name, instead of silently never
  sending them the mail.
- **Purchase orders:** "waiting for your signature" e-mails go only to people who can approve purchases today.
- **Anonymised people:** the Reply-To address of queued e-mails that held their address is cleared too.
- **Contracts:** the check that stops a contract being limited to one site now notices assets at sites you can't see, and its
  message names none of them.
- **AI diagnosis:** a diagnosis shows its text only to people who can see all the work orders it was built from (people who can see
  the whole organization always can). Others see "This diagnosis used work you can't see" with a button to run it again on their
  own view. Diagnoses made before this version are visible to whole-organization access only.
- **Access editing:** taking away a person's last place when every place they had was deleted now asks first and says what they
  will see afterwards.
- A new automatic test fails the build when a query lifts the site limits while also depending on them.

### Safety steps and the phone
- "Before starting" and "photo required" checklist steps can only be removed by people who can edit work orders.
- A photo the phone sends for a step that was removed in the meantime is kept on the work order as "Photo for a step that was
  removed: ..." instead of being lost.
- Checklist answers refuse impossible answers and numbers too large to store.
- People without the permission to move stock no longer see "Issue to a job" or the counts on the phone, and the server refuses it.
- Two phones using the last of a part at once: the second takes what is left and the rest goes on the store keeper's shortage list
  instead of failing.
- Dead phone notification tokens (wrong sender, invalid token) are removed instead of retried, and old sent messages are cleaned
  up after 30 days.

### Saves that no longer lose data
- Editing a completed work order can't start a new stop by ticking "asset down" (report it in the asset's Downtime tab).
- Clearing "Runs hours a day" now means all day (24), not "keep the old value".
- Making a work group, editing, deleting or cancelling a purchase order, renaming or merging brands, models and units, deleting
  stores and parts, and creating a work order with a stop each save fully or not at all.
- Receiving an order, transferring stock, a stock take, posting a stock count, receiving serial parts and ordering from requests
  stay correct if the connection drops while they are saving: they start again from what is stored, so nothing is booked twice
  (no second receipt, no wrong average cost, no second e-mail).
- Importing PMs keeps a meter PM's calendar dates and uses them when a PM is switched on again; importing an asset onto a group PM
  says so instead of dropping the asset.
- Saving a supplier's catalogue row without "preferred" no longer clears the part's preferred supplier.
- Removing a company contact who is named on open work lines is refused (naming the work orders you can see); unticking
  "Contractor" no longer deletes the company's rates; they are hidden and come back when it is ticked again, and rates entered
  at the same time are added to them (a rate for a category that is already kept replaces it).
- Short-for-work drafts say which lines were skipped and why instead of dropping them.

### Right totals
- **Completed (30 days)** on the dashboard counts the organization's own days, and the list its link opens shows the same orders.
- The failure tree report and the reports left open at the end (no "to" date) now use the organization's days and today, as the
  work orders its lines open do; the year-to-date presets use the organization's today too.
- An asset's work history counts a stop shared by two work orders once.
- A re-order proposal shows one total per currency instead of adding prices in different currencies.
- The year-to-date cost-centre budget counts the current month only for the days that have passed (partly covered months in a
  report range are counted by their days).

### Clear messages instead of errors
- Two buyers ordering the same purchase-request line, two people receiving the same order line at once (the phone too), two
  people adding the same supplier or the first budget at once, odd lists sent to the lists screen, duplicate stores in a
  switch-on, a cost centre that is unknown or inactive, and a request access window with an empty date now get a clear message
  instead of a server error or a quietly wrong save. The purchase-order API refuses a link to a request line that is unknown, hidden, not approved, or already on another
  order. Switching a part to serial numbers while stock moves can no longer slip through, and a second switch-on at the same moment is
  told it was already switched on.
- Restarting an approval asks for confirmation.
- The request form drops recipients the chosen site can't offer.

### Good to know
- Two people receiving **different lines of one order** at the same moment: the second is told "This record was changed by someone
  else. Reload it and try again." and receives again (the order is checked as a whole).
- The **completed-date** filter on work lists, its exports and API-key callers now use the organization's days; the **created-date**
  filters still use UTC days.
- A PM whose recipient has lost access to the PM's place can't be saved until that recipient is removed from it.
- A purchase request moves to "Ordered" when an order with linked request lines is saved from the order screen or through the API,
  as it already did when ordered from the requests list.
- Meter readings get the same range limit as other numbers (impossibly large values are refused).

### For whoever runs CMX on AWS
- **CloudFront error alarm** (`cmms-cloudfront-errors`, N. Virginia, to the edge alert topic): CloudFront's 5xx rate at 5 percent
  or more in 3 of 5 minutes. The app stack now has a `DistributionId` output and the workflow passes it to `cmms-edge`; the alarm
  appears on the deploy after the one that adds the output, and is skipped on a first-ever deploy. No `setup.sh` re-run.
- **Sign-in alarm:** the app now logs `SignInRefused` (no address, no e-mail) when it turns an attempt away, and the alarm counts it
  with `SignInFailed`, so an attack that is being refused keeps the alarm on.
- **Azure setup:** `deploy/azure/setup.sh` also trusts GitHub's sign-in with numeric owner and repository ids (credential
  `github-main-ids`), as the AWS setup does; an existing Azure deployment re-runs `setup.sh` once.
- **Security check in CI:** a gitleaks report that is missing, empty or not a list (such as `{}`) now fails the check (gitleaks
  v8.21.2 writes `[]` when it finds nothing), and the security job stops after 20 minutes.
- **Docs:** DEPLOY_AWS's first step says "about 5 minutes" (it also creates `cmms-dr`); the quiet-hour advice allows for a
  rollback's time; the 0.29.0 design's stack table says `setup.sh` creates `cmms-dr`.
- Tests that used a fixed December 2026 date now use dates relative to today.

## [0.29.0] - 2026-11-25

Platform shield and automatic backups. For people using CMX: a new organization now confirms its owner's e-mail address before it
can be used (once the operator switches this on), and a person or network that makes too many attempts is asked to wait, with a
message saying how long. Nothing else changes for existing organizations: their people are never asked to confirm anything and
every screen works as before. For whoever runs CMX on AWS: a web firewall, a load balancer nobody can reach directly, locked
backup copies in a second region, automatic backup and restore checks, and alarms that e-mail a person. Company sign-in (SSO) is
parked, so this release takes the next number after 0.28.0.

### Added
- **Confirm your e-mail (sign-up).** A new organization's owner gets an e-mail (English or Arabic, the language they signed up
  in) with a link valid for 48 hours and cannot sign in until they click it; the link also signs them in. Trying to sign in
  before shows "Confirm your e-mail address to start using CMX" with a "Send the link again" button. Signing up again with the
  same address while waiting sends a new link. Organizations never confirmed within 7 days are deleted with everything in them
  (a daily clean-up that logs each organization's id only). People an administrator adds, imported people, existing
  organizations and service accounts are never asked. Off until `CMMS_REQUIRE_EMAIL_CONFIRMATION` is `true` on AWS (it needs SES
  production access); elsewhere it is on when e-mail is set up (`Auth:RequireEmailConfirmation=false` turns it off). It is never
  on while the server cannot send e-mail, even when the setting says `true` (the server then logs a warning at start), so no
  owner waits for a link that cannot come.
- **Too-many-attempts messages.** Per visitor address (an IPv6 address counts by its /64 network): 20 wrong passwords in 15 minutes (sign-in and renew password; successful
  sign-ins never count), 5 sign-ups an hour, 10 link resends an hour, 20 link confirmations in 15 minutes, and 30 tries at a
  requester answer link in 15 minutes. A refused request says "Too many attempts from your network. Try again in N minutes."
  (in Arabic too) and carries a `Retry-After` header. The numbers can be changed with `Abuse:*` settings and the whole feature
  switched off with `Abuse:Enabled=false`. API keys keep their own limit. The address is held in memory only: no address is
  stored in the database, the activity log or the application log.
- **Security headers** on every response: content security policy, HSTS over HTTPS, frame protection, no content sniffing, a
  referrer policy and a permissions policy (camera, microphone and location stay allowed for CMX itself, so the Android app's QR
  scan, photos and dictation keep working). Downloads of uploaded files keep their stricter policy.
- **Platform jobs.** The server now runs its own daily and weekly jobs (one server runs them): the unconfirmed sign-up clean-up,
  a daily measurement of the database size, and, on AWS, the weekly database export.
- **Runbook:** [docs/SECURITY_AND_BACKUPS.md](docs/SECURITY_AND_BACKUPS.md): what protects CMX, what every alarm means, how to
  restore (a point in time, a snapshot, a file, a native export), how to rebuild in Ireland, how to lift a lock, what to do when a
  deploy fails, and the quarterly rehearsal.

### Changed
- **AWS: two new stacks and a one-time setup re-run.** The deploy now also manages `cmms-edge` (N. Virginia: web firewall and its
  alarm). The recovery stack `cmms-dr` (Ireland: locked backup vault, its key and the copy buckets) is created by
  `deploy/aws/setup.sh`, never by the deploy pipeline, which may only read it; a later change to `infra/aws/dr.yml` takes effect
  when setup is run again (the deploy warns when they differ). **Run `deploy/aws/setup.sh` once more in CloudShell before the
  first deploy of this release**; until then the deploy stops with "Re-run deploy/aws/setup.sh in CloudShell" and changes
  nothing. Setup now also creates a CloudTrail trail (unless the account already has a multi-region one), a permissions boundary,
  the deploy guard and a bucket for the stacks' templates. New repository variables: `CMMS_ALERT_EMAIL` (required),
  `CMMS_WAF_MODE`, `CMMS_REQUIRE_EMAIL_CONFIRMATION`, `CMMS_CREATE_GUARDDUTY_LONDON`, `CMMS_CREATE_GUARDDUTY_US_EAST`,
  `CMMS_DB_MAJOR_ENGINE_VERSION` and `CMMS_IRELAND_DB_COPY`. See docs/DEPLOY_AWS.md.
- **One-time downtime: the load balancer switch.** The public load balancer is replaced by an internal one that only CloudFront
  reaches (through a VPC origin). Expect up to about 20 minutes of errors during the first deploy of this release; pick a quiet
  hour, away from 01:00 UTC and Sundays after 02:00 UTC (see the runbook). The database is not touched. A failed deploy usually
  rolls back by itself; if a rollback gets stuck, docs/SECURITY_AND_BACKUPS.md section 7 has the way out (a one-click recovery
  run). The deploy now waits up to 3 hours for the app's stack, instead of the AWS CLI's 60 minutes.
- **Backups.** Database point-in-time restore goes from 7 to 35 days. Daily snapshots (35 days) and monthly snapshots (12
  months) are copied to a locked vault in Ireland. The Ireland database copy defaults to RDS cross-Region automated backups
  (about 15 minutes of changes at risk; point-in-time restore works in Ireland too); `CMMS_IRELAND_DB_COPY=hourly-snapshots`
  switches to the fallback if RDS refuses the default (hourly snapshot copy kept 7 days; 1 to 2 hours at risk). A weekly native
  export (`.bak`, Sundays) is kept 90 days in London and Ireland, and every file is copied to Ireland. Old file versions are now
  kept 90 days in London (was 14) and a year in Ireland (`infra/aws/dr.yml`, applied by `setup.sh`). Once a month AWS Backup restores the latest snapshot into a temporary instance and e-mails the result.
  Files uploaded before this release need one S3 Batch Replication job to be copied to Ireland (docs/SECURITY_AND_BACKUPS.md).
- **Logs** are kept 90 days (was 30) and written one JSON line per entry, which the alarms read.

### Security
- **Web firewall (AWS WAF) in front of CloudFront**: known bad addresses, SQL injection and exploit patterns, and per-address
  rate limits on sign-in and sign-up, on requester answer links and on all traffic. It starts in `count` mode (records, blocks
  nothing); set `CMMS_WAF_MODE=block` after a day or two with no real users caught.
- **No way around the firewall**: the load balancer has no public address.
- **The deploy pipeline cannot delete backups.** A guard and a permissions boundary stop the deploy role, and every role it
  creates, from deleting recovery points, the Ireland vault or its lock, the Ireland encryption key, locked file copies, or the
  CloudTrail trail and its logs, and from changing anything about the Ireland copies: the vault's access policy and lock, the
  key's policy, and the buckets' lifecycle, replication, Object Lock, versioning, ACLs, policy or other settings, or the recovery
  stack itself. Copying into Ireland (S3 replication, AWS Backup copies, the RDS continuous copy) keeps working. The Ireland vault and buckets are locked in governance mode: only a console administrator (the
  root user or an IAM administrator outside the pipeline) can lift the lock.
- **Detection and alarms**: CloudTrail (every region, log validation, a locked bucket), GuardDuty in London (S3, the app task's
  runtime, malware scan of every upload; alert only) and in N. Virginia, and alarms to `CMMS_ALERT_EMAIL` for site errors, app
  down, database CPU, disk and size (7 GB of the 10 GB Express cap, plus an alarm when the size stops being measured), failed
  sign-in bursts, failed backups and restore tests, the weekly export, files or exports that fail to copy to Ireland, GuardDuty
  findings and heavy firewall blocking. Each
  recipient confirms two subscription e-mails once (London and N. Virginia).
- **CI** stops a build on a known high or critical package flaw in NuGet or npm, or a leaked secret (gitleaks); reviewed
  exceptions go in `.github/security-allowlist.txt` with an expiry date. The deploy scans the container image and stops on a
  critical flaw that has a fix. The CloudFormation templates are linted, and every role under `/cmms/` is checked for the
  boundary.

## [0.28.0] - 2026-11-25

Bilingual data. Names, checklist steps and notes that technicians read can have an Arabic text beside the main one, and each person
sees their own language on the screens, the phone, prints and labels, reports, e-mails and phone notifications. Where there is no
Arabic text, everyone sees the main text. Arabic texts are typed on the forms, filled in from Excel, or drafted by the AI assistant
for someone to check.

### Added
- **Arabic texts** beside the main text of assets and locations (name and notes to technician), parts, asset categories, symptoms,
  causes, remedies, request types, cancel reasons, work templates (name, title, safety notes and each step), PM schedules and work
  orders (title, steps, safety notes). Each form shows the Arabic field next to the main one.
- **Each person's language everywhere:** lists, pickers, the asset, location and part pages, the work order page and job card,
  reports and their exports, labels, the phone, e-mails and phone notifications show the Arabic text to people reading in Arabic
  (their own choice, else the organization's language). Search finds a record by either text, and lists sort by the text shown.
- **Work orders from templates and PMs** copy the Arabic title, steps and safety notes; follow-up work gets an Arabic title too.
  Duplicating a work order keeps them. Changing a template later doesn't change existing work orders.
- **Safety notes** have their own place on work orders made from now on (both languages), shown as a Safety section on the work
  order page, the phone's job and the job card, and in assignment e-mails. Older work orders keep them in their description.
- **Excel:** Arabic columns ("Name (Arabic)", "Title (Arabic)", "Safety notes (Arabic)", "Description (Arabic)", "Notes to technician
  (Arabic)") right after their main column on the Locations, Categories, Symptoms, Causes, Remedies, Assets, Parts, Work templates,
  PM steps and PM schedules sheets, filled in the current-data download. A blank cell keeps what is there.
- **Fill in missing Arabic** on the assets, locations, parts, work templates and PM schedules lists and on the Settings lists: the AI
  assistant drafts a batch of missing Arabic texts (50 names, 100 steps or 20 notes), someone checks, edits or unticks them and
  saves, then drafts the next batch. Each press is one use of the month's AI allowance (shown as "Arabic drafts" in Settings › AI
  usage). Saving never overwrites an Arabic text someone else saved meanwhile. Needs the permission that edits that list.
- **API:** answers that show names follow the request's `Accept-Language`; a record's own detail and the Settings lists give both
  texts as stored. Leaving an Arabic field out keeps it; an empty string clears it. See docs/API.md.

### Changed
- Purchase orders, purchase requests, the re-order proposal, shortages and supplier papers keep the part's main name, whoever reads
  them.
- A follow-up's main title is worded in the organization's language, whoever answered the step.

## [0.26.1] - 2026-11-24

A fix release: 21 issues left by the reviews of 0.24.0–0.26.0, and three older places where people could see records outside their
organization or sites.

### Security
- **Meters (PM › Meters)** listed every organization's meters to anyone who could view PM (since 0.12.0). The list now shows only
  the organization's own meters.
- **Serial units** (Inventory › Units, a part's Units tab, a unit's page) showed every site's units to site-limited people (since
  0.24.0). They now follow site limits.
- **Purchase requests › lines to order** showed approved lines from every site to a site-limited buyer (since 0.16.0). They now
  follow site limits.
- An asset's fitted units, Settings › Storage's list of largest files and the activity log's record names now follow site and
  organization limits; the storage totals stay organization-wide.
- API keys can't reach people's devices (any request under `/api/users/{id}/devices`).

### Fixed
- **Serial-numbered parts:** a part can't be both serial-tracked and a shelf-life item ("A serial-tracked part can't also be a
  shelf-life item."); parts already both work as serial parts and no longer ask for a batch. A repair line is received whole
  ("Receive a repair line whole."). The units list applies its filters before the 500-unit limit and says "Showing the first 500
  units." when there are more. Units fitted to an asset move with it when it changes site, with or without its other child assets.
  Serial lines on a purchase order's receive form no longer say "then issue to WO-…". Fitting a unit and adding a repair line no
  longer need View inventory.
- **Activity log and privacy:** anonymising someone also replaces their address and name in Settings › E-mail log, and e-mails
  still waiting for them are not sent. Naming an employee to anonymise acts on that employee and their own sign-in only. The log
  finds Arabic values, and its From/To dates are the organization's days in its time zone. A wrong current password when renewing
  an expired one is logged as "Sign-in failed" (and the try that locks the account as "Locked out"). The log's person filter works
  for anyone who may open the log.
- **API keys and imports:** an import is marked done in the same save as its data, so a crash right after can't show "Nothing was
  saved" for an import that saved. Long errors are cut to fit, so a failed import can't stay stuck. Old import files are cleared
  from the history only once they are really deleted. PM schedule e-mail recipients and a contract's manager can't be service
  accounts, and the People page's sign-in list leaves them out. Service accounts can be limited to branches like people. The import
  history keeps itself up to date while a check or import runs, and opening a finished import no longer reloads every screen.

## [0.26.0] - 2026-11-24

API keys and background imports. Other systems (an ERP, a BI tool, a sensor gateway) can read and change CMX data with an API key
that acts as a service account, within its roles and sites. Every check and import now runs in the background with a progress bar,
a history and an e-mail when a long one finishes. See docs/API.md.

### Added
- **Service accounts** (Settings › Users, Manage users): accounts for systems, not people, with roles, sites and an active switch.
  They can't sign in, get no e-mail or push, and are never offered where a person is chosen.
- **API keys** (Settings › API keys, Manage users): made for a service account, shown once, optionally read-only and expiring, with
  the time each was last used and Revoke. Send `Authorization: Bearer cmx_…` (or `X-Api-Key`). A key sees and changes what its
  account's roles and sites allow, up to 120 requests a minute; changes show the source **API** in the activity log. Keys can't sign
  in, manage users, roles, keys or security settings, anonymise anyone or use the technician app's sync.
- **API documentation** at `/api/docs` describes the key scheme; it needs sign-in or a key. Guide: docs/API.md.
- **Background imports** (Settings › Import): checks and imports are queued and run one at a time per server, with progress
  ("Checking Assets… 1,240 of 3,000 rows"), a history of past runs with their results and problem rows, and an e-mail to the person
  who started one that took more than a minute. Leaving the page doesn't stop it. Imports by key answer with the job to follow.

### Changed
- Import limits: up to 20,000 rows in one file and 25 MB (was 5,000 rows a sheet and 10 MB, within 45 seconds). An import still
  saves everything or nothing; one that runs over 30 minutes or is stopped by a server restart saves nothing and says so.
- Asset numbers an import uses are taken at once, so other people can keep adding assets while a long import runs; a check only
  shows the numbers it would take. A failed import leaves a gap in the numbering.
- Site-limited administrators see only the imports they started. Uploaded files are kept 30 days after an import finishes.
- The API description (`/openapi/v1.json`) is no longer public.

## [0.25.0] - 2026-11-24

Security and the activity log. An organization can set its own password rules, allow one signed-in device per person, anonymise
people who have left, and see every change and sign-in in one activity log, with how long to keep it. Settings › Storage shows the
space files take. Nothing changes until an administrator sets these. See docs/SECURITY_AND_ACTIVITY.md.

### Added
- **Settings › Security** (Manage settings): minimum password length (8–64), expiry (never, or 30–730 days) and recent passwords
  that can't be reused (0–24). An expired password is renewed at sign-in, and expiry also reaches devices already signed in: the
  web returns to the page after the new password, the phone keeps its waiting changes. A password shorter than a raised minimum is
  changed at the next sign-in. "Last changed by" shows who set each rule.
- **One session per person** (off by default): signing in on a second device asks before ending the first one's session.
- **Anonymise a person who has left** (Manage users), for an inactive employee or sign-in: their name is replaced wherever it was
  copied (by person where CMX kept who it was, by exact name where only the name was typed, left alone when someone else has the
  same name), e-mail, phone and notes are cleared, the sign-in is closed for good and its e-mail freed; hours and costs stay.
- **Settings › Activity log:** every change (records and their lines, users, roles, settings key by key, the organization's name,
  list wording and logo) and security event (signed in, sign-in failed, locked out, signed out, device signed out, password
  changed or renewed, other sessions ended, anonymised), with the source (Web, Phone, Import, Automatic), one change number per
  action ("show everything this action changed"), filters, Excel/CSV export and masked secrets. Site-limited administrators see
  their sites' records and organization-wide changes. Optional retention of 12–120 months.
- **Settings › Storage:** space used, by kind and by record type, files kept with deleted records, and the largest files with a search.
- **History tabs** show their lines' changes (labour, parts, checklist steps, comments, files…) and where a change came from.

### Changed
- Changes made in bulk reach the log: deleting a record's lines logs each line; merges and renames write one summary on the record.
- The history of a person's sign-in, of roles and of organization settings needs Manage users or Manage settings.
- Choosing a new password signs the person out on their other devices.

## [0.24.0] - 2026-11-24

Serial-numbered parts. Pumps, motors and other repairable spares can be tracked one by one: each piece of a serial-tracked part is
a unit with its own serial number, label, page and history, in a store, fitted to an asset, at repair or scrapped. The part's stock
in each store always equals its units there. Parts that aren't serial-tracked work as before. See docs/SERIAL_PARTS.md.

### Added
- **Serial tracking** on a part: tick it on a new part, or switch it on from the part page with a serial for each piece in stock
  (each becomes a unit, no stock movement). An optional unit life in months gives each unit its end of life.
- **Serials at receipt:** manual and purchase-order receipts ask for one serial per piece (packs count their pieces). A line
  ordered for a work order leaves the units in the store until they're fitted.
- **Fit and remove on a work order** (Parts tab), on the web and on the phone, offline too: fitting issues the unit to the job and
  makes it a component of the asset; its running hours can follow the asset's hours meter. Removing sends it back to a store
  (a return that names no work order), to repair, or to scrap, with a condition note.
- **Unit actions** on the part's Units tab and the unit's page: transfer, send for repair, back from repair (with a repair cost),
  scrap, remove without a work order, register a found unit or one already on a machine; "Make this asset a unit" for an existing
  component with a serial. Units print as asset labels.
- **Outside repair:** a purchase order repair line for a unit under repair; receiving it brings the unit back to a store with the
  repair cost on the unit (and on the line's work order, when it names one). Each unit shows its repair count and cost.
- **Unit and Fitted units cards** on asset pages, a units list, "Show spare units" on the asset list, and an alert for units
  reaching their end of life within 30 days.
- **Import:** the Parts sheet has "Serial tracked" and "Unit life (months)".

### Changed
- Issue, return, adjustment and transfer by quantity are refused on serial parts, with what to do instead. New stock counts and the
  stock take leave serial parts out; the Stock sheet refuses their opening quantities; the phone doesn't receive them.
- Units not fitted to an asset stay off the asset list, location tree counts, dashboard and asset pickers until searched for.
- A unit's status and place change only through fit, remove and the unit actions; a unit is scrapped, not deleted, and an asset
  with fitted units or a part with units can't be deleted.

## [0.23.0] - 2026-11-24

Print layouts. Each organization can make its job card, purchase order, request receipt and labels look like its own forms, in
English and Arabic, with several layouts chosen by site and type. With no layout, every paper prints exactly as before. See
docs/PRINT_LAYOUTS.md.

### Added
- **Settings › Print layouts:** a tab per paper (job card, purchase order, request receipt, labels), with today's paper as a
  read-only "Built-in" layout to copy. A layout chooses which blocks print and in what order, the fields each block shows, header,
  footer and terms text in English and Arabic, the paper size (A4, A5, Letter) and the logo; the job card can show asset custom
  fields. A live preview prints a real record with the layout before saving.
- **Label sizes:** today's A4 sheet (3 × 8), two other A4 sheets (3 × 7, 2 × 7) and one label per page for 50 × 25 mm and
  100 × 50 mm label printers, with the details each label shows.
- **Which layout prints:** the one for the record's site and type, then its site, then its type, then the default, then the
  built-in paper. Layouts with neither are picked by hand. Every print page has a "Layout" choice, kept in the page's address.
- **Request receipt:** "Print receipt" on a request: what was asked, by whom, when the work can be done, and the work order that
  followed.
- **Supplier e-mail:** "Send to supplier" follows the purchase order's layout (details, columns, totals, notes, terms, header and
  footer). With the discount column hidden, the unit price is the price after discount. With no layout the e-mail is unchanged.

## [0.22.0] - 2026-11-24

Home pages and roles. Each role can open CMX on what it needs, and everyone can pin the numbers they watch. A role with no home
page keeps today's dashboard, so nothing changes until an administrator sets one up. See docs/HOME_PAGES_AND_ROLES.md.

### Added
- **A home page per role** (Settings › Roles › Home page): the administrator picks and orders the role's cards from the pieces
  of today's dashboard and new cards: my work, unassigned work, late work, assets down now, parts below reorder level, waiting for
  my approval, report a problem, the location tree (report, create work or add an asset at a picked place) and shortcut tiles.
  A card someone's permissions don't cover is left out for them, and the role window says which cards the role can't see.
- **Shortcut tiles:** up to 12 coloured tiles per role, each with a label, an Arabic label and a CMX link.
- **Counters:** "Show on home page" on any saved view puts a tile under My counters with the number of records it matches right
  now (the same as its list), refreshed every minute; up to 24, in the person's order.
- **Menu per role** (Settings › Roles › Menu): hide menu items a role doesn't need. Tidying only: permissions still decide access.
  An item is hidden for someone when all of their roles that can open it hide it.
- **Default columns per role:** "Use these columns for a role…" in a list's column menu, optionally resetting the columns of
  that role's people who changed theirs; they apply until a person picks their own. **Reset columns** on every list.
- **Duplicate role:** copies permissions, home page, hidden menu items and default columns, without the people.
- **Unassigned** view on the work order list (open work with no person assigned).
- People with several roles see the cards of all their roles, in role-name order, without repeats.

### Changed
- People without dashboard permission and without a role home page now see a short message on the home page instead of an
  endless loader.

## [0.21.0] - 2026-11-24

Editable lists, brands and models, units, asset groups and yearly numbering. Each organization can give the fixed lists its own
words, keep one spelling per brand, model and unit, group assets across the tree, and restart numbers each year. Organizations
that change nothing see CMX as before. See docs/LISTS_GROUPS_AND_NUMBERING.md.

### Added
- **Your own words for the fixed lists** (Settings › Lists): names in English and Arabic, colours, order and hidden values for work
  types, priorities, asset statuses and criticality. Meanings stay fixed, so targets, rules and reports keep working. The names show
  on screens, the phone (also offline), the job card, reports, exports and e-mails; the import accepts them and the built-in names.
  A hidden value stays on old records and in list filters but isn't offered for new ones.
- **Brands and models** (Settings › Brands and models), picked on assets, with "Add …" from the picker; the asset keeps the names
  as text, renaming renames everywhere, and renaming onto another name merges the two. The asset list filters by brand and model.
- **Units** (Settings › Units), picked for parts, measurement points and template steps; case-sensitive symbols; a new symbol is
  written to everything using the old one (work orders keep theirs).
- **Starting lists from your data:** on first start, brands, models and units are built from what records already say, and assets
  are linked; the same runs after every import and at the end of a 4CSQL migration run.
- **Asset groups** (Settings › Asset groups): named sets of assets anywhere in the tree, for one site or all. Members from the
  group, the asset form or a bulk action on the asset list. Filters on the asset and work order lists and on seven reports, and a
  PM target that follows the group: an asset added later is included from the next visit.
- **Yearly numbering** (Settings › Organization): work orders, requests, orders, purchase requests, work groups and contracts can
  carry the year and restart at 1 each year (WO-2027-00001), in the organization's time zone.
- **Import sheets:** Brands and models, Asset groups, Asset group members, and an Asset group code column on PM schedules.

## [0.20.0] - 2026-11-23

Cost centres and budgets. Maintenance cost is charged to the organization's own cost centres, set once on locations and assets
and taken by every new work order, and compared with a monthly budget in the Budget against actual report. Organizations that
set up no cost centres see no change. See docs/COST_CENTRES_AND_BUDGETS.md.

### Added
- **Cost centres** (Settings › Cost centres): a tree ("Production › Line 1 › Packing"), each for one site or all; one in use
  can only be made inactive. Someone limited to some sites sees their sites' cost centres and the shared ones.
- **Where cost goes:** a cost centre on locations and assets. Every new work order takes the one chosen, the request's or PM's
  override, else its asset's (up the asset tree), else its location's (up the location tree); a PM round takes the one its
  assets share. Parts issued straight to a location take the location's, or one chosen when issuing.
- **Corrections:** Change cost centre on any work order, closed and cancelled included, one at a time or from the list; it shows
  in the work order's activity and its costs and purchase commitments move with it. A direct issue's cost centre is changed from
  Inventory › Stock movements. Fill in past work gives work and direct issues from a chosen date that have none the cost centre
  in force today; it counts first and never overwrites.
- **Budgets** (Reports › Budgets): one amount per cost centre per month in a year grid; a total typed in spreads evenly over the
  months.
- **Budget against actual** report: budget, committed (approved orders for work orders, not yet received), labour, parts,
  contractors, other costs, parts issued straight to locations, actual and variance, by cost centre (children indented under
  their parents, which add them up, and a "No cost centre" row) or by month, with a cost-centre filter. Opens on this year to
  date.
- **Maintenance costs** report: a cost-centre filter (with the ones under it) and a "Cost centre" grouping; its totals don't change.
- **Import and export:** Cost centres and Budgets sheets, and a Cost centre code column on the Locations, Assets and PM schedules
  sheets.

## [0.19.0] - 2026-11-23

Calendars, availability and the daily timesheet. Planning stays by the day on the planning board, which now counts time away
and extra time in each person's day, warns when work lands on a day someone is away or over their hours, and has a contractor
view. Technicians and supervisors get a daily timesheet on the web and My day on the phone, over the labour already logged on
work orders. Organizations that enter no availability see the board as before. See docs/CALENDARS_AND_TIMESHEET.md.

### Added
- **Availability** (Maintenance › Availability): time away (holiday, sick leave, training, a meeting) and extra time (an extra
  shift) for a person or a team, for a day or a date range, on chosen weekdays, for the whole day or some hours. Types are
  edited in Settings › Availability types (every organization starts with five).
- **Planning board:**
  - Each person's day shows planned against available hours (working pattern − time away + extra time), tinted when they
    are away. Planned hours count all of the person's open work you can see, whatever the board's filters.
  - A warning, never a block, when work is moved onto a day someone is away or past their hours.
  - "Assign to me" on unassigned work for people linked to an employee; two people pressing at once can't both get it.
  - Asset rows show the expected stop from the work template.
- **Contractor visits:** a visit date on contractor lines (Contractors tab), and a "By contractor" board view where visits
  are dragged to another day and recorded (hours done, date, person).
- **Timesheet** (Maintenance › Timesheet): one person's day with hours and overtime per work order, edited in place
  through the same labour entries as each work order, against the hours available; a week view for supervisors.
- **My day** on the phone: a day of the last 30 with my hours per job (including jobs completed since), added offline,
  against the hours I have that day.

## [0.18.1] - 2026-11-23

### Fixed
- **0.18.0 never went live:** the 4CSQL migration tool didn't compile (its supplier catalogue step declared the
  organization's currency twice), so the server build failed and the deploy was skipped. It builds again; 0.18.1 carries
  everything listed under 0.18.0.

## [0.18.0] - 2026-11-23

Supplier catalogue and purchase units. A part can be bought from several suppliers, each with their own part number,
pack, price, discount, lead time and minimum order. Order lines are filled from the catalogue in whole packs, and
receiving a pack books its pieces at cost per piece. Stock stays in the part's own unit; existing orders don't change
(every existing line is a pack of 1). See docs/SUPPLIER_CATALOGUE.md.

### Added
- **Part page › Suppliers:** one row per supplier with their part number, pack (name and pieces per pack), price per pack
  in the row's own currency, discount, lead time, minimum packs and notes. The star sets the preferred supplier; choosing a
  preferred supplier on the part adds a row for it. Each row shows the **last price paid** (set by receipts, which never
  change the catalogue price) with **Use last price** to copy it in.
- **Orders in packs:** picking a part or changing the supplier on the order form fills lines from the catalogue — the
  supplier's pack rounded up to whole packs (at least the minimum), their price and discount when the row is in the
  order's currency, their part number, and the expected date from the longest lead time. Without a catalogue price the
  line keeps its own price per piece × pack. The pieces show under each line, and the supplier's part number is printed
  and e-mailed on the order.
- **Receiving packs** (web and phone) books quantity × pieces per pack at net price × exchange rate ÷ pieces per pack.
- **Re-order proposal:** suggests the preferred supplier, else the only catalogue supplier, else the last one received
  from; lists catalogue suppliers first with their pack and price, and shows what each line becomes ("→ 1 Box of 100").
  *Create orders* and *Order from requests* turn pieces into whole packs at the catalogue price.
- A company shows the **parts it supplies**.
- **Import:** new *Supplier catalogue* sheet (adds and updates rows; blank cells keep what is there) and in the current
  data export. The 4CSQL migration adds a row for every part–supplier pair.

### Changed
- **On order** (parts list, part page, re-order proposal, inventory report) and a purchase request's **ordered** and
  **received** amounts count pieces.
- The upgrade adds a catalogue row for every part with a preferred supplier (pack of 1; its price only in the base
  currency and when more than 0).

## [0.17.0] - 2026-11-23

Contracts and contractors. Suppliers become companies that can supply, contract and/or manufacture; contractor work is
recorded on work orders at the company's rates and counted once in every cost report; service contracts track their
terms, renewals, covered assets and the work done under them, with a warning before a renewal or end date passes.
Organizations that use none of this see no change. See docs/CONTRACTS.md.

### Added
- **Companies** (Purchasing › Companies, was Suppliers): roles *Supplier*, *Contractor* and *Manufacturer*, other contacts
  and addresses, and a contractor's own hourly rate per category. Orders and requests pick suppliers only.
- **Contractor categories** (Settings) with a default hourly rate. People can be linked to a contractor company.
- **Contractor lines on work orders** (Contractors tab): company, category, person, planned hours and hours done. Planners
  add and change lines; technicians record the hours done, the date and the person. The rate is copied onto the line, so
  later rate changes never alter it. The job card prints the lines.
- **Contractor cost** in work order totals, plan vs actual, work groups, Maintenance costs (new column and chart series),
  the asset's Costs tab, the failure tree and asset work history. Labour of people linked to a company counts there too,
  not in Labour, so nothing is counted twice.
- **Service contracts** (Maintenance › Contracts, numbered `CON-00001`): company, manager, type, trade, site, value, payment
  terms, expected work orders, covered assets with a yearly cost, files, amendments and termination.
  - **Automatic renewal** adds a period each time the end passes, catching up if the server was off for a while.
  - **Alerts:** in the alert window before the last day to stop a renewal (or before the end), the contract shows in the
    bell and one e-mail goes to its manager and the people named in Settings › Contracts (new switch *Contract needs
    attention*).
  - **Links:** a contract field on work orders and PMs (a PM passes it to the work it creates), "Covered by" on work orders
    and requests whose asset is under contract, and a contracts card on the asset page.
  - **Reports › Contracts:** value, spend, work completed and expected per contract.
- Permissions *View contracts* (Technician, Viewer, Maintenance Manager, Administrator) and *Create and edit contracts*
  (Maintenance Manager, Administrator).

## [0.16.2] - 2026-11-23

### Fixed
- **Re-order proposal:** people who may raise purchase requests but not orders can now tick lines and request them.
  Before, they saw the "Request purchase" button but no tick boxes. The hint above the list now says the lines become
  draft purchase requests, one per site.

## [0.16.1] - 2026-11-23

Ships 0.16.0 (purchase requests and approval levels), which never went live: its build check failed on the fix below.

### Fixed
- **Two people signing at the same moment:** with two approvers on an "any one" approval level, the second could be told
  "This record was changed by someone else" instead of "This step is already signed off". It happened when they signed
  at the same moment as the first. No order was approved twice, but the message was wrong.

## [0.16.0] - 2026-11-23

Purchase requests and approval levels. Anyone allowed asks for parts or services with a purchase request; one person
approves it; buyers turn approved lines into draft orders by supplier. Orders can be signed by approval levels that add
up with the amount. Organizations that set no levels approve orders exactly as before. See docs/PURCHASE_REQUESTS.md.

### Added
- **Purchase requests** (Purchasing › Requests, numbered `PR-00001`):
  - **Lines:** a part with the store it should arrive in, or free text for services; quantity, needed-by date, work order
    or asset, estimated price and reason.
  - **Approval:** one person with the new *Approve purchase requests* permission, never the requester. Returned requests go
    back to be fixed and submitted again.
  - **Comments, files** and e-mails (submitted, approved, returned, ordered, arrived).
  - **Raised from** a work order's short planned parts, Inventory › Short for work and the Re-order tab, as well as from
    the Requests tab.
- **Requests into orders:** approved lines from one request, or from several at once (**Lines to order**), become draft
  orders grouped by supplier and site. Each order line keeps its request line, and the request follows its orders,
  including when an order is deleted or cancelled.
- **Order types:** Parts, Services and Capital as an editable list; each order has a type, shown and filterable.
- **Approval levels** (Settings › Purchasing):
  - Each level has a minimum amount, up to five approvers, and whether all of them or any one must sign.
  - They can be set for the organization, for a site, or per order type; the most specific levels apply.
  - Orders are signed lowest level first. A return goes back to Draft; earlier rounds stay visible.
  - Restart approval is there for when an approver leaves. Signatures print on the order.
- **My approvals:** a page and a bell count for requests and orders waiting for your signature, and what was sent back to
  you.
- **E-mails and settings:**
  - New e-mail switches: purchase request submitted, approved, returned, ordered, arrived, and order waiting for my
    signature.
  - Per-site and organization purchase-request recipients and number prefix.

### Changed
- *Approve purchase orders* now approves by approval levels when they apply, and within the person's limit otherwise.
- New permission *Raise purchase requests*. Technicians get it; Maintenance Managers and Administrators get both new
  permissions.

### Fixed
- Adding a line to a saved draft purchase order failed with "This record was changed by someone else".

## [0.15.0] - 2026-11-23

AI assistant. Claude (Anthropic's AI) turns a technician's notes into the completion report and diagnoses a fault from
the asset's own history, citing the work orders it relied on. cworks holds one Claude key for the server; every use is
counted against a monthly limit and logged with its estimated cost. Off by default, and off everywhere until the server
has a key. See docs/AI_ASSISTANT.md.

### Added
- Settings › Organization › **AI assistant**: the switch and the monthly limit (AI actions a month; empty means the
  server's ceiling, 300 unless set otherwise). The month runs in the organization's time zone.
- Phone completion sheet: a **microphone** next to *Work done* dictates in Arabic or English with the phone's own speech
  recognition (Android app 0.15.0 and later; the audio stays on the phone), and **Fill with AI** fills work done, cause
  details, symptom, cause and remedy from the notes. Suggested hours and parts become ticked *Log N h for me* and
  *Use N × part* lines, sent on completion as the usual changes; hours already logged or parts already issued start
  unticked.
- Web completion dialog: **Fill from notes** fills work done, cause details and the three codes; suggested hours and
  parts are listed to add by hand.
- **Diagnose** on a work order and in a request's panel: the probable cause with a confidence and up to five ranked
  actions (why, parts with quantities, estimated hours), each citing the past work orders it relied on, with links.
  History comes from the asset, then assets of the same category (same manufacturer and model first), only work the
  person may see; with fewer than three, CMX says so without asking Claude. Diagnoses are kept (*Earlier diagnoses*,
  *Run again*), take a thumbs up or down from everyone, and an action's parts can be added to the planned parts.
- Settings › **AI usage**: this month against the limit, the last 12 months, by feature and by person, and the call log
  (who, feature, record, model, tokens, estimated cost, result) with filters and export to Excel or CSV.
- A symptom field in the web completion dialog and on the phone completion sheet.
- AWS: the stack takes the Claude key from a Secrets Manager secret named by the GitHub variable
  `CMMS_ANTHROPIC_SECRET_ARN`, and an `AiMonthlyCeiling` parameter (default 300).

### Changed
- Android app: microphone permission (asked only when the microphone is first used) for dictation.

## [0.14.0] - 2026-11-23

Failure codes and maintenance analysis. What people saw, what was wrong and what was done are recorded separately, with
the codes most often used together offered first; new reports show the failure tree, responsiveness, the PM year and
an asset's history; assets show their costs by year including downtime; and every report prints, or saves as a PDF,
with the organization's logo. See docs/FAILURE_ANALYSIS.md.

### Added
- Symptoms and remedies (Settings): a symptom on requests (web, phone) and work orders, copied to the work order when a
  request is approved; a remedy next to the cause on completion (web, work group reports, phone). Columns and filters on
  the work order list (*Not recorded* finds work without one), on the job card and in exports.
- Smart ordering: the causes most often recorded with the chosen symptom, and the remedies most often used for the
  chosen cause, come first — also on the phone offline.
- Reports: **Failure tree** (symptom → cause → remedy with work orders, labour hours, downtime and cost; each line opens
  those work orders), **Responsiveness** (each request and work order against its targets; averages by priority or
  trade), **PM annual plan** (a year per PM, month by month: done, late, missed, cancelled and planned) and **Asset work
  history** (one asset, optionally with its components).
- PM compliance by asset category; Maintenance costs with labour hours and by technician.
- Downtime cost per hour on asset categories, used for assets without their own; the asset's **Costs** tab: labour,
  parts, other costs and downtime cost per year, with its components if asked.
- Organization logo (Settings › Organization) on printed reports and job cards.
- Every report prints, or saves as a PDF, on a landscape page with the logo, its period and filters, and who printed it.
- Import: Symptoms, Causes and Remedies sheets; downtime cost per hour on Categories.

### Changed
- Failure codes are called causes on screens; the free-text cause is "Cause details". *Require a failure code on
  breakdown work* reads *Require a cause on breakdown work* and works as before.

## [0.13.0] - 2026-11-22

Smart checklists and follow-up work. A checklist step says what it asks for (OK / Not OK / N/A, a number, a meter
reading or a text), numbers can be judged against shared measurement points with alert and alarm levels, a failed step
raises follow-up work in the same save, and safety steps must be answered before work starts. See
docs/SMART_CHECKLISTS.md.

### Added
- Step types on work templates: OK / Not OK / N/A, Number (unit and decimals, or a measurement point), Meter reading
  (saved on the asset's meter, meter PMs follow) and Text. Any step can be Photo required or Before starting (safety).
- PM › Measurement points: kind, unit, decimals, lowest and highest possible values, up to five levels (alarm low, alert
  low, target, alert high, alarm high), a work template per alert or alarm level, and the assets it is measured on.
- Follow-up work: a Not OK answer or a reading at an alert or alarm level raises a request for triage or a work order
  from a template, once per step, linked back to the step with its answer, value, remarks and photos. Settings ›
  Organization › *A failed step raises* sets the default; each step can choose its own or none.
- Safety steps: answered OK or N/A before the work can start or be completed and before other steps can be answered,
  on the web, in bulk, for groups and on the phone; automatic start waits for them. On a round, per asset.
- On the work order and the phone: an answer that fits each step, a reading's level, a photo on a step, All OK (plain
  OK / Not OK / N/A steps, whole job or one round asset), each round asset in green or red, and the follow-up raised.
- Settings › Organization › *Require every number, meter and text step answered before completing*.
- Asset › Measurements: a chart of each point's readings with its levels, the latest readings and Add reading.
- Reports › Out of limits: readings at an alert or alarm level with the work they raised.
- Import: a Measurement points sheet, and Type, Unit, Decimals, Measurement point, Photo required, Before starting,
  Follow-up and Follow-up template columns on PM steps.

### Changed
- Steps from before 0.13.0 are OK / Not OK / N/A steps; a ticked step counts as OK. Reading and remarks stay on every
  step.
- The printed work order shows each step's result (☑ answered, ☒ Not OK or out of limits, ☐ open) with its answer,
  value, text, reading and follow-up.
- A template used for follow-up work can't be deleted (mark it inactive instead).

## [0.12.1] - 2026-11-22

### Fixed
- Adding a material to a saved work template failed with "This record was changed by someone else".

## [0.12.0] - 2026-11-22

Work templates, triggers and group work. PM tasks become work templates with documents and recipients; PMs can share
calendars, add extra meters and spread their assets over the year; a PM on several assets can make a work group (one
work order per asset, handled together); and checklists can be attached to an asset or a category. See
docs/PM_TEMPLATES_AND_GROUPS.md.

### Added
- Work templates (PM › Work templates, formerly PM tasks): work order title, work type, priority, recipients, expected
  stop hours and documents, with where each template is used. A work order can be made from a template (Template on
  the form), and a PM can make its own copy of a shared template.
- PM calendars (PM › Calendars): every N days, weeks, months or years from a date, or chosen dates (up to 500), shared
  by many PMs. New PM type Calendar; other PMs can add calendars and up to 5 extra meters — whichever comes first.
  Editing a calendar moves the next date of every PM using it.
- Recipients on templates and PMs, and a Work recipients column in Settings › Notifications.
- A PM's own generation rules: skipped asset statuses, non-working days and waiting for the previous work order.
- On a PM with several assets: a template per asset, Round or Group mode, Copy or Split of the plan, and Spread over N
  parts (one block of assets per part, e.g. one asset a month).
- Occurrences on a PM: the next 24 dates or meter readings, and Generate this one now.
- Work › Work groups: assign, write one report, change status, set the due date and comment for all of a group's work
  orders (or the ticked ones); group column and filter on the work order list; the phone shows a job's group and its
  comments.
- Checklists on an asset (Maintenance plan tab) or a category (Settings › Asset categories): their steps are added to
  every new work order on the asset.
- Meters that follow another meter: increases recorded on the source are added to the follower and run its PMs.
- The phone job lists its work template's documents (opened online).

### Changed
- The import's *PM tasks* sheet is called *Work templates* (the old name still imports), with optional Title, Work
  type, Priority and Expected stop hours columns; *PM schedules* has an optional Multi-asset mode column.
- Deleting a template is refused while a PM uses it for an asset or it is a checklist on an asset or category.

## [0.11.0] - 2026-11-22

Phone app: parts, stock and stops. Technicians use and give back parts, look up stock, count stores and receive
deliveries from the phone, offline too; the Android app gets fingerprint unlock and push notifications. See
docs/TECHNICIAN_APP.md.

### Added
- Parts on a job from the phone: *Used* on a planned part or *Add a part*. What the store has is issued at once (with a
  note when it takes parts reserved for another job); what it can't cover is added to the job and shows as short on
  the store keeper's list. *Give back* returns parts to the store. People without permission to issue stock ask for the
  parts instead, and shelf-life parts go on the store keeper's list to be issued with their batch.
- Stock on the phone: search or scan a part to see stock per store and bin; store keepers issue to any open job.
- Stock counts (Inventory › Stock counts): the office opens a count, people count on the phone (offline too, the latest
  count of a part wins), and the office reviews the differences and posts them. Stock moved after a part was counted
  is kept when posting.
- Inventory › Short for work: planned parts on open work that their store can't cover.
- Receiving purchase order deliveries on the phone, for people who may receive.
- On a phone job: mark the asset stopped or back running with the time it happened, add a PM checklist, attach videos
  and documents up to 50 MB, log hours for the crew (new permission "Log hours for others", given to Maintenance
  Managers in new organizations), cancel the job with a reason, and create work orders.
- Android app: unlock with fingerprint or face (Sync page), and notifications when a job is assigned or a request is
  approved. Push needs the server's Firebase key on AWS (docs/DEPLOY_AWS.md › Push notifications) and the 0.11.0 app.

### Changed
- The phone's Sync page names every kind of change in English and Arabic, and a video or document that doesn't get
  through on a slow connection after 3 tries is set aside (Retry or Discard) so the changes after it still go.
- The phone's job page shows *Asset stopped* / *Back running* offline instead of the online-only button, and its *New
  work order* link opens the phone form (also under *My jobs*).

## [0.10.0] - 2026-11-22

Requests that close the loop: requests go to the right people, the requester accepts or refuses finished work, and an
administrator chooses which actions need a comment and who gets which e-mail. See docs/REQUESTS_AND_NOTIFICATIONS.md.

### Added
- Request types (Settings › Request types): a default trade and priority, people told about new requests, and optional
  automatic approval into a work order for the default trade or a team (also for requests raised on the phone).
- "Keep informed" on a request: up to 10 extra people who can see the place. The site's, the type's and the request's
  own recipients are all told about a new request.
- The requester accepts or refuses finished work with a 1–5 rating and a comment. Accepting closes the request (new
  status Closed); refusing reopens the work order with the reason. A requester with a CMX login answers on the request;
  anyone else gets a single-use link that works without signing in and expires after 30 days.
- Comments on requests, e-mailed to the other side; the work order shows them read-only.
- Required comments (Settings › Organization): reject a request, refuse finished work, put on hold, reopen, cancel and
  complete, on the web, for many work orders at once and on the phone.
- Cancel reasons (Settings › Cancel reasons): cancelling a work order asks for one; the reason shows on the work order,
  in the list (filter) and in the new Cancelled work report.
- Access windows on requests and work orders, shown on the work order, the phone job and the planning board, with a
  warning when work is planned outside every window.
- "Maintenance only while stopped" on assets, copied to their requests, work orders and PM schedules, with a badge and a
  filter on the work order list and the planning board.
- Settings › Notifications is a grid: for each work and request e-mail, choose the requester, request recipients,
  technicians, contractors and issuer. New e-mails: comments on requests, finished work refused, work cancelled and work
  overdue (once per due time; old backlog is never e-mailed).
- Reports: Requester satisfaction and Cancelled work.

### Changed
- Cancelling a work order needs a reason when the list has an active one (four are provided).
- When work raised from a request is completed, the requester is asked to accept or refuse it.
- Every e-mail that existed before still goes to the same people by default.

## [0.9.1] - 2026-11-22

Small fixes to sites and access, from the 0.9.0 review.

### Fixed
- A user whose places were all deleted can be edited again (they keep seeing nothing until given new places); the user
  form shows such a place as "(deleted place)" so it can be taken off.
- A limited administrator can't list or sign out the devices of people who see more than they do.
- The change history of a work order's labour, parts, costs and other rows answers "not found" outside the person's sites.
- Saving a work order or PM schedule from a page opened before 0.9.0 no longer clears its team.
- A team's site can't be changed away from its open work and schedules; people with limited access give their teams a
  site.
- The planning board shows people limited to some sites only the technicians who work there (or everywhere).
- A site's request recipients must be able to see all of the site.
- The import's automatic asset numbers skip numbers used in sites the person can't see (no more "already exists").
- The dashboard's "Completed (30 days)" opens the work completed in the last 30 days (new "Completed since" filter);
  the More filters badge counts the team.
- Saving a PM round keeps its assets in parts of the site the person can't see, and generating it covers them; only
  assets the person can see can be added, and such a round can't be turned into a single-asset schedule by them.
- An older page that moves work to another site drops a team that doesn't fit there; a team it sends is kept.

## [0.9.0] - 2026-11-22

People can be limited to their own sites or parts of the location tree, each site can have settings of its own, and
work can be given to teams. Nothing changes until you set something. See [docs/SITES_AND_ACCESS.md](docs/SITES_AND_ACCESS.md).

### Added
- **Sites per person** (Settings › Users): a person sees only their sites, everywhere — lists, records, pickers,
  reports, exports, the import, the dashboard, the alert bell, e-mails and the technician app. A record from another
  site answers "not found". No sites = every site, as before.
- **Limits by part of the location tree**: a person can be limited to places (a building, a floor, a line) and
  everything under them, including places added later. They must choose a location when they add work, requests,
  assets or PM schedules.
- **Site switch** in the header for people who see more than one site, and **Work by site** on the dashboard (open,
  late, completed in 30 days, requests waiting — each number opens that site's list).
- **A site's own settings**: number prefixes (each with its own count), default store, who is told about new requests,
  e-mail sender name and working hours. Empty = the organization's.
- **Teams** (People › Teams): give work orders and PM schedules to a team; members get the e-mail and see the work on
  their phones ("Team: …"); team filter and column on work orders, team filter on the planning board, group by team in
  the Labour hours and Maintenance costs reports.
- **Working hours** for the organization, each site and each person; the planning board measures each person's load
  against their hours for the day (a day off counts as 0).

### Changed
- Settings › Organization: **Working hours** (a weekly pattern) replaces "Hours per day"; until a pattern is saved the
  old number still applies to every day.
- E-mails go only to people who can see the record's site.
- Codes and numbers stay unique across the organization even when the clash is in a site the person can't see (the
  message says so, and the import makes that row a problem instead of failing).
- People whose own access is limited can't add sites, can only give access inside their own, and can only change people
  whose access is inside theirs. People limited to parts of the tree add places only under what they see and can't change
  the site record.
- A part's average cost and the "is it still in use?" check before deleting a shared record (part, supplier, PM task,
  trade, category, person) always count every site.

## [0.8.1] - 2026-11-21

### Added
- **Technician app: "The asset is down"** on the request form (after scanning an asset). It works offline: the stop
  starts at the moment the request was made on the phone, even if it is sent hours later. A late report about a stop
  that has since ended joins that stop instead of overlapping it.
- **Technician app: completing a job with a stop** shows "from the asset's downtime log" instead of asking whether
  the asset was down and for how long.

### Changed
- **Changing a work order's asset moves its stop.** The stop the work order started (still open, nothing else on it)
  goes to the new asset and keeps its start (or starts where the new asset's last stop ended, so stops never
  overlap), so a machine picked by mistake doesn't stay down. If the new asset is already down, the work order joins
  that stop; if the asset is cleared, the stop is removed. A stop that came from a request, or that other records
  share, stays where it is. The work order form says which will happen.

### Fixed
- Running hours are kept to two decimals, so an import of 8.333 doesn't show as a change every time.
- A stop added without a start is refused ("Choose when the asset stopped.").
- An asset's spare-parts list holds at most 500 parts with quantities up to 1,000,000,000, on the screen as in the
  import (a huge quantity used to fail with a server error).
- The Downtime log report says when it shows only the first 5,000 stops.

## [0.8.0] - 2026-11-21

Each asset gets its own spare-parts list and a log of its real stops, and availability counts only the time it is
meant to run.

### Added
- **"The asset is down"** on new requests and on work orders (new and edit), shown once an asset is chosen. It starts
  a stop on the asset's downtime log at the moment the request or work order was raised, so the real start is kept
  even when the work order comes hours later. One open stop per asset: a second report joins it. Approving the
  request carries the stop to its work order.
- **Ending a stop**: completing the work order ends it at the completion's actual end; **Back running** ends it
  earlier, from the asset page, the work order page or the technician app's job page (needs a connection).
  Rejecting or cancelling the paperwork leaves the asset down until someone presses Back running.
- **Asset › Downtime tab**: down since (and for how long), Back running, availability and downtime over the last 30
  days, the running time, and every stop with its reason and the request or work order it came from. People who
  can edit assets add stops by hand and correct a stop's start, end or reason (each change is kept in the history;
  stops may not overlap), or delete a stop that never happened (its requests and work orders let go of it).
- **Running time per asset**: "Runs … hours a day" (0.5–24) and "Runs on" (weekdays), on the asset form and in the
  import. Existing assets run 24 hours, every day, until changed.
- **"Down" badge** on the asset page and list, a **Down now** filter, and an **Assets down now** tile on the dashboard.
- **Downtime log report**: every stop in a period with the hours stopped during the asset's running time.
- **Asset › Parts tab**: the asset's spare parts with quantity and a note, edited by people who can edit assets;
  **Copy from another asset** adds the other asset's parts (a part already listed keeps its quantity).
- **Part › Used on**: the assets whose spare-parts list has the part. A part on such a list can't be deleted.
- **Parts of this asset first**: planning or issuing parts on a work order lists the asset's spare parts first, with
  the quantity from its list.
- **Import**: a new **Asset parts** sheet (asset number, part number, quantity, note); the rows given for an asset
  become its whole list, as with PM parts. The Assets sheet gains "Runs hours a day" and "Runs on".

### Changed
- **Asset reliability report**: breakdowns are the stops that began in the period; downtime, MTBF and availability
  count only each asset's running time, in the organization's time zone. Work completed the old way ("Asset was
  down" with hours typed and no stop) still counts on its completion day, unless it was done while the asset had a
  stop, which already counts those hours. Breakdown work orders where the asset was not down no longer count as
  breakdowns. MTBF now shows one decimal.
- **Failure analysis report**: work orders that share one stop count its downtime once.
- **Completing a work order with a stop**: "Asset was down" and the downtime hours come from the downtime log and
  can't be typed over.

## [0.7.2] - 2026-11-21

0.7.1 was built but never went live: its automatic checks failed on a slow test machine (5,000 locations took 32 s
against a 20-second target). 0.7.2 brings 0.7.1's change together with the fix.

### Fixed
- **Import speed**: a sheet of new locations no longer slows down with the square of its size (5,000 locations: about
  10 s → under 2 s on the test machine), and automatic asset numbers for an import are taken in one go (5,000 assets:
  about 5 s → 3 s). Numbers set aside for rows that turn out to be problems are given back, so numbering has no gaps.

## [0.7.1] - 2026-11-21

### Changed
- **Nobody waits for someone else's unsaved work.** When the app starts, it makes sure the database reads the last
  saved version of a record instead of waiting while another person's change, or an import check, is still in
  progress (SQL Server's READ_COMMITTED_SNAPSHOT). Databases CMX created already work this way; a database that
  doesn't is switched over once, which ends other open connections for a moment (anyone using CMX right then
  retries once).

## [0.7.0] - 2026-11-21

Customers who never used 4CSQL can load their own data from Excel.

### Added
- **Settings › Import** (administrators): load or update locations, assets, parts and stock, people, suppliers and PM
  from one Excel workbook (or a CSV file for one sheet).
  - **Download empty template**: every sheet with its headings, plus a Help sheet listing the columns, which are
    required and the allowed values. In each person's language.
  - **Download current data**: the organization's records in the same layout, with codes. Fix them in Excel and
    load the file again.
  - **Check file** shows what an import would do before anything is saved: new rows, changed rows (each change
    field by field), unchanged rows and problems with their reasons. **Import** then saves the good rows and skips
    the rest; **Download problem rows** gives those rows back with the reason beside each.
- Sheets: sites, locations, categories, trades, part groups, suppliers, stores, assets (custom fields too), people,
  parts, stock, PM tasks, PM steps, PM parts and PM schedules. Headings and fixed values work in English or Arabic.

### How it behaves
- Rows are matched by code: a new code adds a record, a known code updates it. Nothing is deleted (set Active to
  No instead), and a blank cell keeps the current value.
- An imported record is the same as one made on screen: asset numbering, location paths, PM due dates, stock
  ledger entries and "created/updated by".
- Unknown category, trade and part group codes are added and listed in the preview; any other unknown code makes the
  row a problem.
- The opening stock quantity is used only for stock that is new; after that, quantities change through a stock take.
- Steps and parts listed for a PM task replace that task's list. Meter-based PM, PM rounds and "every Nth" tasks
  are still set up on screen.
- Limits: 10 MB per file and 5,000 rows per sheet; a bigger load is split over several files. Old `.xls` files must
  be saved as `.xlsx` first.

## [0.6.0] - 2026-11-21

CMX speaks Arabic, with screens that read right to left.

### Added
- **Arabic**: every screen of the cloud app and the technician app in Arabic, laid out right to left (menus, tables,
  forms, the planning board, dialogs, arrows). Dates use Arabic month names; digits stay 0–9 and codes stay as they are.
- **Each person picks their language**: from the menu under their name, on the sign-in page, or on the technician app's
  Sync page. Whoever hasn't picked one uses the organization's language.
- **Organization language** (Settings › Organization): the language for people who haven't picked one and for orders sent
  to suppliers. An organization set up in Arabic starts in Arabic; someone who signs in in Arabic keeps it.
- **Arabic names for renamed terms** (Settings › Terminology): the site, location and asset levels have an Arabic name
  beside the English one.
- **In Arabic from the server too**: error and check messages, report titles, columns and totals, PM schedule wording
  ("كل 3 أشهر"), and e-mails, which each person gets in their own language (a supplier gets the order in the
  organization's language).
- **Android app**: the "no connection" page is in English and Arabic.

### Notes
- The Arabic wording is formal and follows the terms 4CSQL used. A native speaker should look it over; the text lives
  in `web/src/locales/ar.json` and `server/FourC.Cmms.Api/Localization/ar.json`.
- In Arabic, amounts show the currency code when its sign mixes Latin letters ("USD" rather than "US$"); Arabic signs
  such as "ج.م." stay. Charts keep their usual direction.

## [0.5.6] - 2026-11-21

Clean-ups under the hood, and one real fix found by the new tests.

### Fixed
- **PM tasks**: saving a task that has parts again (for example after renaming it) no longer fails with "changed by
  someone else".
- **Devices**: an administrator looking at their own devices under Settings › Users sees which one is "This device".
- **Files**: a photo or attachment whose record couldn't be saved is removed again instead of being left in storage; an
  upload with one file over 25 MB stores none of them.
- **Deadlines**: the end of a day is also right in time zones whose clocks jump forward over midnight.

### Changed
- Records of handled phone changes are kept for 90 days, then removed.
- The work order page loads planned parts' stock with two queries in all, instead of two per part.
- Android: test builds have their own app id (they install beside the real app); the print and save helpers only work
  on the cloud app's own pages; releases check the APK is signed with the release certificate.
- CI also runs the web app's unit tests and the Android app's checks on every push.
- The deploy summary shows both web addresses and whether e-mail is on; the server builds without warnings.

## [0.5.5] - 2026-11-21

Small fixes people notice, left over from earlier releases.

### Fixed
- **Technician app**:
  - The job list is only downloaded again when something changed (less data on weak signal).
  - "Log hours before completing" is met by anyone's hours on the job, as in the office (it used to want your own).
  - The app asks the phone's browser to keep its saved jobs and waiting changes, so they aren't cleared after a long
    break (Safari clears site data after 7 days otherwise).
- **Android app**: pinch to zoom; downloads and saved files are filed under the right kind of file.
- **Parts**: a quantity that would be saved as 0 (more than three decimals) is refused. When issuing or transferring, an
  expired or short batch is said before the "Issue anyway?" question about reserved stock.
- **Importer**: repeated PM parts rows that are added together are no longer reported as skipped.
- **E-mail**: a pause between batches when many e-mails are waiting; addresses that can't be sent to (for example two
  addresses in one field) are left out instead of failing again and again, and "Send to supplier" says so.
- **PM**: a due date no longer lands on a non-working day (a "whole month" ends on the month's last working day).
- **Work orders**: two checklist steps ticked at the same moment no longer clash when work starts automatically.

## [0.5.4] - 2026-11-21

Twelve more small fixes left over from earlier releases.

### Fixed
- **Targets met report**: finished work imported without a completion or decision time is no longer counted as missed.
- **Technician app**:
  - Hours can only be logged for the last 30 days (the date picker and the server agree).
  - The 30-day sign-in now counts from the last time the app was used (it used to renew only every 15 days or so).
  - Scanning a label of an asset on another site opens it in the full app when there is signal, instead of saying it
    isn't on the phone. A part's number or barcode opens the part. Leaving the scan page while the phone asks for camera
    permission no longer leaves the camera on.
  - A change that has just been sent no longer looks undone until the next refresh.
  - When the jobs can't be refreshed for a reason other than missing signal (for example, the account isn't linked to an
    employee), the app says why.
  - An empty photo is called empty, not "larger than 10 MB".
  - The Android app's "Can't reach CMX" page also covers the server being briefly unavailable.
- **Printing a work order** no longer waits forever when an image doesn't load.
- **Parts**: a part used only on deleted work orders or PM tasks can now be deleted.
- **Exports** no longer repeat a field when two shown columns both carry it (parts, purchase orders).
- **PM**: "Generate next now" waits until schedule changes are saved, so they aren't lost; the PM rules hint says that
  work started by a meter reading doesn't follow the rules.

## [0.5.3] - 2026-11-21

### Changed
- **The app is now called CMX** (was 4C CMMS): the web app's title and header, the sign-in page, the technician view,
  the Android app's name under its icon, and e-mails. E-mails come from "*organization* via CMX" (just "CMX" when the
  organization has that name). New APKs are named `CMX-x.y.z.apk`.
- Nothing else changes: the Android app updates over the old one as before and keeps you signed in.

## [0.5.2] - 2026-11-20

### Changed
- **New web address: https://cmx.cworks.com.eg.** E-mail links and newly printed QR labels use it. The old
  `dxvjhwlc6echh.cloudfront.net` address keeps working, so bookmarks and labels already printed still open.
- **Android app** opens the new address. Before updating, technicians should let the app finish sending any changes
  still waiting; after updating, they sign in once more.
- Deployment: the AWS stack takes the app's own domain and its certificate from the repository variables
  `CMMS_DOMAIN` and `CMMS_DOMAIN_CERTIFICATE_ARN` (see docs/DEPLOY_AWS.md).

## [0.5.1] - 2026-11-20

Small fixes left over from 0.0.2–0.5.0.

### Fixed
- **Planning board**: Undo after moving a person off a job puts back their planned hours, and the Undo button can only
  be clicked once. Cards show the job's status.
- **Targets editor**: choosing days before typing a number no longer jumps back to hours, and decimals such as 1.5 days
  can be typed (1.5 days used to show as 36 h).
- **Exports**: the work order and request deadline columns come out as separately named columns (Due, Due date and
  time, Completion, Response) instead of several columns all called "Due".
- **Technician app**: a hold note sent for a job that is already on hold is kept as a comment. Completing a job that was
  already completed no longer claims notes were added, and completing again after a refusal doesn't send the same
  signatures twice.
- **Assets**: bulk changes use the same bar as the other lists, with the same limit of 500.
- **Settings › Notifications**: quick clicks on several switches no longer undo each other, saving the Organization tab
  no longer puts back old e-mail settings, and Cancel in your own e-mail settings throws away unsaved changes.
- **Alert bell**: the low-stock count leaves out inactive parts.
- **Work order filters**: changing the site clears the asset and person filters, and an asset in the page address
  shows its name in the asset filter.
- "1 work order created" (was "1 work orders created").
- A very far "created to" date in the work order filter no longer gives a server error.

## [0.5.0] - 2026-11-20

Response and completion targets per priority, and a planning board. Nothing changes for an organization until someone sets
targets (Settings › Organization), apart from due dates now meaning "by the end of that day". See
[docs/PLANNING_AND_TARGETS.md](docs/PLANNING_AND_TARGETS.md).

### Added
- **Targets by priority** (Settings › Organization): *respond within* and *complete within*, in hours or days, for
  each priority. New requests and work orders get their deadlines from them, counting every hour. A deadline typed on
  a job always wins; changing a target never moves deadlines already set.
- **Due date and time** on work orders. Lists show "due in 3 h", "2 h late" or "done in time", in orange when due soon
  and red when late; a *Late* filter on work orders and a *Late* tab on requests.
- **Responses**: a request is answered when it is approved or rejected; a work order when work first starts (In
  progress, On hold, a ticked step or logged hours — the phone's time for offline work). Work orders and requests show
  their response deadline and whether it was met.
- **Dashboard**: late work, due soon, and waiting for a response. The alert bell and the backlog report use the due
  time.
- **Report "Targets met"** (Reports › Work): responses and completions met per month or per priority.
- **Planning board** (Maintenance › Planning): week or month, by technician or by asset. Drag a card to another day or
  person (with Undo); each person's day shows planned hours against their working hours (red when over); trays for
  work from earlier days and work without a date; upcoming PMs as dashed cards with *Generate now*.

### Changed
- A date-only due date means the end of that day in the organization's time zone; existing due dates were filled in
  that way. **Check Settings › Organization › Time zone** (now a list): if it was left on UTC, deadlines are an hour
  or two off.
- Approving a request: leave the due time empty to use the priority's target (counted from when the request was
  raised, even if you change the priority); *Use the requester's date* fills in their "Needed by".
- The job card prints the due date and time; the phone app shows the time when a job is due at a time of day.

## [0.4.1] - 2026-11-20

Found in the 0.4.0 phone check: with no signal, the full app's work order page showed "Failed to fetch".

### Fixed
- **No connection is now said plainly.** When the full app can't reach the server it says "No connection. Check your
  signal and try again." instead of the browser's "Failed to fetch", and an orange *You're offline* bar explains that
  the full app needs a connection (with a link to the technician view, which keeps working offline).
- **The technician view notices at once when the phone loses its network** (airplane mode): it shows *Offline* and
  hides the links into the full app (*Full app*, *Issue parts*, *New work order*) instead of waiting for the next sync
  attempt. The Android app now has permission to see the network status, which it needs for this.

## [0.4.0] - 2026-11-20

The technician app. Technicians on plant floors, in basements and at remote sites can do their jobs on a phone with no
signal; everything they do is sent when the phone is back online. See [docs/TECHNICIAN_APP.md](docs/TECHNICIAN_APP.md).

### Added
- **Technician view** at `/tech` (the Android app opens it). *My jobs* shows the open work orders assigned to me, kept
  on the phone. On a job: tick checklist steps and enter readings, log hours, add photos (camera or gallery) and
  comments, start, put on hold, and complete it with my signature and, if wanted, the customer's or supervisor's.
  Works the same with or without a connection.
- **Sync** page: what is waiting to be sent, what was refused and why, *Refresh now*, and *Apply mine anyway* when an
  office user changed the same checklist step in the meantime. A change is never sent twice, and a phone that stays
  offline keeps its changes (even if the app is closed) until it reconnects.
- **QR scanning** in the technician view: scan an asset or location label (or type its number) to see its open jobs,
  enter a meter reading or raise a request, also offline.
- **QR labels** for assets, locations and parts: *Print labels* on the asset and parts lists (select rows first; needs
  edit permission) and on a location (with or without everything below it). An A4 sheet of 3 × 8 labels with the QR
  code, number and name. A label scanned with any phone camera opens the record after signing in.
- **Signed-in devices**: *Signed-in devices* in the user menu lists my phones and browsers, with *Sign out* and *Sign
  out all other devices*; administrators can do the same for any user (Settings › Users). A signed-out device stops
  working within a minute.
- **Signatures** captured on completion are shown on the work order and printed on the job card.
- *Technician view* in the user menu for accounts linked to an employee.
- **Sign out** in the technician view. Signing out (there or in the full app) removes that person's jobs from the
  phone; their unsent changes stay on it until they sign in there again, and are never sent under someone else's name.

### Changed
- On the Android app and in the technician view, *Remember me* keeps you signed in for 30 days, so a phone that is
  offline for days can still send its changes. Office browsers are unchanged.
- A technician view that has had no contact with the server for 30 days locks until you sign in again.
- Phones signed in before 0.4.0 keep their 12-hour sign-in: sign out and in again once to get 30 days.

## [0.3.1] - 2026-11-20

The first step of the technician app (0.4.0): the Android app can open without a connection.

### Changed
- **The Android app opens through a technician start page** that is kept on the phone. With a connection it goes
  straight on to the full app, as before. With no connection it opens from the phone's copy and says
  "Offline check passed" instead of "You're offline". Office browsers are not affected: only pages under `/tech` are
  kept on the device.
- **The Android app can use the camera** (asked the first time it's needed), for QR scanning and photos in 0.4.0. The
  start page has a *Test the camera* button.

### How to check on a phone
1. Install this APK and open it once with a connection (it goes on to the full app).
2. Turn on airplane mode, close the app completely and open it again: it should show *Offline check passed* within a
   few seconds.
3. Tap *Test the camera* and allow it: the camera picture should appear.

## [0.3.0] - 2026-11-20

Planned parts. List the parts a job needs before anyone goes to the store, keep that stock for the job, and see what is
really available. Nothing changes for an organization until someone plans parts.

### Added
- **Planned parts on work orders** (Parts tab): part, store and quantity, with what has been issued, what is still
  reserved and any shortage. The store defaults to the one on the work order's site with the most available stock (or a
  central store on another site). When stock can't cover every job, the job due earliest gets it first; later jobs
  show "short". Completing, closing or cancelling a work order releases what it still reserves; reopening brings it back.
- **Issue anyway?** Issuing or transferring stock that another job has reserved asks first and lists the work orders
  that would go short. The job due first never gets asked when it takes its own parts.
- **Planned hours per technician** (Labour tab) and a **planned against actual cost** table (Costs tab) for labour,
  parts and the total. Without planned hours, planned labour uses the work order's estimate.
- **Parts lists on PM tasks.** Every work order generated from the task arrives with its parts planned and reserved
  (multiplied by the number of assets on a round).
- **Estimated cost per visit** on PM schedules, and per row on the PM forecast with the total.
- **Reserved and available stock** on the part page, which also lists the open work orders holding the part; the parts
  list has an *Available* column (and *Reserved*, hidden by default).
- The job card prints the planned parts with a column for what was used.
- Duplicating a work order copies its planned parts and planned hours.
- The 4CSQL importer brings in PM parts lists (`checklistInv`).

### Changed
- **Re-order checks use available stock** (on hand less what open work has reserved): the parts list's *below re-order
  level* filter, the alert bell, the purchase proposal and the *Stock below re-order level* report. The proposal also
  orders enough to cover planned work beyond stock and open orders, even where no maximum level is set. With nothing
  planned, every figure is as before.
- A part that is planned on a work order or PM task can't be deleted; remove it from them or mark it inactive.

## [0.2.0] - 2026-11-20

The list toolkit: work orders, work requests, PM schedules, parts, purchase orders and assets now share the same tools.

### Added
- **Columns:** show or hide columns on every one of these lists. Your choice is saved with your account, so it follows
  you to any browser or phone.
- **Saved views:** save a list as a named view (its filters, tab, sort, page size and columns), update, rename or
  delete it, and mark one view per list to open by default when you open the list without filters. Views are personal.
- **Filter chips** under the filters show each active filter in words; the × removes it.
- **Export to Excel (.xlsx) or CSV** from every list: all rows that match the filters (up to 10,000), with the columns
  you show, in the same order and with the same titles. In Excel, dates are dates and numbers are numbers.
- **Bulk actions** on ticked rows (up to 500 at a time). Rows that can't change are listed afterwards with the reason:
  - work orders: change status (with the same rules as one at a time, including the completion rules), set priority,
    add technicians (they get the usual e-mail);
  - PM schedules: pause and resume (resuming starts the schedule again from today);
  - parts: mark active or inactive;
  - assets: status, criticality and category, as before.
- New columns you can switch on: work order type, trade, site, location and completed date; request type, site,
  location, asset and needed-by date; PM site, last generated and open work orders; part manufacturer, group,
  critical and status; purchase order site, requester and number of lines.
- The work request list has a search box, a site filter and sortable columns.

### Changed
- The PM schedule list keeps its filters in the address, like the other lists, so it can be bookmarked and saved.
- The asset export follows the columns on screen. Called without columns (for example from a script), it now lists
  every field under its field name instead of the old fixed headings.
- Exports hold up to 10,000 rows; the asset export used to go up to 50,000. The export menu says when more rows match.
- The asset list's column choice moves from the browser to your account (carried over automatically the first time).

## [0.1.0] - 2026-11-19

E-mail notifications. They are **off** for every organization until an administrator switches them on in
Settings › Notifications, and the server needs a sending address first (see *Sending e-mail* in
[docs/DEPLOY_AWS.md](docs/DEPLOY_AWS.md)).

### Added
- **E-mail notifications** for the moments that matter:
  - new work requests to the people who review them;
  - the requester when a request is approved (with the work order number), not approved (with the reason) or done;
  - technicians when work or PM work is assigned to them, and when parts ordered for their job arrive;
  - whoever created a work order when it is completed;
  - approvers when an order within their approval limit is submitted, and the buyer when it is approved or returned.
  Nobody gets an e-mail about something they did themselves, and nobody gets the same e-mail twice. Replies go to the
  person who acted.
- **Send to supplier** on approved purchase orders: e-mails the whole order, with every line and the totals.
- **Settings › Notifications**: switch e-mail on, choose which e-mails go out, send yourself a test e-mail and read the
  e-mail log (sent, waiting or failed, with the reason).
- **Your own e-mail settings** in the user menu: each person can switch off the e-mails they don't want.
- E-mails are queued with the change that causes them and sent in the background within about a minute; a failed
  e-mail is retried up to five times and never holds up anyone's work.
- **Amazon SES** on AWS (the deployment creates the sending identity for your domain and shows its DNS records), or any
  SMTP server. Local Docker runs include a test mailbox at http://localhost:8025.
- While public sign-up is open, only organizations the server's operator lists may send e-mail, so a stranger can't
  send mail from your domain.

## [0.0.2] - 2026-11-19

Quick wins from the DimoMaint comparison. New rules are **off** until an administrator switches them on in
Settings › Organization, so nothing changes for existing organizations on its own.

### Added
- **PM generation rules:** don't generate PM work for assets that are under repair, inactive or in storage (you
  choose which); move PM work that falls on a non-working day to the next working day while the schedule keeps its
  dates; don't generate new PM work while the previous work order is still open. An occurrence is only skipped once it
  falls due: work generated ahead (lead time, Generate now) waits until then. Skipped and waiting occurrences are listed
  with the reason in the PM preview.
- **Completion rules:** require labour, every checklist step ticked, or a failure code on breakdown work before a work
  order can be completed.
- **Work starts automatically:** logging labour or ticking a checklist step on an Open work order moves it to In
  progress, with the reason in its history.
- **Job card:** print any work order as a job card with its checklist, blank rows for labour and parts, completion
  lines and signature lines.
- **Duplicate a work order** with its checklist, assignees and asset (dates, status and bookings are not copied).
- **More work order filters:** location (with sub-locations), asset, assignee, created and due date ranges, and
  source (from PM, from a request, raised directly).
- **Alert bell** in the header: overdue work orders (and how many are yours), requests waiting for triage and parts at
  or below re-order level, each opening the filtered list.
- **Generate now:** create the next PM work order straight from the forecast or the schedule page.

## [0.0.1] - 2026-11-19

### Security
- **Attachments can no longer run script in the app.** An uploaded SVG (or other file a browser treats as a page)
  opened from an attachment ran its script as the signed-in user, in the web app and in the Android app. Only photos
  (PNG, JPEG, GIF, WebP, BMP, AVIF) and PDFs now open in place; every other file, SVG included, is downloaded. All
  attachment responses forbid script (`Content-Security-Policy`), and everything except PDFs shown in place is also
  sandboxed. Files uploaded before this fix are covered too.
- The stored type of an uploaded file now follows its file extension instead of what the browser reported.

### Changed
- **Release tags come from GitHub.** After a release deploys, the deploy workflow tags the commit `vX.Y.Z` itself,
  so a release needs only a push of `main`; `scripts/release.sh` no longer tags and refuses a version already tagged
  on GitHub.

## [0.0.0] - 2026-11-19

The first numbered release: everything built so far.

### Added
- **Platform:** organizations (tenants), users, roles and permissions, audit trail, file attachments, settings and
  terminology.
- **Locations:** sites and an unlimited-depth location tree.
- **Assets:** hierarchy, categories, custom fields, warranty, financials, transfers, photos and documents, bulk edit,
  CSV export.
- **People:** employees and contractors with trades, rates and sites; trades; failure codes.
- **Work requests:** request, triage, approve into a work order or reject; duplicate and warranty checks.
- **Work orders:** full workflow, assignees, task checklists, labour and other costs, completion details, downtime,
  activity feed and files.
- **Preventive maintenance:** PM tasks and schedules on an asset, a location or a **round of several assets** (one
  work order per cycle with the checklist per asset); fixed interval, nth weekday, fixed date and meter-based
  schedules; multiple PM; preview, automatic generation and forecast; meters and readings. Checklist steps record a
  reading and remarks.
- **Inventory:** stores, part groups, parts with store levels, alternates, shelf-life batches; receive, issue, return,
  adjust, transfer and stock take; moving average cost.
- **Purchasing:** suppliers, purchase orders with approval limits, currencies, tax, partial receipts, re-order
  proposal, printable PO.
- **Reports:** 14 reports with KPIs, charts, CSV export and print.
- **4CSQL importer:** locations, assets, people, work history, PM (including multi-asset and section PMs), PM step
  results, meters, inventory and purchasing; verified on 4CSQL 6.108.1.1 with three customer databases.
- **Deployment:** Docker image, GitHub Actions CI, AWS (ECS Fargate, RDS for SQL Server, S3, CloudFront) live in
  eu-west-2, Azure templates prepared.
- **Android app:** an app shell that opens the cloud app, with downloads, file exports, printing, the back button and
  an offline message.
- **Versioning:** this changelog, the `VERSION` file and `scripts/release.sh`.
