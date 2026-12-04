# CMX 0.36.0: Operational dashboards and scheduled reports (design)

Status: DECIDED under the owner's go-ahead of 4 Dec 2026. The owner wrote: "then after releasing 0.34.1 go ahead and start full automatically 0.36.0 with your best picks". They picked "0.36.0 dashboards" and "Yes, release on green". No approval stop: every call the owner would normally make is listed under "Calls made for the owner" at the end. Branch `feature/dashboards-0.36.0`, cut from main 8696ef7 (Release v0.34.1).

## Why

The Maximo parity roadmap card for 0.36.0 brings CMX close to Maximo's Operational Dashboards (9.1/9.2), its report scheduling and its KPI manager. Today CMX has:
- role home pages with 18 fixed cards (0.22.0);
- 25 fixed reports, each viewed on screen, downloaded as CSV in the browser, or printed;
- no way to send a report anyone, no saved report choices, no history of a KPI, no feed for Power BI, and no notices board.

The card's own test of done: **"A maintenance manager builds a dashboard without help and gets it by e-mail every Monday."**

## What already exists (and is reused)

- **Home pages (0.22.0).** `Role.HomeLayout` is a JSON list of `HomeCard` (`Type`, plus `Tiles` for shortcuts). `HomeCardTypes.All` lists the 18 card keys. The web keeps `HOME_CARD_TYPES` and `CARD_INFO` (width, group, permissions) by hand, and tests pin both lists. `RoleHomes.ValidateHome(Validator, List<HomeCardInput>)` checks a layout and refuses duplicate card types; it is pure and has no database access. `CleanHome` and `Merge` copy `Type` and `Tiles` only, so a new field must be carried through all three, through `HomeCardInput`, and through `HomeCard`. `/auth/me` returns the merged home. Nine cards read `GET /api/dashboard`; five list cards read the list endpoints.
- **Reports.** `ReportEndpoints.Catalog` holds 25 `ReportDef`s, each with a key, a permission and its `Param`s (range, site, groupBy, asset, year, cost centre, asset group, days). `GET /api/reports/{key}` builds the `ReportArgs` (it uses the organization's today for an open range) and returns a `ReportResult`: typed columns, rows as dictionaries, an optional chart (bar or donut) and summary KPIs. `Localized(...)` translates it for the person's language.
- **Exports.** `TableExport.Xlsx(IReadOnlyList<ExportSheet>)` writes multi-sheet SpreadsheetML by hand; `TableExport.Csv` writes CSV. There is no server PDF renderer.
- **E-mail.**
  - `EmailOutbox.QueueAsync` (EmailOutbox.cs:473) drops the acting user from the recipients unless `keepActor: true`. It builds one body per language group and adds the rows itself, so it has no way to give each recipient their own body or attachment.
  - `EmailOutbox` queues `OutboundEmail` rows in the same save as the change that causes them. The send is gated by: the allowed organizations, the organization's EmailEnabled and DisabledEmails, the person's `EmailOptOuts`, and site cover.
  - `EmailSenderService` claims rows with `LockedUntil` and sends them through `IEmailSender`: `SesEmailSender` uses SES v2 `Content.Simple`; `SmtpEmailSender` uses MailKit with a MimeKit `BodyBuilder`.
  - `EmailTemplates.Layout(...)` renders in the recipient's language.
  - `EmailEvents.All` lists the switchable e-mails.
  - `EmailMessage` has no attachments.
- **Background work.**
  - `PlatformJobs` ticks hourly and daily, with no distributed lock: CMX runs one task, `DesiredCount: 1`.
  - The safe patterns are a conditional update ("claim") or a `LockedUntil` column.
  - A job that reads tenant data runs under `FixedTenantContext(tenantId, userId, name, source, siteIds, branchPaths)`, so the site filters apply as they would for that person. ImportWorker does this.
- **Time.** `Tenant.Settings.TimeZone` is the organization's zone; `Downtime.LocalDay` and `Downtime.Zone` turn UTC into its date.
- **API keys (0.26.0).**
  - A key acts as its service account, with that account's roles and sites, plus a ReadOnly flag.
  - `ApiKeyRules` closes auth, tech, keys, settings/security, settings/data, anonymise and organization exports.
  - Each key is limited to 120 calls a minute.
  - There is no feed endpoint; docs/API.md promises "Power BI nightly".
- **Charts:** @mantine/charts 8.3 on recharts, with `chartColors.ts` and `chartDirection.ts` (RTL).
- **Permissions:**
  - Adding one means: the constant, its `All` entry, `P.x` on the web, the Arabic name, and an `AppendSql` migration for existing organizations (as `NameplatePermission` does).
  - Administrator is the `IsSystem` role, which reads as `Permissions.All` (Infrastructure.cs:119), so it needs nothing. The Maintenance Manager role has every permission except users.manage and settings.manage. In existing organizations, the 0.32.0 migration reaches only roles named exactly "Maintenance Manager".
  - `FixedTenantContext` carries no permissions: a job checks them with `PermissionService.GetAsync(userId)`.
- **Report periods** use UTC day boundaries (`Start(d)`/`End(d)`); only an open end date uses the organization's today. Anything that must agree with a report uses the same boundaries.
- **Whole-model guards:** GuardFilterLiftTests with its allowlist, AuditScopeTests, NameColumnTests, ClientDeletionTests, OrganizationEraser, ArabicCoverageTests, ActivityReviewTests and the locale test. Every new table and every new text passes them.

## Goals

1. **Dashboards.** A person builds a named dashboard from widgets and shares it with roles. Widget types:
   - an existing home card;
   - a report shown as a chart, a table or summary figures;
   - KPI trends;
   - a work queue;
   - a link to a BI page;
   - the bulletin board.

   A role's home page can show a shared dashboard.
2. **Saved reports.** Any of the 25 reports with its choices saved under a name, with chosen columns, its own filters and its own grouping. Kept to oneself or shared with roles.
3. **Scheduled report e-mails.** A saved report or a dashboard, sent daily, weekly or monthly at an hour, to people in the organization. Each recipient gets an Excel file of the data and a readable summary in the e-mail.
4. **KPI trends.** Ten KPIs month by month, up to 10 on one chart, worked out from history with the same code as the reports. They have figures from the first day.
5. **A read-only BI feed** for Power BI and similar tools: flat datasets as JSON or CSV, read with an API key.
6. **A bulletin board.** Notices for the whole organization or one site, optionally for some roles only, with a start and an end. Shown as a home card and a dashboard widget.

Non-goals:
- PDF attachments (see "Calls made").
- A free-form query builder over every table.
- Pinned Ask CMX answers: that part waits for 0.35.0.
- E-mail to addresses outside the organization's people.
- Embedding BI pages in an iframe.
- Live (pushed) dashboard refresh.
- Snapshots of point-in-time KPIs that history can't rebuild.

Anti-goals, which would make 0.36.0 a failure even if it worked:
- **Leaks across sites.** A recipient or viewer sees data from a site or report they can't see in CMX.
- **Repeated or lost mail.** A scheduled e-mail is sent twice, or silently never.
- **Figures that disagree.** A KPI trend or feed shows numbers that differ from the report of the same name.

## Approaches

1. **Build on the existing reports and home cards (chosen).** Dashboards are arrangements of things CMX already computes: home cards, the 25 reports, and the work order list. Saved reports are a report key plus choices. KPI trends call the same report code month by month. Schedules render a saved report or a dashboard as each recipient. Every number has one source, the site filters stay where they are, and the size fits the card's "M, about 2 days".
2. **A general report builder over the data model** (pick any table, fields, filters and groups). This is closer to Maximo's report designer, but needs a safe query layer over about 150 entities, each with its own site filter and permission. It is weeks of work and a large leak risk. It is rejected for 0.36.0.
3. **Hand the dashboards to Power BI** (the feed plus embedded reports). It is cheap for CMX, but fails "builds a dashboard without help": it needs a Power BI licence and skills. It is kept only as the feed (Goal 5).

## The design

### Shared pieces

**Relative periods.** Saved choices must still mean something next Monday, so a saved range is a preset. The keys are the web's existing ones (`web/src/pages/reports/presets.ts`: `thisMonth`, `lastMonth`, `last90`, `ytd`, `last12`, `lastYear`) plus `last7` and `last30`, with the same date rules. A fixed `from`/`to` is also allowed. `ReportPeriods.Resolve(preset, from, to, today)` turns either into dates, with today being the organization's date. A test pins the server rules to the web's for one fixed today. A report with no range parameter ignores the period. The web report page already has the presets; saving keeps the preset key instead of the dates.

**One report runner.** The switch and argument checks in `GET /api/reports/{key}` move into `ReportRunner.RunAsync(db, key, ReportChoices, CancellationToken)`, which returns a `ReportResult` or a refusal (not found, forbidden, invalid). `ReportChoices` holds the period, siteId, groupBy, assetId, year, components, costCentreId, assetGroupId and days. The endpoint, dashboards, schedules, KPI trends and the feed all call it. The endpoint's behaviour and its answers stay exactly as today; the existing report tests prove it.

**API keys.**
- `/api/report-schedules` joins `ApiKeyRules.Closed`: a key never creates mail.
- `/api/dashboards`, `/api/saved-reports` and `/api/bulletin` join the read-only areas: keys may read them but not change them.
- `/api/kpis` and `/api/feed` are open to keys, ReadOnly keys included.

**Rendering as a person.** `AsPerson.CreateScopeAsync(tenantId, userId)` (new) builds a DI scope whose `ITenantContext` is a `FixedTenantContext` carrying that user's id, name, site ids and branch paths, worked out the same way a web request works them out. It also sets `Translator.CurrentLanguage` to the user's language, or the organization's default. Schedules use it for each recipient; nothing else needs it.

### 1. Saved reports

Entity `SavedReport` (tenant-owned, audited):
- `Name` (1–80 characters)
- `ReportKey` (must be in the catalogue)
- `Choices` (JSON `ReportChoices`)
- `Columns` (JSON list of column keys, in order; null = all, as the report gives them)
- `OwnerUserId`
- `SharedRoleIds` (JSON list of role ids; empty = only the owner)
- `CreatedAt`, `UpdatedAt`

Rules:
- **Seeing one:** the owner, or a person in a shared role, sees it. A saved report whose report needs a permission the person lacks is not listed for them.
- **Changing one:** the owner, or a person with settings.manage, may edit and delete it. Sharing needs `dashboards.manage`.
- **Running one:** runs `ReportRunner` with the viewer's own sites. A shared report with siteId X shows nothing extra to someone without site X: the report's own site filter decides.
- **Columns:** chosen columns filter and order the result's columns, rows keep only those keys, and the chart is kept only if its X and series columns survive. Unknown keys in `Columns` are dropped when saving.
- **Limit:** 100 saved reports per owner.

Endpoints, under `/api/saved-reports`:
- list (mine and shared with me);
- get;
- create;
- update;
- delete;
- `GET /{id}/run`, which returns the `ReportResult`.

Each needs reports.view plus the report's permission.

Web: the Reports page gets a "Saved" section on top. The report view gets "Save as…", a column picker (checkboxes in report order, with move up and move down), "Share with roles", and the period presets. Opening a saved report fills the report view with its choices.

### 2. KPI trends

Catalogue `KpiCatalog.All`: key, name, unit, permission, and how it is worked out. Each KPI is worked out by **one query grouped by month over the whole range** (not one report run per month). It uses the report's own rules and its UTC day boundaries. A test per KPI proves that its value for two seeded months equals what the named report shows when run for each of those months. Results are cached in memory for 5 minutes, keyed by tenant, the person's site scope, KPI, months and siteId. So a dashboard with several trends, or a feed call, costs a handful of queries:

| Key | Name | Unit | From |
|---|---|---|---|
| `wo-raised` | Work orders raised | count | wo-throughput, Raised |
| `wo-completed` | Work orders completed | count | wo-throughput, Completed |
| `wo-on-time` | Completed on time | % | wo-throughput, on-time share |
| `backlog-end` | Open work at month end | count | work orders created by the month end and not closed by then (new query, same rules as wo-backlog's open set) |
| `pm-compliance` | PM compliance | % | pm-compliance, by month |
| `breakdowns` | Breakdowns | count | reliability summary (failures) |
| `mttr` | Mean time to repair | hours | reliability summary |
| `downtime` | Downtime | hours | downtime log summary |
| `maintenance-cost` | Maintenance cost | money | maintenance-costs grouped by month |
| `labour-hours` | Labour hours | hours | labor-hours summary |

`GET /api/kpis` lists the catalogue entries the person may see.

`GET /api/kpis/trend?keys=a,b&months=12&siteId=` returns `{ months: ["2026-01", …], series: [{ key, name, unit, values: [number|null, …] }] }`. Its limits:
- 1–10 keys;
- 3–24 months, ending with the current month to date;
- a key the person may not see is refused (403).

Web: a `KpiTrendChart` component (a LineChart, with % and count on separate axes when mixed), used by the dashboard widget. A "KPI trends" page under Reports lets a person pick up to 10.

### 3. Dashboards

Entity `Dashboard` (tenant-owned, audited):
- `Name` (1–80)
- `Widgets` (JSON list of `DashboardWidget`, at most 16)
- `OwnerUserId`
- `SharedRoleIds` (JSON)
- `CreatedAt`, `UpdatedAt`

`DashboardWidget`:
- `Id` (a short string)
- `Type`
- `Title` (optional, at most 60)
- `Width` (`half` or `full`)
- the settings of its type:
  - `card`: `CardType`, one of `HomeCardTypes.All` except `shortcuts`.
  - `report`: `ReportKey`, `Choices`, `Columns`, `View` (`chart` | `table` | `summary`). The table shows its first 10 rows, with "Open report" (the full report view with these choices).
  - `saved-report`: `SavedReportId` and `View`. If the saved report is gone or hidden from the viewer, it shows "This report isn't available to you".
  - `kpi-trend`: `KpiKeys` (1–10), `Months` (3–24), `SiteId` (optional).
  - `queue`: `Query`, a work order list query string, cleaned to the list's own known parameters; at most 10 rows are shown. Rows open the work order, and the widget's "Open list" link opens the list with that query. Actions are the row's existing ones (open). "Assign to me" and the other row actions stay on the list page.
  - `link`: `Label` and `Url` (https only, at most 500), opened in a new tab with `rel="noopener noreferrer"`. This is the "embedded BI link".
  - `bulletin`: no settings.

Rules:
- Every widget is checked on save, and refused with a clear message: unknown type, a missing setting, or a report or card the saver can't see.
- A viewer sees only the widgets they may see. Others show "Not available to you" in place, so the layout doesn't jump. Data always comes from the viewer's own endpoints, with their own sites and permissions.
- Same owner, share and edit rules as saved reports.
- 30 dashboards per owner.

Endpoints, under `/api/dashboards`: list (mine and shared), get, create, update, delete, and `POST /{id}/copy` (copy a shared one to make it one's own). Viewing needs dashboard.view. Creating, editing and sharing need `dashboards.manage`.

**Home pages.**
- A new card type `dashboard` carries `DashboardId` on `HomeCard`, carried through `HomeCardInput`, `ValidateHome` (a dashboard card needs an id), `CleanHome` and `Merge`.
- The role home editor offers the dashboards shared with that role. The role-home save endpoint, not the pure validator, refuses an id that is not a dashboard of the organization.
- At display time the card shows only if the dashboard still exists and the viewer can see it (owner or in a shared role). Otherwise it is left out quietly, like a card whose permission the viewer lacks. Deleting or unsharing a dashboard, or deleting a role, never blocks and never edits layouts.
- On the home page, the card renders the dashboard's widgets in place, full width, with a header that links to the dashboard page.
- At most 1 dashboard card per role layout, and a merged home keeps the first.
- `HomeCardTypes.All` and the web `HOME_CARD_TYPES` both gain `dashboard` and `bulletin`, and the existing card tests are updated.

Web:
- A "Dashboards" menu item (`dashboards` in `MenuModules`, shown with dashboard.view).
- `/dashboards` lists Mine and Shared with me.
- `/dashboards/:id` shows one. It has an Edit mode: add a widget (a type picker, then its settings form), remove, move up, move down, the half/full toggle and a title. Then Save.
- The dashboard page has "Send by e-mail…", which opens the schedule dialog.

### 4. Bulletin board

Entity `BulletinPost` (tenant-owned, audited):
- `Title` (1–120)
- `Body` (1–2000, plain text, shown with line breaks, links not made clickable)
- `SiteId` (null = everyone)
- `RoleIds` (JSON; empty = every role)
- `StartsAt` (default now), `EndsAt` (optional, after `StartsAt`)
- `Pinned`
- `CreatedByUserId`, `CreatedAt`, `UpdatedAt`

Site filter: `e => e.SiteId == null || CurrentSiteIds!.Contains(e.SiteId.Value)`, as for Team and PrintLayout.

New permission `bulletin.manage`: "Post on the bulletin board". Default roles: Administrator and Maintenance Manager, by the same rule as other new permissions.

Endpoints, under `/api/bulletin`:
- `GET /`: active posts for me. Started, not ended, my site or everyone, my role or every role. Pinned first, then newest. At most 20.
- `GET /all`: managers only, with expired posts too, paged.
- create, update, delete: `bulletin.manage`. A manager whose access is limited to some sites (their access has a site list) can post only for those sites, never for everyone, and can change only posts for those sites. A manager with access to every site can post for everyone.

Web:
- the `bulletin` home card;
- the dashboard widget;
- a small "Bulletin board" page (Settings area or menu) to manage posts.

No e-mail or push on posting.

### 5. E-mail attachments

- `EmailMessage` gains `IReadOnlyList<EmailAttachment>? Attachments`, where `EmailAttachment(string FileName, string ContentType, byte[] Content)`.
- `SesEmailSender` sends `Content.Raw` (a MimeKit message written to bytes) when attachments exist, and `Content.Simple` otherwise, as today.
- `SmtpEmailSender` adds them through `BodyBuilder.Attachments`.

Storage: a new table `OutboundEmailAttachment`:
- `Id`, `OutboundEmailId` (cascade delete), `FileName`, `ContentType`, `Content` (varbinary(max)), `Size`;
- tenant-owned through its e-mail, with no site filter. It is listed in the guard allowlist with the reason: e-mails are not site data.

Rules:
- At most 5 MB per e-mail. A larger report sends the summary and a note "The data was too large to attach; open it in CMX" instead of the file.
- `EmailSenderService` loads the attachments of the rows it claimed.
- Each schedule run attaches at most 25 MB in total. Later recipients get the "too large" note instead of the file.
- Housekeeping clears `Content` (sets it empty) for attachments of e-mails sent or failed more than 7 days ago. Realistic report files are well under 1 MB: the reports are aggregates, and the largest list reports top out at 10,000 rows.
- `EmailOutbox` gets an overload for content per recipient: `QueuePerRecipientAsync(db, ctx, eventKey, recipient, Func<string, (EmailContent, IReadOnlyList<EmailAttachment>)> build, …)`. It keeps every gate (allowed organizations, enabled, disabled events, opt-outs, undeliverable addresses), takes `keepActor: true`, and adds the `OutboundEmailAttachment` rows in the same save.

### 6. Scheduled report e-mails

Entity `ReportSchedule` (tenant-owned, audited):
- **Target:** `SavedReportId` or `DashboardId`, exactly one.
- **When:** `Frequency` (`Daily` | `Weekly` | `Monthly`), `DayOfWeek` (weekly), `DayOfMonth` (monthly, 1–28), `Hour` (0–23, in the organization's time zone).
- **To whom:** `RecipientUserIds` (JSON, 1–50, people in the organization only). **Each recipient must be able to see the target itself:** its owner, or in one of its shared roles. Saving refuses anyone else and names them ("Share the dashboard with their role first: …"), so a private saved report can't be mailed to others and the "Open in CMX" link always works.
- A dashboard schedule needs at least one widget that can go by e-mail (`report`, `saved-report` or `kpi-trend`); otherwise saving is refused with "This dashboard has nothing to send by e-mail".
- **Owner and state:** `OwnerUserId`, `Active`.
- **Run record:** `NextRunAt` (UTC), `LastRunAt`, `LastResult` (short text: "Sent to 4", "Skipped 1: no access", "Paused: the report was deleted").

New e-mail event `report.scheduled` in `EmailEvents.All`, so the organization can switch it off and each person can opt out.

Who may schedule:
- `dashboards.manage` schedules what they can see.
- A schedule is listed for its owner and for people with settings.manage, who can pause or delete any schedule.

Worker `ReportScheduleWorker` (a hosted service, a 5-minute poll, off in tests: the tests call `RunDueAsync` directly):
1. Find the active schedules with `NextRunAt <= now`, across tenants, ignoring query filters.
2. For each, **claim** it with one conditional update: `NextRunAt = next occurrence` where `Id = id` and `NextRunAt = the value read`. Zero rows means another run took it, so skip. The claim moves the next run forward before any mail is built. A crash after the claim loses one send and never repeats it; `LastResult` says what happened. The next occurrence is computed from the schedule's own rule after now, so a server that was down for three days sends once, not three times.
3. For each recipient:
   - Skip, and say so in `LastResult`, if the person is inactive, has no e-mail address, can no longer see the target, or lacks reports.view. Permissions come from `PermissionService.GetAsync`.
   - For a dashboard, widgets the recipient can't see are left out of their e-mail, with a line "N parts of this dashboard are not shown to you". If none is left, the recipient is skipped.
   - Otherwise open `AsPerson.CreateScopeAsync(tenant, recipient)`. Render the saved report, or for a dashboard each `report` and `saved-report` widget plus each `kpi-trend` widget's latest values, **as that recipient**.
   - Build the e-mail with `EmailTemplates.ScheduledReport`: title, period, the summary figures, up to 25 rows as an HTML table (right-to-left for Arabic), and "Open in CMX" (the saved report or dashboard link).
   - Attach the Excel file: one sheet for a saved report; one sheet per report widget for a dashboard, with sheet names cut to 31 characters and made unique.
   - Queue it with `QueuePerRecipientAsync` (all the usual gates). There is no site cover, because the content is already rendered within the recipient's own sites.
4. If the target was deleted, or the owner left or lost `dashboards.manage`, set `Active = false` and say why in `LastResult`.

The e-mail's footer says why the person got it, names the schedule's owner, and links to their notification settings, where they can opt out of `report.scheduled`.

Endpoints, under `/api/report-schedules`:
- list, get, create, update, delete;
- `POST /{id}/send-now`: sends to the owner only, to try it. It is limited to 5 an hour per schedule.

Web:
- a "Send by e-mail…" dialog on saved reports and dashboards: frequency, day, hour, recipients picked from the people list (users only), active;
- a "Scheduled e-mails" list under Reports, with the next and last run and their result.

### 7. BI feed

`GET /api/feed` lists the datasets the caller may read. `GET /api/feed/{dataset}` takes:
- `format=json|csv` (default json);
- `modifiedSince` (ISO, optional, where the dataset has a change time);
- `after` (cursor);
- `limit` (1–5000, default 5000).

JSON returns `{ rows: [...], next: "<cursor>|null" }`. CSV returns the rows, with the next cursor in a `X-Next-Cursor` header. Rows are flat and keyed in English, with ISO dates and ids, plus readable names (site, asset, trade). They are the same for every language.

Datasets, each needing its view permission plus reports.view:
- `work-orders`;
- `work-order-labour`;
- `work-order-parts`;
- `assets`;
- `pm-schedules`;
- `stock-levels` (on hand, reserved, value);
- `stock-transactions`;
- `purchase-orders`;
- `kpis-monthly` (every KPI the caller may see for the last 24 months, one row per month and KPI).

**Feed shape** (fixed from release, because Power BI reports are built on it):
- The builder chooses each dataset's columns: ids, readable names, ISO dates, plain numbers, English keys in camelCase. The columns are listed in docs/API.md.
- A test pins each dataset's column list. From release on, columns may be added but never renamed or removed.
- Paging is keyset: a stable order (created time, then Id), with an opaque `after` cursor that encodes the last row's (time, Id).
- `modifiedSince` exists only on datasets whose rows carry a change time; API.md says which.
- `kpis-monthly` uses the same cached KPI code as the trends.

The feed reads through the normal site filters, so a key limited to sites gets those sites only. API keys may read it (ReadOnly keys too); the 120-a-minute limit applies. docs/API.md gets a "Power BI" section: the Web connector with an `Authorization: Bearer` header, the paging, and an M snippet that walks `next`.

### Permissions and migration

- New `dashboards.manage`: "Build, share and schedule dashboards and saved reports".
- New `bulletin.manage`: "Post on the bulletin board".

New organizations get both through the Maintenance Manager role's default rule; Administrator, the system role, has every permission anyway. Existing organizations: an `AppendSql` migration like 0.32.0's adds both to roles named exactly "Maintenance Manager". Renamed or custom roles get nothing, as in 0.32.0: an administrator adds them by hand, and the owner's checklist says so. The migration `Dashboards0360` adds:
- the tables `SavedReports`, `Dashboards`, `BulletinPosts`, `ReportSchedules`, `OutboundEmailAttachments`;
- the indexes: (TenantId, OwnerUserId) on each owned table; (TenantId, SiteId, EndsAt) on BulletinPosts; (Active, NextRunAt) on ReportSchedules.

Every new text has Arabic. Every new table passes the whole-model guards.

## Real-data check

The check runs before release, on a throwaway copy of the local MEG and EGA data:
1. Build a dashboard for a maintenance manager with a backlog card, a PM compliance report, a 12-month KPI trend and a queue.
2. Schedule it weekly to two users, one of whom is limited to one site.
3. Run the worker against Mailpit, the local SMTP.
4. Check:
   - the site-limited recipient's Excel holds only their site's rows;
   - the Arabic e-mail reads right to left;
   - the KPI values equal the reports for the same months;
   - a second run within the hour sends nothing.

## Size

This is bigger than the card's "M, about 2 days". Pulling `ReportRunner` and the period presets out touches every report and the web report page. That is accepted: the go-ahead is for the release as the card describes it. Tasks will be split so that each one stays reviewable.

## Left to the builder

- The exact visual layout of the builder screen and the widget forms. Mantine, as elsewhere.
- How `AsPerson` gets site ids: reuse whatever the web request uses.
- The internal shape of `KpiCatalog` entries, and any cheaper query proven equal to the report's figure.
- Test wording, file placement and task split.

## Calls made for the owner

These are listed for the owner to check:

- **C1. Approach.** 0.36.0 builds on the existing reports and cards (approach 1). There is no free-form query builder. Cost if wrong: a later release adds one.
- **C2. No PDF.** The e-mail carries an Excel file and a readable summary. There is no server PDF renderer, a new one would bring a dependency and Arabic text-shaping risk, and Excel opens everywhere. Cost if wrong: add a renderer in 0.36.x.
- **C3. Who gets e-mail.** Scheduled e-mails go only to people with CMX accounts in the organization, never typed addresses. That way every recipient has sites and permissions to check against, and the "no e-mail to real customers" rule holds. Cost if wrong: a manager without an account needs a read-only user.
- **C4. Each recipient gets their own view.** Every scheduled e-mail is rendered as its recipient, not as the owner, so it never shows a site or report the recipient can't see. Cost: one render per recipient.
- **C5. One send.** A schedule is claimed (its next run moved forward) before mail is built: a crash can lose one send, never repeat it. A server that was down sends the missed schedule once.
- **C6. Trends from history.** KPI trends are worked out from history with the reports' own code, not stored snapshots. They have figures from day one and agree with the reports. Point-in-time KPIs that history can't rebuild, such as stock value, are left out.
- **C7. BI links open in a new tab,** not an iframe. An iframe would need the security headers widened.
- **C8. Queue actions.** The queue widget opens records and the list. Other row actions stay on the list page.
- **C9. Default roles.** The new permissions go to Maintenance Manager, in new organizations and in existing ones with that exact role name. Administrator has every permission anyway.
- **C13. Recipients must see the target.** A schedule's recipients must be able to see its saved report or dashboard: the owner, or in a shared role. Dashboard widgets a recipient can't see are left out of their e-mail.
- **C14. Keys and mail.** API keys can't create schedules (closed), and can only read dashboards, saved reports and the bulletin board.
- **C15. Attachments live in the database** with the e-mail, cleared after 7 days, with at most 5 MB per e-mail and 25 MB per run. The file store would add files that can be left behind when a save fails.
- **C16. KPI queries.** Each KPI is one query grouped by month, proven equal to its report by a test, and cached for 5 minutes.
- **C17. A dashboard card that no longer resolves** (dashboard deleted, unshared, or role deleted) is left out quietly at display time; nothing blocks.
- **C10. Feed shape.** The BI feed is JSON or CSV with cursor paging, not OData.
- **C11. Bulletin posts** are plain text in one language, with no e-mail or push.
- **C12. Limits:**
  - 16 widgets per dashboard;
  - 30 dashboards and 100 saved reports per owner;
  - 50 recipients per schedule;
  - 5 MB attachments;
  - 10 KPIs per chart.
