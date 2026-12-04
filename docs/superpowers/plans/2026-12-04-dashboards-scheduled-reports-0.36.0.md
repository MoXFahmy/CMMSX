# CMX 0.36.0 Operational Dashboards and Scheduled Reports Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A maintenance manager builds a dashboard without help and gets it by e-mail every Monday. Alongside it:
- saved and shared reports;
- KPI trends;
- a read-only BI feed;
- a bulletin board.

**Architecture:** everything builds on the 25 existing reports and the home cards.
- `ReportRunner` is pulled out of the report endpoint, with relative periods. Saved reports, dashboard widgets, KPI trends, schedules and the feed all call it, or match its figures under test.
- Each scheduled e-mail is rendered as its recipient (`AsPerson`) and queued per recipient with an Excel attachment.
- New server code goes in `server/FourC.Cmms.Api/Features/Dashboards/` (namespace `FourC.Cmms.Api.Features.Dashboards`). Entities go in `server/FourC.Cmms.Core/Dashboards/`.

**Tech Stack:**
- ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server, MailKit/MimeKit, AWS SES v2.
- xUnit + `SkippableFact` + `ApiFixture`.
- React 19 + Mantine 8 (+ @mantine/charts) + react-query + Vitest (no DOM: `renderHtml`).

**Spec:** `docs/superpowers/specs/2026-12-04-dashboards-scheduled-reports-0.36.0-design.md`, decided under the owner's go-ahead of 4 Dec 2026. "§N" means the spec's section "The design" §N; read the spec before any task. Plan against main `8696ef7` (Release v0.34.1) plus the spec commit `0d6b6dd`.

