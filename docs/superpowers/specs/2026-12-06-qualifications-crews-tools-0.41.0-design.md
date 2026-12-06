# CMX 0.41.0: Qualifications, crews and tools (design)

Status: DECIDED under the owner's go-ahead of 5 Dec 2026: "go ahead in full automatic mode, release and deploy with your picks fro 0.40.0, 0.41.0 and 0.42.0." There is no approval stop. Every call the owner would normally make is listed under "Calls made for the owner" at the end. The branch `feature/qualifications-0.41.0` is cut from main after 0.40.0 (permits to work) merges. This design is written against `feature/permits-0.40.0` (main 38f6807 plus the 0.40.0 design commits f9b577e and 8e3e98d) and the 0.40.0 design, `docs/superpowers/specs/2026-12-05-permits-0.40.0-design.md`. It uses that design's names: `PermitType`, `WorkOrderPermitRequirement`, `SafetyPlans.CopyAsync`, `SafetyRows.LoadAsync`, `Permit.HolderEmployeeId` and the permit's Issue move. Revised the same day with the coordinator's rulings on the builder check (B1–B2, see "Builder check").

## Why

The Maximo parity roadmap card for 0.41.0 (wave 4, "Permits first, so qualifications can require them") asks for these:
- "A qualification catalogue (licence, certificate, training) per person with expiry dates and reminders".
- "Requirements on work templates and permit types; the planning board warns or blocks unqualified assignment".
- "Crew types and crews (a lead and members) assigned as one, with labour split across the crew".
- "Tools tracked one by one (reusing serial units), checked out to a person or job and back, with an hourly charge to the work order and reservation on planned work".
- "An expiring-qualifications report".
- "Rotating shift patterns over several weeks (Manage 9.2), and crew timers on the phone (Mobile 9.2)".

The card's gap rows explain why. Qualifications with expiry are a **gap**: CMX has "trades and labour rates only". Crews and crew types are **partial**: CMX has "Teams (0.9.0) and crew hours on the phone (0.11.0)". Tool crib and tool charges are a **gap**. Job plans are complete except that "planned tools are still missing". Rotating shift patterns are **partial**: CMX has "working hours and calendars per person (0.9.0, 0.19.0); no multi-week rotation". The atlas also names Graphical Crew Management as a 0.41.0 gap.

Today a plant such as EGA or MEG keeps its licence register in a spreadsheet. A planner who drags an electrician onto an electrical job has nothing to stop them if that electrician's licence lapsed last month. The tool crib signs tools out in a paper book, and a work order's cost never shows the meggers, torque wrenches and pullers it used.

The card's test of done: **"An electrician without a valid licence can't be put on an electrical permit job, and tool hours show in the work order cost."** The card builds on trades and teams (0.9.0), the planning board (0.19.0) and serial units (0.24.0). It needs 0.40.0's permit types.

## What already exists (and is reused)

- **People** (`server/FourC.Cmms.Core/People/People.cs`):
  - `Trade` (Code, Name, Color, IsActive).
  - `Employee` (Code, FullName, `TradeIds`, `SiteIds` with empty meaning every site, `HourlyRate`, `OvertimeRate`, IsContractor, CompanyId, UserId, IsActive, AnonymisedAt, `WorkingHours`). Employees are organization-wide, with no site query filter (`CmmsDbContext` line 636).
  - `Team` (Code, Name, `SiteId?` with null meaning every site, Color, `MemberIds` as a JSON id list, IsActive). A team has **no lead**. It has a site filter (`CmmsDbContext` line 1647). `TeamEndpoints.CheckForWorkAsync` and `TeamsOfAsync` (Api/Features/TeamEndpoints.cs:101 and :109). `WorkOrder.TeamId` means "its members see it on their phones". It does not add assignees.
- **Working time** (0.9.0, 0.19.0):
  - `Core/People/WorkingHours.cs` holds weekly `WorkingDay(Day, Start, End)` patterns, through `WorkingHours.ForEmployee`, `HoursOn` and `Organization`.
  - `Core/Planning/Availability.cs` holds time away and extra time. `AvailabilityQueries.DaysAsync` reads it.
  - `Core/Pm/ScheduleCalendar.cs` holds PM date calendars only.
  - **There is no multi-week rotation anywhere.** Each person's week repeats.
- **Work orders** (`Core/Work/Work.cs`):
  - `WorkOrder`: TradeId, TeamId, `Assignees`, PmTaskId, PlannedStart, DueDate, EstimatedHours, RowVersion.
  - `WorkOrderAssignee`: EmployeeId, PlannedHours.
  - `WorkOrderLabor`: Hours, OvertimeHours, with Rate and OvertimeRate snapshotted from the employee.
  - `WorkOrderPart`: planned parts, reserved in their store while the work is active.
  - `WorkOrderCost` (Entity, IAuditable): Description, Quantity, UnitCost, Vendor, Reference. Its site filter follows the work order.
