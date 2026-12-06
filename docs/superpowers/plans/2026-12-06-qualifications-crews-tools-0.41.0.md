# CMX 0.41.0 Qualifications, Crews and Tools Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A bilingual qualification catalogue with person records, files, reminders, a bell count and a report; qualification requirements on work templates, permit types and work orders, checked on every assignment path (permit types block, templates warn) and at permit issue; crews as teams with a lead and a crew type, added to work as one and logging hours once; tools as serial units checked out to a person or a job and back (web and phone, offline), charged to the work order at return, planned on templates and work orders with a shortage warning. An organization that sets nothing up sees no change.

**Architecture:**
- **Entities** in `server/FourC.Cmms.Core/People/Qualifications.cs` (namespace `FourC.Cmms.Core.People`) and `server/FourC.Cmms.Core/Inventory/Tools.cs` (namespace `FourC.Cmms.Core.Inventory`). **Pure rules** in `Core/People/QualificationRules.cs` (validity, states, gaps, job day, reminders) and `Core/Inventory/ToolRules.cs` (hours, due back, charge, shortage, texts).
- **Server code** in `server/FourC.Cmms.Api/Features/Qualifications/` (namespace `FourC.Cmms.Api.Features.Qualifications`: catalogue and records, the lifted load `QualificationRows`, the check `QualificationCheck`, `Crews`, `ReminderNotifier`, the people report) and `server/FourC.Cmms.Api/Features/Tools/` (namespace `FourC.Cmms.Api.Features.Tools`: `ToolDesk` shared by the web routes and `TechActions`, `ToolPlan`, the tool report). The check is called inside `WorkOrderEndpoints.CreateAsync` (two modes) and on every other assignment path; the tool charge is a `WorkOrderCost` row, so every cost figure runs unchanged code.
- **Web** in `web/src/pages/people/` (catalogue, records, crew types, team lead), `web/src/pages/work/` (requirements, chips, banner, tools, crew hours, B2 dialog), `web/src/pages/planning/` (marks, team grouping), `web/src/pages/inventory/ToolsPage.tsx`; the phone in `web/src/tech/`.

**Tech Stack:**
- ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server.
- xUnit + `SkippableFact` + `ApiFixture`; `SafetyRig` (0.40.0) for permit types, requirements and permits.
- React 19 + Mantine 8 + react-query + Vitest (no DOM: `renderHtml`).

**Spec:** `docs/superpowers/specs/2026-12-06-qualifications-crews-tools-0.41.0-design.md`, decided under the owner's go-ahead of 5 Dec 2026.
- "§N" means the spec's section "The design" §N; "Exact values" means that section; "8.N" means "Tests to pin" item N. Read the spec before any task. Its "Builder check" (B1–B2), "Left to the builder" and calls C1–C40 are decided; do not reopen them.
- Planned against the 0.40.0 worktree at b0428c3 (`feature/permits-0.40.0`). The branch `feature/qualifications-0.41.0` is cut from main after 0.40.0 merges.
- The spec's "Real-data check" is the controller's release gate after Task 17 (last section of this plan), not a task.

## Pre-flight (6 Dec 2026)

A read-only scan of this plan against the 0.40.0 worktree (b0428c3) found 22 points (F1–F22). The controller accepted every one with the scan's proposed fix; F2 takes option A, F9 adds `cmx-web-build` to the Global Constraints and to tasks 13–16, and Task 11 stays one task. Where each was folded in:

- **F1** StoredText order tie: Decided list ("List order matters") and Task 5 (`StoredText` edit, `The_stored_forms_do_not_swallow_each_other`).
- **F2** phone return without an id (option A, `OutById == caller`): Decided list ("Phone return offline"), Review Focus 4, Task 10 (`ToolDesk.ReturnWithoutIdAsync`, `A_return_without_an_id_leaves_other_checkouts`).
- **F3** `ToolDesk` saves and catches the index violation itself: Task 10 interfaces and tests (`Two_checkouts_at_once`, `Two_returns_at_once`, `Other_save_errors_still_propagate`).
- **F4** `GuardFilterLift` line drift: Global Constraints ("Allowlist line drift") and Step 4 of Tasks 3, 9, 10, 11.
- **F5** e-mail settings labels for the two new events: Task 13 (locale texts with Arabic, label test); Task 8 points to it.
- **F6** `MakeUnitAsync` refuses tool parts: Task 10 (service, endpoints, `Making_a_unit_of_a_tool_part_is_refused`) and Task 15 (make-unit and register-fitted pickers).
- **F7** phone fit picker lists tool units: Task 16 (`JobUnits.tsx`, `fitCandidates`, tests).
- **F8** asset detail lacks `IsTool`: Task 10 (`AssetEndpoints` detail and serial-unit detail, `The_unit_answers_say_it_is_a_tool`) and Task 15 (`AssetUnits.tsx`, `showCheckouts`).
- **F9** web type-check: Global Constraints (command) and Step 6 of Tasks 13–16.
- **F10** anonymise deletes files after the commit: Task 3 (files, `Anonymising_that_rolls_back_keeps_the_files`).
- **F11** report choices underspecified: Decided list ("Report choices"), Task 12 (interfaces and tests), Task 13 (`ReportsPage.tsx`, `savedReports.ts`, `printFilters.ts`, `rep.cat.People`, tests).
- **F12** schedule warning behind early returns: Task 6 (`WarningsAsync` and the extended `Schedule_edit_warns`).
- **F13** the blocked-exception message translated twice: Decided list ("Person-mode refusal") and Task 5 (exception interface, `A_refusal_is_translated_once`).
- **F14** where the catch sits: Decided list, Task 5 (`POST /work-orders`, request approval, `A_refused_approval_leaves_no_work_order`), Task 17 guide.
- **F15** line drift: Global Constraints drift list (`CreateAsync` :1040, group assign :102), Task 5 and Task 6 file lines.
- **F16** bulk answer lives in `BulkBar.tsx`: Task 14 (`BulkBar.tsx`, `list/types.ts`, `BulkBar.test.ts`).
- **F17** `PlannedTypeIdsAsync` mirrors `MissingAsync`: Task 4 (interface and `Planned_types_mirror_the_missing_list`).
- **F18** `.AlertTests.` filter: Task 8 Step 4.
- **F19** return time `max(at, OutAt)`: Decided list and Task 10 (`The_return_time_is_never_before_the_checkout`).
- **F20** Arabic of the rule consts checked by reflection: Global Constraints ("Words") and Task 2 (`Rule_texts_have_arabic` in both rules test classes; Task 2 owns those Arabic keys).
- **F21** new routes refuse closed work: Global Constraints ("Closed work"), Task 4 (qualifications route, where the plan puts it), Task 9 (crew routes), Task 11 (tools routes), one test each.
- **F22** `WorkOrderTool` is `IAuditable`: Task 1 (interface and `Work_order_tools_are_audited`).

## Global Constraints