**Build method:** subagent-driven (the owner's go-ahead: build, then release on green).

## Global Constraints

- **Where things are:**
  - Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/dashboards-0.36.0`, branch `feature/dashboards-0.36.0`.
  - Helpers `H=/Users/mohamedfahmy/Projects/cmx-helpers`, always with `WT=$WT`.
- **Commands:**
  - Server tests: `WT=$WT $H/cmx-test "FullyQualifiedName~<Class>"`.
  - Migration: `WT=$WT $H/cmx-ef <Name>`.
  - Web tests: `WT=$WT $H/cmx-web <filter>`.
- **How tests run:** never run `npm` or `dotnet` on the Mac. Run one SQL-backed command at a time. Implementers run only filtered tests; the full gate is the controller's.
- **Commits:**
  - Every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - Commit only your own files. Never stash, reset or switch branches.
  - Never print passwords, keys or tokens, and keep the owner's e-mail out of code and docs.
- **Words:** every user-visible text has Arabic, server `Localization/ar.json` and web `ar.json`. No key is repeated in an object (0.34.1 test).
- **Whole-model guards:** every new table passes GuardFilterLiftTests (allowlist with a reason), AuditScopeTests, NameColumnTests, ClientDeletionTests, OrganizationEraser, ArabicCoverageTests and ActivityReviewTests.
- **Numbers agree:** a KPI or feed figure never differs from the report of the same name for the same period and sites.
- **Data scope:**
  - Everything shown or sent goes through the viewer's or recipient's own site filters and permissions.
  - Never `IgnoreQueryFilters()`/`.AllSites()` on tenant data except where the existing patterns already do it (the outbox sender, housekeeping) and in the schedule claim query, which is allowlisted with a reason.
- **Limits (spec C12, C15):**
  - 16 widgets per dashboard;
  - 30 dashboards and 100 saved reports per owner;
  - 50 recipients per schedule;
  - 5 MB per e-mail, 25 MB per run;
  - 10 KPIs per chart, 3–24 months;
  - feed `limit` 1–5000.
- **Names in strings:**
  - permissions `dashboards.manage` and `bulletin.manage`;
  - e-mail event `report.scheduled`;
  - home card types `dashboard` and `bulletin`;
  - menu module `dashboards`.

## Review Focus

1. **A site-limited recipient or viewer.** Every dashboard widget, saved report run, scheduled e-mail, Excel file, KPI and feed row shows only their sites. Tests in Tasks 2, 3, 4, 8 and 9 use a two-site organization with a one-site user.
2. **Schedules run twice or catch up.** Two workers, or two calls to `RunDueAsync`, send once. A schedule overdue by 3 days sends once, and `NextRunAt` lands on the next future occurrence (Task 8).
3. **Things removed under a schedule or widget.** A deleted saved report or dashboard, a recipient who left, an owner who lost `dashboards.manage`, or a role deleted from a share: the schedule pauses with a reason, widgets show "not available", and home cards drop out. Nothing throws (Tasks 4, 6 and 8).
4. **Arabic.** Report titles, column names and summary labels in the e-mail and the Excel file follow the recipient's language, and the HTML table is `dir="rtl"` for Arabic (Task 8).
5. **Time zones and month edges.** A weekly schedule at hour 7 in Africa/Cairo fires at 05:00 UTC (04:00 in summer time, where it applies), and a monthly schedule on day 28 fires in February. Period presets resolve on the organization's date, not UTC (Tasks 1 and 8).

---

### Task 1: Report runner and relative periods

**Files:**
- Create: `Features/Dashboards/ReportRunner.cs`, `Features/Dashboards/ReportPeriods.cs`.
- Modify: `Features/ReportEndpoints.cs` (the endpoint calls the runner; the report functions become `internal static`).
- Modify: `web/src/pages/reports/ReportsPage.tsx` (only if the endpoint needs a `preset` query; see Step 3).
- Tests: `ReportPeriodsTests.cs`, `ReportRunnerTests.cs`.

**Interfaces (produces):**
- `public sealed record ReportChoices(string? Preset, DateOnly? From, DateOnly? To, Guid? SiteId, string? GroupBy, int? Days, Guid? AssetId, int? Year, bool? Components, Guid? CostCentreId, Guid? AssetGroupId)`.
- `public static class ReportPeriods`:
  - `string[] Keys = ["last7","last30","thisMonth","lastMonth","last90","ytd","last12","lastYear"]`;
  - `(DateOnly From, DateOnly To) Resolve(string? preset, DateOnly? from, DateOnly? to, DateOnly today)`.
  - The rules match `web/src/pages/reports/presets.ts`.
  - An unknown preset throws `DomainException("Choose a period from the list.")`.
- `public sealed class ReportRunner(CmmsDbContext db, PermissionService perms)`:
  - `Task<ReportOutcome> RunAsync(Guid userId, string key, ReportChoices c, CancellationToken ct)`.
  - `ReportOutcome` is one of `Ok(ReportResult)`, `NotFound`, `Forbidden`; it throws `DomainException` for invalid choices.
  - The result is already `Localized` for `Translator.CurrentLanguage`.
- `public static ReportResult ReportColumns.Apply(ReportResult r, IReadOnlyList<string>? columns)`:
  - keeps and orders the listed columns, drops unknown keys and row keys outside them;
  - keeps the chart only if its X and every series survive.

- [ ] **Step 1: Write the failing tests.**
  - `ReportPeriodsTests`, a theory with today = 2026-03-15:
    - `last7` → 03-09..03-15; `last30` → 02-14..03-15; `thisMonth` → 03-01..03-15; `lastMonth` → 02-01..02-28;
    - `last90` → 2025-12-16..03-15; `ytd` → 01-01..03-15; `last12` → 2025-03-16..03-15; `lastYear` → 2025-01-01..2025-12-31;
    - fixed from/to are passed through;
    - an unknown key throws.
  - `ReportRunnerTests`:
    - `Runner_matches_the_endpoint_for_every_report`: for each catalogue key that needs no asset, the runner's JSON equals `GET /api/reports/{key}` with the same choices;
    - `Runner_refuses_a_report_without_its_permission` → Forbidden;
    - `Unknown_key_is_not_found`;
    - `Columns_apply_keeps_order_and_drops_chart_when_axis_removed`.
- [ ] **Step 2: Run them; they fail.**
- [ ] **Step 3: Implement.**
  - Move the checks and the switch from the endpoint into `RunAsync`. The endpoint maps the outcome to 200/404/403 and keeps its query parameters, adding `preset`.
  - Every existing report test must still pass unchanged. Run `FullyQualifiedName~Report`.
- [ ] **Step 4: Run the tests; they pass.**
- [ ] **Step 5: Commit** `feat(reports): report runner and relative periods`.

### Task 2: Permissions and saved reports

**Files:**
- Create: Core `Dashboards/SavedReport.cs`; Api `Features/Dashboards/SavedReportEndpoints.cs`; migration `Dashboards0360Saved` via `cmx-ef`, with the `AppendSql` for the permissions (as `NameplatePermission`).
- Modify:
  - `Identity.cs`: constants and `All` entries, "Dashboards" group;
  - `AuthContext.tsx`: `P.dashboardsManage`, `P.bulletinManage`;
  - `CmmsDbContext`;
  - `ApiKeyRules.cs`: read-only areas `/api/saved-reports`, `/api/dashboards`, `/api/bulletin`; closed `/api/report-schedules`;
  - both `ar.json` files.
- Web:
  - `web/src/pages/reports/ReportsPage.tsx`: a "Saved" section; "Save as…", the column picker and "Share" on the report view;
  - new `web/src/pages/reports/savedReports.ts` (API calls and pure helpers).
- Tests: `SavedReportTests.cs`, `DashboardPermissionTests.cs`, `web/src/pages/reports/savedReports.test.ts`.

**Interfaces (produces):**
- Entity `SavedReport { Guid Id; Guid TenantId; string Name; string ReportKey; ReportChoices Choices (JSON); List<string>? Columns (JSON); Guid OwnerUserId; List<Guid> SharedRoleIds (JSON); DateTimeOffset CreatedAt, UpdatedAt }`.
- `static class TargetAccess` with `bool CanSee(Guid userId, IReadOnlyCollection<Guid> userRoleIds, Guid ownerId, IReadOnlyList<Guid> sharedRoleIds)`. Tasks 4 and 8 reuse it.
- Routes `/api/saved-reports`: `GET /`, `GET /{id}`, `POST /`, `PUT /{id}`, `DELETE /{id}`, `GET /{id}/run` (returns `ReportResult`).

- [ ] **Step 1: Write the failing tests.**
  - `DashboardPermissionTests`:
    - both new codes are in `Permissions.All`;
    - Maintenance Manager's defaults include them; Technician's don't;
    - the migration SQL appends both to the role named "Maintenance Manager".
  - `SavedReportTests`:
    - `Owner_saves_and_runs_with_preset`: the run equals the runner for the resolved period;
    - `Shared_role_member_sees_it_others_do_not`;
    - `Sharing_needs_dashboards_manage` → 403;
    - `Report_permission_hides_it_from_list`;
    - `Site_limited_viewer_gets_only_their_site`: a two-site org, a report fixed to the other site returns no rows of it;
    - `Unknown_columns_are_dropped_on_save`;
    - `Hundred_and_first_is_refused`;
    - `Api_key_cannot_write_saved_reports` → 403, and a key can GET.
  - Web: `columnsToSave(all, picked)` keeps report order after moves; `presetLabel` covers every key.
- [ ] **Step 2: Run them; they fail.**
- [ ] **Step 3: Implement** per spec §1 and the API keys part of the shared pieces.
- [ ] **Step 4: Run the tests; they pass.** Use `FullyQualifiedName~SavedReport|FullyQualifiedName~DashboardPermission|FullyQualifiedName~ApiKey|FullyQualifiedName~ArabicCoverage|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~AuditScope`, plus `cmx-web savedReports`.
- [ ] **Step 5: Commit** `feat(reports): saved and shared reports`.

### Task 3: KPI trends

**Files:**
- Create: `Features/Dashboards/KpiCatalog.cs`, `Features/Dashboards/KpiEndpoints.cs`, `web/src/components/KpiTrendChart.tsx`, `web/src/pages/reports/KpiTrendsPage.tsx`, `web/src/pages/reports/kpiTrend.ts`.
- Modify: `App.tsx` (route `reports/kpis`), the reports page link, both `ar.json` files.
- Tests: `KpiTrendTests.cs`, `web/src/pages/reports/kpiTrend.test.ts`.

**Interfaces (produces):**
- `sealed record KpiDef(string Key, string Name, string Unit /* count|percent|hours|money */, string Permission)`; `KpiCatalog.All` holds the 10 keys of spec §2, in that order.
- `sealed class KpiService(CmmsDbContext db, IMemoryCache cache, ITenantContext ctx)`:
  - `Task<KpiTrend> TrendAsync(IReadOnlyList<string> keys, int months, Guid? siteId, DateOnly today, CancellationToken ct)`;
  - `KpiTrend(List<string> Months /* "yyyy-MM" */, List<KpiSeries> Series)`, `KpiSeries(string Key, string Name, string Unit, List<decimal?> Values)`.
- Routes: `GET /api/kpis` lists the visible defs. `GET /api/kpis/trend?keys=&months=&siteId=` returns 400 outside 1–10 keys or 3–24 months, and 403 for a key whose permission the caller lacks.

- [ ] **Step 1: Write the failing tests.**
  - `KpiTrendTests` seeds two months of work, PM, labour, costs and downtime on two sites. For each of the 10 keys, `Kpi_<key>_equals_its_report_for_each_month`: run the named report via `ReportRunner` with From/To = that month and compare against the trend's value.
  - Also:
    - `Backlog_end_counts_open_at_month_end_with_report_boundaries`;
    - `Eleven_keys_is_refused`;
    - `Hidden_key_is_forbidden`;
    - `Site_limited_caller_gets_only_their_site`;
    - `Second_call_within_five_minutes_hits_cache` (count queries with a DbCommand interceptor, or assert the cached instance is returned).
  - Web: `kpiTrend.ts` `axesFor(series)` gives one axis for one unit and two axes for percent with count; `toChartData` pivots months into rows.
- [ ] **Step 2: Run them; they fail.**
- [ ] **Step 3: Implement.** One month-grouped query per KPI over the range (spec §2). Cache key: tenant + `string.Join(",", ctx.SiteIds ?? [])` + branch paths + key + months + siteId + today. 5-minute absolute expiry.
- [ ] **Step 4: Run the tests; they pass.**
- [ ] **Step 5: Commit** `feat(reports): KPI trends`.

### Task 4: Dashboards on the server, and the new home cards

**Files:**
- Create: Core `Dashboards/Dashboard.cs` (entity, `DashboardWidget`, `WidgetTypes`); Api `Features/Dashboards/DashboardEndpoints.cs`; migration `Dashboards0360Boards`.
- Modify:
  - `RoleHome.cs`: `HomeCard.DashboardId`; `"dashboard"` and `"bulletin"` in `HomeCardTypes.All` before `Shortcuts`;
  - `RoleHomes.cs`: `HomeCardInput`, `ValidateHome`, `CleanHome`, `Merge`;
  - the role-home save endpoint in `AdminEndpoints.cs` (~572): the dashboard id must exist in the organization;
  - `/auth/me` merged home: drop dashboard cards the person can't see;
  - `MenuModules.All`: `("dashboards", [Permissions.DashboardView])` after `reports`;
  - `CmmsDbContext`, both `ar.json` files.
- Tests: `DashboardTests.cs`; `RoleHomeTests.cs` (update the 18-card literal to 20); `MenuModules` tests on both sides.

**Interfaces (produces):**
- `Dashboard { Id, TenantId, Name, List<DashboardWidget> Widgets (JSON), OwnerUserId, List<Guid> SharedRoleIds (JSON), CreatedAt, UpdatedAt }`.
- `DashboardWidget`:
  - common: `{ string Id; string Type; string? Title; string Width /* half|full */ }`;
  - nullable settings: `CardType`, `ReportKey`, `ReportChoices? Choices`, `List<string>? Columns`, `string? View /* chart|table|summary */`, `Guid? SavedReportId`, `List<string>? KpiKeys`, `int? Months`, `Guid? SiteId`, `string? Query`, `string? Label`, `string? Url`.
- `WidgetTypes`: `card`, `report`, `saved-report`, `kpi-trend`, `queue`, `link`, `bulletin`. `WidgetTypes.Emailable` = report, saved-report, kpi-trend.
- Routes `/api/dashboards`: `GET /`, `GET /{id}` (widgets the viewer can't see come back with `available: false` and no settings), `POST /`, `PUT /{id}`, `DELETE /{id}`, `POST /{id}/copy`.
- `DashboardAccess.CanSeeAsync(db, userId, dashboardId)`; Task 8 uses it.

- [ ] **Step 1: Write the failing tests.**
  - `DashboardTests`:
    - `Manager_builds_and_shares`;
    - `Viewer_in_role_sees_it`;
    - `Seventeen_widgets_refused`;
    - `Shortcuts_card_refused_in_widget`;
    - `Link_must_be_https`;
    - `Queue_query_is_cleaned_to_known_params`;
    - `Report_widget_for_unseen_report_refused_on_save`;
    - `Viewer_without_report_permission_gets_unavailable_widget`;
    - `Copy_makes_an_owned_private_copy`;
    - `Only_owner_or_settings_manager_edits`;
    - `Thirty_first_refused`;
    - `Api_key_can_read_not_write`.
  - `RoleHomeTests`:
    - `Dashboard_card_needs_an_id`;
    - `Dashboard_card_unknown_id_refused_on_save`;
    - `Merged_home_drops_dashboard_viewer_cannot_see`;
    - `Deleting_a_dashboard_leaves_layouts_and_hides_card`.
- [ ] **Step 2: Run them; they fail.**
- [ ] **Step 3: Implement** per spec §3 and the home pages part.
- [ ] **Step 4: Run the tests; they pass.** Use `FullyQualifiedName~Dashboard|FullyQualifiedName~RoleHome|FullyQualifiedName~MenuModule|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~AuditScope|FullyQualifiedName~ArabicCoverage`.
- [ ] **Step 5: Commit** `feat(dashboards): dashboards and dashboard home cards`.

### Task 5: Bulletin board

**Files:**
- Create: Core `Dashboards/BulletinPost.cs`; Api `Features/Dashboards/BulletinEndpoints.cs`; migration `Dashboards0360Bulletin`; `web/src/pages/settings/BulletinSettings.tsx` (manage page); `web/src/components/BulletinList.tsx` (used by the home card and the widget).
- Modify:
  - `CmmsDbContext`: site filter `e => e.SiteId == null || CurrentSiteIds!.Contains(e.SiteId.Value)`;
  - `web/src/pages/home/cards.ts`: `bulletin` card info (half width, group tools, no permission); `HOME_CARD_TYPES`;
  - home card rendering; settings menu entry (shown with `P.bulletinManage`); both `ar.json` files.
- Tests: `BulletinTests.cs`, `web/src/components/bulletin.test.ts`.

**Interfaces (produces):** routes `/api/bulletin`: `GET /` (active for me, at most 20, pinned first then newest), `GET /all?page=`, `POST /`, `PUT /{id}`, `DELETE /{id}`. The posts are `BulletinPostDto(Id, Title, Body, SiteId, SiteName, RoleIds, StartsAt, EndsAt, Pinned, CreatedByName, CreatedAt)`.

- [ ] **Step 1: Write the failing tests.**
  - `BulletinTests`:
    - `Active_posts_only_started_not_ended`;
    - `Site_post_hidden_from_other_site`;
    - `Role_limited_post_shown_only_to_those_roles`;
    - `Pinned_first_then_newest`;
    - `Site_limited_manager_cannot_post_for_everyone`;
    - `Site_limited_manager_cannot_edit_other_site_post`;
    - `Ends_before_starts_refused`;
    - `Body_over_2000_refused`;
    - `Needs_bulletin_manage_to_post`.
  - Web: `bulletin.ts` `formatBody` keeps line breaks and escapes HTML (no links).
- [ ] **Step 2: Run them; they fail.**
- [ ] **Step 3: Implement** per spec §4.
- [ ] **Step 4: Run the tests; they pass.**
- [ ] **Step 5: Commit** `feat(dashboards): bulletin board`.

### Task 6: Dashboards on the web

**Files:**
- Create in `web/src/pages/dashboards/`: `DashboardsPage.tsx` (list), `DashboardPage.tsx` (view and edit), `widgets.tsx` (one renderer per type), `WidgetForm.tsx`, `dashboards.ts` (API calls and pure helpers).
- Modify:
  - `App.tsx` routes `dashboards` and `dashboards/:id`;
  - `components/menuModules.ts` and `AppLayout.tsx` (menu item);
  - `pages/home/cards.ts` and home rendering: the `dashboard` card renders the dashboard's widgets full width;
  - `pages/settings/RoleHomeEditor.tsx`: pick from dashboards shared with the role;
  - both `ar.json` files.
- Tests: `web/src/pages/dashboards/dashboards.test.ts`, `menuModules.test.ts`, `cards.test.ts`.

**Interfaces (consumes):**
- Task 4 routes;
- Task 2 `GET /api/saved-reports/{id}/run`;
- Task 3 `KpiTrendChart`;
- Task 5 `BulletinList`;
- existing home card components (reused by `card` widgets);
- the work order list's query parser (reused by `queue`).

- [ ] **Step 1: Write the failing tests.** In `dashboards.test.ts`:
  - `moveWidget` up and down at the ends;
  - `newWidget(type)` defaults per type;
  - `validateWidget` messages: https link, 1–10 KPIs, report needs a key;
  - `visibleWidgets` keeps unavailable placeholders in place;
  - the `dashboard` card is in `HOME_CARD_TYPES` and `CARD_INFO` with width full;
  - the `dashboards` module is in the menu list, matching the server literal.
- [ ] **Step 2: Run them; they fail.**
- [ ] **Step 3: Implement** per spec §3 (web). The builder works in Edit mode: add (type picker, then form), remove, up/down, half/full, title, Save. Every table, chart and summary reuses the existing report rendering components (`ReportKpis`, `reportCells`).
- [ ] **Step 4: Run the tests; they pass.** Use `cmx-web dashboards`, then `cmx-web` (all).
- [ ] **Step 5: Commit** `feat(dashboards): dashboard pages and builder`.

### Task 7: E-mail attachments

**Files:**
- Create: Core `Notifications/OutboundEmailAttachment.cs`; migration `Dashboards0360Attachments`.
- Modify:
  - `Infrastructure/Email.cs`: `EmailAttachment`; `EmailMessage.Attachments`; SES Raw when attachments exist; SMTP `BodyBuilder.Attachments`;
  - `Features/EmailSenderService.cs`: load the claimed rows' attachments;
  - `Features/EmailOutbox.cs`: `QueuePerRecipientAsync`;
  - `Features/Housekeeping.cs`: clear attachment content of e-mails sent or failed more than 7 days ago;
  - `CmmsDbContext`, the guard allowlist (reason: e-mails are not site data), `OrganizationEraser`, and the client deletion lists.
- Tests: `EmailAttachmentTests.cs`.

**Interfaces (produces):**
- `public sealed record EmailAttachment(string FileName, string ContentType, byte[] Content)`.
- `EmailMessage(..., IReadOnlyList<EmailAttachment>? Attachments = null)`.
- `internal Task<bool> QueuePerRecipientAsync(CmmsDbContext db, ITenantContext ctx, string eventKey, EmailRecipient to, Func<string, (EmailContent Content, IReadOnlyList<EmailAttachment> Files)> build, string? entityType, Guid? entityId, CancellationToken ct)`:
  - same gates as `QueueAsync`, with `keepActor: true` and no site cover;
  - returns false when a gate drops the recipient;
  - builds in the recipient's language.
- `static byte[] SesRaw.Build(EmailMessage m)` (MimeKit) is public so tests can parse it.

- [ ] **Step 1: Write the failing tests.**
  - `Ses_raw_message_has_html_text_and_xlsx_part`: parse with MimeKit and check the parts, the file name, and that the Arabic subject is encoded.
  - `Message_without_attachments_still_uses_simple_content` (unit, on a request builder).
  - `Queue_per_recipient_respects_opt_out_and_disabled_event`.
  - `Queue_per_recipient_keeps_the_actor`.
  - `Attachment_rows_saved_with_the_email`.
  - `Sender_passes_attachments_to_transport` (a recording sender).
  - `Housekeeping_clears_content_after_seven_days`.
  - `Over_five_mb_is_refused_by_queue` (the caller is expected to fall back).
- [ ] **Step 2: Run them; they fail.**
- [ ] **Step 3: Implement** per spec §5.
- [ ] **Step 4: Run the tests; they pass.** Use `FullyQualifiedName~Email|FullyQualifiedName~Housekeeping|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~ClientDeletion|FullyQualifiedName~OrganizationEraser`.
- [ ] **Step 5: Commit** `feat(email): attachments`.

### Task 8: Scheduled report e-mails

**Files:**
- Create: Core `Dashboards/ReportSchedule.cs`; Api `Features/Dashboards/AsPerson.cs`, `ReportScheduleEndpoints.cs`, `ReportScheduleWorker.cs`, `ScheduleRender.cs` (body and xlsx); migration `Dashboards0360Schedules`.
- Modify:
  - `EmailEvents` (`ReportScheduled = "report.scheduled"`, in `All`);
  - `EmailTemplates.ScheduledReport`;
  - Program/DI: the worker, off when `Email:AutoSend` is false or under tests;
  - the web: `web/src/pages/reports/ScheduleDialog.tsx`, `SchedulesPage.tsx` (route `reports/schedules`), and the "Send by e-mail…" buttons on saved reports and dashboards;
  - both `ar.json` files;
  - the notification settings list on the web, if it lists events.
- Tests: `ReportScheduleTests.cs`, `web/src/pages/reports/schedule.test.ts`.

**Interfaces (produces):**
- `ReportSchedule`:
  - target: `Guid? SavedReportId`, `Guid? DashboardId`;
  - timing: `ScheduleFrequency Frequency /* Daily=1, Weekly=2, Monthly=3 */`, `DayOfWeek? DayOfWeek`, `int? DayOfMonth`, `int Hour`;
  - people and state: `List<Guid> RecipientUserIds`, `Guid OwnerUserId`, `bool Active`;
  - run record: `DateTimeOffset NextRunAt`, `DateTimeOffset? LastRunAt`, `string? LastResult`;
  - also `Id`, `TenantId`, `CreatedAt`, `UpdatedAt`.
- `static DateTimeOffset ScheduleClock.Next(ReportSchedule s, TimeZoneInfo zone, DateTimeOffset after)`: the first occurrence strictly after `after`.
- `sealed class AsPerson(IServiceProvider sp)` with `Task<AsyncServiceScope> CreateScopeAsync(Guid tenantId, Guid userId, CancellationToken ct)`. The scope's `ITenantContext` is a `FixedTenantContext` with the user's sites and branch paths, from the same source the web request uses. The caller wraps the work in `Translator.Use(language)`.
- `ReportScheduleWorker.RunDueAsync(DateTimeOffset now, CancellationToken ct)` returns the number of schedules handled.
- Routes `/api/report-schedules`: `GET /`, `GET /{id}`, `POST /`, `PUT /{id}`, `DELETE /{id}`, `POST /{id}/send-now` (owner only, 5 an hour).

- [ ] **Step 1: Write the failing tests.**
  - `ReportScheduleTests` (Mailpit is not needed; read the `OutboundEmails` rows):
    - `Weekly_monday_7_cairo_next_run_is_utc_correct`;
    - `Monthly_day_28_runs_in_february`;
    - `Daily_next_is_tomorrow_when_hour_passed`;
    - `Recipient_who_cannot_see_target_refused_on_save_with_names`;
    - `Dashboard_without_emailable_widget_refused`;
    - `Run_sends_one_email_per_recipient_with_xlsx`;
    - `Site_limited_recipient_xlsx_has_only_their_site` (open the xlsx bytes and check the rows);
    - `Arabic_recipient_gets_arabic_titles_and_rtl_table`;
    - `Second_run_same_hour_sends_nothing`;
    - `Two_concurrent_runs_send_once` (two scopes, `Task.WhenAll`);
    - `Three_days_overdue_sends_once_and_moves_to_future`;
    - `Deleted_target_pauses_with_reason`;
    - `Owner_without_manage_pauses`;
    - `Recipient_opted_out_is_skipped_and_counted`;
    - `Dashboard_hidden_widget_left_out_with_note`;
    - `Too_large_attachment_sends_note_instead`;
    - `Send_now_goes_to_owner_only_and_is_limited`;
    - `Api_key_cannot_reach_schedules`.
  - Web: `schedule.ts` `describe(schedule)` ("Every Monday at 07:00"); recipient picker filtering (users with an account only).
- [ ] **Step 2: Run them; they fail.**
- [ ] **Step 3: Implement** per spec §6.
  - The claim is one `ExecuteUpdateAsync` with `Where(Id == id && NextRunAt == read)`, and that query is allowlisted.
  - The xlsx uses `TableExport.Xlsx(sheets)`, with sheet names cut to 31 characters, made unique, with `[]:*?/\` removed.
- [ ] **Step 4: Run the tests; they pass.**
- [ ] **Step 5: Commit** `feat(dashboards): scheduled report e-mails`.

### Task 9: BI feed, docs and changelog

**Files:**
- Create: `Features/Dashboards/FeedEndpoints.cs`, `Features/Dashboards/FeedDatasets.cs`.
- Modify:
  - `docs/API.md`: a "Power BI" section with the dataset columns, paging, `modifiedSince`, and an M snippet;
  - `CHANGELOG.md`: `## [0.36.0] - <release date>` covering the release;
  - the help text if a help page lists reports.
- Tests: `FeedTests.cs`.

**Interfaces (produces):** `GET /api/feed` and `GET /api/feed/{dataset}?format=&modifiedSince=&after=&limit=` (spec §7). `FeedDatasets.Columns` is a dictionary of dataset to an ordered column list.

- [ ] **Step 1: Write the failing tests.**
  - `FeedTests`:
    - `Dataset_columns_are_pinned`: one literal per dataset;
    - `Paging_walks_all_rows_once`: limit 2 over 5 rows;
    - `Csv_has_header_and_next_cursor_header`;
    - `Modified_since_filters_where_supported_and_400_where_not`;
    - `Site_limited_key_reads_only_its_site`;
    - `Read_only_key_can_read_feed`;
    - `Dataset_without_permission_forbidden`;
    - `Kpis_monthly_matches_trend_service`;
    - `Limit_outside_1_to_5000_refused`.
- [ ] **Step 2: Run them; they fail.**
- [ ] **Step 3: Implement** per spec §7. The keyset is (CreatedAt, Id), and the cursor is base64url of `ticks:guid`.
- [ ] **Step 4: Run the tests; they pass.**
- [ ] **Step 5: Commit** `feat(reports): BI feed and docs`.

### Task 10: Gate, final review, real-data check, release (controller)

- [ ] The full gate is green.
- [ ] The whole-branch final review (most capable model) runs, with one fix wave and a re-gate.
- [ ] The real-data check on a throwaway copy of MEG and EGA (spec "Real-data check"), with Mailpit for the e-mail.
- [ ] Merge `--no-ff`, then `release.sh 0.36.0` with `RELEASE_DRIVE_DIR`. Push from GitHub Desktop and watch CI, the deploy, `/api/health` and the tag.
- [ ] The rulings report and the owner's checklist go to Drive `00 Development`.