- **Every assignment path:**
  - `WorkOrderEndpoints.CreateAsync` applies the input, calls `SyncAssignees` (private static), then the template branch (steps, parts → `WorkOrderPart` through `Planning.DefaultStoreAsync`), then `configure` (WorkOrderEndpoints.cs:968). **It then queues the creation e-mail and push at once** (:970: `mail.WorkOrderCreatedAsync`, which calls `push.JobAssignedAsync` and adds `PushMessages` rows, and `mail.TeamGivenAsync`), before `AssetChecklists.AppendAsync` (:975) and the save (:978). 0.40.0 adds `SafetyPlans.CopyAsync` after `configure` (B1 below moves the mail after it). Its callers:
    - web `POST /work-orders`;
    - request approval (`WorkRequestEndpoints.cs:259`, with the approver's AssigneeIds and TeamId);
    - PM generation (`PmGenerator.CreateWorkOrderAsync`, which takes the schedule's active `AssigneeIds` and `TeamId`);
    - group PMs (`WorkGroups.cs:52`);
    - the phone's `workorder.create` (AssignToMe);
    - the checklist follow-ups (`Checklists.cs:172`);
    - FMEA adopt (no assignees).
  - `PUT /work-orders/{id}` uses `SyncAssignees` and `mail.AssigneesAddedAsync`. It sets the RowVersion original value from the input.
  - `POST /work-orders/bulk` uses `BulkInput.AddAssigneeIds`. A refused row comes back as `BulkSkip(Id, Number, reason)` in `BulkResult`.
  - `WorkGroupEndpoints.cs:116` adds people to a group's work orders.
  - `PlanningBoardEndpoints`:
    - `POST /planning/move` (`MoveInput`: day, from, to, planned hours) answers `{ warning }` from `PeopleWarningAsync`, under the rule "warnings only — the board never refuses a move for them";
    - `POST /planning/take` is "Assign to me";
    - `GET /planning/board` splits each job's estimate equally across its people by default.
  - A PM's own `PmSchedule.AssigneeIds` and `TeamId` (PmEndpoints `ScheduleInput`).
  - A request type's `TeamId` (RequestTypeEndpoints.cs:62).
- **Labour and crew hours** (0.11.0):
  - `AddLaborAsync` snapshots the rates.
  - The phone's `labor.add` (`TechActions.cs:280`) takes `LaborPayload.EmployeeId` for another person, which needs `workorders.logForOthers`.
  - The bundle's job `Crew` is the assignees plus the team's members.
  - The phone's `HoursModal` (web/src/tech/JobPage.tsx) has a "whose hours" select.
  - On the web, `POST /work-orders/{id}/labor` takes any person with `workorders.execute`.
  - **There is no labour timer on the phone.**
- **How cost reaches the work order:**
  - The work order detail's `Totals` are LaborCost, PartsCost, **OtherCost** (the `WorkOrderCost` rows), ContractorCost and TotalCost. Its `Planned` comes from `Planning.Labour`.
  - Reports use `ReportEndpoints.CostLine` and `CostLinesAsync`, where **Other is `WorkOrderCost` rows dated by `CreatedAt`**. The consumers are the maintenance-costs report, budget against actual (`BudgetReport.cs:39`), `KpiCatalog.cs:261`, `AssetHealthService.cs:383`, the asset's yearly costs (`AssetEndpoints.cs:146`) and the work group totals.
  - The web shows these through `web/src/pages/work/woTotals.ts` `costLines`.
  - `POST` and `DELETE /work-orders/{id}/costs` (WorkOrderEndpoints.cs:596) need `workorders.execute`.
- **Serial units** (0.24.0):
  - A unit is an `Asset` with `PartId`. In store means InStorage with a StoreId. Fitted means Active with a parent. At repair means UnderRepair. Scrapped means Disposed.
  - `SerialUnitsService.cs` (`SerialUnits.FitAsync`, `RemoveAsync`, `TransferAsync`, `SendForRepairAsync`, `ScrapAsync`, `RegisterInStoreAsync` and others) posts a stock ledger entry for every move, so a store's quantity equals its units.
  - Plain issue is refused for serial parts. Stock counts leave them out.
  - `/tech/stock` sends spare `Units` to the phone. `UnitRules.StateOf` gives a unit's state.
- **Reservations:** the `StockReservations` view sums planned `WorkOrderPart` quantities on active work. `Reservations.InOrderOfNeed` orders them by due date, planned start and number. `Planning.CopyPlanAsync` copies planned parts and hours.
- **Work templates:** `PmTask` (`Core/Pm/Pm.cs`) has Steps, `Parts` (`PmTaskPart`), RecipientIds as a JSON id list, TradeId and EstimatedHours. `PmSchedule` has TeamId and AssigneeIds.
- **From 0.40.0:**
  - `PermitType` is organization-wide, with ELEC "Electrical work" (أعمال كهربائية) in the standard list.
  - `WorkOrderPermitRequirement` is the work order's own copy, made by `SafetyPlans.CopyAsync` at creation, by "Add from the plan" and by requesting a permit.
  - `SafetyRows.LoadAsync` is the lifted load pattern (B5).
  - The permit's Issue move is four-eyes, with `HolderEmployeeId` or `HolderCompanyId`.
  - `permits.manage` edits permit types.
- **Notifications:**
  - `ContractNotifier` is the reminder model: a per-organization pass with "today" in the organization's zone, `AlertSentFor` so each deadline alerts once, one context per record, and errors that never stop the others.
  - `EmailOutbox` provides `QueueAsync`, `UsersWithPermissionAsync` and `ReachingSiteAsync`. `EmailEvents` lists the events. Push goes through `PushOutbox`.
  - `AlertEndpoints` gives one bell count per kind, null without the permission.
  - `ReportScheduleWorker` (0.36.0) e-mails any saved report on a schedule.
- **Reports:** `ReportEndpoints.Catalog` of `ReportDef(Key, Category, Title, Description, Permission, Params)`. The categories are Work, Reliability, Costs, Assets, Inventory and Purchasing, plus Safety from 0.40.0. Icons come from `CATEGORY_ICON` in `web/src/pages/reports/ReportsPage.tsx`.
- **Permissions:**
  - `Core/Identity/Identity.cs`: `people.view` and `people.manage` ("Manage employees, trades and rates"), `workorders.edit`, `workorders.execute`, `workorders.logForOthers`, `inventory.transact`, `inventory.manage` and `pm.manage`.
  - The Technician default role (`TenantProvisioning.DefaultRoles`) has `people.view` and `inventory.transact`.
- **Attachments:** `AttachmentEndpoints.EntityPermissions` (in SupportEndpoints.cs:212).
- **Guards:** `Core/Auditing/AuditScope.cs`, `Core/People/NameColumns.cs`, and `ActivitySites` and the labels in `ActivityEndpoints.cs`.
- **The phone's queue:** `TechActions.RunAsync` applies each change once per (user, clientId), keeps `at` within 30 days with `Clamp`, and answers done or rejected. `web/src/tech` has `outbox.ts`, `overlay.ts`, `JobUnits.tsx`, `StockPages.tsx` and `DayPage.tsx`.
- **Conflicts:** the global handler (`Infrastructure.cs:320`) answers a `DbUpdateConcurrencyException` with 409 "This record was changed by someone else. Reload it and try again."
- **Demo Suit:** `Core/Services/SampleFmea.cs` is called from `AdminEndpoints.cs:475`, and 0.40.0 adds `SamplePermits` beside it.

## Goals

1. An organization-wide, bilingual qualification catalogue (licence, certificate, training). Each person has records with an issue date, an expiry date and attached files, and a history of renewals.
2. Reminders before a qualification ends and when it ends, in the organization's time zone, plus a bell count and an "Expiring qualifications" report that managers can schedule.
3. Qualification requirements on work templates and on 0.40.0's permit types. Every assignment path **blocks** people missing a permit type's qualification and **warns** about a template's. Permit issue refuses while unqualified people are on the job.
4. Crew types, and teams with a lead. A team's members can be put on work as one: from the web, from the board and on PMs. The lead logs the crew's hours once, and each member's hours land at their own rate.
5. Tools as serial units of a part marked "tool", with an hourly charge, checked out to a person or a job and back on the web and the phone, offline included. The charge lands in the work order's cost.
6. Planned tools on templates and work orders, with a day-by-day shortage warning. Overdue and lost tools are handled.
7. Plain words and Arabic for every text. 409 with a plain sentence on stale edits.

**Non-goals:**
- Rotating shift patterns over several weeks, and crew timers on the phone (see "Left for 0.41.x").
- A people × qualifications matrix, and crew "positions" by craft.
- Tool calibration dates, tool kits, and reserving a specific unit for a time slot.
- Contractor companies' qualifications.

**Anti-goals:**
- **An existing organization sees any change before it sets something up.** EGA and MEG assign, log labour and cost work every day, and none of that may change. It is guaranteed five ways:
  1. The qualification check returns "nothing to check" at once when the work order has no qualification of its own and no permit requirement whose type needs a qualification. Both lists are empty until a person fills them.
  2. The migration makes no catalogue entries, records, requirements, crew types, leads or tools, and backfills nothing. New organizations get no catalogue either.
  3. Crew behaviour is new and opt-in. `TeamId` alone keeps today's meaning, no team has a lead, and `PmSchedule.AddTeamMembers` is off.
  4. Tools exist only on parts someone marks as tools. Tool charges are `WorkOrderCost` rows written at a tool's return, so `CostLine`, `CostLinesAsync`, the work order totals and every cost report run **unchanged code**.
  5. Tests pin it. With nothing set up, every assignment path gives the same results, answers and messages as 0.40.0. PM generation makes the same work orders with the same comments. Every labour and cost figure is equal to the cent. The new tables stay empty.
- Refusing to record a fact. Labour logged by anyone, a tool's return and a lost tool are always recorded, whatever the work order's status. A requirement added to work that already has people on it is never refused.
- A block that depends on the background pass. Validity is worked out from the dates at each check, never from a stored flag.
- Silent background failure. PM generation never fails over qualifications. It leaves the person off and says so on the work order.

## Approaches

1. **Qualifications as trades.** Add an expiry to the trade list and require trades. This reuses the most, but a trade is a craft, not a licence. A person has one licence record per renewal, files and reminders, and a trade can't carry those without changing its meaning for every report that groups by trade. It fails the card.
2. **A qualification catalogue with person records, id lists on templates, permit types and work orders, and one check with two levels (chosen).**
   - One pure rule (`QualificationRules`) and one loader cover every assignment path. Paths where a person is present refuse. Background paths leave the person off and note it.
   - Crews extend the existing `Team` (a lead and a crew type) instead of adding a parallel concept.
   - Tools are serial units of a part flagged as a tool. A checkout record holds the unit while it is out, and the charge becomes a `WorkOrderCost` row, so all cost plumbing stays as it is.
3. **Maximo's model:** job plans with labour lines per craft and qualification, a crew entity with positions and a membership history, a tool crib separate from inventory with its own tool transactions, and a separate tool cost class everywhere. It is the most complete, but it is three or four releases of work and duplicates teams and the stock ledger. Parts can grow from approach 2 later (see "Left for 0.41.x").

## The design

### Exact values

- **Kinds:** `QualificationKind { Licence = 1, Certificate = 2, Training = 3 }` (رخصة، شهادة، تدريب).
- **A record is valid on day d** (an organization-local date) when `IssuedOn ≤ d` and (`ExpiresOn == null` or `d ≤ ExpiresOn`). `ExpiresOn` is the last valid day. A person **holds** qualification Q on day d when any live record of Q is valid on d. Renewals are new records, and older records stay as history.
- **States shown** (person page, phone, report):
  - **Valid** (ساري);
  - **Ending in N days** (ينتهي خلال N يوم), when `ExpiresOn` is within the qualification's `RemindDays`;
  - **Ended on {date}** (انتهى في {date});
  - **Starts on {date}** (يبدأ في {date});
  - **None recorded** (غير مسجل).
- **Today and the job day:**
  - "Today" is `OrganizationTime.Today(now, Sla.Zone(settings.TimeZone))`.
  - A work order's **job day** is its planned start day, else its due day, else today. A day before today counts as today.
  - Every assignment check judges validity on the job day.
- **Levels:**
  - **Block**: a qualification needed by a permit type that the work order requires (`WorkOrderPermitRequirement` → `PermitType.QualificationIds`).
  - **Warn**: a qualification in the work order's own list (`WorkOrder.QualificationIds`, copied from its template or added by a person).
  - When a qualification is in both, Block wins.
  - Inactive or deleted qualifications are not checked anywhere.
  - **Every person on the job must hold each required qualification.** It is not enough for one of them to hold it.
- **Who is "on the job":** the work order's assignees. For the permit issue check, the permit's holder employee too. Team members who are not assignees are not checked.
- **When the check runs:** for each person **being added**, and for **every** assignee when the planned day changes. People already on the job are never re-checked by other edits. They show a warning on the work order and the board, and permit issue catches them.
- **The warn and block matrix:**

  | Path | Block (permit type's qualification) | Warn (template's or work order's) |
  |---|---|---|
  | Web `POST /work-orders`, request approval, API | refused: a validation problem on `assigneeIds`, nothing saved | saved; the answer's `qualificationWarnings` are shown after saving |
  | Web `PUT /work-orders/{id}` | refused for people added, and for everyone when the planned day changes | saved with warnings |
  | Bulk "add people" | that row is a `BulkSkip` with the reason; the rest go through | updated; `BulkResult.Warnings` lists them |
  | Group "add people" (`WorkGroupEndpoints`) | that work order is skipped with the reason | added, with warnings |
  | Board `POST /planning/move` (add or move a person) | refused (400 with the message); the card goes back | moved; the text joins the existing `warning` |
  | Board day move | refused if an assignee won't hold it on the new day | moved, with a warning |
  | Board "Assign to me" (`/planning/take`) | refused | taken, with a warning |
  | **A team's members added as one** (web, board, PM with "add the team's members") | blocked members are **left off and named**; the others are added | added, with warnings |
  | PM generation, group PMs, any automatic creation | the person is left off; the creation comment says why | assigned; the comment names the gaps |
  | Phone `workorder.create` with "assign to me" (offline) | created without me; the answer's message says why | assigned to me; the message says what is missing |
  | 0.40.0 permit Issue and Re-issue | refused while the holder employee or any assignee doesn't hold it on the issue day **and** on the "valid until" day | – |
  | 0.40.0 permit Request and Issue with a **name-only holder** (no employee, no contractor company), for a type with qualifications (B2) | refused: "Choose the holder from your people or a contractor company." | – |
  | PM schedule edit (its assignees, from the template's list and the permit types of its safety plan) | warning only: "will be left off generated work while …" | warning |
  | Team edit (a crew type's qualifications) | – | warning per member |

  **Override: none.** A block is lifted by recording the person's qualification (`people.manage`, kept in the activity log) or by choosing someone else. Warnings need no override.
- **Messages** (English in code, Arabic in both ar.json files):
  - Block: "{0} can't be put on this job. {1} needs a valid {2}: {3}." ({1} is the permit type's name; {3} is "none recorded", "ended on 3 Dec 2026" or "starts on 10 Jan 2027".)
  - Warn: "{0} has no valid {1} for this job: {2}."
  - Left off: "Left off this work: {0}. {1} needs a valid {2}: {3}."
  - Team: "Added {0} of {1} team members. Left off: {2}." (Each left-off item reads "{name} ({qualification}: {state})".)
  - Permit issue: "This permit can't be issued while people on the job lack a qualification it needs: {0}." ({0} lists items such as "Ali Hassan: Electrical licence ended on 3 Dec 2026".)
  - Work order banner: "{0} has no valid {1}, which {2} needs. The permit can't be issued while they are on the job."
  - Schedule edit: "{0} has no valid {1} today and will be left off generated work until it is recorded."
  - Contractor holder (shown at issue): "A contractor's qualifications aren't kept in CMX. Check them before you sign."
  - Name-only holder (B2; 400 at request and issue, a `PermitRules`/`PermitGate` constant): "Choose the holder from your people or a contractor company."
  - Deleting a used qualification: "This qualification is needed by {0} templates and {1} permit types, or held by {2} people. Mark it inactive instead."
- **Reminders:**
  - **Early:** when today ≥ `ExpiresOn − RemindDays`, once per record per `ExpiresOn` (`RemindedFor`). `RemindDays` is per qualification: 0–180, default 30, and 0 means no early reminder.
  - **Ended:** on the first day after `ExpiresOn`, once (`EndedNotifiedFor`). It is sent only while `ExpiresOn ≥ today − 7`, so records entered with old dates never flood anyone.
  - **Skipped** when another live record of the same person and qualification is valid on the reminder's target day (already renewed), when the person or the qualification is inactive, or when the employee is anonymised.
  - **Sent to** the person's own user only, as e-mail and push, in their language. Managers see the bell count and the report, which they can schedule (0.36.0).
  - E-mail texts: "Your {0} ends on {1}." and "Your {0} ended on {1}."
  - Events: `EmailEvents.QualificationEnding = "qualification.ending"` and `ToolOverdue = "tool.overdue"`. Both have fixed recipients and are not in the Settings grid.
- **The background pass:** `ReminderNotifier`, built like `ContractNotifier`. It runs over writable organizations, with one `FixedTenantContext` each, and each record is saved with its e-mail in a context of its own. Start delay 120 s, interval 15 minutes, at most 200 records per organization per pass. Config keys: `Reminders:AutoRun`, `Reminders:IntervalMinutes`.
- **Bell:**
  - `QualificationsEnding`, for `people.manage`: (person, qualification) pairs whose latest record ends between today − 30 and today + 30 and has no later record. Active people and qualifications only.
  - `ToolsOverdue`, for `inventory.view`: open checkouts past due back, under the person's site filter.
  - Both are null without the permission and 0 with nothing set up.
- **Tools:**
  - `Part.IsTool` needs `IsSerialTracked`, and can't be set on a kit or a shelf item.
  - `Part.ToolRate`: an hourly charge of 0–100,000, decimal(18,2), optional (empty means 0).
  - Refusals when marking a part as a tool:
    - "Only a part with serial numbers can be a tool."
    - "Units of this part are fitted to assets, so it can't be a tool."
  - Refusal when unmarking it: "Tools of this part are checked out. Return them first."
- **A tool's state** (worked out, not stored):
  - **In the crib** (في المخزن): the unit is InStore and has no open checkout.
  - **Out** (مصروفة) to {person} for {job}, due {time}.
  - **Overdue** (متأخرة): out, past due back.
  - **At repair**.
  - **Lost** (مفقودة): scrapped through "Mark lost".
- **Checkout:**
  - Only from In the crib.
  - It is given to a person, to a job, or both. At least one is needed. The job must be at the tool's site and not Closed or Cancelled.
  - The unit does **not** change state or store, and **no stock move is posted**. The ledger still equals the units.
  - At most one open checkout per unit, enforced by a filtered unique index.
  - **Due back** defaults to 23:59 of the checkout day in the organization's zone, can be at most 30 days ahead, and is never in the past.
  - `Rate` is snapshotted from `Part.ToolRate`.
- **Return:**
  - **Hours charged**, step 0.25:
    - the default is the time out, rounded up to the next 0.25 h and capped at 12 h for each calendar day the checkout spans (organization zone);
    - the person may change it to anything from 0 up to the time out;
    - above that it is refused: "Hours used can't be more than the time the tool was out ({0} h)."
  - **The charge** is written only for a checkout to a job, when hours > 0 and the work order is not Closed or Cancelled. It is one `WorkOrderCost` row:
    - Description "Tool: {part name} ({unit number})", Quantity = hours, UnitCost = the snapshot rate;
    - Reference = the unit number, `ToolCheckoutId` = the checkout;
    - `CreatedAt` = the return time, so cost reports date it by the return.
  - A return on Closed or Cancelled work is recorded with the note "Not charged: the work order is closed."
- **The tool cost line:** it can't be deleted on the work order ("This cost comes from returning a tool. Change the return on the tool instead."). Changing the return's hours while the work order is open rewrites its row.
- **While a tool is out:**
  - Fit, transfer, send for repair and scrap are refused: "This tool is checked out to {0} since {1}. Return it first."
  - Fitting a tool unit is always refused: "A tool can't be fitted to an asset. Check it out instead."
- **Lost:**
  - "Mark lost" on an open checkout records the hours (as Return) and `LostAt`.
  - It scraps the unit through `SerialUnits.ScrapAsync` with the note "Lost while checked out to {0} ({1})". The store's quantity drops by one through the ledger.
  - A lost tool that is found is registered again as a new unit (0.24.0 `RegisterInStoreAsync`).
- **Overdue:** shown at once from `DueBackAt < now`. One e-mail and push per checkout ("{0} was due back at {1}. Please return it.") goes to the holder's user, or, when the holder has no user, to the person who checked it out.
- **Planned tools and shortage:**
  - A **planned tool line** has a tool part, a store (default `Planning.DefaultStoreAsync`), a quantity of 1–10 units and planned hours (0–1,000).
  - On a day D, a store's **demand** for a tool part is the sum of the quantities on active work orders (Open, InProgress, OnHold) whose job day is D.
  - **Supply** is that part's units at that store whose state is InStore (out or not).
  - When demand > supply, the warning reads "Short of {0} on {1}: {2} planned, {3} in {4}." It shows on the work order's Tools section and as a tool mark on the board's card. **It never blocks.** No specific unit is reserved.
  - **Planned tool cost** is planned hours × quantity × the part's rate. It goes into the work order's `Planned` total (zero without planned tools).
- **Crews:**
  - A team's **lead** (`Team.LeadEmployeeId`) must be one of its active members ("The lead must be a member of the team.").
  - **Crew type** (`Team.CrewTypeId`) is optional.
  - A crew type's `QualificationIds` are what every member should hold. The team page warns per member and never refuses.
  - **"Add the team's members"** adds the team's active members whose sites include the work's site as assignees, and sets `TeamId`, with the check per member as in the matrix.
  - **Crew hours** are one entry by the lead or a supervisor: a date, hours and overtime, and ticked people from the job's crew (assignees plus team members). Each ticked person gets **the same hours, each at their own rate**, one `WorkOrderLabor` row each, editable per row before saving.
  - On the phone, the lead of the work order's team may do this **without `workorders.logForOthers`**, for people in that crew only. Anyone else still needs `workorders.logForOthers`.
- **Limits:**
  - qualifications: 300 per organization; code 20; name 100 per language;
  - `ValidityMonths`: 1–120 or empty (the default expiry is the issue date + months − 1 day);
  - a record's number is up to 50, "issued by" 200 and notes 500; `IssuedOn` is at most one year ahead; `ExpiresOn` is at or after `IssuedOn` and within 50 years;
  - 10 qualifications per template, per permit type, per work order and per crew type;
  - crew types: 100 per organization; code 20; name 100;
  - 30 planned tool lines per template or work order; a checkout's notes 300.
- **Enums and numbers:** only `QualificationKind` is new. No `NumberKind` is needed: tools keep their unit numbers.
- **409s:** the global sentence "This record was changed by someone else. Reload it and try again." covers the qualification, the person's record, the crew type, the team and the checkout. A return or loss of a checkout that is already closed answers 409 "This tool was already returned by {0} at {1}. Reload to see it."
- **Organization time:** every time is stored in UTC. All dates (issue, expiry, job day, due back, the report's "days left") are organization-local through `OrganizationTime` and the web's date helpers.

### 1. Data

All new types live in Core: `Core/People/Qualifications.cs` (qualifications and crew types) and `Core/Inventory/Tools.cs` (tools).

- **`Qualification`** (TenantEntity, organization-wide): Code (unique per organization among live rows), Name, NameAr, Kind, ValidityMonths?, RemindDays (default 30), IsActive, RowVersion.
- **`EmployeeQualification`** (TenantEntity): EmployeeId, QualificationId (Restrict), Number?, IssuedOn (date), ExpiresOn (date?), IssuedBy?, Notes?, RemindedFor (date?), EndedNotifiedFor (date?), RowVersion.
  - Index (TenantId, EmployeeId, QualificationId) and (TenantId, ExpiresOn).
  - Files are `Attachment` rows with `EntityType = "EmployeeQualification"`.
  - When an employee is anonymised, their records lose Number, IssuedBy and Notes, and their files are deleted.
- **`CrewType`** (TenantEntity, organization-wide): Code, Name, NameAr, `QualificationIds` (JSON id list like `Team.MemberIds`), IsActive, RowVersion.
- **New columns.** Each is nullable or has a constant default, so the migration stays metadata-only:
  - `PmTask.QualificationIds`, `PermitType.QualificationIds` and `WorkOrder.QualificationIds` (nullable JSON id lists; null means none);
  - `Team.LeadEmployeeId?` and `Team.CrewTypeId?`;
  - `PmSchedule.AddTeamMembers` (bit, default 0);
  - `Part.IsTool` (bit, default 0) and `Part.ToolRate?`;
  - `WorkOrderCost.ToolCheckoutId?` (unique where not null).
- **`PmTaskTool`** (Entity + ITenantOwned, child of `PmTask`): PmTaskId, PartId, Quantity, PlannedHours?, Sequence.
- **`WorkOrderTool`** (child of `WorkOrder`): WorkOrderId, PartId, StoreId?, Quantity, PlannedHours?, Notes?, Sequence.
- **`ToolCheckout`** (TenantEntity): UnitId (the unit `Asset`, Restrict), PartId (copy), StoreId, SiteId (copied from the store), EmployeeId?, WorkOrderId?, OutAt, OutById, OutByName, DueBackAt, ReturnedAt?, ReturnedById?, ReturnedByName?, Hours?, Rate, LostAt?, OverdueNotifiedAt?, Notes?, RowVersion.
  - A check constraint requires EmployeeId or WorkOrderId.
  - A unique filtered index on (TenantId, UnitId) where `ReturnedAt IS NULL AND LostAt IS NULL AND IsDeleted = 0`.
  - Indexes on (TenantId, EmployeeId, ReturnedAt), (TenantId, WorkOrderId) and (TenantId, SiteId, DueBackAt).
- **Copies at creation** sit wherever template parts are copied today: `CreateAsync`'s template branch, the PM generator's template path (a round with per-asset templates takes their union) and `Planning.CopyPlanAsync` (tools only):
  - `w.QualificationIds = task.QualificationIds`;
  - `PmTaskTool` → `WorkOrderTool` with `DefaultStoreAsync`.

  The copy is a snapshot: a template edited later changes nothing on existing work. Permit types' lists are **read live** through the work order's own permit requirements, which are already 0.40.0's snapshot (C6).
- **Guards** (where each new entity sits):

  | Entity | Site filter | AuditScope | ActivitySites | ActivityLabels | NameColumns |
  |---|---|---|---|---|---|
  | Qualification, CrewType | none (organization-wide) | TenantEntity, recorded | – | "{Code} · {Name}" | – |
  | EmployeeQualification | none (employees are organization-wide) | TenantEntity, recorded | – | "{employee code} · {qualification code}" | – |
  | ToolCheckout | `CurrentSiteIds.Contains(SiteId)` | TenantEntity, recorded | `Own` | "{unit number} · {part name}" | OutByName/OutById, ReturnedByName/ReturnedById |
  | PmTaskTool | none (templates are organization-wide) | child of "PmTask" | – | – | – |
  | WorkOrderTool | follows the work order (`WorkOrders.Any(...)`) | child of "WorkOrder" | follows WorkOrder (a Parent) | – | – |
  | The new columns | their table's | recorded with their row | – | – | – |

  - Every new table carries TenantId, so `OrganizationExportTests` and `ClientDeletionTests` cover them. Seed a row of each where those tests ask.
  - `Qualification.Name/NameAr` and `CrewType.Name/NameAr` go into `AiTranslate.Lists`.
  - `AttachmentEndpoints.EntityPermissions["EmployeeQualification"] = (PeopleView, PeopleManage)`.
  - **The requirement loads are lifted on purpose,** as 0.40.0's B5. `QualificationRows.LoadAsync` reads the work order's `QualificationIds`, its `WorkOrderPermitRequirement` rows and their types' lists with `IgnoreQueryFilters()`, matching `TenantId` and `WorkOrderId` by hand and skipping soft-deleted rows, so no caller's site or branch scope can hide a requirement. Add GuardFilterLift entries only for statements the test reports, with the reason "The qualification check reads the work order's own requirements whatever the caller's scope, so no scope can bypass it." Records need no lift because employees have no site filter.
  - The new label lookups use `IgnoreQueryFilters` with the organization matched by hand, as the existing ones do.
  - The bell, the Tools page and the reports use the person's own filter. `ReminderNotifier` runs per organization without a site scope.

### 2. Qualifications and the check

- **`QualificationRules`** (Core, pure functions):
  - `Holds(records, qualificationId, day)`;
  - `Gaps(requirements, records, employeeIds, day)` returns `(EmployeeId, QualificationId, Level, State)` for each missing item, and returns empty at once when `requirements` is empty;
  - `State(records, qualificationId, day)` returns None recorded, Ended on, or Starts on.
- **`QualificationCheck`** (Api):
  - `ForWorkOrderAsync(db, w, employeeIds, day, ct)` loads the requirements (lifted) and only the named people's records of the required qualifications.
  - Inside `CreateAsync` it takes the in-memory lists the copies just made, because nothing is saved yet. It runs **after** `configure` and `SafetyPlans.CopyAsync`, so the permit types from template and asset plans count.
- **The two modes of `CreateAsync`:**
  - **Person:** web, API and request approval. A Block throws a validation problem, so nothing is saved.
  - **Background:** PM generation, group PMs, the checklist follow-ups, automatic creation and the phone's create. Blocked people are removed from `w.Assignees` and the note joins the creation comment.

  The mode is a parameter. Existing callers keep their behaviour because, without requirements, both modes do nothing.
- **The creation messages move (B1).** In `CreateAsync`, `mail.WorkOrderCreatedAsync` and `mail.TeamGivenAsync` move from straight after `configure` to after `SafetyPlans.CopyAsync` and the qualification check, for every caller. So they read the final `w.Assignees`:
  - a person the check left off gets no "New job" e-mail and no push (`PushMessages` row);
  - the "team given" e-mail goes to the team's members **minus anyone the check left off**, even when that person is a member of the work order's team. `TeamGivenAsync` takes the left-off ids to exclude.

  With no requirements the order of rows queued changes but their content and recipients don't, so 0.40.0's results hold.
- **`POST /qualifications/check`** (`workorders.view`) takes { workOrderId? or (pmTaskId?, assetId?, siteId), employeeIds, day? } and returns each person's gaps with their level.
  - It derives the permit types the copy would make, through 0.40.0's plan readers.
  - The web's assignee picker, the "Add the team's members" button and the board's drop use it, so blocked people show greyed out with the reason before saving. The server checks again on save.
- **Permit issue** (0.40.0's Issue and Re-issue): after 0.40.0's own checks, `QualificationRules.Gaps` runs for the holder employee and every assignee, on the issue day and on the "valid until" day. A gap refuses the issue. A contractor holder (`HolderCompanyId`, no employee) shows the note and isn't checked.
- **Name-only holders (B2).** When the permit's type has qualifications, a holder given only as a typed name (no `HolderEmployeeId`, no `HolderCompanyId`) is refused at **request and at issue** (and re-issue) with 400 "Choose the holder from your people or a contractor company." Permit types with no qualifications behave exactly as in 0.40.0.
  - 0.40.0's request and issue forms, on the web and on the phone, require the holder to be picked from the people or the contractor companies **only for types with qualifications**; for other types the typed name stays allowed.
- **The work order:** the detail answer gains `qualifications` { needed: [id, name, level, source: template, added or permit type {name}], gaps: [...] }.
  - The Planning tab lists them. People with `workorders.edit` add and remove the work order's own list. Permit types' lists are read-only there.
  - Assignee rows show a red or amber chip, and the banner appears when a block-level gap exists.

### 3. Crews

- The team form gains **Lead** (a member) and **Crew type**. The team list shows the lead. The crew type page (Settings › People) lists the team members missing its qualifications.
- **"Add the team's members"**:
  - On the work order form, next to Team: the client asks `/qualifications/check`, adds the passing members and shows who was left off.
  - `POST /work-orders/{id}/team-members` {teamId} (`workorders.edit`) does the same on the server for an existing work order.
  - On the board: `POST /planning/team` {workOrderId, teamId, day?} (`workorders.edit`).
  - On PMs: `PmSchedule.AddTeamMembers` ("Add the team's members to each work order"). The generator takes the members **at generation time**, so crew changes follow automatically.
- **The planning board:**
  - a **Group by team** switch: people rows under team headers, with the lead first;
  - dropping a job on a team header runs `POST /planning/team`;
  - job cards get a red mark (block-level gap), an amber mark (warn-level gap) and a tool mark (shortage on that day), each with its text on hover;
  - a **"People with"** filter (a qualification held on the shown day).

  With nothing set up, none of these marks shows and the answer's new fields are empty lists.
- **Crew hours:**
  - On the web: `POST /work-orders/{id}/labor/crew` {workDate, hours, overtimeHours, rows: [{employeeId, hours?, overtimeHours?}]} (`workorders.execute`), in one transaction, through `AddLaborAsync` per row.
  - On the phone, the `HoursModal`'s "whose hours" select gains **Whole crew**: ticks for the job's crew, the same hours for all, and an edit per row. It queues one `labor.add` per person, so offline works with the existing action.
  - The server rule in `TechActions` `labor.add` becomes: `LogForOthers`, **or** "I am the lead of the work order's team and the person is in that team or on the job".
  - The bundle gains `crewLeadId` per job and `can.logCrew`.

### 4. Tools

- **Part form:** "This part is a tool" (`inventory.manage`) and "Hourly charge".
- **Inventory › Tools** (`inventory.view`): one row per tool unit, with part, unit number, serial, store, state, holder, job and due back. Filters by store, state and part.
  - Actions with `inventory.transact`: **Check out** (a unit by scan or pick; to a person and/or a job; due back; notes), **Return** (hours prefilled, notes), **Mark lost** and **Change return** (hours while the work is open).
  - Routes: `GET /tools`; `POST /tools/{unitId}/checkout`; `POST /tools/checkouts/{id}/return`; `POST /tools/checkouts/{id}/lost`; `PUT /tools/checkouts/{id}`.
- **The unit's page** (0.24.0) gains a Checkouts tab with the history and the charges.
- **Templates:** a Tools section (`pm.manage`) with tool part, quantity and planned hours, beside Parts.
- **The work order's Tools section:**
  - planned tools with store, quantity, planned hours, planned cost and the shortage warning, edited with `workorders.edit` (`/work-orders/{id}/tools`);
  - tools out to this job, with Return;
  - tools returned, with hours and charge;
  - **Check out a tool**.

  The Cost tab marks tool lines with a tool icon. `Planned` gains ToolHours and ToolCost, inside TotalCost.
- **0.24.0's code:**
  - `FitAsync` and `RegisterFittedAsync` refuse tool parts.
  - Fit lists leave tool units out.
  - `TransferAsync`, `SendForRepairAsync` and `ScrapAsync` refuse a unit with an open checkout, except through Mark lost.
- **One `ToolDesk` service** holds checkout, return and lost, shared by the web endpoints and `TechActions`, as 0.40.0's `Lockout` is.

### 5. Phone

- **Bundle:**
  - `me.qualifications` [name, kind, number, issuedOn, expiresOn, state];
  - `me.tools` (my open checkouts: unit, part, job number, outAt, dueBackAt, overdue);
  - per job: `tools` { planned, out } and `crewLeadId`;
  - `can.tools` (`inventory.transact`) and `can.logCrew`.

  `/tech/stock`'s spare `Units` gain `isTool` and `outTo`. Everything is read from the bundle, so it works offline.
- **Screens:**
  - **My qualifications** (from the menu): read-only, with an "Ending" or "Ended" chip. Files open when online.
  - **My tools**: due back, an Overdue chip and Return, with hours asked only for a job checkout and prefilled.
  - On the job page, **Tools**: planned and out, with **Check out**, which scans the unit's barcode or picks from the crib's units of a planned part.
  - **Whole crew** in the hours dialog.
- **Queue:** the new types are `tool.checkout` {unitId, workOrderId?, dueBackAt?} and `tool.return` {checkoutId, hours?}. Times come from `at` (clamped as today). `overlay.ts` shows them before they sync. Mark lost is web only.
- **Server rules:**
  - A checkout of a unit that isn't in the crib is rejected: "Already checked out to {0} at {1}." (so is a second offline checkout of the same unit).
  - A return of a checkout already returned answers done with the message "Already returned by {0} at {1}.", because the tool is back either way.
  - `workorder.create` follows the background mode: it is created, without me when blocked, with the reason in the message.

### 6. Reports and notifications

- **"Expiring qualifications"** (new category **People** with icon `IconUsers`; permission `people.view`):
  - params: "Ends within" (30, 60 or 90 days; default 60), "Show ended" (yes or no; default yes, the last 90 days), Site (people whose sites include it) and Trade;
  - columns: person, code, trades, qualification, kind, number, issued, ends, days left (negative once ended), state, has file;
  - only each person's latest record per qualification, and only those not replaced by a later record;
  - summary: ended, ending within 30 days, ending within the window, people affected.
- **"Tool use"** (Inventory, `inventory.view`, Range + Site):
  - columns: tool, unit, store, held by, work order, out, due back, back, hours charged, rate, charge, and state (returned, overdue, lost, out);
  - summary: checkouts, hours charged, charges, overdue now, lost in the period.
- Both reports are registered in `ReportArabicTests`, can go on dashboards and can be scheduled (0.36.0). Their dates are in the organization's zone.
- **E-mail and push** go out as "Exact values" says (qualification ending and ended, to the holder; tool overdue, to the holder or the person who checked it out). Assignment e-mails and push go only to the people actually on the work: `AssigneesAddedAsync` goes to people actually added, and at creation `WorkOrderCreatedAsync` and `TeamGivenAsync` run after the check (B1), so a person left off gets neither the "New job" e-mail and push nor the "team given" e-mail.

### 7. Demo Suit sample data

`SampleQualifications.SeedAsync`, called after `SamplePermits` and idempotent, makes:
- the catalogue:
  - ELIC Electrical licence (رخصة كهربائية, Licence, 36 months);
  - FORK Forklift licence (رخصة رافعة شوكية);
  - CSE-T Confined space training (تدريب الأماكن المحصورة, Training, 24 months);
  - FA First aid certificate (شهادة الإسعافات الأولية, 24 months);
- ELEC (Electrical work) needing ELIC, and CSE needing CSE-T;
- three sample electricians: one valid, one ending in 10 days and one ended last month, which shows the block;
- crew type "Electrical crew" (طاقم كهربائي) needing ELIC, and the sample electrical team with a lead and that type;
- one sample PM with "add the team's members";
- a tool part "Insulation tester" (جهاز قياس العزل, rate 15/h) with two units in the sample store: one returned from a closed sample work order with 2.5 h charged, and one out to a sample technician on an open job, due back yesterday (overdue).

### 8. Tests to pin

1. **No change without setup:**
   - web create, PUT, bulk, group add, board move, day move and take, request approval, PM generation (single and group), the phone create and the API give the same results, answers and messages as 0.40.0;
   - PM generation's work orders match in assignees, steps, parts and comments;
   - `CostLinesAsync`, the work order `Totals` and `Planned`, the group totals, budget against actual, the KPI cost and asset health give equal figures;
   - the new tables stay empty and the bell's new counts are 0.
2. **The card, part 1:** an electrician whose ELIC ended is refused on every person path, with the message. PM generation and the phone create leave him off with the note. One whose ELIC ends the day before the job day is refused; one ending **on** the job day passes. Recording a renewal lets him on.
3. **Permit issue:** an electrician assigned before the ELEC requirement existed (permit request, "Add from the plan") stays on the job with the banner. Issue is refused until he is removed or his licence is recorded. A contractor holder isn't checked.
   - **Name-only holder (B2):** for a type with qualifications, request and issue with a typed holder name only are refused with "Choose the holder from your people or a contractor company."; for a type without qualifications both behave as in 0.40.0.
4. **Warn level:** template requirements never refuse, on any path. Their warnings appear in the create and PUT answers, `BulkResult.Warnings` and the board's `warning`.
5. **When it runs:** PUT without a day change doesn't re-check people already on; a day change does, on PUT and on the board. Inactive qualifications aren't checked. Deleting a used qualification is refused.
6. **Lifted load:** a branch-limited planner can't avoid a block because a requirement row sits outside their scope.
7. **Crews:**
   - adding a team leaves off and names blocked members, and sets `TeamId`;
   - `TeamId` alone adds nobody (as today);
   - `AddTeamMembers` takes members at generation time;
   - on the phone the lead logs crew hours without `logForOthers`, a non-lead without it is refused, each row lands at its person's own rate, and the cost report's labour equals the sum.
8. **The card, part 2:**
   - a checkout to a job and a return with 3.5 h write one `WorkOrderCost` row (3.5 × the snapshot rate), dated at the return; it shows in `Totals.OtherCost`, the cost table and the maintenance-costs report;
   - a rate change after checkout doesn't change the charge;
   - a checkout to a person only is not charged, and neither is a return on Closed work;
   - hours above the time out are refused;
   - the tool line can't be deleted.
9. **Tools, the rest:**
   - offline checkout and return land with their queued times, and the second of two offline checkouts of one unit is rejected;
   - fit, transfer, repair and scrap are refused while out;
   - Mark lost scraps the unit with the note, and the store quantity drops by one;
   - the shortage warning shows on the day and never blocks.
10. **Reminders:**
    - they are sent once per record per expiry, in the organization's zone;
    - not after a renewal, not to inactive or anonymised people, and no ended notices more than 7 days late;
    - the overdue tool notice is sent once.
11. **Creation messages (B1):** in Background mode (PM generation, group PMs, a checklist follow-up, the phone's create), a person left off gets **no `PushMessages` row and no e-mail row**, neither "New job" nor "team given", even as a member of the work order's team; the others get theirs. In Person mode a refused create queues nothing.
12. **The guards** (AuditScope, NameColumns, ActivitySites, GuardFilterLift with the reason, Arabic coverage, ApiDocs and ReportArabic), 409 on a stale RowVersion, and the closed-checkout 409 sentence.

### Permissions and migration

- **No new permission** (C12):
  - The catalogue, person records, files and crew types use `people.manage`. Viewing them uses `people.view`.
  - Team lead and crew type are on the team form (`people.manage`).
  - Template requirements and tools use `pm.manage`. Permit types' qualifications use `permits.manage` (0.40.0).
  - The work order's own list and planned tools use `workorders.edit`.
  - Adding a team's members uses `workorders.edit`. Crew hours use `workorders.execute` (plus the lead rule on the phone).
  - The tool flag and rate use `inventory.manage`. Checkout, return and lost use `inventory.transact`. The Tools page and Tool use report use `inventory.view`. The Expiring qualifications report uses `people.view`.

  So the role grants, `Seats.TechnicianPermissions` and seat counts don't change.
- **One additive migration:**
  - six tables (`Qualifications`, `EmployeeQualifications`, `CrewTypes`, `PmTaskTools`, `WorkOrderTools`, `ToolCheckouts`) with their indexes and check constraints;
  - the new columns, each nullable or with a constant default, so the change is metadata-only;
  - no data backfill.
- **New organizations** get nothing new from `TenantProvisioning`, because there is no standard list (C14).
- **Docs:**
  - new `docs/QUALIFICATIONS_CREWS_AND_TOOLS.md`;
  - updates to TECHNICIAN_APP.md (my qualifications, tools and whole-crew hours), PERMITS_AND_LOCKOUT.md (the issue check), the planning board and serial units guides, REQUESTS_AND_NOTIFICATIONS.md (the two e-mails), API.md (routes; ApiDocsTests) and ROADMAP.md.

## Real-data check

This runs on the throwaway copy (Cmms036, MEG and EGA) with no AI key. Two copies are used, one on v0.40.0 and one on this build, where a comparison is needed.

1. **Migration:**
   - Time it: above 60 s is a finding; above 5 minutes is alarming.
   - SQL checks:
     - the six tables are empty;
     - every new id-list column is null;
     - `Teams.LeadEmployeeId`, `Teams.CrewTypeId`, `Parts.ToolRate` and `WorkOrderCosts.ToolCheckoutId` are null everywhere;
     - `Parts.IsTool` and `PmSchedules.AddTeamMembers` are 0 everywhere;
     - the roles' permission lists are byte-equal before and after;
     - `Seats.CountAsync` is unchanged.
2. **Assignment unchanged.** On each database, take 20 open work orders (PM and manual; with and without a team; Open, InProgress and OnHold), on both builds:
   - create with three assignees through the web API;
   - add a person by PUT;
   - change the planned day by PUT;
   - bulk-add two people over 10 rows;
   - make a board move, a day move and a take;
   - approve one request.

   Outcomes, answers and messages must be equal, and the new tables must stay empty. Time 50 board moves (p95 above 300 ms is a finding; above 1 s is alarming).
3. **PM generation:** generate the next 30 days on both copies. The work orders must match in count, numbers, assignees, steps, parts and comments. Time both: +20 % is a finding; +50 % is alarming.
4. **Labour and cost figures unchanged.** On both builds, compare:
   - maintenance costs (12 months, by month and by asset);
   - budget against actual;
   - labour hours;
   - the KPI cost tiles;
   - asset health for the top 20 assets;
   - the `Totals` and `Planned` of 30 work orders;
   - two work group totals.

   All must be equal to the cent. SQL: `SUM(Hours*Rate + OvertimeHours*OvertimeRate)` of `WorkOrderLabor`, the count and sum of `WorkOrderCosts` and the issue totals are equal before and after the migration.
5. **Speed:**
   - the planning board for MEG's busiest week: above 2 s is a finding; above 5 s is alarming;
   - `/tech/bundle` for MEG's busiest technician: above 2 s is a finding; above 5 s is alarming; payload growth above 10 % is a finding;
   - `/tech/stock`: the same thresholds;
   - the bell: above 300 ms is a finding; above 1 s is alarming.
6. **Set up on EGA:**
   - Add ELIC (36 months) and give three electricians records: valid, ending in 10 days, and ended. Make ELEC need ELIC. Give one electrical template ELEC in its plan and FORK as its own requirement.
   - Try every person path with the ended electrician: refused with the message. Then the valid one: passes, with the FORK warning.
   - Generate the PM: the ended electrician is left off, with the note in SQL.
   - Assign him before requesting a permit, then try to issue: refused. Record a renewal: issue passes.
   - Move the job to a day after the 10-day record ends: the board refuses.
7. **Reminders:** set one record's `ExpiresOn` to today + 30 in EGA's zone. Within one pass, exactly one e-mail row is queued and `RemindedFor` is set. A second pass queues nothing. Check the bell count and the Expiring qualifications report (above 10 s is a finding; above 30 s is alarming), and that the dates are local.
8. **Crews:**
   - Give a team a lead and turn on "add the team's members" for one PM. Generate: the members are assigned.
   - Log crew hours through phone actions with `at` 1 h back, as the lead without `logForOthers`. SQL: one `WorkOrderLabor` per member at that member's rate, and the maintenance-costs labour for the month rises by exactly their sum.
9. **Tools:**
   - Mark a serial part as a tool (rate 25), register two units and plan one on a template; generate.
   - Check out through a phone action with `at` 2 h back, and return with 1.5 h. SQL: a `WorkOrderCosts` row of 1.5 × 25 = 37.50 with `CreatedAt` at the return time, and `ToolCheckoutId` set.
   - The work order's `Totals.OtherCost` and the month's "other" in the maintenance-costs report each rise by exactly 37.50, and nothing else moves.
   - Try to fit the unit: refused.
   - Set a checkout's due back to now − 1 minute: the bell's `ToolsOverdue` is 1 and one e-mail is queued.
   - Mark it lost: the unit is Disposed with the note, and the store quantity drops by one through a UnitMove ledger row.
   - Time the Tools page and the Tool use report (the same thresholds as reports).
10. **Logs and memory:** no exceptions; note the app's peak memory. The throwaway, with its test setup, is thrown away afterwards.

## Size

About 1.6 days, against 1.5 on the roadmap. The board's team grouping, the atlas row "Graphical crew management", adds 0.1 (C36). The builder-check rulings B1 and B2 (moving the creation messages, the name-only holder refusal and the two forms) fit inside part 3. Parts:
1. data model, migration and guard placements (0.15);
2. the catalogue, person records with files, `ReminderNotifier` and the bell (0.25);
3. requirements on templates, permit types and work orders, the check in every path with its two modes, the check route, the permit issue check and the work order's Planning tab (0.35);
4. crews: lead, crew type, "add the team's members" (web, board, PM), group by team and crew hours on web and phone (0.25);
5. tools: the part flag, `ToolDesk`, the Tools page, the charge row, planned tools with the shortage warning, and the 0.24.0 refusals (0.35);
6. phone screens and the two queue actions (0.1);
7. two reports, sample data, docs and Arabic (0.15).

## Left for 0.41.x

- **Rotating shift patterns over several weeks.** Only weekly `WorkingDay` patterns exist. A rotation needs a pattern with a start date, and changes in `WorkingHours.ForEmployee`, `AvailabilityQueries`, the board's hours, the timesheet and the phone's My day. That is a release part of its own, and nothing in the card's test needs it.
- **Crew timers on the phone.** There is no labour timer at all today. A timer for a crew needs a running state that survives offline use, app restarts and crew changes mid-job. Crew hours entered once (this release) cover the split.
- **Overriding a permit-type qualification block with a reason.** No override exists yet; adding one is additive (C4).
- **Checking qualifications at work start and at labour logging.** Today the check runs at assignment and at permit issue.
- **A people × qualifications matrix, and coverage** ("who can do electrical work at site X this week").
- **Technicians adding their own certificate photo from the phone** for a manager to confirm.
- **Crew types on templates** (plan "an electrical crew") with the board suggesting crews; crew positions by craft; crew membership history.
- **A separate "Tools" cost column** in cost reports, budgets and KPIs. Today tools sit in Other costs (C24).
- **Tool calibration due dates**, refusing checkout of an out-of-calibration tool, and PMs on spare units.
- **Tool kits**, several tools checked out as one.
- **Reserving a specific unit for a time slot.** Today reservations are by tool type and day.
- **Contractor companies' qualifications.**
- **Mark lost on the phone**, and "found" without registering the unit again.

## Builder check (5 Dec 2026)

A builder checked this design against the code before planning. The coordinator ruled for the owner on the two questions left:

- **B1. Creation messages.** `CreateAsync` queued the creation e-mail and push (`mail.WorkOrderCreatedAsync`, which queues `PushMessages` rows, and `mail.TeamGivenAsync`) straight after `configure`, before 0.40.0's `SafetyPlans.CopyAsync` and before this release's check. So in Background mode a person the check removed would already have been sent "New job".
  - **Ruling:** move both calls after the copy and the qualification check, for every caller of `CreateAsync`, including the checklist follow-ups at `Checklists.cs:172` (added to the caller list).
  - A person the check removes gets no "New job" e-mail or push, and no "team given" e-mail even as a team member: the team e-mail goes to the team's members minus anyone removed.
  - Test 11 pins it. The "Reports and notifications" sentence on assignment e-mails is corrected.
  - Cost if wrong: none (C39).
- **B2. Name-only permit holders.** 0.40.0 lets a holder be an employee, a contractor company, or only a typed name. The check ran only on a holder employee, so typing the electrician's name instead of picking him skipped the card's test.
  - **Ruling:** when the permit type has qualifications, a name-only holder is refused at request and at issue with 400 "Choose the holder from your people or a contractor company." (Arabic in both ar.json files; a `PermitRules`/`PermitGate` constant).
  - Types with no qualifications behave as in 0.40.0. A contractor-company holder keeps the note and isn't checked; contractor qualifications stay in 0.41.x.
  - 0.40.0's request and issue forms (web and phone) require picking the holder only for types with qualifications.
  - Cost if wrong: an issuer must pick the holder from the list instead of typing a name, for qualified permit types (C40).

## Left to the builder

- Make sure the `WorkOrderCost` row's `CreatedAt` is the return time and isn't overwritten by the context's IAuditable stamping (set it after the stamp, or teach the stamp to keep a set value).
- Find the PM generator's own template path (round templates included) and copy the qualification list and tools beside its parts. Check that follow-ups made with `CopyPlanAsync` copy tools.
- The board: skip the gap and shortage queries when the organization has no requirement row, no permit type with a qualification and no planned tool. Use one cheap `Any` per request, so EGA's and MEG's board stays as fast as 0.40.0's.
- The EF translation of `Contains` on the JSON id lists, as `Team.MemberIds` already does in `TeamsOfAsync`.
- The name of 0.40.0's issue endpoint and service, so the qualification check sits after its own checks, and the permit dialog's place for the contractor note.
- The `SyncAssignees` change: it stays private. `CreateAsync` and `PUT` call the check on the added people before or after it, as the two modes need.
- Anonymising an employee clears the records' Number, IssuedBy and Notes and deletes their files. Find the existing anonymise path.
- Arabic for every new text in both ar.json files. Check `LocalizationFileTests` for repeated keys. Use the report column keys of the existing reports.

## Calls made for the owner

- **C1. Rotating shift patterns move to 0.41.x.** Cost if wrong: a plant on a 4-on-4-off rotation keeps showing wrong availability on the board until 0.41.x.
- **C2. Crew timers on the phone move to 0.41.x;** the lead enters crew hours once instead. Cost if wrong: crews keep writing times on paper, then typing them.
- **C3. Permit types' qualifications block; templates' and work orders' own qualifications only warn.** Cost if wrong: a plant that wanted a hard block on, say, forklift work must put it on a permit type to get one.
- **C4. No override of a block;** the way through is recording the qualification or choosing someone else. Cost if wrong: an urgent electrical job waits for someone with `people.manage` to record a renewal.
- **C5. Every person on the job must hold each required qualification,** not "at least one of them". Cost if wrong: a licensed electrician with an unlicensed helper can't both be put on an ELEC job; the helper must stay off the assignee list.
- **C6. Permit types' lists are read live; templates' lists are copied onto the work order** and editable there. Cost if wrong: adding a qualification to a template doesn't reach work already generated.
- **C7. Validity is judged on the job day** (planned start, else due, never before today). Permit issue is judged on the issue day and the "valid until" day; `ExpiresOn` is inclusive. Cost if wrong: a job planned for after a licence ends is refused today, though the licence may be renewed in time.
- **C8. Blocks apply to people being added, and to everyone on a day change;** people already on the job are warned and caught at permit issue. Cost if wrong: a person whose licence ends after assignment stays on a non-permit job without a hard stop.
- **C9. Permit issue checks the holder employee and every assignee;** contractor-company holders aren't checked (a note instead); name-only holders are refused for qualified types (C40). Cost if wrong: an unqualified contractor relies on the issuer's judgement only, as today.
- **C10. Background paths never fail;** they leave the blocked person off and note it in the creation comment. Cost if wrong: a PM can be generated with nobody on it, and planners must read the comment.
- **C11. Inactive qualifications aren't checked anywhere.** Cost if wrong: deactivating a qualification silently lifts its blocks.
- **C12. No new permission;** everything maps to existing ones (`people.manage`, `pm.manage`, `permits.manage`, `workorders.edit`, `inventory.transact`, `inventory.manage`). Cost if wrong: an organization wanting a separate "licence administrator" role must give them all of `people.manage`.
- **C13. Qualification lists are JSON id lists on `PmTask`, `PermitType`, `WorkOrder` and `CrewType`,** like `Team.MemberIds`, not child tables. Cost if wrong: per-line extras such as "needs 2 people with it" need a table later.
- **C14. No standard qualification list,** for new or existing organizations, because licences are country-specific; the Demo Suit has samples. Cost if wrong: every organization types its own list from scratch.
- **C15. Reminders go to the holder only** (e-mail and push), RemindDays before (default 30) and on the day after the end; managers use the bell and a scheduled report. Cost if wrong: a manager who doesn't schedule the report or watch the bell misses lapses.
- **C16. Renewals are new records;** history is kept, and the latest valid record counts. Cost if wrong: people editing the old record instead lose the history, but the check still works.
- **C17. Crews are teams extended with a lead and a crew type;** there is no separate crew entity. Cost if wrong: teams used as departments and crews used as working gangs share one list.
- **C18. "Add the team's members" adds active members as assignees and sets `TeamId`;** choosing a team alone keeps today's meaning. Cost if wrong: people expect choosing a team to assign it, and must press the button.
- **C19. PM schedules get "Add the team's members" (off by default),** taking members at generation time. Cost if wrong: a PM's people change when the team changes, which a planner may not expect.
- **C20. The crew split books the entered hours to each ticked member at their own rate** (not hours divided), and the lead logs crew hours on the phone without `logForOthers`. Cost if wrong: a plant that meant "6 crew hours shared out" over-books labour by the crew's size.
- **C21. The board groups people by team, and dropping a job on a team header assigns the team;** a "People with" filter and red, amber and tool marks are added. Cost if wrong: 0.1 day spent on a view few use.
- **C22. Tools reuse serial units through `Part.IsTool`;** a checkout doesn't move stock or change the unit's state. Cost if wrong: a tool out of the crib still counts in the store's quantity and value.
- **C23. The hourly charge sits on the part and is snapshotted at checkout.** Cost if wrong: two units of one tool type can't have different rates.
- **C24. Tool charges are `WorkOrderCost` rows (Other costs) written at return,** with no new cost category, so every cost figure and report runs unchanged code. Cost if wrong: reports show tools inside "Other"; a separate column is 0.41.x work.
- **C25. Only checkouts to a job are charged;** checkouts to a person alone are not. Cost if wrong: a tool kept by a person all week and used on five jobs charges nothing unless checked out per job.
- **C26. Hours charged default to the time out, rounded up to 0.25 h and capped at 12 h per calendar day,** editable from 0 up to the time out. Cost if wrong: unedited returns overcharge (a tool idle in a van) or undercharge (a 24-hour job).
- **C27. Due back defaults to 23:59 of the checkout day** (organization zone); overdue shows in the bell and sends one e-mail and push to the holder. Cost if wrong: multi-day jobs need the due back changed at checkout, or they show as overdue.
- **C28. A lost tool closes its checkout and is scrapped through 0.24.0;** a found tool is registered again. Cost if wrong: the unit's history splits across two records.
- **C29. Planned tools reserve by tool type, store and job day, as a warning only;** no specific unit is held. Cost if wrong: two jobs planned on one day for one tool both look fine until the shortage warning is read.
- **C30. A tool's cost line can't be deleted by hand;** the return's hours are changed instead. Cost if wrong: one more click for a planner fixing a mistake.
- **C31. Returns on Closed or Cancelled work are recorded but not charged.** Cost if wrong: late returns lose their charge, so the work order's cost is understated.
- **C32. Checkout, return and lost need `inventory.transact`** (technicians have it); the tool flag and rate need `inventory.manage`. Cost if wrong: every technician can check out to anyone; a plant with a crib keeper must take `inventory.transact` from technicians.
- **C33. Two reports:** "Expiring qualifications" (new category People, `people.view`) and "Tool use" (Inventory, `inventory.view`). Cost if wrong: nobody gets a matrix or coverage view until 0.41.x.
- **C34. On the phone, own qualifications are read-only, and tool checkout and return work offline;** Mark lost is web only. Cost if wrong: a technician can't report a lost tool from the field.
- **C35. Two new bell counts:** `QualificationsEnding` (`people.manage`, ±30 days) and `ToolsOverdue` (`inventory.view`). Cost if wrong: the bell gets noisier for managers in plants with many records.
- **C36. The size is about 1.6 days,** 0.1 over the card, keeping the board's team grouping in. Cost if wrong: 0.1 day.
- **C37. Planned tool cost goes into the work order's planned total.** Cost if wrong: planned against actual shifts for work with planned tools (only those).
- **C38. The reminder pass runs every 15 minutes,** alongside the tool overdue check, and ended notices are sent only within 7 days of the end. Cost if wrong: an organization that loads its register with old dates gets no "ended" e-mail for them (the bell and the report still show them).
- **C39. The creation e-mail and push move after the safety copy and the qualification check, for every caller of `CreateAsync`** (checklist follow-ups included), so a person left off gets no "New job" e-mail or push and no "team given" e-mail (builder check B1). Cost if wrong: none.
- **C40. A name-only permit holder is refused at request and at issue when the permit type has qualifications** ("Choose the holder from your people or a contractor company."); other types behave as in 0.40.0, and contractor companies keep the note (builder check B2). Cost if wrong: an issuer must pick the holder from the list instead of typing a name, for qualified permit types.