- **Per-record cost on long-lived contexts (lesson from 0.40.0's real-data check, 6 Dec 2026).** PM generation, group PMs and imports create thousands of work orders on one long-lived DbContext. Code that runs for every created or saved work order must not call `ChangeTracker.Entries<T>()`, `DbSet.Local`, `DetectChanges` or any scan of the tracked graph unless it has first found that it has work to do, and must exit before any query when the organization has set nothing up. 0.40.0's safety copy did this and made MEG's 30-day PM generation 53 % slower. Each task that adds per-work-order code to `CreateAsync`, the generator or bulk paths adds a test that counts DetectChanges (`ChangeTracker.DetectingAllChanges`) and asserts zero for an organization with nothing set up.

- **Where things are:**
  - Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/qualifications-0.41.0` (the controller makes it), branch `feature/qualifications-0.41.0`.
  - Helpers `H=/Users/mohamedfahmy/Projects/cmx-helpers`, always with `WT=$WT`.
- **Commands:**
  - Server tests: `WT=$WT $H/cmx-test "FullyQualifiedName~<Class>" -- xUnit.MaxParallelThreads=2` (several classes: `FullyQualifiedName~A|FullyQualifiedName~B`).
  - Migration: `WT=$WT $H/cmx-ef <Name>`.
  - Web tests: `WT=$WT $H/cmx-web <filter>`.
  - Web type-check and build (tsc and vite on the committed branch; `cmx-web` runs vitest only): `BRANCH=feature/qualifications-0.41.0 WT=$WT $H/cmx-web-build`. Its default `BRANCH` is console-0.29.4, so always pass the branch. Run it after the commit in Tasks 13–16 (pre-flight F9).
  - Exit code 235 means the SQL container ran out of memory: `docker start cmmsx-sql-1`, then re-run.
  - A class whose name ends other class names is filtered with dots, so it matches that class alone: `FullyQualifiedName~.WorkTests.` doesn't pick up `BilingualWorkTests`.
- **How tests run:** never run `npm` or `dotnet` on the Mac. Run one SQL-backed command at a time. Implementers run only filtered tests; the full gate is the controller's. `ClientDeletionTests` always run on their own.
- **Commits:**
  - Every commit ends with a blank line and `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - Commit only your own files. Never stash, reset or switch branches.
  - Never print passwords, keys or tokens. Keep the owner's e-mail out of code and docs.
  - Do not dispatch subagents.
- **Allowlist line drift (F4):** `guard-filter-lift-allowlist.txt` holds `PmGenerator.cs:307`, `TechEndpoints.cs:85`, `SerialUnitEndpoints.cs:177/383/393` and `InventoryEndpoints.cs:324`, with `Drift = 10`; a stale entry fails the build. When an edit moves an allowlisted line by more than 10, update its line number in `server/FourC.Cmms.Tests/guard-filter-lift-allowlist.txt` in the same commit. Every task that edits one of those files (Tasks 3, 4, 9, 10, 11, 17) runs `FullyQualifiedName~GuardFilterLift` in its Step 4, not only at the end.
- **Closed work (F21):** every new work-order sub-route refuses closed work as its neighbours do. `PUT /work-orders/{id}/qualifications`, `/tools` (post, put, delete) use `PlanningEndpoints.PlannableAsync` ("This work order is no longer open, so its plan can't change. Reopen it first."); `/team-members` and `/labor/crew` call `RequireOpenAsync` ("This work order is closed. Reopen it to make changes."). Each such task has one closed-work refusal test.
- **Words:**
  - Every user-visible text has Arabic, in server `server/FourC.Cmms.Api/Localization/ar.json` and web `web/src/locales/ar.json` (with `en.json`). No key may be repeated in an object: before adding a key, check an earlier task has not added it (`LocalizationFileTests` and the web locale tests catch repeats).
  - Plain words on screens: "qualification", "licence", "certificate", "training", "crew", "crew type", "lead", "tool", "check out", "return", "due back", "mark lost", "hourly charge", "planned tools".
  - Server texts are English in code (`public const string` in the rules classes) and translated at the edge (`Translator.T`, `Validator.Problem()`, `TechActions.RunAsync`). Dates inside texts use `Translator.Date`. Items listed inside one sentence are joined with `"; "`.
  - `Translator.T` matches a template with any number of `{n}` and translates each value again. So:
    - Names put into a sentence are already in the reader's language: `NameAr` when the reader is Arabic and one exists.
    - The list items "{name}: {qualification} {state}" and "{name} ({qualification}: {state})" are built already in the reader's language, with their state words through `Translator.T` and their dates through `Translator.Date`. ar.json gets no template for these item shapes, because a bare `{0}: {1} {2}` would match almost any text.
    - **Rule consts have Arabic, checked by reflection (F20).** `ArabicCoverageTests` only sees texts handed straight to recognised calls, so a const that is only referenced would pass unchecked. Task 2 owns the Arabic in server `ar.json` of every `public const string` of `QualificationRules` and `ToolRules`, and pins it with `Rule_texts_have_arabic` (as 0.40.0's `SafetyGateFlowTests.Gate_texts_have_arabic` and `PermitTests.cs:657` do). Later tasks add Arabic only for texts that are not such consts, and never repeat a key.
    - Each block, warn or left-off sentence is translated on its own. They are never joined into one string before `T`, because the anchored template would swallow the next sentence into its last value. `Validator.Add` takes one sentence per call, and a `Results.Problem` title translates each sentence, then joins them with a space.
- **Whole-model guards:** every new table, column, route and text passes:
  - GuardFilterLiftTests (`server/FourC.Cmms.Tests/guard-filter-lift-allowlist.txt`);
  - AuditScopeTests, NameColumnTests;
  - ClientDeletionTests and OrganizationExportTests (seed a row of each new table where those tests ask);
  - SiteFilterSqlTests and FilterLeakTests;
  - ArabicCoverageTests (`server/FourC.Cmms.Tests/arabic-coverage-allowlist.txt`) and LocalizationFileTests;
  - ActivityReviewTests (including ActivitySiteMapTests);
  - ApiDocsTests and ReportArabicTests;
  - SeatTests and the permission and role tests (no new permission code).
- **Guard placements** (spec §1 "Guards", fixed against the code):
  - Qualification, CrewType: no site filter; recorded (TenantEntity); labels `"{Code} · {Name}"` (Arabic name when the reader is Arabic and one exists); no `ActivitySites` entry.
  - EmployeeQualification: no site filter (employees are organization-wide); recorded; label `"{employee code} · {qualification code}"`; no `ActivitySites` entry.
  - ToolCheckout: site filter `CurrentSiteIds.Contains(SiteId)`; recorded; `ActivitySites.Own` gains `"ToolCheckout"`; label `"{unit number} · {part name}"`; `NameColumns.All` gains `(ToolCheckout, OutByName, OutById)` and `(ToolCheckout, ReturnedByName, ReturnedById)`.
  - Children (AuditScope `Children`): `PmTaskTool` → (`"PmTask"`, `PmTaskId`), no query filter (templates are organization-wide); `WorkOrderTool` → (`"WorkOrder"`, `WorkOrderId`), query filter `WorkOrders.Any(w => w.Id == x.WorkOrderId)` (the `WorkOrderPart` pattern). Add an `ActivitySites` entry only if ActivitySiteMapTests reports one.
  - The new columns are recorded with their row.
  - `AiTranslate.Lists` gains `"qualifications"` (Name) and `"crew-types"` (Name), each with `people.manage`.
  - Attachments: `EntityPermissions["EmployeeQualification"] = (Permissions.PeopleView, Permissions.PeopleManage)` (SupportEndpoints.cs:213) and an `"EmployeeQualification"` case in `SiteAccess.VisibleAsync`: visible when the record exists in the organization.
  - **The requirement loads are lifted on purpose:** `QualificationRows.LoadAsync` reads the work order's `QualificationIds`, its `WorkOrderPermitRequirement` rows and their types' lists with `IgnoreQueryFilters()`, matching `TenantId` and `WorkOrderId` by hand and skipping soft-deleted types. Add a GuardFilterLift entry only for a statement the test reports, each reading: "The qualification check reads the work order's own requirements whatever the caller's scope, so no scope can bypass it." Records need no lift. New label lookups use `IgnoreQueryFilters` with the organization matched by hand. Nothing else is lifted: the bell, the Tools page, the board and the reports use the person's own filter. `ReminderNotifier` lists `Writable()` organizations through `FixedTenantContext(null)` and works on each in `new FixedTenantContext(tenantId, null, "CMX")`.
- **Exact values (spec "Exact values", verbatim):**
  - `QualificationKind { Licence = 1, Certificate = 2, Training = 3 }` (رخصة، شهادة، تدريب).
  - A record is valid on day d (an organization-local date) when `IssuedOn ≤ d` and (`ExpiresOn == null` or `d ≤ ExpiresOn`). `ExpiresOn` is the last valid day. A person holds Q on day d when any live record of Q is valid on d. Renewals are new records.
  - States: Valid (ساري); Ending in N days (ينتهي خلال N يوم), when `ExpiresOn` is within the qualification's `RemindDays`; Ended on {date} (انتهى في {date}); Starts on {date} (يبدأ في {date}); None recorded (غير مسجل).
  - "Today" is the organization's date (`OrganizationTime.Today(now, settings.TimeZone)`). A work order's job day is its planned start day, else its due day, else today; a day before today counts as today. Every assignment check judges validity on the job day.
  - Levels: Block = a qualification needed by a permit type the work order requires (`WorkOrderPermitRequirement` → `PermitType.QualificationIds`); Warn = one in `WorkOrder.QualificationIds`. Block wins when in both. Inactive or deleted qualifications are not checked anywhere. Every person on the job must hold each required qualification.
  - On the job: the assignees; for permit issue, the holder employee too. Team members who are not assignees are not checked.
  - The check runs for each person being added, and for every assignee when the planned day changes. People already on are never re-checked by other edits.
  - The warn and block matrix of "Exact values" applies path by path (Tasks 5–7, 9). Override: none.
  - Messages: Block "{0} can't be put on this job. {1} needs a valid {2}: {3}."; Warn "{0} has no valid {1} for this job: {2}."; Left off "Left off this work: {0}. {1} needs a valid {2}: {3}."; Team "Added {0} of {1} team members. Left off: {2}." (item "{name} ({qualification}: {state})"); Permit issue "This permit can't be issued while people on the job lack a qualification it needs: {0}." (item "Ali Hassan: Electrical licence ended on 3 Dec 2026"); Banner "{0} has no valid {1}, which {2} needs. The permit can't be issued while they are on the job."; Schedule edit "{0} has no valid {1} today and will be left off generated work until it is recorded."; Contractor holder "A contractor's qualifications aren't kept in CMX. Check them before you sign."; Name-only holder "Choose the holder from your people or a contractor company."; In use "This qualification is needed by {0} templates and {1} permit types, or held by {2} people. Mark it inactive instead." State words inside messages: "none recorded", "ended on {0}", "starts on {0}".
  - Reminders: early when today ≥ `ExpiresOn − RemindDays`, once per record per `ExpiresOn` (`RemindedFor`); `RemindDays` 0–180, default 30, 0 = none. Ended on the first day after `ExpiresOn`, once (`EndedNotifiedFor`), only while `ExpiresOn ≥ today − 7`. Skipped when another live record of the same person and qualification is valid on the target day, when the person or qualification is inactive, or the employee is anonymised. Sent to the person's own user only (e-mail and push, their language): "Your {0} ends on {1}." / "Your {0} ended on {1}." Events `EmailEvents.QualificationEnding = "qualification.ending"`, `ToolOverdue = "tool.overdue"` (in `All`, not in `Grid`).
  - `ReminderNotifier`: start delay 120 s, every 15 minutes, at most 200 records per organization per pass; config `Reminders:AutoRun`, `Reminders:IntervalMinutes`.
  - Bell: `QualificationsEnding` (`people.manage`): (person, qualification) pairs whose latest record ends between today − 30 and today + 30 with no later record, active people and qualifications only. `ToolsOverdue` (`inventory.view`): open checkouts past due back, person's site filter. Null without the permission, 0 with nothing set up.
  - Tools: `Part.IsTool` needs `IsSerialTracked`, not a kit or shelf item; `Part.ToolRate` 0–100,000, decimal(18,2), empty = 0. Refusals: "Only a part with serial numbers can be a tool."; "Units of this part are fitted to assets, so it can't be a tool."; unmark "Tools of this part are checked out. Return them first."
  - Tool states (worked out): In the crib (في المخزن), Out (مصروفة) to {person} for {job}, due {time}; Overdue (متأخرة); At repair; Lost (مفقودة).
  - Checkout: only from In the crib; to a person, a job or both; the job at the tool's site and not Closed or Cancelled; no unit state or store change and no stock move; one open checkout per unit (filtered unique index); due back defaults to 23:59 of the checkout day (organization zone), at most 30 days ahead, never in the past; `Rate` snapshotted from `Part.ToolRate`.
  - Return: hours in steps of 0.25; default = time out rounded up to the next 0.25 h, capped at 12 h per calendar day the checkout spans (organization zone); 0 up to the time out; above: "Hours used can't be more than the time the tool was out ({0} h)." The charge is written only for a job checkout with hours > 0 on work not Closed or Cancelled: one `WorkOrderCost` (Description "Tool: {part name} ({unit number})", Quantity = hours, UnitCost = rate, Reference = unit number, `ToolCheckoutId`, `CreatedAt` = return time). On Closed or Cancelled work: recorded with the note "Not charged: the work order is closed."
  - The tool cost line can't be deleted ("This cost comes from returning a tool. Change the return on the tool instead."); changing the hours while the work is open rewrites its row.
  - While out: fit, transfer, repair and scrap refused "This tool is checked out to {0} since {1}. Return it first."; fitting a tool unit always refused "A tool can't be fitted to an asset. Check it out instead."
  - Lost: records the hours (as Return) and `LostAt`; scraps the unit through `SerialUnits.ScrapAsync` with "Lost while checked out to {0} ({1})".
  - Overdue: from `DueBackAt < now`; one e-mail and push per checkout "{0} was due back at {1}. Please return it." to the holder's user, else to the person who checked it out.
  - Planned tools: tool part, store (default `Planning.DefaultStoreAsync`), quantity 1–10, planned hours 0–1,000. Demand on day D = sum of quantities on active work (Open, InProgress, OnHold) whose job day is D; supply = the part's units at the store in state InStore (out or not). Demand > supply: "Short of {0} on {1}: {2} planned, {3} in {4}." Never blocks. Planned tool cost = planned hours × quantity × the part's rate, in `Planned`.
  - Crews: the lead must be one of the team's active members ("The lead must be a member of the team."); crew type optional; a crew type's qualifications warn per member, never refuse; "Add the team's members" adds active members whose sites include the work's site and sets `TeamId`; crew hours give each ticked person the same hours at their own rate, one `WorkOrderLabor` row each; on the phone the lead of the work order's team may log for people in that crew without `workorders.logForOthers`.
  - Limits: qualifications 300 per organization, code 20, name 100 per language; `ValidityMonths` 1–120 or empty (default expiry = issue date + months − 1 day); record number 50, issued by 200, notes 500; `IssuedOn` at most one year ahead; `ExpiresOn` ≥ `IssuedOn` and within 50 years; 10 qualifications per template, permit type, work order and crew type; crew types 100 per organization, code 20, name 100; 30 planned tool lines per template or work order; checkout notes 300.
  - 409s: the global sentence covers qualification, record, crew type, team and checkout. A return or loss of an already closed checkout answers 409 "This tool was already returned by {0} at {1}. Reload to see it."
  - Times are stored in UTC; issue, expiry, job day, due back and "days left" are organization-local.
- **Decided in this plan** (the spec leaves these to the builder or is silent):
  - **Lists:** the three new id-list columns on existing tables are `List<Guid>?` and an empty list is stored as null (a NOT NULL `nvarchar(max)` with a default is not metadata-only). `CrewType.QualificationIds` is `List<Guid>` with default `'[]'`.
  - **Person-mode refusal (F13, F14):** `CreateAsync` throws `QualificationBlockedException : DomainException`. It holds the block sentences as a list in English; `Message` = each sentence `Translator.T`-ed on its own, then joined with a space (an uncaught one still answers 400 with that text, in the reader's language, translated once). `ToValidator()` adds each sentence on `assigneeIds` with one `Translator.T` per sentence and no second translation of a joined string. The catch sits outside `Atomic.RunAsync` in `POST /work-orders`, and around `ApproveCoreAsync` in request approval (see Task 5). A refused create still uses up a work order number.
  - **Request approval:** `ApproveCoreAsync` uses Person mode when `autoNote` is null (a person approving) and Background for `AutoApproveAsync`.
  - **Answers grow, never change:** `POST /work-orders` gains `qualificationWarnings`; `PUT` answers `{ id, qualificationWarnings }`; `WorkOrderBulkResult` gains `List<BulkSkip> Warnings`; the group assign answer gains `skipped` and `warnings` (lists of `BulkSkip`). With nothing set up they are empty lists and every older field is equal.
  - **Background comments:** the creation note (`WorkOrderStatusChange.Note`, 2,000 characters) is a stored line, so it follows 0.40.0's `PermitGate.ReopenHeld` and `ReopenHeldAfterNote` pattern. It is shown through `StoredText.Show`, which translates only registered forms. Two new forms go into `QualificationRules`, `StoredText.Forms` and `StoredText.Values`:
    - `CheckedNote = "Qualifications: {0}."` with `[Value.Items]`, used when the caller gave no note.
    - `CheckedAfterNote = "{0} Qualifications: {1}."` with `[Value.Note, Value.Items]`, after the caller's note, including 0.40.0's skipped-points note.
    - **List order matters (F1).** `StoredText` sorts its forms by fixed-text length, longest first, with a stable sort, and its holes are lazy `.+?`. `CheckedNote`/`CheckedAfterNote` have 18 fixed characters, the same as "Generated from PM {0}", so list order breaks the tie. Insert both **before** the history notes ("Generated from PM {0}", …) in `StoredText.Forms`, with a comment saying equal lengths keep list order. Appended after them, the PM form would match first, its `{0}` would swallow "PM-0001. Qualifications: …" and the Arabic page would show the qualification part in English.
    - The items are the left-off and warn sentences without their final full stop, joined with `"; "`: `LeftOffItem = "Left off this work: {0}. {1} needs a valid {2}: {3}"` and `WarnItem = "{0} has no valid {1} for this job: {2}"`. Each item and each form has its Arabic in ar.json.
    - The note is built in English inside `Translator.Use("en")`, names in English, because a phone create can run in an Arabic request. It is cut to 2,000 characters by dropping whole items from the end.
    - The answers to people, such as the phone's message and `qualificationWarnings`, keep the spec's full sentences in the reader's language.
  - **Group PMs (split plan):** tool lines are not split; each child keeps the template's quantity, planned hours divided by the share (2 decimals).
  - **Duplicate** (`CopyPlanFromId`) copies planned tools (spec: `CopyPlanAsync`, tools only), not the qualification list.
  - **"People with" on the board** keeps people holding the qualification on every shown day.
  - **"Add the team's members" count {1}** = the team's active members whose sites include the work's site; others are not mentioned.
  - **Team edit:** `TeamInput` gains `Guid? LeadEmployeeId, Guid? CrewTypeId, bool? ManagesCrew`; without `ManagesCrew == true` both are kept (pages from before 0.41.0). Answer `{ id, warnings }` with "{0} has no valid {1}, which this crew type needs: {2}."
  - **Labour logging** keeps today's closed-work rule (`RequireNotClosed` in `labor.add`); 0.41.0 adds no qualification check to labour.
  - **Phone return offline:** `tool.return` carries `{ checkoutId?, unitId, hours? }`; without a checkout id (a checkout made offline on the same phone) the server takes only an open checkout of the unit with `OutById == ctx.UserId` (made by this phone's user; controller's ruling F2, option A), so a return can never close another person's checkout. Otherwise: the unit's latest checkout is closed → done "Already returned by {0} at {1}."; anything else (never checked out, or open but made by someone else) → rejected "This tool isn't checked out." With a checkout id, that checkout is closed as before. The return time is `max(at, OutAt)` (F19).
  - **Checkout race:** a unique-index violation on the open-checkout index answers 400 "Already checked out to {0} at {1}." on the web too (not the global 409 code text).
  - **Changing a return:** `PUT /tools/checkouts/{id}` on Closed or Cancelled work is refused "The work order is closed, so this tool charge can't change."; hours to 0 removes the row; 0 to more adds it.
  - **Deleting a used qualification** counts templates, permit types and people with a live record; work orders' and crew types' lists keep the id and ignore it.
  - **Report choices (F11):** `ReportChoices` (Core/Dashboards/SavedReport.cs) and `ReportArgs` gain `Guid? TradeId = null, bool? ShowEnded = null`; the Expiring report's "Ends within" is the `days` param as a select (30, 60, 90; default `"60"`, a string). `showEnded` defaults to true: the server reads `ShowEnded ?? true`, and because the web's `boolParam` sends a value only when ticked, the page sends `'false'` explicitly when the box is unticked. Saved reports and print filters carry `tradeId` and `showEnded` as they carry `categoryId` (Tasks 12, 13).
  - **Id lists in queries** use `list.Contains(id)`, as `TeamEndpoints.TeamsOfAsync` does with `MemberIds` (EF's OPENJSON translation). A null list matches nothing.
  - **The board's cheap checks:** one `Any` per feature per request, `QualificationCheck.AnySetUpAsync` and `WorkOrderTools.AnyAsync()`, rather than the spec's single `Any`. When one is true, the board loads that feature's rows for all shown jobs at once: `QualificationRows.LoadManyAsync` and one shortage pass, never per job.
  - **Phone checkout of a unit that isn't free:** a unit with an open checkout is rejected with "Already checked out to {0} at {1}."; a unit at repair or scrapped is rejected with "This tool isn't in the crib.", because it has no holder to name.
  - New texts: "This part isn't a tool."; "A kit or a shelf item can't be a tool."; "Hours used must be in steps of 0.25."; "Due back can't be in the past."; "Due back can be at most 30 days ahead."; "Check the tool out to a person, a job or both."; "This tool isn't in the crib."; "The job must be at the tool's site."; "Tools can't be checked out to closed or cancelled work."; "This tool isn't checked out."; "This crew type is used by {0} teams. Mark it inactive instead."; "Choose a team to add its members."; "Choose people from this job's crew."; "An organization can have at most 300 qualifications."; "An organization can have at most 100 crew types."; "At most 10 qualifications."; "At most 30 tools."; "A tool's quantity is 1 to 10 units."; "Planned hours are 0 to 1,000."; "The hourly charge is 0 to 100,000."; "The issue date can be at most a year ahead."; "The expiry can't be before the issue date."; "The expiry must be within 50 years of the issue date."; "{0} is already used." (existing).
- **Drift found against b0428c3** (plan against the real code; line numbers are for b0428c3 and move as tasks edit):
  - `CreateAsync` (WorkOrderEndpoints.cs:1040 against b0428c3, not :1028, F15): `configure` at 1081, the mail at 1083, `SafetyPlans.CopyAsync` at 1090, `AssetChecklists.AppendAsync` at 1096, save at 1100 (spec: 968–978).
  - FMEA adopt is not a `CreateAsync` caller. Request approval is at WorkRequestEndpoints.cs:264 inside `ApproveCoreAsync` (:251), reached from the approve route (:175) and `AutoApproveAsync` (:345); group PMs call it at WorkGroups.cs:71; the Duplicate route calls `CopyPlanAsync` at :327.
  - PM generation (PmGenerator.cs:260) and group PMs copy template parts in their `configure` lambda (no `TemplateId`), so qualification lists and tools are copied there too. `CopyPlanAsync` (Planning.cs:145) is used only by Duplicate; follow-ups get tools through the template branch (`TemplateId`).
  - The bulk answer is `WorkOrderBulkResult(Updated, Skipped, Held)` (Infrastructure/Bulk.cs:13), not `BulkResult`. The group assign route is WorkGroupEndpoints.cs:102 (not :101, F15) and answers `{ assigned, leftAlone, message }` without `SyncAssignees`.
  - `labor.add` is TechActions.cs:290 (spec :280); costs routes are WorkOrderEndpoints.cs:631/642 (spec :596).
  - The phone has no permit request or issue form, and the web Issue dialog has no holder picker: B2's form change is the web `RequestPermitDialog` only; the Issue dialog shows the refusal and the contractor note.
  - Planned parts routes live in `PlanningEndpoints.cs` (`/work-orders/{id}/planned-parts`, group needs `workorders.edit` + `inventory.view`); planned tools go beside them.
  - `/tech/stock` and its spare `Units` are in TechEndpoints.cs:269/290, not PhoneStock.cs. The bundle has no `me` object (top-level `employeeId`), so new fields are top-level `myQualifications` and `myTools`.
  - `UnitRules.StateOf` is in `Core/Inventory/SerialUnits.cs`; the `SerialUnits` service is `Api/Features/SerialUnitsService.cs`; `ScrapAsync` requires a note.
  - `OrganizationTime.Today(DateTimeOffset now, string? timeZone)` takes the zone id.
  - IAuditable stamping keeps a set `CreatedAt` (CmmsDbContext.cs:1921: `if (a.CreatedAt == default)`), so the charge row keeps the return time (spec "Left to the builder" resolved).
  - Teams are edited on `web/src/pages/people/PeoplePage.tsx` (tabs people, teams, trades); qualifications and crew types become tabs there.
  - The web reports page reads its bool param as `components`; `ReportChoices` has no trade or show-ended choice.
  - Unique-index violations answer the global 409 "A record with the same code or number already exists." (Infrastructure.cs ~320).
  - Anonymising an employee is `AnonymiseEndpoints.RunAsync`/`CloseAsync`; its handler has no `IFileStorage` yet.
- **Organization time:** times are stored in UTC; dates and times on screens, in e-mails, the report and refusals show the organization's zone (`Sla.Zone(settings.TimeZone)`; web date helpers).
- **Permissions:** no new code (C12). `people.view`/`people.manage`: catalogue, records, files, crew types, team lead and crew type; `pm.manage`: template requirements and tools; `permits.manage`: permit types' qualifications; `workorders.edit`: the work order's own list, planned tools, adding a team's members; `workorders.execute`: crew hours; `inventory.manage`: tool flag and rate; `inventory.transact`: checkout, return, lost, change; `inventory.view`: Tools page, Tool use report; `people.view`: Expiring qualifications report; `workorders.view`: `/qualifications/check`.

## Review Focus

1. **The organization's midnight.** In Cairo (UTC+2) at 00:30 on 6 Dec (22:30 UTC on 5 Dec), a licence with `ExpiresOn` 5 Dec is Ended and a job planned "today" is refused; at 23:30 on 5 Dec it passes (Task 4).
2. **A tool out across midnight or for days.** 22:00–02:00 local defaults to 4 h; 08:00 day 1 to 20:00 day 3 (60 h out) defaults to 36 h (3 days × 12); 61 minutes out defaults to 1.25 h; 1.25 is allowed, 1.5 refused with "(1.25 h)" (Task 2).
3. **Two people checking out one unit at the same moment on the web.** The second gets 400 "Already checked out to Sara Adel at {time}.", not the generic 409 code text, and only one open checkout exists (Task 10).
4. **An offline checkout and its return queued on one phone before either synced.** The return carries no checkout id; it closes the open checkout of that unit made by this phone's user (`OutById` = the caller), at its queued time, with the charge dated then. If the office checked the unit out to someone else in between, the queued checkout is rejected and the queued return must not close the office's checkout: it answers "This tool isn't checked out." (Task 10; the phone side in Task 16).
5. **An Arabic reader refused on a person path.** The block answer is Arabic throughout: sentence, the qualification's and permit type's Arabic names, the state words and the date (Task 5).

---

### Task 1: Model, migration and guard placements

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Core/People/Qualifications.cs`; `server/FourC.Cmms.Core/Inventory/Tools.cs`.
- Modify:
  - `Core/People/People.cs`: `Team.LeadEmployeeId` (`Guid?`), `Team.CrewTypeId` (`Guid?`).
  - `Core/Pm/Pm.cs`: `PmTask.QualificationIds` (`List<Guid>?`), `PmTask.Tools` (`List<PmTaskTool>`); `PmSchedule.AddTeamMembers` (bool).
  - `Core/Safety/Safety.cs`: `PermitType.QualificationIds` (`List<Guid>?`).
  - `Core/Work/Work.cs`: `WorkOrder.QualificationIds` (`List<Guid>?`); `WorkOrderCost.ToolCheckoutId` (`Guid?`).
  - `Core/Inventory/Inventory.cs`: `Part.IsTool` (bool), `Part.ToolRate` (`decimal?`).
  - `Core/Data/CmmsDbContext.cs`: six sets, configuration, query filters (Guard placements).
  - `Core/Auditing/AuditScope.cs`, `Core/People/NameColumns.cs`, `Features/ActivityEndpoints.cs` (`ActivitySites.Own`, labels), `Features/SupportEndpoints.cs` (`EntityPermissions`, `SiteAccess`), `Features/Ai/AiTranslate.cs` (two lists), `Localization/ar.json` (kind names, labels).
- Migration: `WT=$WT $H/cmx-ef Qualifications0410`. Additive only; no `Sql(...)`, no data rows.
- Test: `server/FourC.Cmms.Tests/QualificationModelTests.cs`.

**Interfaces (produces):**
- `Qualification : TenantEntity`: `Code` (20), `Name` (100), `NameAr` (100), `QualificationKind Kind`, `int? ValidityMonths` (check 1–120), `int RemindDays = 30` (check 0–180), `IsActive = true`. Filtered unique (TenantId, Code) where `[IsDeleted] = 0`.
- `EmployeeQualification : TenantEntity`: `EmployeeId` (Restrict), `QualificationId` (Restrict), `Number` (50), `DateOnly IssuedOn`, `DateOnly? ExpiresOn`, `IssuedBy` (200), `Notes` (500), `DateOnly? RemindedFor`, `DateOnly? EndedNotifiedFor`. Check `CK_EmployeeQualifications_Dates` (`ExpiresOn IS NULL OR ExpiresOn >= IssuedOn`). Indexes (TenantId, EmployeeId, QualificationId), (TenantId, ExpiresOn).
- `CrewType : TenantEntity`: `Code` (20), `Name` (100), `NameAr` (100), `List<Guid> QualificationIds = []` (default `'[]'`), `IsActive = true`. Filtered unique (TenantId, Code).
- `PmTaskTool : Entity, ITenantOwned`: `TenantId`, `PmTaskId`, `PartId` (Restrict), `int Quantity` (check 1–10), `decimal? PlannedHours` (18,2; check 0–1000), `int Sequence`. Unique (PmTaskId, PartId).
- `WorkOrderTool : Entity, ITenantOwned, IAuditable` (as `WorkOrderPart`, Work.cs:216; F22): `TenantId`, `WorkOrderId`, `PartId` (Restrict), `Guid? StoreId`, `int Quantity` (1–10), `decimal? PlannedHours`, `Notes` (300), `int Sequence`, and the four `IAuditable` columns in the migration. Index (TenantId, WorkOrderId).
- `ToolCheckout : TenantEntity`: `UnitId` (Restrict to Assets), `PartId`, `StoreId`, `SiteId`, `EmployeeId?`, `WorkOrderId?`, `OutAt`, `OutById?`, `OutByName` (200), `DueBackAt`, `ReturnedAt?`, `ReturnedById?`, `ReturnedByName` (200), `decimal? Hours` (18,2), `decimal Rate` (18,2), `LostAt?`, `OverdueNotifiedAt?`, `Notes` (300). Check `CK_ToolCheckouts_Target` (`EmployeeId IS NOT NULL OR WorkOrderId IS NOT NULL`). Filtered unique `UX_ToolCheckouts_OpenPerUnit` (TenantId, UnitId) where `[ReturnedAt] IS NULL AND [LostAt] IS NULL AND [IsDeleted] = 0`. Indexes (TenantId, EmployeeId, ReturnedAt), (TenantId, WorkOrderId), (TenantId, SiteId, DueBackAt).
- `Part.ToolRate` decimal(18,2); `Part.IsTool` and `PmSchedule.AddTeamMembers` default 0; `WorkOrderCost.ToolCheckoutId` filtered unique where `[ToolCheckoutId] IS NOT NULL`, no foreign key; `Team.LeadEmployeeId` and `Team.CrewTypeId` Restrict.
- Sets: `Qualifications`, `EmployeeQualifications`, `CrewTypes`, `PmTaskTools`, `WorkOrderTools`, `ToolCheckouts`.

- [ ] **Step 1: Write the failing tests** in `QualificationModelTests`:
  - `New_enum_values`: `(int)QualificationKind.Licence == 1`, `(int)QualificationKind.Training == 3`.
  - `One_open_checkout_per_unit`: two open checkouts of one unit throw `DbUpdateException`; a returned and an open one save; a lost and an open one save.
  - `A_checkout_needs_a_person_or_a_job`: neither id → `DbUpdateException`.
  - `Codes_are_unique_among_live_rows`: a second live "ELIC" throws; after soft-deleting the first it saves. Same for crew types.
  - `A_tool_cost_line_belongs_to_one_checkout`: two `WorkOrderCost` rows with one `ToolCheckoutId` throw; two with null save.
  - `New_columns_start_empty`: a new work order, template and permit type have `QualificationIds == null`; a new team has no lead or crew type; a new part `IsTool == false`, `ToolRate == null`; a new schedule `AddTeamMembers == false`.
  - `Guards_are_placed`: `AuditScope.ParentTypeOf(typeof(PmTaskTool)) == "PmTask"`, `(WorkOrderTool) == "WorkOrder"`; `IsRecorded` for Qualification, EmployeeQualification, CrewType, ToolCheckout; `ActivitySites.Own` contains "ToolCheckout"; `NameColumns.All` contains both ToolCheckout pairs.
  - `Work_order_tools_are_audited` (F22): `typeof(IAuditable).IsAssignableFrom(typeof(WorkOrderTool))`; a saved `WorkOrderTool` has `CreatedAt` stamped, and `UpdatedAt` after an edit.
  - `No_new_permission`: `Permissions.All` has no code containing "qualif", "crew" or "tool"; `Seats.TechnicianPermissions` is unchanged.
- [ ] **Step 2:** Run `FullyQualifiedName~QualificationModelTests`. Expected: FAIL.
- [ ] **Step 3:** Add the model, configuration, filters, guard entries, labels and the two `AiTranslate` lists; generate `Qualifications0410`.
- [ ] **Step 4:** Run `FullyQualifiedName~QualificationModelTests|FullyQualifiedName~AuditScopeTests|FullyQualifiedName~NameColumnTests|FullyQualifiedName~OrganizationExportTests|FullyQualifiedName~SiteFilterSqlTests|FullyQualifiedName~FilterLeakTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~ActivityReviewTests|FullyQualifiedName~ArabicCoverageTests|FullyQualifiedName~LocalizationFileTests|FullyQualifiedName~SeatTests`. Expected: PASS. Then run `ClientDeletionTests` on its own.
- [ ] **Step 5:** Commit `feat(qualifications): model and migration for qualifications, crews and tools (0.41.0)`.

### Task 2: The pure rules

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Core/People/QualificationRules.cs`; `server/FourC.Cmms.Core/Inventory/ToolRules.cs`.
- Modify: `server/FourC.Cmms.Api/Localization/ar.json` (the Arabic of every `public const string` of the two classes: the spec's Arabic where it gives one, otherwise the controller's wording; F20).
- Test: `server/FourC.Cmms.Tests/QualificationRulesTests.cs`, `ToolRulesTests.cs` (plain `[Fact]`/`[Theory]`, no database), and the reflection tests below, which read `ar.json` and so sit in a test class that loads it (`ArabicCoverageTests` style).

**Interfaces (produces):**
- In `QualificationRules.cs`: `enum QualificationLevel { Warn = 1, Block = 2 }`; `enum QualificationStatus { Valid = 1, Ending = 2, Ended = 3, NotStarted = 4, None = 5 }`; records `QualificationRecord(Guid EmployeeId, Guid QualificationId, DateOnly IssuedOn, DateOnly? ExpiresOn)`, `QualificationNeed(Guid QualificationId, QualificationLevel Level, Guid? PermitTypeId)`, `QualificationState(QualificationStatus Status, DateOnly? On, int? DaysLeft)`, `QualificationGap(Guid EmployeeId, Guid QualificationId, QualificationLevel Level, Guid? PermitTypeId, QualificationState State)`.
- `static class QualificationRules`, every message of Global Constraints as a `public const string` (`Block`, `Warn`, `LeftOff`, `TeamAdded`, `TeamItem = "{0} ({1}: {2})"`, `PermitIssue`, `PermitIssueItem = "{0}: {1} {2}"`, `CheckedNote`, `CheckedAfterNote`, `LeftOffItem`, `WarnItem` (stored forms, see "Decided in this plan"), `Banner`, `ScheduleEdit`, `CrewTypeWarn`, `ContractorNote`, `InUse`, `NoneRecorded`, `EndedOn`, `StartsOn`, the limit texts and `QualificationEndingMail = "Your {0} ends on {1}."`, `QualificationEndedMail = "Your {0} ended on {1}."`), and:
  - `bool IsValid(QualificationRecord r, DateOnly day)`; `bool Holds(IEnumerable<QualificationRecord> records, Guid employeeId, Guid qualificationId, DateOnly day)`.
  - `QualificationState StateOf(IEnumerable<QualificationRecord> records, Guid employeeId, Guid qualificationId, DateOnly day, int remindDays)`: a valid record (the one ending last, null = never) gives Valid, or Ending with `DaysLeft = ExpiresOn − day` when `day ≥ ExpiresOn − remindDays` and `remindDays > 0`; else the earliest record starting after `day` gives NotStarted (`On = IssuedOn`); else the latest ended gives Ended (`On = ExpiresOn`); else None.
  - `IReadOnlyList<QualificationNeed> Merge(IEnumerable<Guid> own, IEnumerable<(Guid PermitTypeId, IReadOnlyList<Guid> QualificationIds)> permitTypes, IReadOnlySet<Guid> active)`: Block needs first (named by the first permit type in input order), then Warn needs; Block wins; ids not in `active` dropped; distinct.
  - `IReadOnlyList<QualificationGap> Gaps(IReadOnlyList<QualificationNeed> needs, IReadOnlyList<QualificationRecord> records, IReadOnlyCollection<Guid> employeeIds, DateOnly day)`: empty at once when `needs` or `employeeIds` is empty; employees in input order, needs in input order; the state as `StateOf(..., 0)`.
  - `DateOnly JobDay(DateOnly? plannedStart, DateOnly? dueDate, DateOnly today)`; `DateOnly? DefaultExpiry(DateOnly issuedOn, int? validityMonths)` (`issuedOn.AddMonths(m).AddDays(-1)`).
  - `bool RemindDue(QualificationRecord r, IEnumerable<QualificationRecord> others, int remindDays, DateOnly today, DateOnly? remindedFor)`: `remindDays > 0`, `ExpiresOn` set, `ExpiresOn − remindDays ≤ today ≤ ExpiresOn`, `remindedFor != ExpiresOn`, and no other record valid on `ExpiresOn + 1`.
  - `bool EndedDue(QualificationRecord r, IEnumerable<QualificationRecord> others, DateOnly today, DateOnly? endedNotifiedFor)`: `today > ExpiresOn`, `ExpiresOn ≥ today − 7`, `endedNotifiedFor != ExpiresOn`, no other record valid on `today`.
- In `ToolRules.cs`: `static class ToolRules` with every tool text of Global Constraints as a `public const string`, named:
  - `NotSerial` "Only a part with serial numbers can be a tool."; `NotATool` "This part isn't a tool."; `KitOrShelf`; `UnitsFitted`; `StillOut` "Tools of this part are checked out. Return them first.".
  - `CheckedOut` "This tool is checked out to {0} since {1}. Return it first."; `NoFit`.
  - `AlreadyOut` "Already checked out to {0} at {1}."; `AlreadyReturned` "Already returned by {0} at {1}."; `ReturnedConflict` "This tool was already returned by {0} at {1}. Reload to see it.".
  - `TooManyHours`; `HoursStep`; `NotCharged`; `CostLocked`; `ChargeLocked` "The work order is closed, so this tool charge can't change.".
  - `LostNote` "Lost while checked out to {0} ({1})"; `Overdue`; `Short`; `CostDescription` "Tool: {0} ({1})".
  - `NotInCrib`; `NeedTarget`; `WrongSite`; `JobClosed`; `NotCheckedOut`; `DueBackPast`; `DueBackFar`; `QuantityRange`; `PlannedHoursRange`; `RateRange`.

  And:
  - `decimal TimeOut(DateTimeOffset outAt, DateTimeOffset backAt)`: hours rounded up to 0.25 (0 when back ≤ out).
  - `decimal DefaultHours(DateTimeOffset outAt, DateTimeOffset backAt, TimeZoneInfo zone)`: `min(TimeOut, 12 × local calendar days from out's day to back's day inclusive)`.
  - `string? HoursProblem(decimal hours, decimal timeOut)`: `hours < 0` or not a multiple of 0.25 → `HoursStep`; `hours > timeOut` → `TooManyHours` with `timeOut` formatted `0.##`.
  - `(DateTimeOffset DueBack, string? Error) DueBack(DateTimeOffset outAt, DateTimeOffset? asked, TimeZoneInfo zone)`: none → 23:59 local of the out day, or of the next day when that is not after `outAt`; `asked < outAt` → `DueBackPast`; `asked > outAt + 30 days` → `DueBackFar`.
  - `decimal Charge(decimal hours, decimal rate)` (rounded to 2 places).
  - Records `ToolDemand(Guid WorkOrderId, Guid PartId, Guid StoreId, DateOnly Day, int Quantity)`, `ToolShortage(Guid PartId, Guid StoreId, DateOnly Day, int Planned, int Supply)`; `IReadOnlyList<ToolShortage> Shortages(IEnumerable<ToolDemand> demand, IReadOnlyDictionary<(Guid PartId, Guid StoreId), int> supply)`.

- [ ] **Step 1: Write the failing tests:**
  - `Validity_is_inclusive` (Theory): issued 2026-01-10, expires 2026-12-05: valid on 01-10 and 12-05; not on 01-09 or 12-06; no expiry → valid on 2099-01-01.
  - `States`: valid with 40 days left and RemindDays 30 → Valid; 10 days left → Ending, DaysLeft 10; RemindDays 0 → Valid; ended 3 Dec → Ended On 3 Dec; ended record plus one starting 10 Jan 2027 → NotStarted On 10 Jan; none → None.
  - `Merge`: own [FORK, ELIC], ELEC needing [ELIC] → [ELIC Block (ELEC), FORK Warn]; an inactive id is dropped; empty inputs → empty.
  - `Gaps`: two people, one holding ELIC, one not → one gap; every person must hold each (C5); a record ending the day before the job day is a gap, one ending on it is not; empty needs → empty without reading records.
  - `Job_day`: planned start 10 Dec → 10 Dec; only due 12 Dec → 12 Dec; neither → today; planned 1 Dec with today 5 Dec → 5 Dec.
  - `Default_expiry`: 2026-01-10 + 36 months → 2029-01-09; no months → null.
  - `Reminders`: early due at `ExpiresOn − 30` and not one day before; not when `remindedFor == ExpiresOn`; not when another record is valid on `ExpiresOn + 1`; ended due on `ExpiresOn + 1` and up to `ExpiresOn + 7`, not at `+ 8`; not when renewed.
  - `Tool_hours` (Review Focus 2), zone Africa/Cairo: 22:00–02:00 local → 4; 08:00 day 1 → 20:00 day 3 → 36; 61 minutes → 1.25; back before out → 0; `HoursProblem(1.25, 1.25)` null, `(1.5, 1.25)` → "Hours used can't be more than the time the tool was out (1.25 h).", `(1.1, 2)` → "Hours used must be in steps of 0.25.".
  - `Due_back`: none at 09:00 local → 23:59 local the same day; none at 23:59:30 → 23:59 the next day; 31 days ahead → `DueBackFar`; a minute before out → `DueBackPast`.
  - `Charge`: 3.5 h × 15.00 → 52.50; 1.5 × 25 → 37.50.
  - `Shortages`: two jobs on 10 Dec planning 1 each of the megger at store A with 1 unit → one shortage (2 planned, 1 supply); on different days → none.
  - `Rule_texts_have_arabic` (F20), one in `QualificationRulesTests` over `QualificationRules` and one in `ToolRulesTests` over `ToolRules`: reflect over every `public const string`; each has an entry in server `ar.json` that is not equal to the English and has no English word left, using `ArabicCoverageTests.EnglishLeft`; the check is made with the sample placeholders `QZXSAMPLEA`/`QZXSAMPLEB` in place of `{0}`/`{1}` so a template's Arabic keeps its holes. Pattern: `SafetyGateFlowTests.Gate_texts_have_arabic` (:453) and `PermitTests.cs:657`.
- [ ] **Step 2:** Run `FullyQualifiedName~QualificationRulesTests|FullyQualifiedName~ToolRulesTests`. Expected: FAIL.
- [ ] **Step 3:** Implement (the consts, the pure functions and their Arabic in `ar.json`).
- [ ] **Step 4:** Run `FullyQualifiedName~QualificationRulesTests|FullyQualifiedName~ToolRulesTests|FullyQualifiedName~LocalizationFileTests|FullyQualifiedName~ArabicCoverageTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): validity, gap, reminder and tool rules (0.41.0)`.

### Task 3: The catalogue, person records with files, crew types and my qualifications

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Qualifications/QualificationEndpoints.cs`.
- Modify: `Program.cs` (map); `Features/AnonymiseEndpoints.cs` (POST handler takes `IFileStorage`; a step after `PermitHoldersAsync` clears the employee's records' `Number`, `IssuedBy`, `Notes` and deletes their `EmployeeQualification` attachment rows, when applying. The step runs inside the handler's `strategy.ExecuteAsync` transaction (:58–78), so it only **collects the storage keys** of those attachments; the stored files are deleted after `tx.CommitAsync`, best effort and logged, the save-then-delete pattern of SupportEndpoints.cs:389–391, so a rollback never leaves attachment rows pointing at files that are gone (F10)); `Features/TechEndpoints.cs` (bundle `MyQualifications`); `Localization/ar.json`.
- Test: `server/FourC.Cmms.Tests/QualificationCatalogTests.cs`.

**Interfaces (consumes):** Task 1 entities; Task 2 `QualificationRules`.

**Interfaces (produces):**
- Records: `QualificationInput(string Code, string Name, string? NameAr, QualificationKind Kind, int? ValidityMonths, int RemindDays = 30, bool IsActive = true, string? RowVersion = null)`; `EmployeeQualificationInput(Guid QualificationId, string? Number, DateOnly IssuedOn, DateOnly? ExpiresOn, string? IssuedBy, string? Notes, string? RowVersion = null)`; `CrewTypeInput(string Code, string Name, string? NameAr, List<Guid>? QualificationIds, bool IsActive = true, string? RowVersion = null)`.
- Routes (`/api`):
  - `GET /qualifications?active=` (`people.view`): id, code, name (reader's language), nameAr, kind, validityMonths, remindDays, isActive, rowVersion, `usedBy { templates, permitTypes, people }`. `POST /qualifications`, `PUT /qualifications/{id}`, `DELETE /qualifications/{id}` (soft; refused with `InUse`) — `people.manage`.
  - `GET /employees/{id}/qualifications` (`people.view`): every record, newest first per qualification, with qualification name and kind, `state` (`QualificationRules.StateOf` today with the qualification's `RemindDays`: status, on, daysLeft), `fileCount`, rowVersion. `POST /employees/{id}/qualifications`, `PUT /employee-qualifications/{id}`, `DELETE /employee-qualifications/{id}` (`people.manage`). An empty `ExpiresOn` becomes `DefaultExpiry`. Files go through the attachment routes with `EntityType = "EmployeeQualification"`.
  - `GET /crew-types?active=` (`people.view`): with `teams` (count) and `missing` [{ employeeId, name, teamName, qualification, state }] for active members of teams of that type lacking its qualifications today. `POST /crew-types`, `PUT /crew-types/{id}`, `DELETE /crew-types/{id}` (`people.manage`; refused "This crew type is used by {0} teams. Mark it inactive instead.").
- Bundle (top level): `MyQualifications` [{ qualificationId, name, kind, number, issuedOn, expiresOn, state, daysLeft, fileIds }]: the person's latest record per active qualification.

- [ ] **Step 1: Write the failing tests** in `QualificationCatalogTests`:
  - `The_catalogue_round_trips_in_both_languages`: ELIC "Electrical licence" / "رخصة كهربائية", Licence, 36 months; an Arabic reader's list shows the Arabic name.
  - `Limits_are_checked`: the 301st qualification, a 21-character code, a 101-character name, `ValidityMonths` 0 and 121, `RemindDays` 181, an 11-qualification crew type, the 101st crew type, a 51-character number, `IssuedOn` a year and a day ahead, `ExpiresOn` before `IssuedOn`, `ExpiresOn` 50 years and a day after → 400 with the texts of Global Constraints; a duplicate live code → "ELIC is already used.".
  - `A_record_defaults_its_expiry`: ELIC issued 2026-01-10 with no expiry → 2029-01-09; a qualification without months → null.
  - `Renewals_are_new_records`: an ended record and a valid renewal → the list shows both, the state of the latest is Valid.
  - `Deleting_a_used_qualification_is_refused`: used by one template, one permit type and two people → "This qualification is needed by 1 templates and 1 permit types, or held by 2 people. Mark it inactive instead."; unused → 204.
  - `Files_follow_people_permissions`: a Technician (`people.view`) lists and downloads a record's file; uploading answers 403; a Maintenance Manager uploads.
  - `A_stale_row_version_answers_409` for a qualification, a record and a crew type, with the global sentence.
  - `Anonymising_clears_records`: after anonymising, the employee's records keep dates but `Number`, `IssuedBy`, `Notes` are null, their attachment rows are gone and their stored files are deleted (through the test's `IFileStorage`), deleted only after the commit.
  - `Anonymising_that_rolls_back_keeps_the_files` (F10): make the transaction fail after the records step; the attachment rows exist, `Number` is unchanged and no file was deleted.
  - `The_phone_bundle_lists_my_qualifications`: one record ending in 10 days → `state` Ending, `daysLeft` 10; an older ended record of the same qualification is not listed.
  - `New_organizations_get_no_catalogue`: a new organization has no qualification and no crew type.
- [ ] **Step 2:** Run `FullyQualifiedName~QualificationCatalogTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~QualificationCatalogTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~AnonymiseTests|FullyQualifiedName~StorageTests|FullyQualifiedName~SiteAccessTests|FullyQualifiedName~.TechTests.|FullyQualifiedName~ArabicCoverageTests|FullyQualifiedName~LocalizationFileTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): catalogue, person records, files and crew types (0.41.0)`.

### Task 4: Requirements, the copies, the lifted load and the check

**Model tier:** most capable (the lifted load; live permit-type lists against copied template lists; organization time).

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Qualifications/QualificationRows.cs`, `QualificationCheck.cs`.
- Modify:
  - `Features/PmEndpoints.cs`: `TaskInput` gains `List<Guid>? QualificationIds = null` (left out = kept, ≤ 10, known ids); the template detail returns them.
  - `Features/Safety/SafetyLibraryEndpoints.cs`: `PermitTypeInput` gains `List<Guid>? QualificationIds = null` (left out = kept, ≤ 10); views return them.
  - `Features/Safety/SafetyPlans.cs`: `internal static Task<List<Guid>> PlannedTypeIdsAsync(CmmsDbContext db, Guid? pmTaskId, Guid? assetId, CancellationToken ct)` (F17: it mirrors `MissingAsync` exactly. Only active permit types count, the asset's plan counts only when the work has no round assets, and the result is capped at 5 as in `MissingAsync`; the template's and the asset's plans are the sources it reads).
  - `Features/PlanningEndpoints.cs` (`hoursGroup`, `workorders.edit`): `PUT /work-orders/{id}/qualifications` `{ qualificationIds, rowVersion }` → `{ qualificationWarnings }` (open work only: `PlannableAsync`, F21).
  - `Features/WorkOrderEndpoints.cs`: `CreateAsync`'s template branch sets `w.QualificationIds` from the template; the detail answer gains `Qualifications`.
  - `Features/PmGenerator.cs` (:305 `configure`) and `Features/WorkGroups.cs` (:71 `configure`): `w.QualificationIds` = the union of the PM template's list and each round asset's own template's list (group: the child's template `t`); `ownTemplates` is loaded with its lists.
  - `server/FourC.Cmms.Tests/guard-filter-lift-allowlist.txt` (only reported statements).
- Test: `server/FourC.Cmms.Tests/QualificationCheckTests.cs`.

**Interfaces (consumes):** Task 2 `QualificationRules`; Task 3 routes (test setup); 0.40.0 `SafetyRig.RequireAsync`.

**Interfaces (produces):**
- `QualificationRows.LoadAsync(CmmsDbContext db, Guid tenantId, Guid workOrderId, CancellationToken ct) → Task<QualificationRowSet>`; `QualificationRows.LoadManyAsync(CmmsDbContext db, Guid tenantId, IReadOnlyCollection<Guid> workOrderIds, CancellationToken ct) → Task<IReadOnlyDictionary<Guid, QualificationRowSet>>` (one query per table, for the board); `QualificationRowSet(IReadOnlyList<Guid> Own, IReadOnlyList<PermitTypeNeed> PermitTypes)`; `PermitTypeNeed(Guid PermitTypeId, string Name, string? NameAr, IReadOnlyList<Guid> QualificationIds)`.
- `sealed record QualificationProblem(Guid EmployeeId, string EmployeeName, Guid QualificationId, string QualificationName, QualificationLevel Level, string? PermitTypeName, QualificationState State)` with `string StateText()`, `BlockText()`, `WarnText()`, `LeftOffText()`, `IssueItem()`, `TeamItem()`, `BannerText()` (English templates, names in the reader's language, dates through `Translator.Date`).
- `sealed record CheckResult(IReadOnlyList<QualificationProblem> Problems)` with `IReadOnlySet<Guid> Blocked`, `IEnumerable<QualificationProblem> Blocks`, `IEnumerable<QualificationProblem> Warns`, `static CheckResult None`.
- `static class QualificationCheck`:
  - `Task<DateOnly> TodayAsync(CmmsDbContext db, DateTimeOffset now, CancellationToken ct)`; `Task<DateOnly> JobDayAsync(CmmsDbContext db, WorkOrder w, DateTimeOffset now, CancellationToken ct)`.
  - `Task<IReadOnlyList<QualificationNeed>> NeedsAsync(CmmsDbContext db, WorkOrder w, CancellationToken ct, bool unsaved = false)`: empty at once when the organization has no active qualification; `unsaved` reads `w.QualificationIds` and `db.WorkOrderPermitRequirements.Local` for `w.Id` (the copy just made), otherwise `QualificationRows.LoadAsync`.
  - `Task<CheckResult> CheckAsync(CmmsDbContext db, IReadOnlyList<QualificationNeed> needs, IReadOnlyCollection<Guid> employeeIds, DateOnly day, CancellationToken ct)`: `None` at once when either is empty; loads only those people's records of those qualifications.
  - `Task<CheckResult> ForWorkOrderAsync(CmmsDbContext db, WorkOrder w, IReadOnlyCollection<Guid> employeeIds, DateOnly day, CancellationToken ct, bool unsaved = false)`.
  - `Task<IReadOnlyList<QualificationNeed>> NeedsForPlanAsync(CmmsDbContext db, Guid? pmTaskId, Guid? assetId, IReadOnlyCollection<Guid> own, CancellationToken ct)`.
  - `Task<bool> AnySetUpAsync(CmmsDbContext db, CancellationToken ct)` (one `Qualifications.AnyAsync(q => q.IsActive)`).
- `POST /qualifications/check` (`workorders.view`) `QualificationCheckInput(Guid? WorkOrderId, Guid? PmTaskId, Guid? AssetId, Guid? SiteId, List<Guid>? QualificationIds, List<Guid> EmployeeIds, DateOnly? Day)` (without a work order: the plan's needs from the template, the asset and the unsaved own list; `SiteId` is the new work's site) → `{ day, people: [{ employeeId, level: "block" | "warn" | null, messages }] }` (messages translated; block sentences for blocks, warn sentences for warns).
- Detail `Qualifications = { needed: [{ id, name, level, source: "template" | "added" | "permitType", permitType }], gaps: [{ employeeId, qualificationId, level, text }], banner }` (`source` "template" when the id is in the template's current list; `banner` = the first Block problem's `BannerText()`, else null).

- [ ] **Step 1: Write the failing tests** in `QualificationCheckTests`:
  - `Nothing_to_check_without_requirements`: an organization with no qualification → `NeedsAsync` empty; with ELIC but no requirement → empty; the detail's `needed` and `gaps` are empty and `banner` null.
  - `Templates_copy_and_permit_types_are_read_live` (C6): a template with FORK → a new work order's list is [FORK]; editing the template after → the work order keeps [FORK]; ELEC (required through `SafetyRig.RequireAsync`) gains ELIC after creation → the need ELIC Block appears.
  - `PM_generation_takes_the_union_of_round_templates`: a round with one asset's own template needing CSE-T and the PM's needing FORK → the work order's list holds both.
  - `The_check_route_answers_before_saving`: `pmTaskId` whose plan has ELEC needing ELIC, two people (valid, ended) → the ended one `level: "block"` with "Ali Hassan can't be put on this job. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026."; the other `null`.
  - `The_lifted_load` (8.6): a planner limited to a branch, with the work order in the branch and its ELEC requirement added by someone else, adding the ended electrician through `PUT` is refused (Task 6 reuses this; here assert `NeedsAsync` under the planner's context returns the Block need).
  - `Today_is_the_organizations_date` (Review Focus 1): organization zone Africa/Cairo; a record with `ExpiresOn` 2026-12-05; a work order with no planned or due day; `TodayAsync` at 2026-12-05T21:30Z → 5 Dec and the check passes; at 2026-12-05T22:30Z → 6 Dec and the gap is Ended On 5 Dec.
  - `Inactive_and_deleted_qualifications_are_not_checked` (C11).
  - `The_work_order_list_is_edited_with_workorders_edit`: `PUT /work-orders/{id}/qualifications` adds FORK → answer warns for an assignee without it; an 11th id → "At most 10 qualifications."; a Technician → 403.
  - `Planned_types_mirror_the_missing_list` (F17): a work order with round assets reads no asset plan; an inactive permit type in a plan is left out; six planned types give five; `PlannedTypeIdsAsync` equals the ids `MissingAsync` reports as missing for the same inputs.
  - `The_list_of_closed_work_is_refused` (F21): `PUT /work-orders/{id}/qualifications` on a Closed work order answers 400 "This work order is no longer open, so its plan can't change. Reopen it first." and the list is unchanged. The route uses `PlannableAsync`.
  - `The_detail_shows_needs_gaps_and_banner`: ELEC requirement, an assignee with ended ELIC → `banner` "Ali Hassan has no valid Electrical licence, which Electrical work needs. The permit can't be issued while they are on the job."
- [ ] **Step 2:** Run `FullyQualifiedName~QualificationCheckTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~QualificationCheckTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~SafetyPlanTests|FullyQualifiedName~SafetyLibraryTests|FullyQualifiedName~.TemplateTests.|FullyQualifiedName~PmRoundTests|FullyQualifiedName~ApiDocsTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): requirements on templates, permit types and work orders, and the check (0.41.0)`.

### Task 5: Creation's two modes and the creation messages (B1)

**Model tier:** most capable (one change inside the creation path for every caller; nothing saved or queued on a refusal).

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Qualifications/QualificationBlockedException.cs` (with `CheckMode` and `QualificationOutcome`).
- Modify:
  - `Features/WorkOrderEndpoints.cs`: `CreateAsync` (:1040, F15) gains `CheckMode check = CheckMode.Background, Action<QualificationOutcome>? onQualifications = null` (appended). New order after `configure` and `db.WorkOrders.Add`: steps; `SafetyPlans.CopyAsync`; the check for every assignee on the job day with `unsaved: true` (Person: throw on any Block; Background: remove blocked people from `w.Assignees` and add `CheckedNote`/`CheckedAfterNote` over the `created` note, with the left-off and warn items, as "Decided in this plan" says); `onQualifications`; then `mail.WorkOrderCreatedAsync` and `mail.TeamGivenAsync(..., leftOff)`; then `AssetChecklists.AppendAsync` and the rest. `POST /work-orders` (:305) uses Person mode and adds `QualificationWarnings` (translated) to its answer. The catch sits **outside** `Atomic.RunAsync` (F14): the exception propagates out of the atomic block, the transaction rolls back, and the handler then answers `ToValidator().Problem()`. A refused create still uses up a work order number (Task 17's guide says so).
  - `Features/EmailOutbox.cs`: `TeamGivenAsync(CmmsDbContext db, ITenantContext ctx, WorkOrder w, CancellationToken ct, IReadOnlyCollection<Guid>? leftOff = null)` excludes `leftOff`.
  - `Features/WorkRequestEndpoints.cs` `ApproveCoreAsync` (:251): Person when `autoNote` is null, Background otherwise. The approve route (:170–178, `AtomicallyAsync` = `InTransactionAsync`) is the only caller with `autoNote` null. Catch the exception **around the `CreateAsync` call inside `ApproveCoreAsync`**, remove the added work order from the context (`db.WorkOrders.Remove`, nothing saved yet) and return `(validator, null)`, so the transaction commits nothing of the failed create and the request stays waiting (F14).
  - `Features/PmGenerator.cs`, `Features/WorkGroups.cs`, `Features/Checklists.cs` (:172): Background (the default; no code change beyond B1 unless a test needs one).
  - `Features/TechActions.cs` `workorder.create` (:475): Background; the answer's message joins the skipped-points text, the left-off sentence for "me" and the warnings, each translated.
  - `Infrastructure/StoredText.cs`: `QualificationRules.CheckedNote` and `CheckedAfterNote` in `Forms`, inserted **before** the history notes ("Generated from PM {0}", …), with a comment "equal fixed-text lengths keep list order" (F1), and their `Values` (`[Value.Items]`, `[Value.Note, Value.Items]`).
- Test: `server/FourC.Cmms.Tests/QualificationCreateTests.cs`.

**Interfaces (consumes):** Task 4 `QualificationCheck`, `QualificationProblem`.

**Interfaces (produces):**
- `public enum CheckMode { Person = 1, Background = 2 }`.
- `public sealed record QualificationOutcome(IReadOnlyList<string> Warnings, IReadOnlyList<string> LeftOff)` (English sentences).
- `public sealed class QualificationBlockedException : DomainException` (F13). Constructor `(IReadOnlyList<string> messages)`: the block sentences in English, already built with names in the reader's language. `IReadOnlyList<string> Messages` holds them untranslated; `Message` = each sentence `Translator.T`-ed on its own, then joined with a space, so an uncaught one reads in the reader's language. `Validator ToValidator()` adds each sentence translated once on `"assigneeIds"` and does not translate again; the `Problem()` call must not translate the joined text a second time.

- [ ] **Step 1: Write the failing tests** in `QualificationCreateTests`:
  - `Nothing_set_up_changes_nothing_on_create` (8.1): with no qualification, web create, request approval (by hand and automatic), PM generation (single, round and group), a checklist follow-up and the phone's create give the assignees, comments ("Generated from PM PM-0001", "Created on the phone", …) and answers 0.40.0 gives; `qualificationWarnings` is `[]`; the six new tables are empty; the e-mail and `PushMessages` rows have the same recipients as before.
  - `An_ended_licence_is_refused_on_person_paths` (8.2): the template plan has ELEC needing ELIC; web create with Ali Hassan (ended 3 Dec) → 400 with `errors.assigneeIds` == ["Ali Hassan can't be put on this job. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026."]; no work order, no e-mail and no `PushMessages` row; request approval with him → the same problem and the request stays waiting.
  - `The_job_day_decides` (8.2): planned start 10 Dec; `ExpiresOn` 9 Dec → refused; `ExpiresOn` 10 Dec → created; recording a renewal lets the first one on.
  - `Background_paths_leave_the_person_off` (8.2, 8.11): PM generation with Ali and Sara assigned and the team holding Ali: Ali is not an assignee; the comment is "Generated from PM PM-0001 Qualifications: Left off this work: Ali Hassan. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026."; `StoredText.Show(note, "ar")` is the Arabic form with the PM number, the names as written and the Arabic item and state words; Ali has no `PushMessages` row and no e-mail row ("New job" or "team given"); Sara has hers. The same for a group PM child, a checklist follow-up and automatic approval.
  - `The_phone_create_is_made_without_me` (8.2): `workorder.create` with AssignToMe for Ali on an asset whose plan has ELEC → done, the work order has no assignee, the message holds the left-off sentence.
  - `The_stored_forms_do_not_swallow_each_other` (F1; `StoredText.Arabic`): (a) the plain `CheckedNote` "Qualifications: Left off this work: Ali Hassan. Electrical work needs a valid Electrical licence: ended on 3 Dec 2026." gives the Arabic form; (b) the after-PM note "Generated from PM PM-0001 Qualifications: …" gives the Arabic of **both** parts, the PM number kept and the qualification part in Arabic (not English inside the PM form's hole); (c) a skipped-points note followed by the qualification note ("{skipped-points note} Qualifications: …") nests correctly and is Arabic throughout.
  - `A_refusal_is_translated_once` (F13): with `Accept-Language: ar`, the `assigneeIds` message equals the Arabic block sentence built once; an uncaught `QualificationBlockedException` answered through the generic handler reads in Arabic with two sentences each translated on its own and joined by a space (neither left in English nor translated twice).
  - `A_refused_approval_leaves_no_work_order` (F14): a refused request approval by a person leaves the request waiting, no work order, no e-mail and no `PushMessages` row, in the same transaction; a refused `POST /work-orders` leaves no work order row (it may use up a number).
  - `Template_warnings_never_refuse` (8.4): template FORK, Sara without it → created, `qualificationWarnings` == ["Sara Adel has no valid Forklift licence for this job: none recorded."]; PM generation assigns her and its comment names the gap.
  - `An_Arabic_reader_is_refused_in_Arabic` (Review Focus 5): `Accept-Language: ar`, ELIC with NameAr "رخصة كهربائية", ELEC "أعمال كهربائية" → the `assigneeIds` message is the Arabic block sentence with both Arabic names, the Arabic state words and an Arabic date; no English word remains but the person's name.
- [ ] **Step 2:** Run `FullyQualifiedName~QualificationCreateTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run, in two commands, `FullyQualifiedName~QualificationCreateTests|FullyQualifiedName~.WorkTests.|FullyQualifiedName~RequestTypeTests|FullyQualifiedName~.PmTests.|FullyQualifiedName~PmRoundTests|FullyQualifiedName~GroupGenerationTests|FullyQualifiedName~FollowUpTests` and `FullyQualifiedName~PhoneJobTests|FullyQualifiedName~.PushTests.|FullyQualifiedName~.EmailTests.|FullyQualifiedName~SafetyPlanTests|FullyQualifiedName~SafetyNoChangeTests|FullyQualifiedName~PartsReadyPushTests|FullyQualifiedName~StoredTextTests|FullyQualifiedName~ArabicCoverageTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): check at creation in person and background modes; creation messages after the check (0.41.0)`.

### Task 6: The other assignment paths and schedule warnings

**Model tier:** most capable (each path's answer kept equal with nothing set up).

**Files:**
- Modify:
  - `Infrastructure/Bulk.cs`: `WorkOrderBulkResult(int Updated, List<BulkSkip> Skipped, List<BulkSkip> Held, List<BulkSkip> Warnings)`.
  - `Features/WorkOrderEndpoints.cs`: `PUT /work-orders/{id}` (:335) checks before `if (!v.IsValid)`: added = new ids minus current; when `JobDay` changes, everyone; Blocks → `v.Add("assigneeIds", …)`; answer `{ Id, QualificationWarnings }`. Bulk add-people (:450): a blocked row is a `BulkSkip` with the translated block sentences; warnings → `Warnings`.
  - `Features/WorkGroupEndpoints.cs` (:102, F15): a work order with a blocked person is skipped (`Skipped` entry); warnings in `Warnings`; `Assigned` counts the rest.
  - `Features/PlanningBoardEndpoints.cs`: `/move` (:166) checks the person added (`ToEmployeeId`) and, when `Day` changes the job day, every assignee; Block → `Results.Problem(title: <each block sentence translated on its own, joined with a space>, statusCode: 400)` before any change; warnings join `warning`. `/take` (:239) checks me: Block → the same 400.
  - `Features/PmEndpoints.cs` `WarningsAsync` (:923; F12): it returns `[]` early when `s.Assets.Count == 0` (every single-asset PM) and again when no round template is stepless, so the qualification warnings are computed **separately, before those returns**, and the method returns the no-steps warning (when there is one) followed by them. They add `ScheduleEdit` per assignee lacking, today, a qualification of the template's list or of the permit types of the template's and the asset's safety plans (`NeedsForPlanAsync` over `s.PmTaskId` and, for a round, every round asset's own template).
- Test: `server/FourC.Cmms.Tests/QualificationAssignTests.cs`.

**Interfaces (consumes):** Task 4 `QualificationCheck` (`JobDayAsync`, `ForWorkOrderAsync`, `NeedsForPlanAsync`).

- [ ] **Step 1: Write the failing tests** in `QualificationAssignTests`:
  - `Nothing_set_up_changes_nothing_on_assignment` (8.1): PUT answers `{ id, qualificationWarnings: [] }`; bulk add-people gives the same `updated`, `skipped`, `held` and `warnings: []`; group assign the same `assigned`, `leftAlone`, `message` plus empty `skipped` and `warnings`; board move, day move and take give the same `warning` as 0.40.0 (null, or the due-date sentence).
  - `PUT_checks_only_people_added_unless_the_day_moves` (8.5): Ali already on (assigned before ELEC was required); a PUT changing the title passes; adding Omar (ended) is refused with the block sentence on `assigneeIds`; a PUT moving the planned day refuses because Ali doesn't hold ELIC on the new day.
  - `PUT_answers_warnings` (8.4): a work order whose own list holds FORK; a PUT adding Sara (no FORK) saves and answers `qualificationWarnings` == ["Sara Adel has no valid Forklift licence for this job: none recorded."].
  - `Bulk_skips_blocked_rows_and_lists_warnings` (8.2, 8.4): three rows, one requiring ELEC → that row in `skipped` with the sentence, two updated; a FORK template row → `warnings` entry.
  - `Group_add_skips_blocked_work_orders`.
  - `The_board_refuses_a_blocked_drop_and_a_day_move` (8.2, 8.5): drop Ali on the ELEC job → 400 with the sentence and no change; moving the job to the day after a 10-day record ends → 400; moving a person from Sara to Ali → 400 and Sara stays; a warn-level gap joins `warning` after the due-date text.
  - `Take_is_refused_for_a_blocked_person`.
  - `The_lifted_load_holds_for_a_branch_planner` (8.6).
  - `Schedule_edit_warns` (spec "Exact values"): a PM whose template plan has ELEC and Ali among assignees → `warnings` contains "Ali Hassan has no valid Electrical licence today and will be left off generated work until it is recorded."; it saves. Add (F12): the same on a single-asset PM (no round assets, so the early return was taken before), and on a round whose templates all have steps (the no-steps early return); and a PM with no-steps templates still returns the no-steps warning first, then the qualification warning.
- [ ] **Step 2:** Run `FullyQualifiedName~QualificationAssignTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~QualificationAssignTests|FullyQualifiedName~PlanningBoardTests|FullyQualifiedName~BulkTests|FullyQualifiedName~GroupActionTests|FullyQualifiedName~.PmTests.|FullyQualifiedName~AccessWindowTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): check on edit, bulk, group, board and take; schedule warnings (0.41.0)`.

### Task 7: The permit issue check and name-only holders (B2)

**Model tier:** standard.

**Files:**
- Modify: `Core/Safety/PermitRules.cs` (`public const string NameOnlyHolder = "Choose the holder from your people or a contractor company."`); `Features/Safety/PermitEndpoints.cs`: `RequestAsync` (:223) refuses a holder with neither `HolderEmployeeId` nor `HolderCompanyId` when the type has qualifications; `IssueAsync` (:303) after the validity check (:341): the same B2 refusal for the permit's holder, then the check for the holder employee and every assignee on the organization-local day of `now` and of `validTo` (any gap on either → `PermitIssue` with `IssueItem()`s joined `"; "`); the permit detail gains `ContractorNote` (the text, when the holder is a company and the type has qualifications) and `NeedsQualifications` (bool); `Localization/ar.json`.
- Test: `server/FourC.Cmms.Tests/PermitQualificationTests.cs`.

**Interfaces (consumes):** Task 4 `QualificationCheck.CheckAsync`, `QualificationProblem.IssueItem()`; 0.40.0 `SafetyRig.PermitAsync`.

- [ ] **Step 1: Write the failing tests** in `PermitQualificationTests`:
  - `Issue_is_refused_while_people_on_the_job_lack_it` (8.3): Ali assigned before the ELEC requirement; ELEC requested with holder Sara (valid) → issue refused "This permit can't be issued while people on the job lack a qualification it needs: Ali Hassan: Electrical licence ended on 3 Dec 2026."; removing Ali → issued; recording Ali's renewal instead → issued.
  - `Issue_checks_the_valid_until_day`: Sara's ELIC ends today; valid until 23:00 local today → issued; valid until 02:00 local tomorrow → refused.
  - `The_holder_employee_is_checked`: holder Omar (ended), no assignees → refused naming Omar.
  - `A_contractor_holder_is_not_checked`: holder company → issued; the detail's `contractorNote` is "A contractor's qualifications aren't kept in CMX. Check them before you sign."
  - `A_name_only_holder_is_refused_for_qualified_types` (8.3 B2): request with only `holderName` → 400 "Choose the holder from your people or a contractor company."; a name-only permit made before ELEC gained ELIC → issue and re-issue refused the same.
  - `Types_without_qualifications_behave_as_before`: HOT (no qualifications) with a name-only holder → requested and issued as in 0.40.0; `contractorNote` null.
- [ ] **Step 2:** Run `FullyQualifiedName~PermitQualificationTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~PermitQualificationTests|FullyQualifiedName~.PermitTests.|FullyQualifiedName~PermitRulesTests|FullyQualifiedName~ArabicCoverageTests|FullyQualifiedName~LocalizationFileTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): permit issue check and picked holders for qualified types (0.41.0)`.

### Task 8: Reminders, overdue tools and the bell

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Qualifications/ReminderNotifier.cs`.
- Modify: `Core/Notifications/OutboundEmail.cs` (`EmailEvents.QualificationEnding`, `ToolOverdue`, in `All`, not in `Grid`); `Features/EmailOutbox.cs` and `Features/Push.cs` (two methods each); `Features/AlertEndpoints.cs` (`QualificationsEnding`, `ToolsOverdue`); `Program.cs` (singleton + hosted service); `server/FourC.Cmms.Tests/ApiTests.cs` fixture (`Reminders:AutoRun` false, beside :66); `Localization/ar.json`.
- Test: `server/FourC.Cmms.Tests/QualificationReminderTests.cs`.

**Interfaces (consumes):** Task 2 `RemindDue`, `EndedDue`, `ToolRules.Overdue`; Task 1 entities (tests insert checkouts directly).

**Interfaces (produces):**
- `EmailOutbox.QualificationNoticeAsync(CmmsDbContext db, ITenantContext ctx, EmployeeQualification r, bool ended, CancellationToken ct)`: e-mail and push to the employee's user in their language ("Your {0} ends on {1}." / "Your {0} ended on {1}."), `EventKey` `qualification.ending`.
- `EmailOutbox.ToolOverdueAsync(CmmsDbContext db, ITenantContext ctx, ToolCheckout c, CancellationToken ct)`: to the holder employee's user, else `OutById`; `EventKey` `tool.overdue`.
- `ReminderNotifier : BackgroundService` with `Task<(int Reminded, int Ended, int Overdue)> RunOnceAsync(DateTimeOffset now, CancellationToken ct, Guid? onlyTenant = null, int maxPerTenant = 200)`: the `ContractNotifier` shape; each record saved with its notice in a context of its own; an error on one record is logged and the pass goes on; `RemindedFor`, `EndedNotifiedFor` and `OverdueNotifiedAt` are set whether or not e-mail is on.
- Bell: `QualificationsEnding` (int?, `people.manage`) and `ToolsOverdue` (int?, `inventory.view`).
- Step 4's `.AlertTests.` has dots on purpose (F18): `FullyQualifiedName~AlertTests` would also run `ContractAlertTests` and `SignInAlertTests`.
- The e-mail settings labels for the two new events (`email.events.qualification_ending`, `email.events.tool_overdue`) are web texts and are added in Task 13 (F5).

- [ ] **Step 1: Write the failing tests** in `QualificationReminderTests`:
  - `An_early_reminder_goes_once` (8.10): `ExpiresOn` = today + 30 (organization zone) → one e-mail row and one `PushMessages` row to the holder's user with "Your Electrical licence ends on {date}."; `RemindedFor` set; a second pass queues nothing.
  - `The_ended_notice_goes_once_within_7_days`: `ExpiresOn` = today − 1 → "Your Electrical licence ended on {date}." once; `ExpiresOn` = today − 8 → nothing.
  - `No_reminder_after_a_renewal`, `None_to_inactive_or_anonymised_people`, `None_for_an_inactive_qualification`.
  - `Reminders_follow_the_organizations_date`: Cairo; `ExpiresOn` = 4 Jan, RemindDays 30; at 21:30Z on 4 Dec nothing; at 22:30Z on 4 Dec (5 Dec local) one reminder.
  - `An_Arabic_holder_reads_Arabic`.
  - `The_overdue_tool_notice_goes_once` (8.10): a checkout due back a minute ago → one e-mail and push "Insulation tester (U-0001) was due back at {time}. Please return it." to the holder's user; with no holder employee → to the person who checked it out; a second pass nothing.
  - `At_most_200_records_per_organization_per_pass`.
  - `The_bell_counts` (C35): a Maintenance Manager sees `qualificationsEnding` 2 (one ending in 10 days, one ended 20 days ago; one replaced by a later record not counted) and `toolsOverdue` 1; a Technician gets `qualificationsEnding` null; with nothing set up both are 0.
- [ ] **Step 2:** Run `FullyQualifiedName~QualificationReminderTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~QualificationReminderTests|FullyQualifiedName~.AlertTests.|FullyQualifiedName~EmailGridTests|FullyQualifiedName~.PushTests.|FullyQualifiedName~ArabicCoverageTests|FullyQualifiedName~LocalizationFileTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): reminders, overdue tool notices and the bell (0.41.0)`.

### Task 9: Crews: lead, crew type, adding a team's members and crew hours

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Qualifications/Crews.cs`.
- Modify:
  - `Features/TeamEndpoints.cs`: `TeamInput` gains `Guid? LeadEmployeeId = null, Guid? CrewTypeId = null, bool? ManagesCrew = null`; lead must be an active member; list and detail return `leadEmployeeId`, `leadName`, `crewTypeId`; POST/PUT answer `{ id, warnings }`.
  - `Features/WorkOrderEndpoints.cs`: `POST /work-orders/{id}/team-members` `{ teamId }` (`workorders.edit`); `POST /work-orders/{id}/labor/crew` (`workorders.execute`); both call `RequireOpenAsync` first (F21).
  - `PmGenerator.cs:307`, `TechEndpoints.cs:85` and the other allowlisted lines move with these edits: update `guard-filter-lift-allowlist.txt` in the same commit (Global Constraints, F4).
  - `Features/PlanningBoardEndpoints.cs`: `POST /planning/team` `{ workOrderId, teamId, day? }` (`workorders.edit`): a day sets `PlannedStart` (as `/move`) before adding.
  - `Features/PmEndpoints.cs`: `ScheduleInput.AddTeamMembers` (`bool?`, left out = kept; on without a team → "Choose a team to add its members."); detail echoes it.
  - `Features/PmGenerator.cs` (:265) and `Features/WorkGroups.cs` (:52): with `AddTeamMembers` and a team, assignees ∪ `Crews.MembersAtSiteAsync` at generation time.
  - `Features/TechActions.cs` `labor.add` (:290): another person needs `workorders.logForOthers` or `Crews.LeadMayLogAsync`.
  - `Features/TechEndpoints.cs`: per job `CrewLeadId`; `Can.LogCrew`.
- Test: `server/FourC.Cmms.Tests/CrewTests.cs`.

**Interfaces (consumes):** Task 4 `QualificationCheck`; Task 5 background mode in creation.

**Interfaces (produces):**
- `Crews.MembersAtSiteAsync(CmmsDbContext db, Guid teamId, Guid siteId, CancellationToken ct) → Task<List<Guid>>` (active members whose `SiteIds` is empty or contains the site).
- `Crews.AddMembersAsync(CmmsDbContext db, ITenantContext ctx, EmailOutbox mail, WorkOrder w, Guid teamId, CancellationToken ct) → Task<CrewAddResult>`: sets `TeamId`; checks each new member on the job day; adds the passing ones; `AssigneesAddedAsync` for them only.
- `CrewAddResult(int Added, int Eligible, IReadOnlyList<string> LeftOff, IReadOnlyList<string> Warnings, string? Message)`; `Message` = "Added {0} of {1} team members. Left off: {2}." (items `TeamItem()` joined `"; "`) when someone was left off, else null.
- `Crews.LeadMayLogAsync(CmmsDbContext db, Guid me, Guid person, WorkOrder w, CancellationToken ct) → Task<bool>`: `w.TeamId`'s team is active, its `LeadEmployeeId == me`, I am an active member, and the person is a member of that team or an assignee.
- `CrewHoursInput(DateOnly WorkDate, decimal Hours, decimal OvertimeHours, List<CrewHoursRow> Rows, string? Notes)`; `CrewHoursRow(Guid EmployeeId, decimal? Hours, decimal? OvertimeHours)`; `Crews.LogAsync(CmmsDbContext db, ITenantContext ctx, Guid workOrderId, CrewHoursInput input, CancellationToken ct) → Task<Validator>` (each row through `AddLaborAsync`, rows' own hours when given; anyone outside assignees ∪ team members → "Choose people from this job's crew."; all or nothing).
- Bundle: job `CrewLeadId` (Guid?); `Can.LogCrew` = `logForOthers` or the person leads an active team.

- [ ] **Step 1: Write the failing tests** in `CrewTests`:
  - `The_lead_must_be_an_active_member`: a non-member lead → "The lead must be a member of the team."; an inactive member → the same; a PUT without `managesCrew` keeps the lead.
  - `A_crew_type_warns_per_member`: crew type "Electrical crew" needing ELIC; a team of that type with Ali (ended) → saved, `warnings` == ["Ali Hassan has no valid Electrical licence, which this crew type needs: ended on 3 Dec 2026."]; `GET /crew-types` lists Ali under `missing`.
  - `TeamId_alone_adds_nobody` (8.7, C18).
  - `Adding_a_team_leaves_off_and_names_blocked_members` (8.7): ELEC work; team of Ali (ended), Sara, Omar (valid), Hoda (other site) → assignees Sara and Omar, `TeamId` set, message "Added 2 of 3 team members. Left off: Ali Hassan (Electrical licence: ended on 3 Dec 2026)."; the same through `/planning/team` with a day.
  - `AddTeamMembers_takes_members_at_generation_time` (8.7, C19): add Omar to the team after saving the PM → his name is on the next generated work order; a blocked member is left off with the note.
  - `Crew_hours_land_at_each_persons_rate` (8.7, C20): rates 100, 120, 80; 6 h each → three `WorkOrderLabor` rows at their own rates; the maintenance-costs labour equals 1,800; a row outside the crew → refused, nothing saved.
  - `The_lead_logs_crew_hours_on_the_phone` (8.7): the lead without `logForOthers` queues `labor.add` for two members → done at their rates; a non-lead member → rejected; a person outside the team and job → rejected.
  - `Crew_routes_refuse_closed_work` (F21): `POST /work-orders/{id}/team-members` and `POST /work-orders/{id}/labor/crew` on a Closed work order answer 400 "This work order is closed. Reopen it to make changes." (`RequireOpenAsync`), with no assignee added and no labour row.
  - `The_bundle_marks_the_lead`: `crewLeadId` on the team's job; `can.logCrew` true for the lead.
- [ ] **Step 2:** Run `FullyQualifiedName~CrewTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~CrewTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~.TeamTests.|FullyQualifiedName~.TechTests.|FullyQualifiedName~PhoneJobTests|FullyQualifiedName~.PmTests.|FullyQualifiedName~GroupGenerationTests|FullyQualifiedName~TimesheetTests|FullyQualifiedName~ApiDocsTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(crews): team lead, crew types, adding a team's members and crew hours (0.41.0)`.

### Task 10: Tools: the flag, checkout and return, the charge and the 0.24.0 refusals

**Model tier:** most capable (offline times, idempotent queue, races, unchanged cost plumbing).

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Tools/ToolDesk.cs`, `ToolEndpoints.cs`.
- Modify:
  - `Features/InventoryEndpoints.cs`: `PartInput` gains `bool? IsTool = null, decimal? ToolRate = null` (left out = kept) with the refusals of Global Constraints; part views return them.
  - `Features/SerialUnitsService.cs`: `FitAsync` (:154), `RegisterFittedAsync` (:327) and `MakeUnitAsync` (:344; F6: it turns an already fitted asset into a unit of a serial part, which for a tool part would give a fitted tool) refuse tool parts (`NoFit`); `TransferAsync` (:268), `SendForRepairAsync` (:278) and `ScrapAsync` (:307, gains `bool forLostTool = false`) refuse a unit with an open checkout (`ToolDesk.OpenCheckoutProblemAsync`).
  - `Features/SerialUnitEndpoints.cs`: fit lists leave tool units out; the make-unit route (:311) and the register-fitted route answer `NoFit` for a tool part; the unit's detail answer gains `IsTool`.
  - `Features/AssetEndpoints.cs` (detail, :191/209; F8): units carry `IsTool` (the part's flag), so the web can decide whether to show a unit's Checkouts. Task 15 reads it.
  - `Features/WorkOrderEndpoints.cs` `DELETE /{id}/costs/{costId}` (:642): a row with `ToolCheckoutId` → `CostLocked`.
  - `Features/TechActions.cs`: cases `tool.checkout` and `tool.return` (the `lockout.apply` pattern at :516).
  - `Features/TechEndpoints.cs`: `/tech/stock` units gain `IsTool`, `OutTo`; bundle `MyTools`, per job `Tools { Planned, Out }` (Planned filled in Task 11), `Can.Tools`.
  - `Program.cs`; `Localization/ar.json`.
- Test: `server/FourC.Cmms.Tests/ToolDeskTests.cs`.

**Interfaces (consumes):** Task 2 `ToolRules`; Task 1 entities.

**Interfaces (produces):**
- `CheckoutInput(Guid? EmployeeId, Guid? WorkOrderId, DateTimeOffset? DueBackAt, string? Notes)`; `ReturnInput(decimal? Hours, string? Notes, string? RowVersion)`; `ChangeReturnInput(decimal Hours, string? RowVersion)`.
- **`ToolDesk` saves and catches inside (F3).** `CheckOutAsync`, `ReturnAsync` and `LostAsync` call `SaveChangesAsync` themselves and catch two things, because `TechActions.RunOnceAsync` (:185–227) turns a bare `DbUpdateException` into `PriorAsync ?? throw new InvalidOperationException("Change neither applied nor recorded.")` (a 500 the phone retries forever) and a concurrency exception into the generic "changed by someone else":
  - a `DbUpdateException` whose inner message names `UX_ToolCheckouts_OpenPerUnit`: reload, throw `DomainException` with `AlreadyOut` (holder and time of the open checkout), 400 on the web, rejected on the phone;
  - a `DbUpdateConcurrencyException` on return or lost: reload, throw a conflict exception carrying `ReturnedConflict` ("This tool was already returned by {0} at {1}. Reload to see it."), 409 on the web, **done** on the phone (the phone's text is `AlreadyReturned`, "Already returned by {0} at {1}.").
  Every other `DbUpdateException` keeps propagating. The callers (routes and `TechActions`) do not save again after a `ToolDesk` call.
- `ToolDesk.CheckOutAsync(CmmsDbContext db, ITenantContext ctx, Guid unitId, CheckoutInput input, DateTimeOffset at, CancellationToken ct) → Task<ToolCheckout>` (saves; the index violation → `DomainException(AlreadyOut)` as above).
- `ToolDesk.ReturnAsync(CmmsDbContext db, ITenantContext ctx, Guid checkoutId, ReturnInput input, DateTimeOffset at, CancellationToken ct) → Task<ReturnOutcome>`; `ReturnOutcome(ToolCheckout Checkout, WorkOrderCost? Charge, string? Note)`. **Return time (F19):** `ReturnedAt = max(at, OutAt)`, so a phone whose queued `at` is before the server's `OutAt` never gives negative hours or sticks on "Hours used can't be more than…"; the time out, the default hours and the charge's `CreatedAt` use that value.
- `ToolDesk.ReturnWithoutIdAsync(CmmsDbContext db, ITenantContext ctx, Guid unitId, decimal? hours, DateTimeOffset at, CancellationToken ct) → Task<ReturnOutcome>` (F2, option A; the phone's `tool.return` with no checkout id): looks only for an open checkout of the unit with `OutById == ctx.UserId` and returns it as `ReturnAsync` does. If there is none: the unit's latest checkout is closed → done `AlreadyReturned` ("Already returned by {0} at {1}."); anything else, including an open checkout made by someone else → rejected `NotCheckedOut` ("This tool isn't checked out."). One `Where(c => c.OutById == ctx.UserId)` in this method.
- `ToolDesk.LostAsync(CmmsDbContext db, ITenantContext ctx, Guid checkoutId, ReturnInput input, DateTimeOffset at, CancellationToken ct) → Task<ReturnOutcome>`.
- `ToolDesk.ChangeAsync(CmmsDbContext db, ITenantContext ctx, Guid checkoutId, ChangeReturnInput input, CancellationToken ct) → Task<ToolCheckout>`.
- `ToolDesk.OpenCheckoutProblemAsync(CmmsDbContext db, Guid unitId, CancellationToken ct) → Task<string?>` (`CheckedOut` with holder name and out time).
- Routes: `GET /tools?storeId=&state=&partId=` (`inventory.view`): unit id, part, unit number, serial, store, state ("inCrib", "out", "overdue", "atRepair", "lost"), holder, work order, outAt, dueBackAt, open checkout id; `GET /tools/units/{unitId}/checkouts` (`inventory.view`) with hours, rate and charge; `POST /tools/{unitId}/checkout`, `POST /tools/checkouts/{id}/return`, `POST /tools/checkouts/{id}/lost`, `PUT /tools/checkouts/{id}` (`inventory.transact`).
- Phone payloads: `ToolCheckoutPayload(Guid UnitId, Guid? WorkOrderId, DateTimeOffset? DueBackAt)` (to me); `ToolReturnPayload(Guid? CheckoutId, Guid UnitId, decimal? Hours)` (without `CheckoutId` it goes through `ToolDesk.ReturnWithoutIdAsync`, F2). `at` is clamped as today and is the out or return time.
- Bundle: `MyTools` [{ checkoutId, unitId, unitNumber, partName, workOrderId, workOrderNumber, outAt, dueBackAt, overdue }]; job `Tools.Out` [{ checkoutId, unitId, unitNumber, partName, employeeName, outAt, dueBackAt }]; `Can.Tools` (`inventory.transact`).

- [ ] **Step 1: Write the failing tests** in `ToolDeskTests`:
  - `Marking_a_part_as_a_tool`: not serial → "Only a part with serial numbers can be a tool."; a kit → "A kit or a shelf item can't be a tool."; units fitted → "Units of this part are fitted to assets, so it can't be a tool."; unmarking with one out → "Tools of this part are checked out. Return them first."; rate 100,000.01 → refused.
  - `A_job_checkout_is_charged_at_return` (8.8): rate 15; checkout to Sara for WO-1 at 09:00, return 12:30 with 3.5 h → one `WorkOrderCost` (Description "Tool: Insulation tester (U-0001)", Quantity 3.5, UnitCost 15, Reference "U-0001", `ToolCheckoutId`, `CreatedAt` = 12:30); the detail's `Totals.OtherCost` 52.50; `ReportEndpoints.CostLinesAsync` for the month has the line at 52.50; the maintenance-costs report's "other" for the month rises by 52.50; no stock ledger row; `UnitRules.StateOf` is still InStore in its store.
  - `The_rate_is_the_one_at_checkout` (8.8): rate changed to 20 after checkout → charge 52.50.
  - `No_charge_for_a_person_only_checkout_or_closed_work` (8.8, C25, C31): return note "Not charged: the work order is closed." on Closed work.
  - `Hours_are_checked` (8.8): 3 h out, 3.5 → "Hours used can't be more than the time the tool was out (3 h)."; empty → the default.
  - `The_tool_line_cant_be_deleted_and_changes_follow_the_return` (8.8, C30): delete → "This cost comes from returning a tool. Change the return on the tool instead."; `PUT` hours 2 → the row's quantity 2; 0 → row removed; on Closed work → "The work order is closed, so this tool charge can't change."; a stale row version → 409.
  - `A_second_return_answers_409`: "This tool was already returned by Sara Adel at {time}. Reload to see it."
  - `Two_checkouts_at_once` (Review Focus 3, F3): two contexts load the in-crib unit; the first saves; the second answers 400 "Already checked out to Sara Adel at 09:00." and one open checkout exists. Through the phone (`tool.checkout` run by `TechActions.RunOnceAsync`) the loser is **rejected** with the same text, not an `InvalidOperationException` and not retried.
  - `Two_returns_at_once` (F3): two contexts load the same open checkout; the first return saves; the second answers 409 "This tool was already returned by Sara Adel at {time}. Reload to see it." on the web and **done** "Already returned by Sara Adel at {time}." on the phone; one charge row only. A `tool.lost` race answers the same.
  - `Other_save_errors_still_propagate` (F3): a `DbUpdateException` that does not name `UX_ToolCheckouts_OpenPerUnit` is not turned into `AlreadyOut`.
  - `The_return_time_is_never_before_the_checkout` (F19): a return queued with `at` 10 minutes before `OutAt` is recorded at `OutAt`: hours 0, no charge, no "Hours used can't be more than…" refusal and the queue item is done.
  - `Making_a_unit_of_a_tool_part_is_refused` (F6): `POST /assets/{id}/make-unit` and the register-fitted route with a tool part → 400 "A tool can't be fitted to an asset. Check it out instead."; the asset stays a plain asset; nothing is created.
  - `The_unit_answers_say_it_is_a_tool` (F8): `GET /assets/{id}` of a unit of a tool part has `isTool` true on its unit data, false for a unit of an ordinary serial part and for a plain asset; `GET /serial-units/{id}` has `isTool`.
  - `Refusals_while_out` (8.9): transfer, send for repair and scrap → "This tool is checked out to Sara Adel since {time}. Return it first."; fit (any time) → "A tool can't be fitted to an asset. Check it out instead."; fit lists leave the unit out.
  - `Mark_lost` (8.9, C28): records hours and `LostAt`; the unit's status is Disposed (`UnitRules.StateOf` Scrapped) and its Scrapped movement's note is "Lost while checked out to Sara Adel (WO-00012)"; the store quantity drops by one through a `UnitMove` ledger row; a job checkout's hours are charged as a return's would be.
  - `Checkout_refusals`: not in the crib → "This tool isn't in the crib."; neither person nor job → "Check the tool out to a person, a job or both."; a job at another site → "The job must be at the tool's site."; Closed work → "Tools can't be checked out to closed or cancelled work."; due back 31 days ahead → "Due back can be at most 30 days ahead."
  - `Offline_checkout_and_return` (8.9): `tool.checkout` with `at` 2 h back and `tool.return` with `at` now and 1.5 h → out and back at the queued times; a second offline `tool.checkout` of the unit → rejected "Already checked out to Sara Adel at {time}."; a repeated return → done "Already returned by Sara Adel at {time}."
  - `A_return_queued_without_a_checkout_id` (Review Focus 4): both actions queued before sync, the return carrying only `unitId` → it closes the open checkout the first made (`OutById` = the caller), the charge dated at the return's `at`; a return for a unit never checked out → rejected "This tool isn't checked out."; a repeated one after it closed → done "Already returned by {0} at {1}."
  - `A_return_without_an_id_leaves_other_checkouts` (F2, option A): a phone queues `tool.checkout` of unit U to its job, then `tool.return` of U without an id. Meanwhile the office checks U out to someone else. At sync the queued checkout is rejected ("This tool isn't in the crib."), the queued return is rejected "This tool isn't checked out.", and the office's checkout stays open with no `ReturnedAt`, no `ReturnedById`, no hours and no `WorkOrderCost` row.
  - `The_phone_sees_tools`: `/tech/stock` unit `isTool` true and `outTo` "Sara Adel"; the bundle's `myTools` lists the checkout with `overdue` after due back.
- [ ] **Step 2:** Run `FullyQualifiedName~ToolDeskTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~ToolDeskTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~UnitFitTests|FullyQualifiedName~UnitActionTests|FullyQualifiedName~UnitRepairTests|FullyQualifiedName~SerialGuardTests|FullyQualifiedName~PhoneUnitTests|FullyQualifiedName~PhoneStockTests|FullyQualifiedName~.InventoryTests.|FullyQualifiedName~AssetCostTests|FullyQualifiedName~ApiDocsTests|FullyQualifiedName~ArabicCoverageTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(tools): tool checkout, return, charge and lost, on the web and the phone (0.41.0)`.

### Task 11: Planned tools, the shortage warning and the board

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Tools/ToolPlan.cs`.
- Modify:
  - `Features/PmEndpoints.cs`: `TaskInput` gains `List<TaskToolInput>? Tools = null` (left out = kept, ≤ 30 lines, tool parts only); detail returns tools with rate and planned cost.
  - `Features/PlanningEndpoints.cs` (group `g`): `POST /work-orders/{id}/tools`, `PUT /work-orders/{id}/tools/{lineId}`, `DELETE /work-orders/{id}/tools/{lineId}`, each through `PlannableAsync` (F21).
  - Edits to `PmGenerator.cs`, `TechEndpoints.cs` and `InventoryEndpoints.cs` here move allowlisted lines: update `guard-filter-lift-allowlist.txt` in the same commit (F4).
  - `Features/WorkOrderEndpoints.cs`: `CreateAsync`'s template branch copies `PmTaskTool` → `WorkOrderTool` with `DefaultStoreAsync`; the detail gains `Tools { Planned, Out, Returned }` and `Planned.ToolHours`, `Planned.ToolCost` (inside `Planned.TotalCost`).
  - `Features/PmGenerator.cs` and `Features/WorkGroups.cs` `configure`: tool lines summed per part over round templates (group: whole quantity, hours ÷ share); `Features/Planning.cs` `CopyPlanAsync`: tool lines.
  - `Features/TechEndpoints.cs`: job `Tools.Planned` [{ partId, partName, quantity, plannedHours, storeId }].
  - `Features/PlanningBoardEndpoints.cs`: `BoardJob` gains appended `string? QualificationMark = null` ("block" | "warn"), `string? QualificationText = null`, `string? ToolText = null`; the answer gains `Teams` [`BoardTeam(Guid Id, string Name, Guid? LeadEmployeeId, List<Guid> MemberIds)`] (active teams with a member among the people); `GET /planning/board` takes `qualificationId` (people holding it on every shown day). Gap queries run only when `QualificationCheck.AnySetUpAsync` is true, and then once for all shown jobs through `QualificationRows.LoadManyAsync` and one records query. Shortage queries run only when `WorkOrderTools.AnyAsync()` is true, through one `ToolPlan.ShortagesAsync` call.
- Test: `server/FourC.Cmms.Tests/ToolPlanTests.cs`.

**Interfaces (consumes):** Task 2 `ToolRules.Shortages`; Task 4 `QualificationCheck`; Task 10 checkouts (Out and Returned lists).

**Interfaces (produces):**
- `TaskToolInput(Guid PartId, int Quantity, decimal? PlannedHours)`; `WorkOrderToolInput(Guid PartId, Guid? StoreId, int Quantity, decimal? PlannedHours, string? Notes)`.
- `PlannedToolView(Guid Id, Guid PartId, string PartNumber, string PartName, Guid? StoreId, string? StoreCode, int Quantity, decimal? PlannedHours, decimal Rate, decimal PlannedCost, string? Shortage)`.
- `ToolPlan.LinesAsync(CmmsDbContext db, WorkOrder w, CancellationToken ct) → Task<List<PlannedToolView>>`; `ToolPlan.ShortagesAsync(CmmsDbContext db, IReadOnlyCollection<(Guid WorkOrderId, DateOnly Day)> jobs, CancellationToken ct) → Task<ILookup<Guid, string>>` (translated `Short` texts per work order).

- [ ] **Step 1: Write the failing tests** in `ToolPlanTests`:
  - `Template_tools_are_copied` (spec §1): a template with 1 megger, 2 h → a new work order's line in the site's default store; PM generation of a round with an own template adds both templates' lines summed; a group child keeps quantity 1 with hours halved on a split of 2; Duplicate copies the lines.
  - `Limits`: the 31st line → "At most 30 tools."; quantity 11 → "A tool's quantity is 1 to 10 units."; hours 1,001 → "Planned hours are 0 to 1,000."; a part that isn't a tool → "This part isn't a tool." (`ToolRules.NotATool`), on the template and on the work order.
  - `Planned_tools_refuse_closed_work` (F21): `POST`, `PUT` and `DELETE /work-orders/{id}/tools…` on a Closed work order answer 400 "This work order is no longer open, so its plan can't change. Reopen it first." (`PlannableAsync`, as planned parts) and change nothing.
  - `Shortage_on_the_day_never_blocks` (8.9, C29): two work orders on 10 Dec each planning 1 megger at store A with 1 unit → both show "Short of Insulation tester on 10 Dec 2026: 2 planned, 1 in Main store."; one moved to 11 Dec → neither; both still save, start and assign.
  - `Planned_tool_cost_is_in_the_planned_total` (C37): 2 h × 1 × 15 → `Planned.ToolCost` 30, `Planned.TotalCost` includes it; without planned tools every `Planned` and `Totals` figure equals 0.40.0's.
  - `The_board_marks_and_groups`: an ELEC job with Ali → `qualificationMark` "block" with the text; a FORK gap → "warn"; the shortage job → `toolText`; `teams` lists the electrical team with its lead; `qualificationId` = ELIC keeps only people holding it all week.
  - `Nothing_set_up_board_is_unchanged` (8.1): every job's new fields are null and people, jobs, earlier and unscheduled equal 0.40.0's.
  - `Nothing_set_up_costs_are_unchanged` (8.1): a work order and a work group with labour, issued parts, a contractor line and an "other" cost, and no tools → `CostLinesAsync`, the detail's `Totals` and `Planned`, the group totals, budget against actual and the KPI cost tile each equal the sum of those rows, and no line has a `ToolCheckoutId`.
- [ ] **Step 2:** Run `FullyQualifiedName~ToolPlanTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~ToolPlanTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~PlanningBoardTests|FullyQualifiedName~PlannedPartsTests|FullyQualifiedName~GroupGenerationTests|FullyQualifiedName~BudgetReportTests|FullyQualifiedName~KpiTrendTests|FullyQualifiedName~AssetHealthReadTests|FullyQualifiedName~ApiDocsTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(tools): planned tools, shortage warning and board marks (0.41.0)`.

### Task 12: The two reports

**Model tier:** standard.

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Qualifications/PeopleReports.cs`; `server/FourC.Cmms.Api/Features/Tools/ToolReports.cs`.
- Modify: `Core/Dashboards/SavedReport.cs` (`ReportChoices` gains `Guid? TradeId = null, bool? ShowEnded = null`); `Features/ReportEndpoints.cs` (`ReportArgs` gains the same; `Catalog` entries; the route takes `tradeId` and `showEnded`); `Features/Dashboards/ReportRunner.cs` (switch and args, :53 and :84); `server/FourC.Cmms.Tests/ReportArabicTests.cs` (both keys); `Localization/ar.json`.
- Test: `server/FourC.Cmms.Tests/QualificationReportTests.cs`.

**Interfaces (produces):**
- `new("expiring-qualifications", "People", "Expiring qualifications", "Each person's latest record of every qualification that ends soon or has ended, with days left.", Permissions.PeopleView, [new Param("days", "select", [30, 60, 90 as options], 60), new Param("showEnded", "bool", null, true), SiteP, new Param("tradeId", "trade")])`.
  - `showEnded` (F11): a `bool?` that the server reads as `ShowEnded ?? true`; absent means "show ended". The web sends `'false'` explicitly when the box is unticked (Task 13), because `boolParam` sends only when ticked.
  - `days`: the select's options are the strings "30", "60", "90", default "60" (a string; `ReportRunner` :53 clamps days, and a saved report or the runner's 180 counts as 60).
  - The category "People" is new: its name `rep.cat.People` is added to both locales (Task 13).
- `new("tool-use", "Inventory", "Tool use", "Every tool checkout in the period: who held it, for which job, hours charged and the charge.", Permissions.InventoryView, [Range, SiteP])`.
- `PeopleReports.ExpiringAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct) → Task<ReportResult>`: columns person, code, trades, qualification, kind, number, issued, ends, daysLeft, state, hasFile; latest record per person and qualification not replaced by a later one; ended ones within the last 90 days when `ShowEnded`; site = people whose sites include it (empty sites = all); summary: ended, ending within 30 days, ending within the window, people affected. Dates organization-local. A `Days` other than 30, 60 or 90 (a saved report or the runner's default of 180) counts as 60.
- `ToolReports.ToolUseAsync(CmmsDbContext db, ReportArgs a, CancellationToken ct) → Task<ReportResult>`: columns tool, unit, store, heldBy, workOrder, out, dueBack, back, hours, rate, charge, state (returned, overdue, lost, out); summary: checkouts, hours charged, charges, overdue now, lost in the period.

- [ ] **Step 1: Write the failing tests** in `QualificationReportTests`:
  - `Expiring_lists_latest_records_only`: Ali ended 20 days ago (days left −20, state Ended), Sara ending in 10 days, Omar renewed (not listed), Hoda ending in 75 days (only with 90); `showEnded` false hides Ali; trade and site filters narrow; summary figures match.
  - `Tool_use_lists_checkouts`: the Task 10 checkout → hours 3.5, rate 15, charge 52.50, state returned; an overdue one state overdue; summary.
  - `Both_reports_are_in_Arabic_and_in_their_categories`: the catalog lists "People" with `expiring-qualifications` (`people.view`) and `tool-use` under Inventory; an Arabic run has Arabic column titles and state words.
  - `A_saved_report_keeps_trade_and_show_ended` (F11): a saved "Expiring qualifications" with `showEnded=false` and a `tradeId` runs through `ReportRunner` with both and omits the ended; one saved without `showEnded` still shows them.
  - `Show_ended_defaults_to_true`: the route with no `showEnded` lists ended records; `showEnded=false` hides them.
- [ ] **Step 2:** Run `FullyQualifiedName~QualificationReportTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `FullyQualifiedName~QualificationReportTests|FullyQualifiedName~ReportArabicTests|FullyQualifiedName~SavedReportTests|FullyQualifiedName~ReportRunnerTests|FullyQualifiedName~DashboardTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): Expiring qualifications and Tool use reports (0.41.0)`.

### Task 13: Web — people, crews, templates, permit types, parts and reports

**Model tier:** standard.

**Files:**
- Create: `web/src/pages/people/QualificationsTab.tsx`, `CrewTypesTab.tsx`, `PersonQualifications.tsx` (drawer from a person's row: records, renew, files), `qualifications.ts`, `qualifications.test.ts`; `web/src/pages/pm/TemplateTools.tsx`.
- Modify: `web/src/pages/people/PeoplePage.tsx` (tabs Qualifications and Crew types; team form Lead and Crew type with `managesCrew: true`, the save's `warnings`); `web/src/pages/pm/TemplatePage.tsx` (Qualifications multi-select ≤ 10, Tools section); `web/src/pages/safety/PermitTypeEditor.tsx` (Qualifications multi-select); `web/src/pages/pm/PmScheduleFormPage.tsx` ("Add the team's members to each work order" with a team; the save's warnings shown); `web/src/pages/inventory/PartFormPage.tsx` ("This part is a tool", "Hourly charge", only when serial); `web/src/pages/reports/ReportsPage.tsx` (`CATEGORY_ICON.People = IconUsers`; `days` with options as a Select (`daysParam` :95 is a NumberInput today); `trade` param; `showEnded` by name, where `boolParam` (→ `components` :99/108/173) sends only when ticked, so `showEnded` sends `'false'` when unticked and nothing otherwise, F11); `web/src/pages/reports/savedReports.ts` (:6/69/81/91) and `web/src/pages/reports/printFilters.ts` (carry `tradeId` and `showEnded` as they carry `categoryId`); `web/src/components/EmailPreferences.tsx` (:37) and `web/src/pages/settings/NotificationSettings.tsx` (:88/108) need no code change: they render `t('email.events.<key>')` and its description, and `en.json` has `email.events.permit_ending` (:2065) but nothing for the two new events (F5); locales. Locale texts this task adds (en / ar):
  - `email.events.qualification_ending`: "Qualification ending" / "انتهاء صلاحية مؤهل"; its description "Your own licence, certificate or training is about to end or has ended." / "اقتراب انتهاء رخصتك أو شهادتك أو تدريبك أو انتهاؤه" (Arabic: controller's wording).
  - `email.events.tool_overdue`: "Tool overdue" / "أداة متأخرة"; its description "A tool you hold, or one you checked out, is past its due-back time." / "أداة بحوزتك أو صرفتَها تجاوزت موعد إعادتها" (Arabic: controller's wording).
  - `rep.cat.People`: "People" / "الأفراد" (Arabic: controller's wording).
  - The days options "30 days", "60 days", "90 days" / "30 يومًا"، "60 يومًا"، "90 يومًا" (Arabic: controller's wording); the checkbox "Show ended" / "إظهار المنتهية" (Arabic: controller's wording); "Ends within" / "ينتهي خلال" (as the spec's state words).

**Interfaces (consumes):** Tasks 3, 4, 9, 10, 11, 12 routes.

**Interfaces (produces)** in `qualifications.ts`: `stateLabel(state: { status: string; on?: string; daysLeft?: number }, t, formatDate): string` (Valid, "Ending in N days", "Ended on {date}", "Starts on {date}", None recorded); `stateColor(status): 'green' | 'yellow' | 'red' | 'gray'`; `defaultExpiry(issuedOn: string, months?: number | null): string | null`; `kindLabel(kind, t)`.

- [ ] **Step 1: Write the failing tests** in `qualifications.test.ts`: `defaultExpiry('2026-01-10', 36) === '2029-01-09'`, `defaultExpiry('2026-01-10', null) === null`; `stateLabel` for each status in English and Arabic ("ينتهي خلال 10 يوم", "انتهى في …", "غير مسجل"); `stateColor('Ending') === 'yellow'`; locale tests: every new key in both languages; a `renderHtml` of `QualificationsTab` with two rows shows the codes and the kind words. Add (F5), in the style of `web/src/pages/safety/safety.test.ts:61–68`: `email.events.qualification_ending` and `email.events.tool_overdue` each have a label and a description in both languages, with the English labels "Qualification ending" and "Tool overdue". Add (F11): `rep.cat.People` exists in both languages; the Expiring report's `days` choice has options "30", "60", "90" with default "60"; `showEnded` unticked sends `'false'`, ticked sends nothing or `'true'`; `savedReports.ts` and `printFilters.ts` round-trip `tradeId` and `showEnded` (a saved report with `showEnded=false` reopens unticked).
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web qualifications`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web people`, `WT=$WT $H/cmx-web reports`, `WT=$WT $H/cmx-web safety`, then `FullyQualifiedName~LocalizationFileTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): web catalogue, records, crew types, template and part settings (0.41.0)`.
- [ ] **Step 6 (F9):** Run `BRANCH=feature/qualifications-0.41.0 WT=$WT $H/cmx-web-build` (type-check and build of the committed branch). Expected: PASS; fix any type error and commit it.

### Task 14: Web — the work order, permits and bulk answers

**Model tier:** standard.

**Files:**
- Create: `web/src/pages/work/qualificationsPanel.ts`, `qualificationsPanel.test.ts`, `WorkOrderTools.tsx`, `CrewHoursDialog.tsx`, `tools.ts`, `tools.test.ts`.
- Modify: `web/src/pages/work/WorkOrderPlanning.tsx` (needed list with sources, add/remove own list, read-only permit-type rows); `WorkOrderDetailPage.tsx` (banner, red/amber chips on assignee rows, Tools section, Crew hours button with `workorders.execute`, tool icon on cost lines); `WorkOrderFormPage.tsx` (assignee picker asks `/qualifications/check` and greys blocked people with the reason; "Add the team's members" next to Team; `qualificationWarnings` shown after save; a 400 on `assigneeIds` shown on the field); `woTotals.ts` (planned tool cost line); `RequestPermitDialog.tsx` (B2: for a type with `qualificationIds`, the holder must be picked from people or contractor companies; a typed name alone disables Request with the sentence); `web/src/pages/permits/PermitDialogs.tsx` (Issue shows `contractorNote`); bulk `warnings` listed after `skipped` in `web/src/components/list/BulkBar.tsx` (`showBulkResult`, `bulkTitle`), with `warnings?` added to the result type in `web/src/components/list/types.ts` (:17) and a test in `web/src/components/list/BulkBar.test.ts` (F16: the bulk answer is shown there, not in `WorkOrdersPage.tsx`); `WorkGroupPages.tsx` (group assign `skipped` and `warnings`); locales.

**Interfaces (consumes):** Tasks 4–7, 9–11.

**Interfaces (produces):**
- `qualificationsPanel.ts`: `chipFor(gaps: Gap[], employeeId: string): { color: 'red' | 'yellow'; text: string } | null` (red wins); `pickerOptions(people, check): { value; label; disabled; description }[]` (blocked → disabled with the message; warn → enabled with the message); `holderMustBePicked(type?: { qualificationIds?: string[] | null }): boolean`.
- `tools.ts`: `plannedToolCost(lines): number`; `isToolCost(cost: { toolCheckoutId?: string | null }): boolean`; `defaultReturnHours(outAt: string, now: string, zone: string): number` (the server's rule).

- [ ] **Step 1: Write the failing tests:**
  - `qualificationsPanel.test.ts`: `chipFor` red over yellow; null without gaps; `pickerOptions` disables the blocked person with "Ali Hassan can't be put on this job. …"; `holderMustBePicked` true for `['id']`, false for `[]`, `null` and `undefined`.
  - `tools.test.ts`: `plannedToolCost` 2 h × 1 × 15 = 30; `isToolCost`; `defaultReturnHours` 22:00–02:00 Cairo → 4.
  - `woTotals.test.ts`: the planned tool line appears only when `toolCost > 0`.
  - `renderHtml` of `RequestPermitDialog` with a qualified type and only a typed name shows the B2 sentence and a disabled Request; with HOT it is enabled.
  - `BulkBar.test.ts` (F16): a bulk answer with `warnings: [{ …sentence }]` lists them after the skipped rows with a title of their own; an answer with `warnings: []` or none gives today's text unchanged.
  - Locales: every new key in both languages.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web work`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web work`, `WT=$WT $H/cmx-web permits`, `WT=$WT $H/cmx-web BulkBar`, then `FullyQualifiedName~LocalizationFileTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(qualifications): work order requirements, tools, crew hours and picked permit holders on the web (0.41.0)`.
- [ ] **Step 6 (F9):** Run `BRANCH=feature/qualifications-0.41.0 WT=$WT $H/cmx-web-build`. Expected: PASS; fix any type error and commit it.

### Task 15: Web — the board, Inventory › Tools, unit checkouts and the bell

**Model tier:** standard.

**Files:**
- Create: `web/src/pages/inventory/ToolsPage.tsx`, `toolsPage.ts`, `toolsPage.test.ts` (checkout, return, lost and change dialogs inside the page).
- Modify: `web/src/pages/planning/board.ts` and `board.test.ts` (`groupByTeam`, `markFor`); `PlanningPage.tsx` (Group by team switch, drop on a team header → `POST /planning/team`, marks with hover text, "People with" filter); `web/src/App.tsx` (route `inventory/tools`); `web/src/pages/inventory/InventoryPage.tsx` (link to Tools with `inventory.view`); `web/src/pages/assets/AssetUnits.tsx` (F8: the unit's card, which reads `/serial-units/{id}`, gets a Checkouts section shown when the unit's `isTool` is true, from Task 10's `isTool` on the serial-unit and asset detail answers; the make-unit part picker (:100, `/parts` list) leaves out parts with `isTool`, F6); `web/src/pages/inventory/PartUnits.tsx` (no "Register as fitted" for a tool part, F6) and the `PartListItem` type (`isTool`); `web/src/components/AlertBell.tsx` and `AlertBell.test.ts` (`qualificationsEnding` → the Expiring report; `toolsOverdue` → Tools filtered to overdue); locales.

**Interfaces (consumes):** Tasks 8, 10, 11 routes.

**Interfaces (produces):**
- `board.ts`: `groupByTeam(people: BoardPerson[], teams: BoardTeam[]): { team: BoardTeam | null; people: BoardPerson[] }[]` (lead first, then by name; people in no team last under null; a person in two teams under each); `markFor(job): { color: 'red' | 'yellow'; text: string }[]` (qualification mark, then tool mark).
- `toolsPage.ts`: `stateLabel(state, t)` (في المخزن, مصروفة, متأخرة, مفقودة, at repair); `filterRows(rows, { storeId?, state?, partId? })`; `returnHoursDefault(row, now, zone)`; `showCheckouts(unit: { isTool?: boolean }): boolean`; `makeUnitParts<T extends { isTool?: boolean }>(parts: T[]): T[]`.

- [ ] **Step 1: Write the failing tests:**
  - `board.test.ts`: `groupByTeam` puts the lead first and unteamed people last; `markFor` gives red then a tool mark; no marks when the fields are null.
  - `toolsPage.test.ts`: state words in both languages; filters; the return default 3 h for 09:00–12:00.
  - `AlertBell.test.ts`: the two counts show only when > 0 and link to their pages; null hides them.
  - `toolsPage.test.ts` (F6, F8): `showCheckouts(unit: { isTool?: boolean })` is true only for a tool unit; `makeUnitParts(parts)` drops parts with `isTool`.
  - Locales.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web planning`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web planning`, `WT=$WT $H/cmx-web inventory`, `WT=$WT $H/cmx-web AlertBell`, then `FullyQualifiedName~LocalizationFileTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(tools): planning board crews and marks, Tools page, unit checkouts and bell (0.41.0)`.
- [ ] **Step 6 (F9):** Run `BRANCH=feature/qualifications-0.41.0 WT=$WT $H/cmx-web-build`. Expected: PASS; fix any type error and commit it.

### Task 16: Phone — my qualifications, my tools, job tools and whole-crew hours, offline

**Model tier:** standard.

**Files:**
- Create: `web/src/tech/tools.ts`, `tools.test.ts`, `web/src/tech/ToolsSection.tsx`, `MyToolsPage.tsx`, `MyQualificationsPage.tsx`, `crew.ts`, `crew.test.ts`.
- Modify: `web/src/tech/types.ts` (`myQualifications`, `myTools`, job `tools`, `crewLeadId`, `can.tools`, `can.logCrew`; stock unit `isTool`, `outTo`); `outbox.ts` (types `tool.checkout`, `tool.return`); `overlay.ts` (`withQueued` applies queued checkouts and returns to the job's `tools.out`; `unitsWithQueued` sets `outTo` on stock units; new `myToolsWithQueued(tools: MyTool[], queue: QueuedChange[], jobs: TechJob[], me: string): MyTool[]` for My tools); `JobPage.tsx` (Tools section; `HoursModal` gains "Whole crew" when `can.logForOthers` or I am `crewLeadId`: ticks for the job's crew, the same hours, an edit per row, one `labor.add` per person); `TechApp.tsx` (menu: My qualifications, My tools); `StockPages.tsx` (tool units show "Out to {name}"); `JobUnits.tsx` (:29, F7: `spares` is built from `unitsWithQueued(stock?.units ?? [], …)` and lists every spare unit, so a technician could queue a fit the server refuses; it now filters through `fitCandidates`); `labels.test.ts` (`families` gains `'tool'`); `overlay.test.ts`, `outbox.test.ts`; locales (`tech.tools.*`, `tech.qualifications.*`, `tech.change.tool.checkout|return`).

**Interfaces (consumes):** Tasks 3, 9, 10, 11 bundle fields and actions.

**Interfaces (produces):**
- `tools.ts`: `checkoutPayload(unitId: string, workOrderId?: string, dueBackAt?: string)`; `returnPayload(row: { checkoutId?: string; unitId: string }, hours?: number)` (no `checkoutId` for a checkout still queued); `needsHours(row): boolean` (true only for a job checkout); `defaultHours(outAt, now, zone): number`; `isOverdue(row, now): boolean`; `pickUnits(stockUnits, partId, storeId)` (in-crib units of a planned part); `fitCandidates<T extends { isTool?: boolean }>(units: T[]): T[]` (F7: drops tool units; used by `JobUnits.tsx` for the Fit-a-unit picker).
- `crew.ts`: `crewRows(job: TechJob, hours: number, overtime: number): { employeeId: string; name: string; hours: number; overtimeHours: number }[]`; `mayLogCrew(bundle, job): boolean`.

- [ ] **Step 1: Write the failing tests:**
  - `tools.test.ts`: `returnPayload` for a queued checkout has `unitId` and no `checkoutId` (Review Focus 4, phone side); `needsHours` false for a person checkout; `defaultHours` 2 h → 2; `isOverdue` after due back; `pickUnits` leaves out units already out; `fitCandidates` (F7) drops a unit with `isTool: true` and keeps an ordinary spare, and a `renderHtml` of `JobUnits` with one tool unit and one spare offers only the spare in the Fit picker.
  - `overlay.test.ts`: a queued `tool.checkout` shows the unit in `myTools` and "Out" on the job before sync; a queued return removes it; a stock unit shows `outTo` me.
  - `outbox.test.ts`: both types queue with `at`.
  - `crew.test.ts`: `crewRows` gives every crew member the same hours; `mayLogCrew` true for the lead without `logForOthers`, false for a member.
  - `labels.test.ts` finds `tech.change.tool.*`; every new `tech.*` key in both languages.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web tech`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web tech`, then `FullyQualifiedName~LocalizationFileTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(tools): my qualifications, my tools, job tools and whole-crew hours on the phone (0.41.0)`.
- [ ] **Step 6 (F9):** Run `BRANCH=feature/qualifications-0.41.0 WT=$WT $H/cmx-web-build`. Expected: PASS; fix any type error and commit it.

### Task 17: Demo Suit sample data, docs and changelog

**Model tier:** cheap.

**Files:**
- Create: `server/FourC.Cmms.Core/Services/SampleQualifications.cs` (`public static Task<int> SeedAsync(CmmsDbContext db, CancellationToken ct = default)`, returns records made); `docs/QUALIFICATIONS_CREWS_AND_TOOLS.md`.
- Modify: `Features/AdminEndpoints.cs` (after the `SamplePermits` line :477: `await db.InTransactionAsync(tk => SampleQualifications.SeedAsync(db, tk), ct);`); `CHANGELOG.md`; `docs/TECHNICIAN_APP.md`, `docs/PERMITS_AND_LOCKOUT.md`, the planning board and serial units guides, `docs/REQUESTS_AND_NOTIFICATIONS.md`, `docs/API.md`, `docs/ROADMAP.md`.
- Test: `server/FourC.Cmms.Tests/SampleQualificationsTests.cs`.

**Interfaces (consumes):** Task 1 entities; 0.40.0 standard permit types (ELEC, CSE).

**Interfaces (produces):** `SeedAsync` (spec §7): ELIC Electrical licence (رخصة كهربائية, Licence, 36 months); FORK Forklift licence (رخصة رافعة شوكية, Licence); CSE-T Confined space training (تدريب الأماكن المحصورة, Training, 24 months); FA First aid certificate (شهادة الإسعافات الأولية, Certificate, 24 months); ELEC needs ELIC, CSE needs CSE-T; three sample electricians (valid; ending in 10 days; ended last month); crew type "Electrical crew" (طاقم كهربائي) needing ELIC; the sample electrical team (made if missing) with a lead and that type; one sample PM with `AddTeamMembers`; a serial tool part "Insulation tester" (جهاز قياس العزل, rate 15) with two units in the sample store: one returned from a closed sample work order with 2.5 h charged (its `WorkOrderCost` row), one out to a sample technician on an open job, due back yesterday. Writes rows directly; nothing is made when a qualification already exists.

- [ ] **Step 1: Write the failing tests** in `SampleQualificationsTests`:
  - `Sample_data_shows_the_card`: four qualifications; ELEC needs ELIC; three records with states Valid, Ending (10), Ended; the bell's `qualificationsEnding` 2 and `toolsOverdue` 1; the closed work order's `Totals.OtherCost` 37.50; checking the ended electrician on an ELEC job gives the Block sentence.
  - `Loading_twice_adds_nothing`.
- [ ] **Step 2:** Run `FullyQualifiedName~SampleQualificationsTests`. Expected: FAIL.
- [ ] **Step 3:** Implement `SampleQualifications`; write the guide (catalogue and records, renewals, files, reminders and the bell, requirements and levels with the matrix and every message (and that a create refused for a qualification still uses up a work order number, F14), permit issue and picked holders, crews and crew hours, tools: flag, checkout, return, charge, lost, overdue, planned tools and shortage, reports, phone, permissions, limits, and "what it does not do" from the non-goals and "Left for 0.41.x"); the doc updates of §Permissions and migration; `CHANGELOG.md` `## [0.41.0] - 2026-12-06` in plain words: no new permission, the migration `Qualifications0410` (additive; no rows; new columns nullable or default 0), the two e-mails (fixed recipients), the new config keys `Reminders:AutoRun` and `Reminders:IntervalMinutes` (no new stack parameters or secrets), the two bell counts and the two reports; every route of Tasks 3, 4, 9, 10 and 11 in `docs/API.md`.
- [ ] **Step 4:** Run `FullyQualifiedName~SampleQualificationsTests|FullyQualifiedName~SamplePermitsTests|FullyQualifiedName~ReportArabicTests|FullyQualifiedName~ApiDocsTests|FullyQualifiedName~LocalizationFileTests|FullyQualifiedName~ArabicCoverageTests|FullyQualifiedName~GuardFilterLift|FullyQualifiedName~AuditScopeTests|FullyQualifiedName~NameColumnTests|FullyQualifiedName~ActivityReviewTests`. Expected: PASS. Check by hand that `docs/API.md` lists every route of those tasks.
- [ ] **Step 5:** Commit `feat(qualifications): sample data, guide, docs and changelog (0.41.0)`.

---

## Real-data check (the controller's release gate after Task 17; not an implementer task)

Run on the throwaway copy (Cmms036, MEG and EGA) with no AI key; two copies, one on v0.40.0 and one on this build, where a comparison is needed. Thresholds as the spec gives them.

1. **Migration:** time it (above 60 s a finding; above 5 minutes alarming). SQL: the six tables are empty; every new id-list column is null; `Teams.LeadEmployeeId`, `Teams.CrewTypeId`, `Parts.ToolRate`, `WorkOrderCosts.ToolCheckoutId` null everywhere; `Parts.IsTool` and `PmSchedules.AddTeamMembers` 0 everywhere; the roles' permission lists byte-equal before and after; `Seats.CountAsync` unchanged.
2. **Assignment unchanged:** on each database, 20 open work orders (PM and manual; with and without a team; Open, InProgress, OnHold), on both builds: create with three assignees through the web API; add a person by PUT; change the planned day by PUT; bulk-add two people over 10 rows; a board move, a day move and a take; approve one request. Outcomes, answers (older fields) and messages equal; the new tables empty. Time 50 board moves (p95 above 300 ms a finding; above 1 s alarming).
3. **PM generation:** the next 30 days on both copies; count, numbers, assignees, steps, parts and comments match. Time both (+20 % a finding; +50 % alarming).
4. **Labour and cost figures unchanged:** maintenance costs (12 months, by month and by asset), budget against actual, labour hours, the KPI cost tiles, asset health for the top 20 assets, `Totals` and `Planned` of 30 work orders, two work group totals: equal to the cent. SQL: `SUM(Hours*Rate + OvertimeHours*OvertimeRate)` of `WorkOrderLabor`, count and sum of `WorkOrderCosts`, issue totals equal before and after the migration.
5. **Speed:** the planning board for MEG's busiest week, `/tech/bundle` for MEG's busiest technician (payload growth above 10 % a finding), `/tech/stock` (above 2 s a finding; above 5 s alarming); the bell (above 300 ms a finding; above 1 s alarming).
6. **Set up on EGA:** ELIC (36 months); three electricians valid, ending in 10 days, ended; ELEC needs ELIC; one electrical template with ELEC in its plan and FORK as its own requirement. Every person path with the ended electrician → refused with the message; the valid one passes with the FORK warning. Generate the PM: the ended one is left off, the note in SQL. Assign him before requesting a permit, try to issue → refused; record a renewal → issue passes. Move the job past the 10-day record's end → the board refuses.
7. **Reminders:** a record's `ExpiresOn` = today + 30 in EGA's zone → within one pass exactly one e-mail row and `RemindedFor` set; a second pass nothing. The bell count and the Expiring qualifications report (above 10 s a finding; above 30 s alarming); dates local.
8. **Crews:** a team lead and "add the team's members" on one PM; generate → members assigned. Crew hours through phone actions with `at` 1 h back, as the lead without `logForOthers` → one `WorkOrderLabor` per member at that member's rate; the month's maintenance-costs labour rises by exactly their sum.
9. **Tools:** a serial part as a tool (rate 25), two units registered, one planned on a template; generate. Check out through a phone action with `at` 2 h back, return with 1.5 h → a `WorkOrderCosts` row of 37.50 with `CreatedAt` at the return and `ToolCheckoutId` set; `Totals.OtherCost` and the month's "other" each rise by exactly 37.50, nothing else moves. Fitting the unit → refused. Due back set to now − 1 minute → `ToolsOverdue` 1 and one e-mail queued. Mark lost → the unit Disposed with the note, the store quantity down by one through a `UnitMove` ledger row. Time the Tools page and the Tool use report (report thresholds).
10. **Logs and memory:** no exceptions; note the app's peak memory. Throw the throwaway away afterwards.
