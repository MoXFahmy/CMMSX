# CMX 0.34.0 Kits, ABC, Cycle Counts and Staging Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The store room gets closer to Maximo Manage:
- kits are assembled and broken in the store;
- parts are ranked A/B/C per store and offered for counting at their class's frequency, at a level daily load;
- pick lists stage parts for jobs and tell the technicians when parts are ready;
- transfers between stores can go through transit;
- serial units carry a condition with its own value;
- technicians request parts from the phone.

**Architecture (approach A, the owner's pick):**
- **Stock still moves only through `StockLedger.PostAsync`.**
  - Two new ledger types, `KitOut = 7` and `KitIn = 8`, cover assembling and breaking.
  - Shipments sit between a TransferOut and its TransferIn.
  - Unit conditions only change the unit cost that serial moves post at.
- **Reservations stay derived.** `PlanLine` gains a staged quantity, and `Reservations.Shortages` serves staged quantities first. With
  nothing staged, it gives exactly today's answer.
- **ABC classes and count dates are columns on `StockLevel`.**
  - Pure rules: `Abc` (ranking) and `CountSlots` (fixed slots per level, so the load stays level).
  - A cycle count is an ordinary `StockCount` of kind Cycle with a `StockCountItem` list.
- **New server code** lives in `server/FourC.Cmms.Api/Features/Stores/` (namespace `FourC.Cmms.Api.Features.Stores`). Pure rules and
  entities live in `server/FourC.Cmms.Core/Inventory/` and `server/FourC.Cmms.Core/Work/`.

**Tech Stack:**
- ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server.
- xUnit + `SkippableFact` + `ApiFixture`, and `RecordingPushTransport`.
- React 19 + Mantine 8 + react-query + Vitest (no DOM: `renderHtml` from `@/test/render`).
- The Capacitor phone view `/tech/`, with the IndexedDB outbox.

**Spec:** `docs/superpowers/specs/2026-12-03-kits-abc-cycle-counts-staging-0.34.0-design.md` (approved 3 Dec 2026).
- "§N" means the spec's section "The design" §N. Read the spec before any task.
- Plan against main `709f0be` (tag `v0.32.0`) plus the two spec commits `3808718` and `2959160`.

**Build method:** subagent-driven, the owner's choice on 3 Dec 2026, with the plan accepted.

## Global Constraints

- **Where things are:**
  - Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/kits-abc-0.34.0`, branch `feature/kits-abc-0.34.0`.
  - Helpers `H=/Users/mohamedfahmy/Projects/cmx-helpers`, always with `WT=$WT`.
- **Commands:**
  - Server tests: `WT=$WT $H/cmx-test "FullyQualifiedName~<Class>"`.
  - Migration: `WT=$WT $H/cmx-ef <Name>`.
  - Web tests: `WT=$WT $H/cmx-web <filter>`.
  - Web build: commit first, then `BRANCH=feature/kits-abc-0.34.0 $H/cmx-web-build`.
  - Full gate: `WT=$WT BRANCH=feature/kits-abc-0.34.0 bash $H/gate.sh`, then read `$H/gate.log`.
- **How tests run:**
  - Never run `npm` or `dotnet` on the Mac.
  - **Run one SQL-backed command at a time**, and never build Docker images while a test gate runs. Implementers run only filtered
    tests.
  - The full suites are the controller's. They run in halves (A–L, M–Z by `FullyQualifiedName`) with xUnit MaxParallelThreads 2–3.
  - If tests stall, drop only leftover `CmmsTest_%` databases.
  - Local test databases live in the `cmmsx-sql-1` container (Cmms, Legacy_EGA, Legacy_MEG, Legacy_KandilGlass). Never change
    them except through a throwaway copy (Task 21).
- **Commits and releases:**
  - Every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - Commit only your own files. Never stash, reset or switch branches.
  - **No merge, push, release or deploy without the owner's explicit word** (Task 23 waits for it). `VERSION` is set only by
    `release.sh`, never by a build task (0.32.0's R44).
  - Run the db-free test classes before any push, and CI's exact Release build (`cmx-ci`) before release.
- **Secrets and privacy:**
  - Never print, log or commit the database password, keys, tokens or TOTP secrets.
  - Keep the owner's e-mail out of code and docs. Refer to Drive as "Drive `01 CMMS/1000 CMX`".
- **Nothing changes for an organization until an administrator sets it up:**
  - kits exist only when someone makes one;
  - `CycleCounting` and `TrackUnitCondition` start off;
  - staging changes nothing until someone stages;
  - the transfer form's server default stays "Arrives now" (the web picks "Ship" between sites, §5.2).
- **Owner decisions** (spec, marked (owner)):
  - Approach A, in one release.
  - A site-limited store keeper may choose any active store of the organization as a shipment's destination, seeing only its code,
    name and site. A shipment is visible from either end.
- **Exact values (spec):**
  - **Ledger types:** `KitOut = 7` and `KitIn = 8`, both with positive quantities. KitIn recalculates the average cost like a receipt.
  - **Kit reference:** `KIT-<kit part number>-<yyyyMMdd>`.
  - **ABC:** shares A **80**, B **15** (C is the rest). Usage runs over the 12 months to yesterday.
  - **Count intervals:** A **30**, B **90**, C **365** days. The daily number per store may be empty, meaning keep-up.
  - **Keep-up:** Σ(levels in class ÷ interval) × 7 ÷ working days per week, rounded up. MGM-SP is about **33**.
  - **Calendar:** the next **4** weeks by week.
  - **Unit condition rates:** New **100**, Refurbished **80**, Used **50**.
  - **Shipment prefix:** `TR-`.
  - **Cycle count name:** `<store code> cycle <yyyy-MM-dd>`.
- **Plan rulings** (the controller logs each in the decisions log with "cost if wrong". P1 also goes to the owner with the plan):
  - **P1 Non-working days.** §3.2 moves a due date on a non-working day "to the next working day". With Friday and Saturday off,
    that puts three days of slots on Sunday, about 2.1 times the average before noise, which fails §Testing's "about twice" bar.
    So a slot on a non-working day moves forward to one of the next W working days (W = working days per week), picked by a
    second fixed hash of the level. The same level always moves the same way, never backwards, and never before today.
  - **P2 ABC boundaries.** A level's class is decided by the cumulative share of the levels ranked above it, so the top level is
    always A when it has usage. Levels with equal usage value get the same class.
  - **P3 Who closes a shipment.**
    - Receiving needs sight of the receiving store.
    - "Send back" and "Close short" post into the sending store, so they need sight of the sending store.
  - **P4 Pick list "available"** shares the store's stock over every open job's lines at all sites (`allSites: true`). Only jobs
    the person can see are shown. The shortages list keeps today's site-limited lines. That pre-existing difference is logged as a
    follow-up, not fixed here.
  - **P5 Monthly ABC.** The nightly loop recalculates when no stock level of the organization has `AbcSetAt` on or after the 1st of
    the current month (organization time). A background job never writes the settings JSON.
  - **P6 Staged marks clear in the ledger.** `StockLedger.PostAsync` calls `Staging.AfterIssueAsync` for every Issue to a work
    order, so every issue path (web, phone, unit fit) clears marks.
  - **P7 Shipment site filter.** `Shipment` stores `FromSiteId` and `ToSiteId`.
  - **P8 TransferIn cost.** A TransferIn with an explicit `UnitCost` posts at it. Only without one does it read its TransferOut's
    cost.
  - **P9 Interval changes.** Changing a class's interval while cycle counting is on re-places that class's levels by the
    class-change rule.
  - **P10 Organization day.** Count posting dates, "today" for due lists and request needed-by defaults all use the organization's
    local day, never the UTC date.
- **Words:**
  - Server text for clients goes through `Translator.T(...)`, with Arabic in `server/FourC.Cmms.Api/Localization/ar.json` (keys are
    the English text). Web strings go in `web/src/locales/en.json` and `ar.json`.
  - `ArabicCoverageTests`, `locales.test.ts` and `alignment.test.ts` must stay green. Pages must read right to left.
- **Server test conventions:**
  - SQL-backed tests are `[SkippableFact]`/`[SkippableTheory]` beginning
    `Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");`. Db-free tests are plain `[Fact]`.
  - Use `Loop.cs` (`OrgAsync`, `UserAsync`, `EmployeeAsync`, `Ok`, `Id`, `DbAsync`), `TestSettings.SetSettingsAsync` and
    `RecordingPushTransport`.
- **Guard tests that must stay green:** `AuditScopeTests`, `NameColumnTests`, `GuardFilterLiftTests`, `ArabicCoverageTests`.
  - Every new site-filter lift gets an entry in `server/FourC.Cmms.Tests/guard-filter-lift-allowlist.txt`, citing the spec
    section, in the file's format.
- **Decisions log.** The controller records rulings made during the build in Drive
  `01 CMMS/1000 CMX/00 Development/CMX 0.34.0 decisions made during the build.md` (R1…, each with "cost if wrong"). P1–P10 go in first.

## Review Focus

1. **The organization's day, not UTC.** Cairo is UTC+2/3, so a count posted at 00:30 local time belongs to the new day. So do
   "today's" due list and a request's default needed-by. `StockCountEndpoints` post dates by UTC today; this release moves it to the
   organization's day. Tests:
   - Task 9: `Counts_posted_after_local_midnight_are_dated_by_the_organizations_day`;
   - Task 11: `Needed_by_defaults_to_the_organizations_day`.
2. **Bins as people write them.** "A-2" must come before "A-10", empty bins last, and Arabic bins sorted by their digits. An
   ordinal sort sends the keeper zig-zagging, which is a spec anti-goal. Test in Task 10: `Bins_sort_naturally`.
3. **Shipment moves racing or retried.** Two people receive the same line at once, or a dropped connection re-runs the
   transaction. Received + sent back + lost must never pass the shipped quantity. Tests in Task 12:
   - `Receipts_racing_never_exceed_in_transit`;
   - `Close_short_after_partial_receipt_takes_only_what_is_left`.
4. **A part's kind changing under the new features.** A part switched to serial or shelf-life while it is inside a kit, has stock
   in transit, or is classed. Each must be refused, or must clear the class and due date. Tests:
   - Task 3: `Component_cannot_switch_to_serial_or_shelf`;
   - Task 12: `Part_in_transit_cannot_switch_to_serial_or_shelf`;
   - Task 7: `Part_switched_to_serial_loses_class_and_due_date`.
5. **The same request applied twice.** The phone queues a request, the connection drops after the server saved, and the change is
   sent again. The planned quantity must rise once. Test in Task 11:
   `Request_replayed_after_dropped_connection_adds_once`.

Also watch: turning off "This is a kit" on a part with assembled stock (Task 3, `Kit_with_stock_cannot_stop_being_a_kit`). And a
cycle-count list item whose part was since made inactive or serial, which is counted or skipped and never crashes the post (Task 9,
`Count_list_survives_a_part_changing`).

---

### Task 0: Baseline (controller)

**Files:** none changed.

- [ ] **Step 1:** Confirm `$WT` is on `feature/kits-abc-0.34.0` with only the spec (and this plan's) commits on top of main
  `709f0be` (`git -C $WT log --oneline -5`).
- [ ] **Step 2:** `WT=$WT BRANCH=feature/kits-abc-0.34.0 bash $H/gate.sh` (server in halves), then read `$H/gate.log`. Expected:
  `SERVER_EXIT=0`, `WEB_EXIT=0`, `BASH-N-OK`, `SHELLCHECK-OK`, `ACTIONLINT-OK`, and the security check passing. Record the server and
  web test counts as R1.
- [ ] **Step 3:** Write P1–P10 into the decisions log in Drive.

### Task 1: Data model and the migration

**Files:**
- Modify:
  - `server/FourC.Cmms.Core/Inventory/Inventory.cs`: the enum, `Part`, `StockLevel`, `Store` and `StockTransaction`;
  - `server/FourC.Cmms.Core/Inventory/StockCount.cs`;
  - `server/FourC.Cmms.Core/Inventory/SerialUnits.cs`: `UnitMovementKind`;
  - `server/FourC.Cmms.Core/Work/Work.cs`: `WorkOrder` (~122–188) and `WorkOrderPart` (~214);
  - `server/FourC.Cmms.Core/Assets/Assets.cs`: `Asset` (~51);
  - `server/FourC.Cmms.Core/Tenancy/Tenant.cs`: `TenantSettings` (~83);
  - `server/FourC.Cmms.Core/Services/Numbering.cs`;
  - `server/FourC.Cmms.Core/Data/CmmsDbContext.cs`: sets, configuration, the site filters ~1400–1425, and the WorkOrderPart index ~721.
- Create:
  - `server/FourC.Cmms.Core/Inventory/Kits.cs` (entity now, rules in Task 3);
  - `server/FourC.Cmms.Core/Inventory/Shipments.cs`;
  - `server/FourC.Cmms.Core/Work/PartRequest.cs`.
- Migration: `WT=$WT $H/cmx-ef KitsAbcStaging0340`.
- Test: `server/FourC.Cmms.Tests/StoresModelTests.cs` (SQL).

**Interfaces:**
- Produces (exact names; quantities use the precision of `StockLevel.QuantityOnHand`, costs that of `Part.AverageCost`):
  ```csharp
  public enum StockTransactionType { Receipt = 1, Issue = 2, Return = 3, Adjustment = 4, TransferOut = 5, TransferIn = 6, KitOut = 7, KitIn = 8 }
  public enum AbcClass { A = 1, B = 2, C = 3 }
  // Part: bool IsKit
  // StockLevel: AbcClass? AbcClass; decimal? AbcValue; DateTimeOffset? AbcSetAt; bool AbcPinned; DateOnly? LastCountedOn; DateOnly? NextCountOn
  // Store: string? StagingBin (max 50)
  // StockTransaction: Guid? KitPartId
  public class KitComponent : TenantEntity { Guid KitPartId; Part? KitPart; Guid ComponentPartId; Part? ComponentPart; decimal QuantityPerKit; }
  public enum StockCountKind { Full = 1, Cycle = 2 }            // StockCount.Kind, default Full
  public class StockCountItem : TenantEntity { Guid StockCountId; Guid PartId; int Order; }
  // WorkOrderPart: decimal StagedQuantity (default 0); DateTimeOffset? StagedAt; Guid? StagedById
  // WorkOrder: DateTimeOffset? PartsReadyAt
  public enum PartRequestStatus { Open = 1, Cancelled = 2, Done = 3 }
  public class PartRequest : TenantEntity { Guid WorkOrderId; Guid PartId; Guid StoreId; decimal Quantity; decimal PlannedAfter;
      Guid RequestedById; string RequestedByName; DateTimeOffset RequestedAt; DateOnly NeededBy; PartRequestStatus Status;
      string? ClientId; DateTimeOffset? ClosedAt; }
  public enum ShipmentStatus { InTransit = 1, PartlyReceived = 2, Received = 3, Returned = 4, Closed = 5 }
  public class Shipment : TenantEntity { string Number; Guid FromStoreId; Guid ToStoreId; Guid FromSiteId; Guid ToSiteId;
      DateOnly ShippedOn; Guid? ShippedById; string? ShippedByName; string? Note; ShipmentStatus Status; DateTimeOffset CreatedAt;
      List<ShipmentLine> Lines; }
  public class ShipmentLine : TenantEntity { Guid ShipmentId; Guid PartId; decimal Quantity; decimal UnitCost; string? BatchNumber;
      DateOnly? ExpiryDate; Guid TransferOutId; decimal Received; decimal SentBack; decimal Lost; string? LossReason; }
  public enum UnitCondition { New = 1, Refurbished = 2, Used = 3 }   // Asset.Condition: UnitCondition?
  // UnitMovementKind gains ConditionChanged = 9
  public sealed class InventorySettings
  {
      public bool CycleCounting { get; set; }
      public DateOnly? CycleCountingSince { get; set; }
      public int AbcShareA { get; set; } = 80;
      public int AbcShareB { get; set; } = 15;
      public int IntervalA { get; set; } = 30;
      public int IntervalB { get; set; } = 90;
      public int IntervalC { get; set; } = 365;
      public Dictionary<Guid, int> DailyLines { get; set; } = [];   // store id → lines a day; missing = keep-up
      public bool TrackUnitCondition { get; set; }
      public int RefurbishedRate { get; set; } = 80;
      public int UsedRate { get; set; } = 50;
  }
  // TenantSettings: InventorySettings Inventory = new(); string ShipmentNumberPrefix = "TR-"
  // NumberKind gains Shipment; Numbering.For(…, NumberKind.Shipment, …) uses ShipmentNumberPrefix, like PurchaseOrder
  ```
- **Indexes:**
  - unique `KitComponent(KitPartId, ComponentPartId)`;
  - unique `StockCountItem(StockCountId, PartId)`;
  - unique filtered `StockCount(StoreId) WHERE Kind = 2 AND Status = 1` (one open cycle count per store);
  - unique `Shipment(TenantId, Number)`;
  - `ShipmentLine(TransferOutId)`;
  - unique filtered `PartRequest(TenantId, RequestedById, ClientId) WHERE ClientId IS NOT NULL`;
  - `PartRequest(WorkOrderId, PartId, Status)`;
  - `StockLevel(StoreId, NextCountOn)`;
  - filtered `StockTransaction(KitPartId) WHERE KitPartId IS NOT NULL`.
- **Site filters:**
  - `Shipment`: no site limit, or the person sees `FromSiteId` or `ToSiteId`.
  - `ShipmentLine`: through its shipment.
  - `PartRequest`: through its work order, as `WorkOrderPart` does.
  - `StockCountItem`: through its count's store.
  - `KitComponent`: none (parts are organization-wide).
- **Migration data:** existing `StockCount.Kind` = 1. Existing serial units (`Asset.PartId != null`) get `Condition` = 1. Nothing else
  is backfilled.

- [ ] **Step 1: Write the failing tests** in `StoresModelTests`:
  - `New_tables_round_trip_under_tenant_filters` (one row of each new table, read back from a second organization: not found);
  - `Existing_counts_are_full_and_existing_units_are_new` (rows made through EF before the migration are hard to fake; instead
    assert the defaults on a new count and a new serial unit, and check the migration SQL contains the two `UPDATE`s);
  - `Shipment_is_visible_from_either_end_only` (a person limited to the to-site sees it, as does one limited to the from-site;
    a person at a third site doesn't);
  - `One_open_cycle_count_per_store` (the second insert throws `DbUpdateException`).
- [ ] **Step 2:** Run `WT=$WT $H/cmx-test "FullyQualifiedName~StoresModelTests"`. Expected: build fails (types missing).
- [ ] **Step 3:** Add the types, the configuration and the filters. Then `WT=$WT $H/cmx-ef KitsAbcStaging0340`, and add the two
  data `UPDATE`s to its `Up`.
- [ ] **Step 4:** Grep server and web for exhaustive switches or label maps over `StockTransactionType` (transaction lists, report
  type names, imports). Add `KitOut`/`KitIn` with the labels "Kit out" / "Kit in" (Arabic in `ar.json` and the web locales).
- [ ] **Step 5:** Run `StoresModelTests`, then `AuditScopeTests`, `NameColumnTests` and `GuardFilterLiftTests`, one command at a time.
  Expected: PASS. Add audit coverage for the new entities where `AuditScopeTests` asks. `OrganizationTables.Discover` finds the new
  tables by `TenantId`. Also run `FullyQualifiedName~OrganizationExport` and `FullyQualifiedName~Eraser`: PASS.
- [ ] **Step 6:** Commit `feat(stores): 0.34.0 data model and migration`.

### Task 2: Ledger: kit types, the kit link, in-transit basis, explicit TransferIn cost

**Files:**
- Modify: `server/FourC.Cmms.Core/Inventory/StockLedger.cs` (`StockPost` at 10–20, `PostAsync` at 79–133, direction in `ValidateAsync`)
- Test: `server/FourC.Cmms.Tests/StockLedgerKitTests.cs` (SQL)

**Interfaces:**
- Consumes: Task 1 types.
- Produces:
  - `StockPost` gains a last optional parameter `Guid? KitPartId = null`. It is written to `StockTransaction.KitPartId`.
  - `public static Task<decimal> AverageBasisAsync(CmmsDbContext db, Guid partId, CancellationToken ct)`: the sum over every store
    (`AllSites()`) plus `Σ(Quantity − Received − SentBack − Lost)` over the part's shipment lines (`AllSites()`), floored at 0.
    Receipt and KitIn use it in place of today's level sum.
  - Direction: `KitOut` takes stock out and `KitIn` puts it in, both with positive input quantities.
  - `KitIn` needs `UnitCost >= 0` (else "Enter the unit cost."). It recalculates `AverageCost` like a receipt and leaves
    `LastPurchasePrice` alone.
  - A `TransferIn` with `UnitCost` set posts at it (P8).

- [ ] **Step 1: Write the failing tests:**
  - `KitOut_takes_stock_out_and_KitIn_puts_it_in`;
  - `KitIn_recalculates_average_cost_like_a_receipt` (10 on hand at 5, KitIn 10 at 8 → average 6.5);
  - `KitIn_needs_a_unit_cost`;
  - `KitIn_leaves_last_purchase_price`;
  - `Kit_entries_carry_the_kit_link`;
  - `Average_basis_counts_stock_in_transit` (a `ShipmentLine` seeded with 10 in transit and 0 on hand, then a receipt of 10 at 20
    on an average of 10 → 15);
  - `TransferIn_with_a_cost_does_not_read_the_TransferOut` (as a person who can't see the TransferOut's store).
- [ ] **Step 2:** Run `FullyQualifiedName~StockLedgerKitTests`. Expected: FAIL.
- [ ] **Step 3:** Implement the changes in `StockLedger.cs`.
- [ ] **Step 4:** Run `StockLedgerKitTests`, then `InventoryTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): kit ledger types and in-transit cost basis`.

### Task 3: Kit definitions

**Files:**
- Modify:
  - `server/FourC.Cmms.Core/Inventory/Kits.cs` (rules);
  - `server/FourC.Cmms.Api/Features/InventoryEndpoints.cs` (the part update path that switches serial/shelf, near the
    "planned on a work order" check at ~293).
- Create: `server/FourC.Cmms.Api/Features/Stores/KitEndpoints.cs` (mapped where `MapInventoryEndpoints` is mapped)
- Test: `server/FourC.Cmms.Tests/KitRuleTests.cs` (db-free), `server/FourC.Cmms.Tests/KitDefinitionTests.cs` (SQL)

**Interfaces:**
- Produces:
  ```csharp
  public sealed record KitComponentInput(Guid PartId, decimal QuantityPerKit);
  public static class Kits
  {
      /// <summary>The first problem with this kit definition, or null. Exact English messages below.</summary>
      public static string? Problem(Part kit, IReadOnlyList<(Part Part, decimal QuantityPerKit)> components);
  }
  // GET  /inventory/parts/{id}/kit  (inventory.view) → { isKit, components:[{partId, partNumber, name, unit, quantityPerKit, averageCost}],
  //                                                     usedIn:[{kitPartId, partNumber, name}] }
  // PUT  /inventory/parts/{id}/kit  (inventory.manage) body { isKit: bool, components: KitComponentInput[] }
  ```
- Messages (exact, through `Translator.T`):
  - "A kit needs at least one part inside it."
  - "A kit can't hold itself."
  - "{0} is listed twice."
  - "Quantity per kit must be positive."
  - "{0} is a kit: a kit can't hold another kit."
  - "{0} is serial-tracked: a kit can't hold it."
  - "{0} is a shelf-life item: a kit can't hold it."
  - "A kit can't be serial-tracked or a shelf-life item."
  - "{0} is inside kit {1}: take it out of the kit first." (when switching a component to serial or shelf-life)
  - "{0} has assembled kits in stock: break them first." (turning `IsKit` off while any store holds the kit)

- [ ] **Step 1: Write the failing tests.**
  - `KitRuleTests`: one test per message, plus `Valid_kit_has_no_problem`.
  - `KitDefinitionTests`:
    - `Making_a_kit_needs_inventory_manage`;
    - `Kit_list_saves_and_reads_back_with_used_in`;
    - `Component_cannot_switch_to_serial_or_shelf` (Review Focus 4);
    - `Kit_with_stock_cannot_stop_being_a_kit`;
    - `Kit_part_cannot_be_made_serial`.
- [ ] **Step 2:** Run both classes. Expected: FAIL.
- [ ] **Step 3:** Implement `Kits.Problem`, the endpoints, and the serial/shelf refusal in the part update path.
- [ ] **Step 4:** Run both classes and `InventoryTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): kit definitions`.

### Task 4: Assemble and break

**Files:**
- Modify:
  - `server/FourC.Cmms.Core/Inventory/Kits.cs` (`BreakUnitCosts`);
  - `server/FourC.Cmms.Api/Features/InventoryEndpoints.cs` (make `ReservedConflictAsync` at ~568 `internal`).
- Create: `server/FourC.Cmms.Api/Features/Stores/KitService.cs`, and add routes to `KitEndpoints.cs`
- Test: `KitRuleTests.cs` (add), `server/FourC.Cmms.Tests/KitAssemblyTests.cs` (SQL)

**Interfaces:**
- Consumes: `StockPost(..., KitPartId)` (Task 2), `Kits.Problem` (Task 3).
- Produces:
  ```csharp
  // Kits:
  public static IReadOnlyList<decimal> BreakUnitCosts(decimal kitValueOut, IReadOnlyList<(decimal AverageCost, decimal Quantity)> parts);
  public sealed record KitResult(string Reference, decimal KitUnitCost, IReadOnlyList<Guid> TransactionIds);
  public static class KitService
  {
      public static Task<KitResult> AssembleAsync(CmmsDbContext db, ITenantContext ctx, Guid kitPartId, Guid storeId, int kits, DateOnly date, CancellationToken ct);
      public static Task<KitResult> BreakAsync(CmmsDbContext db, ITenantContext ctx, Guid kitPartId, Guid storeId, int kits, DateOnly date, CancellationToken ct);
  }
  // POST /inventory/parts/{id}/assemble { storeId, kits, date?, confirm? }  (inventory.transact) → 200 KitResult | 409 reserved list | 400
  // POST /inventory/parts/{id}/break    { storeId, kits, date? }            (inventory.transact)
  // GET  /inventory/parts/{id}/kit gains history: [{ reference, date, storeCode, kind: "assemble"|"break", kits, kitUnitCost }]
  //      (from the kit's KitIn/KitOut entries, grouped by reference; newest first, 50 at most)
  ```
- **Cost split.** `BreakUnitCosts`: weight_i = AverageCost_i × Quantity_i. When every weight is 0, use weight_i = Quantity_i. Then
  unit_i = round4(kitValueOut × weight_i ÷ Σweight ÷ Quantity_i). Σ(unit_i × Quantity_i) equals kitValueOut at 2 decimals (assert to
  0.01).
- **Assemble** runs in one `db.InTransactionAsync` (with `ChangeTracker.Clear()` first):
  - per component, a KitOut of quantity × kits at its average;
  - then a KitIn of `kits` at Σ(out values) ÷ kits.
  - The reference is `KIT-{partNumber}-{date:yyyyMMdd}` (trimmed to 100), with `KitPartId` on every entry.
- **Short parts:** before posting, if any component's on hand is below its need, throw `DomainException("Not enough parts to
  assemble: {list}")`. The list reads "PN-1 needs 4, has 2", joined by "; ". Nothing is posted.
- **Reserved stock:** without `confirm`, the reserved-stock question runs `ReservedConflictAsync` per component (toWorkOrderId null).
  The first 409 is returned, merged across components into one `Reserved` list.
- `kits` must be at least 1 ("Assemble at least one kit.").
- **Break** refuses more kits than on hand ("Only {0} kits in {1}."). Kits go out at the kit's average cost, and the parts come in at
  the `BreakUnitCosts` costs.

- [ ] **Step 1: Write the failing tests.**
  - `KitRuleTests`:
    - `Break_costs_follow_average_times_quantity` (kit 30; A×2 @10, B×1 @4 → A 12.5, B 5);
    - `Break_costs_share_by_quantity_when_all_zero`;
    - `Break_costs_add_up_to_the_kit_value`.
  - `KitAssemblyTests`:
    - `Assemble_moves_parts_out_and_kits_in_at_total_cost` (2 kits of A×2 @10, B×1 @4: A out 4, B out 2, kit in 2 @24);
    - `Assemble_posts_nothing_when_a_part_is_short_and_names_it`;
    - `Assemble_asks_before_taking_reserved_parts`;
    - `Break_returns_the_full_value_with_scaled_costs`;
    - `Break_with_all_zero_cost_parts_shares_by_quantity`;
    - `Break_refuses_more_kits_than_the_store_has`;
    - `Kit_moves_share_one_reference_and_the_kit_link`;
    - `Editing_the_list_keeps_assembled_kits_cost`;
    - `Kit_history_lists_assemblies_and_breaks`;
    - `Assembling_needs_inventory_transact`.
- [ ] **Step 2:** Run both classes. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run both classes. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): assemble and break kits`.

### Task 5: Staged stock is served first

**Files:**
- Modify:
  - `server/FourC.Cmms.Core/Inventory/Reservations.cs`;
  - `server/FourC.Cmms.Api/Features/Planning.cs` (both `OpenLinesAsync` overloads, 43–72);
  - `server/FourC.Cmms.Tests/guard-filter-lift-allowlist.txt`.
- Test: `server/FourC.Cmms.Tests/ServedFirstTests.cs` (db-free). `ReservationTests` must stay green.

**Interfaces:**
- Produces:
  ```csharp
  public sealed record PlanLine(Guid LineId, Guid WorkOrderId, string WorkOrderNumber, DateOnly? DueDate, DateOnly? PlannedStart,
      decimal StillReserved, decimal Staged = 0);
  public static decimal Reservations.CanStage(decimal onHand, IReadOnlyList<PlanLine> lines, Guid lineId);
  Planning.OpenLinesAsync(CmmsDbContext db, Guid partId, Guid storeId, CancellationToken ct, bool allSites = false);
  Planning.OpenLinesAsync(CmmsDbContext db, IReadOnlyCollection<Guid> partIds, IReadOnlyCollection<Guid> storeIds, CancellationToken ct, bool allSites = false);
  ```
- **`Shortages`:**
  1. left = max(onHand, 0).
  2. Pass 1, in order of need: each line gets min(left, min(Staged, StillReserved)).
  3. Pass 2, in order of need: each line gets min(left, StillReserved − given).
  4. Short = StillReserved − given.
- **`WouldShort`:** when the move goes to a work order and lowers that job's StillReserved by `used`, it also sets that line's
  `Staged = max(Staged − used, 0)`.
- **`CanStage`:** min(line.StillReserved, max(max(onHand, 0) − Σ over other lines of min(Staged, StillReserved), 0)).
- **`OpenLinesAsync`** fills `Staged` from `WorkOrderPart.StagedQuantity`. With `allSites`, both `WorkOrderParts` and `WorkOrders`
  are read with `.AllSites()`. Add allowlist entries for the two statements with the reason "Pick list available (spec §4.2, plan
  P4): every open job's planned lines share the store's stock, also at sites the keeper can't see; only quantities are used, no
  hidden job is shown."

- [ ] **Step 1: Write the failing tests:**
  - `With_nothing_staged_shortages_are_unchanged` (200 seeded-random line sets compared with a copy of today's algorithm kept in
    the test);
  - `Staged_quantity_is_served_before_earlier_due_jobs`;
  - `Staged_above_still_reserved_counts_only_what_is_still_reserved`;
  - `Issue_to_another_job_reports_the_staged_job_as_shorted`;
  - `Issue_to_the_staged_job_uses_its_own_staged_stock_first`;
  - `CanStage_is_what_is_left_after_other_staged_lines`.
- [ ] **Step 2:** Run `ServedFirstTests`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `ServedFirstTests`, `ReservationTests`, `PhoneStockTests` and `GuardFilterLiftTests`, one at a time. Expected:
  PASS.
- [ ] **Step 5:** Commit `feat(stores): staged stock is served first`.

### Task 6: Short kits and purchasing

**Files:**
- Modify:
  - `server/FourC.Cmms.Api/Features/InventoryEndpoints.cs` (`/shortages` 446–475, `/proposal` 479–527);
  - `server/FourC.Cmms.Api/Features/ReportEndpoints.cs` (`ReorderAsync` ~964);
  - `server/FourC.Cmms.Api/Features/PurchaseRequestEndpoints.cs` (the create path).
- Test: `server/FourC.Cmms.Tests/KitShortageTests.cs` (SQL)

**Interfaces:**
- Consumes: Task 5 `Shortages`.
- Produces:
  - Each shortage row gains `bool IsKit` and `IReadOnlyList<KitNeed>? KitParts`, where
    `KitNeed(Guid PartId, string PartNumber, string PartName, string Unit, decimal Needed, decimal Available, decimal Short)`.
    - Needed = the kit row's Short × quantity per kit.
    - Available = on hand − reserved (`StockReservations`) for that part in that store, floored at 0.
    - Short = max(Needed − Available, 0).
  - (Task 12 adds `bool OnItsWay`.)
- Kits are excluded from `/proposal` and from the re-order report.
- A purchase request line for a kit part is refused: "{0} is a kit: assemble it from its parts instead of buying it."

- [ ] **Step 1: Write the failing tests:**
  - `Short_kit_lists_its_short_parts` (WO plans 3 kits; 1 assembled; A×2 with 3 on hand and 1 reserved elsewhere → A needed 4,
    available 2, short 2);
  - `Kit_shortage_cannot_become_a_purchase_request`;
  - `Kits_stay_out_of_the_purchase_proposal_and_reorder_report`;
  - `Kit_is_reserved_issued_and_returned_as_one_line`;
  - `Kit_on_a_PM_template_is_planned_on_generated_jobs` (through `PmGenerator`, 294–308);
  - `Short_kits_do_not_reserve_their_parts`.
- [ ] **Step 2:** Run. Expected: FAIL (the first three and the last).
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `KitShortageTests`, then `FullyQualifiedName~PurchaseRequest`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): short kits list their parts; kits are never bought`.

### Task 7: ABC classes

**Files:**
- Create:
  - `server/FourC.Cmms.Core/Inventory/Abc.cs` (pure);
  - `server/FourC.Cmms.Api/Features/Stores/AbcService.cs`;
  - `server/FourC.Cmms.Api/Features/Stores/CycleCountEndpoints.cs` (ABC routes now, cycle routes in Task 9).
- Modify:
  - `server/FourC.Cmms.Api/Features/OverdueNotifier.cs` (the per-organization pass, 32–58);
  - `server/FourC.Cmms.Api/Features/InventoryEndpoints.cs`:
    - the parts list (68–94): an `AbcClass` column and `abc` filter when `storeId` is given;
    - the part page store lines: class, pinned, next count, last counted;
    - the part update: clear class columns and `NextCountOn` when the part becomes serial or shelf-life.
- Test: `server/FourC.Cmms.Tests/AbcRuleTests.cs` (db-free), `server/FourC.Cmms.Tests/AbcTests.cs` (SQL)

**Interfaces:**
- Consumes: `CountSlots.FirstPlacing`/`OnClassChange` (Task 8). Implement Task 8's pure class first if working in parallel; otherwise
  this task places nothing until Task 8 lands, and Task 8 Step 3 wires it.
- Produces:
  ```csharp
  public sealed record AbcLevel(Guid LevelId, decimal UsageValue, AbcClass? PinnedClass);
  public static class Abc
  {
      public static IReadOnlyDictionary<Guid, AbcClass> Classify(IReadOnlyList<AbcLevel> levels, int shareA, int shareB);
      public static (DateOnly From, DateOnly To) Window(DateOnly today);   // today.AddYears(-1) .. today.AddDays(-1), inclusive
  }
  public sealed record AbcRun(int Classed, int A, int B, int C, int Unclassed, int Changed);
  public static class AbcService
  {
      public static Task<AbcRun> RecalculateAsync(CmmsDbContext db, DateOnly today, CancellationToken ct);
      public static Task SetClassAsync(CmmsDbContext db, Guid levelId, AbcClass? pinTo, DateOnly today, CancellationToken ct); // null = unpin
      public static Task<bool> MonthlyDueAsync(CmmsDbContext db, DateOnly today, string timeZone, CancellationToken ct);       // P5
  }
  // POST /inventory/abc/recalculate              (inventory.manage) → AbcRun
  // PUT  /inventory/stock-levels/{id}/abc { abcClass: "A"|"B"|"C"|null }  (inventory.manage)
  ```
- **`Classify`, per store (P2):**
  1. Rank every level by UsageValue, highest first, ties by LevelId.
  2. total = Σ max(UsageValue, 0).
  3. Walk groups of equal value. cumBefore < A% of total → A; < (A+B)% → B; else C. Add the group's value to cumBefore.
  4. UsageValue ≤ 0 → C. A pinned level keeps `PinnedClass`.
- **Scope, per store:**
  - the part is active, not serial-tracked and not shelf-life;
  - and the level has QuantityOnHand > 0 or net issued quantity in the window > 0.
- **Usage value:** −Σ(Quantity × UnitCost) over the store's `Issue` and `Return` entries in `Window(today)`. Kit, transfer, shipment
  and adjustment types are not usage.
- **Writes:**
  - In scope: `AbcValue`, `AbcSetAt` = now, and `AbcClass` when it changed.
  - When cycle counting is on: levels newly in scope get `FirstPlacing`; levels whose class changed get `OnClassChange`.
  - Out of scope: clear `AbcClass`, `AbcValue`, `AbcSetAt`, `AbcPinned` and `NextCountOn`; keep `LastCountedOn`.
  - Never touches stock.
- **Monthly (P5):** in the per-organization pass, when `Inventory.CycleCounting` and `MonthlyDueAsync`, call `RecalculateAsync` with
  the organization's day.

- [ ] **Step 1: Write the failing tests.**
  - `AbcRuleTests`:
    - `Top_value_is_A_even_when_it_alone_passes_the_A_share`;
    - `Cumulative_shares_split_80_15_5`;
    - `Equal_values_share_one_class`;
    - `Zero_usage_or_cost_is_C`;
    - `Pinned_levels_keep_their_class`;
    - `Window_is_12_months_to_yesterday`.
  - `AbcTests`:
    - `Usage_is_the_stores_issues_less_returns_at_their_cost`;
    - `Only_the_stores_own_issues_count`;
    - `Kit_moves_transfers_and_adjustments_are_not_usage`;
    - `Only_levels_with_stock_or_usage_are_classed`;
    - `Serial_and_shelf_parts_are_never_classed`;
    - `Out_of_scope_levels_lose_class_and_due_date`;
    - `Recalculation_never_touches_stock`;
    - `Setting_a_class_pins_it_and_unpin_keeps_it_until_recalculated`;
    - `Monthly_run_happens_once_a_month`;
    - `Part_switched_to_serial_loses_class_and_due_date` (Review Focus 4);
    - `Parts_list_filters_by_class_for_a_store`.
- [ ] **Step 2:** Run both. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run both, then `InventoryTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): ABC classes per store`.

### Task 8: Count due dates and Settings › Inventory (server)

**Files:**
- Create:
  - `server/FourC.Cmms.Core/Inventory/CountSlots.cs` (pure);
  - `server/FourC.Cmms.Api/Features/Stores/CycleCounts.cs` (placing service).
- Modify: `server/FourC.Cmms.Api/Features/AdminEndpoints.cs` (the settings validation chain at ~345, and the save handler under
  `/settings` at 294)
- Test: `server/FourC.Cmms.Tests/CountSlotTests.cs` (db-free), `server/FourC.Cmms.Tests/InventorySettingsTests.cs` (SQL)

**Interfaces:**
- Produces:
  ```csharp
  public sealed record CountCycle(DateOnly Since, int Interval, IReadOnlySet<DayOfWeek> WorkingDays);
  public static class CountSlots
  {
      public static int Phase(Guid partId, Guid storeId, int interval);  // SHA-256(partId bytes ++ storeId bytes), bytes 0–7 as ulong LE, mod interval
      public static int Shift(Guid partId, Guid storeId, int workingDaysPerWeek); // bytes 8–15 as ulong LE, mod W (P1)
      public static DateOnly OnWorkingDay(CountCycle c, DateOnly raw, int shift); // raw if working; else the (shift+1)-th working day after raw
      public static DateOnly FirstPlacing(CountCycle c, Guid partId, Guid storeId, DateOnly today, DateOnly? lastCounted);
      public static DateOnly AfterCycleCount(CountCycle c, Guid partId, Guid storeId, DateOnly countedOn);
      public static DateOnly AfterOtherCount(CountCycle c, Guid partId, Guid storeId, DateOnly countedOn, DateOnly today);
      public static DateOnly OnClassChange(CountCycle c, Guid partId, Guid storeId, DateOnly today, DateOnly? lastCounted, DateOnly? current, int oldInterval);
      public static int KeepUp(int levelsA, int levelsB, int levelsC, InventorySettings s, int workingDaysPerWeek);
      public static IReadOnlySet<DayOfWeek> WorkingDays(TenantSettings s); // HoursOn(Organization(s), d) > 0; none → all seven
  }
  public static class CycleCounts
  {
      public static CountCycle CycleFor(TenantSettings s, AbcClass c);
      public static Task<int> PlaceMissingAsync(CmmsDbContext db, TenantSettings s, DateOnly today, CancellationToken ct);
      public static Task<int> ReplaceClassAsync(CmmsDbContext db, TenantSettings s, AbcClass c, int oldInterval, DateOnly today, CancellationToken ct); // P9
  }
  // GET /inventory/cycle-counts/keep-up (inventory.view) → [{ storeId, code, levelsA, levelsB, levelsC, keepUp }]
  ```
- **Rules** (raw slot k = Since + phase + k × Interval; every result goes through `OnWorkingDay`):
  - "nearest slot to t" = the raw slot with k = round((t − Since − phase) ÷ Interval), with k ≥ 0;
  - "never before today": take the next k until the result is ≥ today.
  - `FirstPlacing`: with a `lastCounted`, the nearest slot to lastCounted + Interval, not before today; without one, the first slot
    ≥ today.
  - `AfterCycleCount`: countedOn + Interval.
  - `AfterOtherCount`: the nearest slot to countedOn + Interval, not before today.
  - `OnClassChange`: the nearest slot to lastCounted + Interval, or the first slot ≥ today when never counted. Never before today.
    When `Interval < oldInterval` and `current` is set, never later than `current`.
  - `KeepUp`: ceil((A ÷ IntervalA + B ÷ IntervalB + C ÷ IntervalC) × 7 ÷ W).
- **Settings validation** (keys and exact text):
  - `settings.inventory.abcShares`: "The A and B shares are whole percents, together under 100." (A 1–98, B 1–98, A + B ≤ 99)
  - `settings.inventory.intervals`: "Count intervals are 1 to 730 days, A no longer than B, B no longer than C."
  - `settings.inventory.dailyLines`: "A daily number of lines is 1 to 5,000." (each key must be a store of the organization)
  - `settings.inventory.rates`: "Condition rates are 0 to 100 percent, Used no higher than Refurbished."
  - `settings.shipmentNumberPrefix`: "The shipment number prefix is 1 to 10 characters."
- **Switching on** (saved true, stored false):
  - set `CycleCountingSince` to the organization's day if it is empty;
  - save;
  - then run `AbcService.RecalculateAsync` and `CycleCounts.PlaceMissingAsync` in the same request.
  - An interval change while on calls `ReplaceClassAsync` for that class (P9).
  - Turning off keeps everything.

- [ ] **Step 1: Write the failing tests.**
  - `CountSlotTests`:
    - `Phase_is_fixed_for_a_part_and_store`;
    - `First_placing_spreads_levels_evenly` (seeded 8,000 C + 400 B + 100 A, `Since` a Sunday, Friday and Saturday off; per working
      day over 365 days, max ≤ 2 × average);
    - `After_a_full_count_dues_stay_spread` (all counted on one day; the same bar for the next year);
    - `After_a_cycle_count_next_due_is_exactly_the_interval`;
    - `Class_change_re_places_the_level_and_never_later_when_shorter`;
    - `Non_working_days_move_forward_to_a_fixed_working_day` (P1);
    - `Never_before_today`;
    - `Keep_up_for_8500_C_levels_five_days_is_33`.
  - `InventorySettingsTests`:
    - `Each_validation_message` (a theory over the five);
    - `Switching_on_records_since_once_and_places_every_level`;
    - `Switching_off_and_on_places_only_levels_without_a_date`;
    - `Changing_an_interval_replaces_that_class`;
    - `Keep_up_numbers_per_store`;
    - `Settings_need_settings_manage`.
- [ ] **Step 2:** Run both. Expected: FAIL.
- [ ] **Step 3:** Implement, and wire placing into `AbcService` (Task 7).
- [ ] **Step 4:** Run both, `AbcTests`, and `TenantSettingsTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): count due dates and inventory settings`.

### Task 9: Cycle counts and counting

**Files:**
- Modify:
  - `server/FourC.Cmms.Api/Features/Stores/CycleCountEndpoints.cs`;
  - `server/FourC.Cmms.Api/Features/StockCountEndpoints.cs`: `Kind` and items in the read model; post at 69–85 uses the
    organization's day and the count's kind;
  - `server/FourC.Cmms.Api/Features/InventoryEndpoints.cs`: `PostCountAsync` at 536 gains `StockCountKind kind`, and the stock-take
    at 435 passes `Full`;
  - `server/FourC.Cmms.Api/Features/PhoneStock.cs`: make `DayAsync` internal for the organization's day (P10);
  - `server/FourC.Cmms.Api/Features/TechEndpoints.cs`: `/tech/stock` at ~236, where open counts gain `Kind` and `Items` (in
    `DueList` order) and parts gain `IsKit` (§8).
- Test: `server/FourC.Cmms.Tests/CycleCountTests.cs` (SQL); add to `StockCountTests` and `PhoneStockTests` (the bundle).

**Interfaces:**
- Consumes: `CountSlots` (Task 8).
- Produces:
  ```csharp
  public sealed record DueLevel(Guid PartId, AbcClass Class, DateOnly NextCountOn, string? Bin, string PartNumber);
  public static IReadOnlyList<Guid> CycleCounts.DueList(IEnumerable<DueLevel> levels, DateOnly today, int cap); // pure
  // GET  /inventory/cycle-counts (inventory.view) → CycleStoreView[]
  public sealed record WeekLoad(DateOnly WeekStart, int A, int B, int C);
  public sealed record ClassSummary(int A, int B, int C, decimal ValueA, decimal ValueB, decimal ValueC);
  public sealed record CycleStoreView(Guid StoreId, string Code, string Name, int DueToday, int Overdue, int DailyLines,
      IReadOnlyList<WeekLoad> NextWeeks, ClassSummary Summary, Guid? OpenCycleCountId);
  // POST /inventory/cycle-counts/{storeId}/start (inventory.transact) → { countId }
  internal static Task<int> InventoryEndpoints.PostCountAsync(CmmsDbContext db, ITenantContext ctx, Guid storeId, DateOnly date,
      IReadOnlyList<(Guid PartId, decimal Counted)> lines, string note, StockCountKind kind, CancellationToken tk);
  ```
- **`DueList`:**
  - takes levels with NextCountOn ≤ today;
  - order: overdue (< today) first, then A, B, C, then `PickLists.CompareBins` (Task 10; until then ordinal), then part number;
  - capped at `cap`, where `cap` = `DailyLines[store]` or the store's keep-up.
- **"Start":**
  - returns the store's open cycle count if there is one;
  - otherwise creates `StockCount { Kind = Cycle, Name = "<code> cycle <yyyy-MM-dd>" }` with `StockCountItem`s in list order.
  - The filtered unique index decides races: on `DbUpdateException`, re-read and return the winner.
- **`PostCountAsync`:** after adjusting, for each counted part, set the level's `LastCountedOn` = date. When cycle counting is on and
  the level is classed, set `NextCountOn` = Cycle ? `AfterCycleCount` : `AfterOtherCount`.
- **Dates:** the count post and the stock-take default date use the organization's day.

- [ ] **Step 1: Write the failing tests** (`CycleCountTests`):
  - `Count_todays_parts_lists_due_levels_overdue_first_then_class_then_bin_up_to_the_daily_number`;
  - `A_part_counted_on_its_slot_30_days_ago_is_on_todays_list` (the card's test);
  - `Only_one_open_cycle_count_per_store`;
  - `Posting_any_count_sets_last_counted_and_next_due` (Full, Cycle and stock-take);
  - `Uncounted_listed_parts_keep_their_due_date`;
  - `Stock_take_line_equal_to_balance_counts_as_counted`;
  - `Counts_posted_after_local_midnight_are_dated_by_the_organizations_day` (Review Focus 1);
  - `Count_list_survives_a_part_changing` (a listed part made inactive and another made serial before posting);
  - `Cycle_view_shows_due_overdue_four_weeks_and_class_split`;
  - `Phone_bundle_carries_count_kind_list_and_kit_mark`.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `CycleCountTests`, `StockCountTests` and `PhoneStockTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): cycle counts`.

### Task 10: Pick lists, staging and parts ready

**Files:**
- Create:
  - `server/FourC.Cmms.Core/Inventory/PickLists.cs` (pure);
  - `server/FourC.Cmms.Core/Inventory/Staging.cs`;
  - `server/FourC.Cmms.Api/Features/Stores/PickListEndpoints.cs`.
- Modify:
  - `server/FourC.Cmms.Core/Inventory/StockLedger.cs`: after an `Issue` with `WorkOrderId`, call `Staging.AfterIssueAsync` (P6);
  - `server/FourC.Cmms.Api/Features/Push.cs`: `PartsReadyAsync`, beside `JobAssignedAsync` at 128;
  - the work order detail DTO: `PartsReadyAt`;
  - `Planning.LinesAsync` (83): `Staged` per line;
  - `server/FourC.Cmms.Api/Features/InventoryEndpoints.cs`: the stores form and list gain `StagingBin`.
- Test: `server/FourC.Cmms.Tests/PickListRuleTests.cs` (db-free), `server/FourC.Cmms.Tests/PickListTests.cs` (SQL),
  `server/FourC.Cmms.Tests/PartsReadyPushTests.cs` (SQL)

**Interfaces:**
- Consumes: `PlanLine.Staged`, `Reservations.CanStage`, `OpenLinesAsync(…, allSites: true)` (Task 5).
- Produces:
  ```csharp
  public static class PickLists
  {
      public static (bool Include, bool Late) ForDay(DateOnly day, DateOnly? plannedStart, DateOnly? dueDate, DateOnly? earliestRequestNeededBy);
      public static int CompareBins(string? a, string? b);   // natural: digit runs (Western or Arabic-Indic) by value, other text ordinal-ignore-case; empty last
      public static decimal PutBack(decimal staged, decimal stillReserved); // max(staged − stillReserved, 0)
  }
  public static class Staging
  {
      public static Task AfterIssueAsync(CmmsDbContext db, Guid workOrderId, Guid partId, decimal issued, CancellationToken ct);
  }
  public Task PushOutbox.PartsReadyAsync(CmmsDbContext db, ITenantContext ctx, WorkOrder w, Store store, bool partial, CancellationToken ct);
  public sealed record RequestMark(Guid RequestId, string RequestedBy, decimal Quantity, DateOnly NeededBy);
  public sealed record PickRow(Guid LineId, Guid WorkOrderId, string WorkOrderNumber, string? Title, DateOnly? NeededOn, bool Late,
      Guid PartId, string PartNumber, string PartName, string Unit, string? Bin, bool IsKit, decimal StillToIssue, decimal Staged,
      decimal Available, decimal Short, DateTimeOffset? PartsReadyAt, IReadOnlyList<RequestMark> Requests);
  public sealed record PutBackRow(Guid LineId, string WorkOrderNumber, string Reason /* "closed" | "cut" */, string PartNumber,
      string PartName, string? Bin, string? StagingBin, decimal Quantity);
  // GET  /inventory/pick-list?storeId=&day=yyyy-MM-dd   or   ?storeId=&workOrderId=   → { rows: PickRow[], putBack: PutBackRow[] }
  // POST /inventory/pick-list/stage     { lineId, quantity? } → PickRow
  // POST /inventory/pick-list/unstage   { lineId }
  // POST /inventory/pick-list/put-back  { lineId }
  // POST /inventory/pick-list/ready     { storeId, workOrderIds: Guid[] }
  // all inventory.transact
  ```
- **`ForDay`:**
  - The job's date is plannedStart ?? dueDate.
  - Include when that date ≤ day, or when earliestRequestNeededBy ≤ day.
  - Late when the earliest of the dates that brought it in is < day.
  - A job with neither date and no request is included only in the work order view.
- **Rows:**
  - lines of open, visible jobs with `StoreId` = store and still to issue > 0;
  - `Available` = StillReserved − Short from `Shortages` over `OpenLinesAsync(…, allSites: true)`.
  - The server returns rows in bin order (`CompareBins`, then part number, then work order number).
- **Stage:**
  - `StagedQuantity` = min(quantity ?? still to issue, `CanStage`); `StagedAt` = now; `StagedById` = the user.
  - It posts no stock.
- **Ready:**
  - For each job, set `PartsReadyAt` = now.
  - `partial` = any of its lines in this store with Staged < still to issue.
  - Push to the users of the job's assignees and its team's members. `QueueAsync` already skips the marker and delivers one
    message per person.
  - Link `/tech/jobs/{id}`.
  - Title "Parts ready: {0}". Body:
    - "Parts for {0} are ready at {1}, bin {2}";
    - "Some parts for {0} are ready at {1}, bin {2}";
    - without a staging bin, "Parts for {0} are ready at {1}" or "Some parts for {0} are ready at {1}".
- **`AfterIssueAsync`:**
  - the job's line for the part: Staged = max(Staged − issued, 0);
  - when its still-to-issue is ≤ 0, clear Staged, `StagedAt` and `StagedById`;
  - then, if `PartsReadyAt` is set and every line of the job is issued in full, clear it;
  - then settle the job's open part requests for the part: each becomes Done (`ClosedAt` = now) once net issued ≥ its
    `PlannedAfter`. This lives here, in Core, because the ledger calls it; Task 11 adds the tests.
- Switch `CycleCounts.DueList` (Task 9) to `CompareBins` for its bin order.
- **Put back:**
  - rows are lines with Staged > 0 on closed or cancelled jobs (reason "closed"), or with Staged > StillReserved (reason "cut");
  - the quantity is `PutBack`;
  - ticking sets Staged = min(Staged, StillReserved), which is 0 on closed jobs. No stock moves.

- [ ] **Step 1: Write the failing tests.**
  - `PickListRuleTests`:
    - `Day_includes_jobs_planned_or_due_by_the_day_and_marks_earlier_ones_late`;
    - `Job_without_planned_start_uses_its_due_date`;
    - `Request_needed_earlier_brings_the_line_forward_as_late`;
    - `Bins_sort_naturally` (A-2 < A-10 < B-1; "رف-٢" < "رف-١٠"; empty last; Review Focus 2);
    - `Put_back_is_staged_above_what_is_still_needed`.
  - `PickListTests`:
    - `Pick_list_for_a_day_and_for_a_work_order`;
    - `Rows_come_in_bin_order`;
    - `Staging_changes_no_stock_and_no_reservation`;
    - `Staging_is_capped_at_what_the_store_can_give`;
    - `Staged_stock_is_not_available_to_another_job`;
    - `With_nothing_staged_shortages_are_exactly_as_before` (the `/shortages` answer before and after the release's code on the same
      data: compare against the Task 5 algorithm copy);
    - `Issue_lowers_staged_and_clears_marks_and_ready` (web issue, phone Used and unit fit);
    - `Put_back_lists_closed_jobs_and_cut_plans_and_clears_without_moving_stock`;
    - `Pick_list_shows_only_visible_jobs_but_counts_all_reservations`;
    - `Kit_goes_from_assembly_to_issue_through_the_pick_list` (Done means 3: make, assemble, plan, stage, mark ready with the push,
      issue as one line, break the spare; stock and value checked at each step);
    - `Pick_list_needs_inventory_transact`.
  - `PartsReadyPushTests`:
    - `Mark_ready_pushes_each_technician_once_in_their_language_and_not_the_marker`;
    - `Partial_ready_says_some_parts`;
    - `Without_a_staging_bin_the_text_leaves_the_bin_out`.
- [ ] **Step 2:** Run the three. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run the three, then `PushTests`, `InventoryTests` and `SerialFixTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): pick lists, staging and parts ready`.

### Task 11: Part requests from the phone

**Files:**
- Create: `server/FourC.Cmms.Api/Features/Stores/PartRequests.cs`
- Modify:
  - `server/FourC.Cmms.Api/Features/PhoneStock.cs`: `PlanAsync` at 112–123 and `AskAsync` at 76;
  - `server/FourC.Cmms.Api/Features/TechActions.cs`: new cases beside `part.use` at 322;
  - `server/FourC.Cmms.Api/Features/TechEndpoints.cs`: the jobs feed's planned lines at ~111;
  - `server/FourC.Cmms.Api/Features/Stores/PickListEndpoints.cs`: request marks, and needed-by days in `ForDay`.
- Test: `server/FourC.Cmms.Tests/PartRequestTests.cs` (SQL); add to `PhoneStockTests`.

**Interfaces:**
- Produces:
  ```csharp
  public static class PartRequests
  {
      public static Task<PartRequest> RequestAsync(CmmsDbContext db, ITenantContext ctx, WorkOrder w, Guid partId, Guid? storeId,
          decimal quantity, DateOnly? neededBy, string? clientId, CancellationToken ct);
      public static Task CancelAsync(CmmsDbContext db, ITenantContext ctx, Guid requestId, CancellationToken ct);
  }
  // Open → Done happens in Staging.AfterIssueAsync (Task 10), on every issue to the job.
  // PhoneStock.PlanAsync now finds the job's line for the part whatever its store, and returns how much the plan went up:
  internal static Task<(WorkOrderPart Line, decimal Raised)> PlanAsync(CmmsDbContext db, Guid workOrderId, Guid partId, Guid storeId,
      decimal atLeastMore, CancellationToken ct);
  // queued actions: "part.request" { partId, storeId?, quantity, neededBy? }  — Require workorders.execute
  //                 "part.request.cancel" { requestId }                       — Require workorders.execute; requester only
  // jobs feed planned line gains: staged, partsReady (job), requests: [{ id, quantity, status, state: "requested"|"ready"|"used", mine }]
  ```
- **Store:** the existing line's store when the job plans the part; otherwise the payload's store, or the job's store
  (`StoreOfAsync`). A payload store that differs from the line's is ignored.
- **Request:**
  - `line.Quantity += quantity` (creating the line when there is none);
  - `PlannedAfter` = the new quantity;
  - `NeededBy` = payload ?? `w.PlannedStart` ?? the organization's day;
  - `ClientId` = the queued change's client id.
- **Ask (§7.2):** after `PlanAsync`, when `Raised > 0`, record a request of `Raised`.
- **Cancel:**
  - only by `RequestedById` ("Only the person who asked can cancel this request.");
  - only while Open ("This request is no longer open.");
  - only while net issued ≤ PlannedAfter − Quantity ("Parts were already issued against this request.");
  - then `line.Quantity` = max(line.Quantity − Quantity, net issued), and the status is Cancelled.
- **Phone states:** "used" when Done; "ready" when Open and the job's `PartsReadyAt` is set; else "requested".

- [ ] **Step 1: Write the failing tests** (`PartRequestTests`):
  - `Request_adds_its_quantity_to_the_plan` (4 + 2 = 6);
  - `Request_uses_the_lines_store_when_the_part_is_already_planned`;
  - `Used_on_a_part_planned_in_another_store_raises_that_line` (the duplicate-line fix);
  - `Ask_records_a_request_for_what_the_plan_went_up_by`;
  - `Cancel_lowers_only_the_requests_quantity_never_below_issued`;
  - `Cancel_refused_once_parts_were_issued_against_it`;
  - `Only_the_requester_can_cancel`;
  - `Request_queued_twice_counts_once`;
  - `Request_replayed_after_dropped_connection_adds_once` (Review Focus 5: run the action twice with one client id, the second after
    `ChangeTracker.Clear()` → plan 6, one request);
  - `Offline_replay_applies_requests_in_order`;
  - `Request_is_done_when_issued_covers_the_plan_after_it`;
  - `Requested_line_shows_on_its_needed_by_day_with_the_requesters_name`;
  - `Needed_by_defaults_to_the_organizations_day` (Review Focus 1);
  - `Jobs_feed_carries_staged_ready_and_request_marks`;
  - `Stock_bundle_version_does_not_change_when_staging`.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `PartRequestTests`, `PhoneStockTests`, `PhonePartsTests` and `PickListTests`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): part requests from the phone`.

### Task 12: Shipments

**Files:**
- Create:
  - `server/FourC.Cmms.Api/Features/Stores/ShipmentService.cs`;
  - `server/FourC.Cmms.Api/Features/Stores/ShipmentEndpoints.cs`.
- Modify:
  - `server/FourC.Cmms.Core/Inventory/Shipments.cs` (pure helpers);
  - `server/FourC.Cmms.Api/Features/InventoryEndpoints.cs`:
    - transfer at 414: `Mode`;
    - part page: in transit;
    - `/proposal` OnOrder at 490;
    - `/shortages`: `OnItsWay`;
    - part update: refuse serial/shelf with stock in transit;
    - the stores list `StockValue` at ~120 is unchanged.
  - `server/FourC.Cmms.Api/Features/ReportEndpoints.cs`: `ValuationAsync` at 946 gets "in transit" rows.
  - `guard-filter-lift-allowlist.txt`.
- Test: `server/FourC.Cmms.Tests/ShipmentTests.cs` (SQL)

**Interfaces:**
- Consumes: P7/P8 ledger behaviour (Task 2), `NumberKind.Shipment` (Task 1), `ReservedConflictAsync` (Task 4).
- Produces:
  ```csharp
  public static class Shipments
  {
      public static decimal InTransit(ShipmentLine l) => l.Quantity - l.Received - l.SentBack - l.Lost;
      public static ShipmentStatus StatusOf(IReadOnlyList<ShipmentLine> lines);
  }
  public sealed record ShipLine(Guid PartId, decimal Quantity, string? BatchNumber);
  public static class ShipmentService
  {
      public static Task<Shipment> ShipAsync(CmmsDbContext db, ITenantContext ctx, Guid fromStoreId, Guid toStoreId, DateOnly date,
          string? note, IReadOnlyList<ShipLine> lines, CancellationToken ct);
      public static Task ReceiveAsync(CmmsDbContext db, ITenantContext ctx, Guid shipmentId, DateOnly date,
          IReadOnlyList<(Guid LineId, decimal Quantity)> lines, CancellationToken ct);
      public static Task SendBackAsync(CmmsDbContext db, ITenantContext ctx, Guid shipmentId, DateOnly date, CancellationToken ct);
      public static Task CloseShortAsync(CmmsDbContext db, ITenantContext ctx, Guid shipmentId, DateOnly date, string reason, CancellationToken ct);
  }
  // GET  /inventory/shipments?storeId&status      (inventory.view) → [{ id, number, from, to, shippedOn, status, lines, valueInTransit }]
  // GET  /inventory/shipments/{id}                 (inventory.view)
  // POST /inventory/shipments                      (inventory.transact) { fromStoreId, toStoreId, date?, note?, lines: ShipLine[], confirm? }
  // POST /inventory/shipments/{id}/receive         (inventory.transact) { date?, lines: [{ lineId, quantity }] }
  // POST /inventory/shipments/{id}/send-back       (inventory.transact) { date? }
  // POST /inventory/shipments/{id}/close-short     (inventory.transact) { date?, reason }
  // GET  /inventory/stores/destinations            (inventory.transact) → [{ id, code, name, siteName }]  (AllSites, active only)
  // POST /inventory/transfer gains Mode: "now" (default) | "ship"; "ship" creates a one-line shipment
  ```
- **`StatusOf`:**
  - Anything still in transit → PartlyReceived if anything was received, else InTransit.
  - Nothing in transit → Received if everything was received; Returned if nothing was received or lost; else Closed.
- **Ship:**
  - one TransferOut per line, `Reference` = the number, Notes "Shipment {n} to {code}";
  - the line takes `UnitCost`, batch and expiry from its TransferOut;
  - the shipment number comes from `Numbering.For(…, NumberKind.Shipment, …)`;
  - serial parts are refused ("{0} is serial-tracked: transfer its units one by one.");
  - the same store at both ends is refused ("Choose a different store to ship to.");
  - without `confirm`, the reserved question runs per line.
- **Receive, send back and close short** each move the line first with a conditional
  `ExecuteUpdateAsync(... WHERE Quantity − Received − SentBack − Lost >= @q)`. Zero rows → "Only {0} of {1} is still in transit."
  - Then a TransferIn at `line.UnitCost`, with `RelatedTransactionId` = TransferOutId and batch/expiry, into the receiving store
    (receive) or the sending store (send back, close short).
  - Close short then posts an Adjustment of −q at `line.UnitCost`, Reference = number, Notes "Lost in transit, shipment {n}: {reason}".
    An empty reason is refused: "Enter the reason for the loss."
  - Each move needs sight of the store it posts into (P3; "Store not found." otherwise).
  - The status is recomputed after each move.
- **In transit elsewhere:**
  - valuation adds one row per receiving store, labelled "{code} · {name} (in transit)", at Σ InTransit × current `AverageCost`;
  - `/proposal` OnOrder adds in-transit to that store;
  - shortages `OnItsWay` = any in-transit quantity of the part to that store;
  - the part page gets `InTransit: [{ toStoreId, code, quantity }]`;
  - a part with stock in transit is refused a switch to serial or shelf-life ("{0} has stock in transit: receive or close its
    shipments first.").

- [ ] **Step 1: Write the failing tests:**
  - `Shipping_takes_stock_out_of_the_sender_and_into_neither_store` (the card's test);
  - `Partial_receipts_move_status_to_partly_received_then_received`;
  - `Receiving_more_than_in_transit_is_refused`;
  - `Receipts_racing_never_exceed_in_transit` (two contexts receive the last 5 at once → one wins; Review Focus 3);
  - `Send_back_returns_to_the_sender_at_the_line_cost`;
  - `Close_short_needs_a_reason_and_leaves_the_sender_balance_unchanged`;
  - `Close_short_after_partial_receipt_takes_only_what_is_left`;
  - `Batch_and_expiry_travel_with_the_line`;
  - `Total_valuation_is_unchanged_across_ship_and_receive`;
  - `Average_cost_basis_includes_stock_in_transit`;
  - `Proposal_counts_in_transit_as_on_order`;
  - `Shortage_shows_on_its_way`;
  - `Shipment_visible_from_either_end_and_receivable_without_seeing_the_sender`;
  - `Site_limited_keeper_can_ship_to_any_store_seeing_code_name_site_only`;
  - `Serial_parts_cannot_be_shipped`;
  - `Part_in_transit_cannot_switch_to_serial_or_shelf` (Review Focus 4);
  - `Transfer_now_is_unchanged`.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement. Add allowlist entries for `/stores/destinations` and any lifted in-transit sum, citing §5.2/§5.5.
- [ ] **Step 4:** Run `ShipmentTests`, `InventoryTests`, `GuardFilterLiftTests` and `FullyQualifiedName~Report`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): shipments through transit`.

### Task 13: Unit conditions

**Files:**
- Create: `server/FourC.Cmms.Core/Inventory/UnitConditions.cs` (pure)
- Modify:
  - `server/FourC.Cmms.Api/Features/SerialUnitsService.cs`: every `StockLedger.PostAsync`/`TransferAsync` with `UnitMove` passes
    the condition value (found 88, fit 119, remove 177, repair 215/231/247, transfer 218–224, scrap 267);
  - `server/FourC.Cmms.Api/Features/SerialUnitEndpoints.cs`: the condition endpoint, and the list's column and filter;
  - the purchase receipt that creates units (`PurchasingEndpoints.cs`): New;
  - `ReportEndpoints.ValuationAsync` and the stores list value at `InventoryEndpoints.cs` ~120: serial parts valued per unit;
  - `TechEndpoints.cs` `/tech/stock`: unit condition.
- Test: `server/FourC.Cmms.Tests/UnitConditionTests.cs` (rates db-free as `[Fact]`, moves SQL)

**Interfaces:**
- Produces:
  ```csharp
  public static class UnitConditions
  {
      public static decimal Rate(UnitCondition? c, InventorySettings s);            // setting off → 1; New 1; Refurbished s.RefurbishedRate/100m; Used s.UsedRate/100m
      public static decimal Value(decimal averageCost, UnitCondition? c, InventorySettings s); // round4(averageCost × Rate)
  }
  // PUT /units/{id}/condition { condition: "New"|"Refurbished"|"Used" } (inventory.manage)
  //   → a UnitMovement of kind ConditionChanged, note "{old} → {new}"; no stock posted. Refused when the setting is off:
  //     "Turn on unit conditions in Settings › Inventory first."
  ```
- **Transitions** (setting on only):
  - purchase receipt → New;
  - found → the chosen condition (payload `condition`, default New);
  - back from repair → Refurbished;
  - removed to the store → Used.
  - Fit, transfer, sent for repair and scrap keep the condition.
  - Moves that change the condition post at the new condition's value.
- **Valuation:** for a serial part in a store, Σ over its units in the store of `Value(AverageCost, unit.Condition, s)`. With the
  setting off this equals today's quantity × average.

- [ ] **Step 1: Write the failing tests:**
  - `Rates_follow_the_settings_and_are_one_when_off`;
  - `With_the_setting_off_nothing_changes`;
  - `Transitions_with_the_setting_on`;
  - `Every_unit_move_posts_at_the_condition_value` (including repair and scrap);
  - `Refurbished_unit_fitted_charges_the_job_80_percent` (Done means 5);
  - `Valuation_sums_units_at_their_rates`;
  - `Manual_change_is_recorded_and_posts_no_stock`;
  - `Phone_bundle_carries_the_condition`.
- [ ] **Step 2:** Run. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `UnitConditionTests`, `SerialFixTests`, `SerialGuardTests`, `SerialReceiptTests` and `PhoneUnitTests`, one at a
  time. Expected: PASS.
- [ ] **Step 5:** Commit `feat(stores): unit conditions`.

### Task 14: Web: Settings › Inventory, staging bin, ABC on the parts list, and the part page

**Files:**
- Create:
  - `web/src/pages/settings/InventorySettings.tsx`;
  - `web/src/pages/inventory/KitPanel.tsx` (kit switch and parts table, assemble and break dialogs, assemblies list).
- Modify:
  - `web/src/pages/settings/SettingsPage.tsx`: a tab `inventory` in `tabs` at 66;
  - `web/src/api/types.ts`;
  - `web/src/pages/inventory/InventoryPage.tsx`: parts list class column and filter when a store is chosen; stores form
    `StagingBin`;
  - `web/src/pages/inventory/PartDetailPage.tsx`: store lines with class, "set by hand", next count, in transit, and set/unpin;
    `KitPanel`;
  - `web/src/locales/en.json`, `web/src/locales/ar.json`.
- Test: `web/src/pages/settings/InventorySettings.test.tsx`, `web/src/pages/inventory/KitPanel.test.tsx`

**Interfaces:**
- Consumes: the endpoints of Tasks 3, 4, 7, 8 and 12.
- Produces: `export function kitTotal(components: { quantityPerKit: number; averageCost: number }[]): number` in `KitPanel.tsx`
  (the cost of one kit shown before assembling).
- **Settings section:**
  - cycle counting on/off;
  - A and B shares;
  - three intervals;
  - per store, a "lines a day" `NumberInput` with "keeps up at {n}" helper text from `/inventory/cycle-counts/keep-up`;
  - track unit condition with the two rates;
  - shipment number prefix.
  - Editable with `settings.manage`.
- **Who sees what:** Assemble and Break show only with `inventory.transact`; kit editing and set/unpin only with
  `inventory.manage`.

- [ ] **Step 1: Write the failing tests:**
  - `InventorySettings shows each store's keep-up number`;
  - `InventorySettings is read-only without settings.manage`;
  - `kitTotal sums quantity times cost`;
  - `KitPanel hides Assemble without inventory.transact`.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web InventorySettings` and `WT=$WT $H/cmx-web KitPanel`. Expected: FAIL.
- [ ] **Step 3:** Implement, with Arabic strings.
- [ ] **Step 4:** Run both, then `WT=$WT $H/cmx-web locales` and `WT=$WT $H/cmx-web alignment`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(web): inventory settings, kits and classes on the part page`.

### Task 15: Web: Cycle counts tab and the stock-take

**Files:**
- Create:
  - `web/src/pages/inventory/CycleCountsTab.tsx`;
  - `web/src/pages/inventory/stockTake.ts`.
- Modify: `web/src/pages/inventory/InventoryPage.tsx`:
  - `TABS` at 33 gains `cycle-counts`, shown only when cycle counting is on;
  - the stock-take at 321–326 sends `entered(lines)`.
- Test: `web/src/pages/inventory/cycleCounts.test.ts`, `web/src/pages/inventory/stockTake.test.ts`

**Interfaces:**
- Produces:
  - `export function entered<T extends { counted: number | '' | null }>(lines: T[]): T[]`: every line with a count entered.
  - `export function weekRows(view: CycleStoreView): { week: string; a: number; b: number; c: number }[]`.
- **Page:**
  - per store: due today, overdue, the four-week table, and the class summary (parts and value);
  - "Count today's parts" (`inventory.transact`) calls `/start` and opens the count;
  - "Recalculate classes" (`inventory.manage`).

- [ ] **Step 1: Write the failing tests:**
  - `entered sends unchanged lines that have a count`;
  - `entered skips empty lines`;
  - `weekRows lists four weeks with the class split`.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web stockTake` and `WT=$WT $H/cmx-web cycleCounts`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run both. Expected: PASS.
- [ ] **Step 5:** Commit `feat(web): cycle counts tab; stock-take records unchanged lines`.

### Task 16: Web: Pick lists tab and short kits

**Files:**
- Create:
  - `web/src/pages/inventory/PickListsTab.tsx`;
  - `web/src/pages/inventory/pickList.ts`.
- Modify:
  - `web/src/pages/inventory/InventoryPage.tsx`: `pick-lists` in `TABS`, shown with `inventory.transact`;
  - `web/src/pages/inventory/CountsAndShortages.tsx`:
    - kit rows show "Assemble" instead of the select box;
    - kit part sub-rows are selectable, with the note;
    - an "on its way" badge.
  - `web/src/pages/work/WorkOrderDetailPage.tsx`: the "Parts ready" badge when `partsReadyAt` is set (§4.3).
- Test: `web/src/pages/inventory/pickList.test.ts`, `web/src/pages/inventory/shortages.test.ts`,
  `web/src/pages/inventory/PickListsTab.test.tsx`

**Interfaces:**
- Produces:
  - `export function byJob(rows: PickRow[]): { workOrderNumber: string; rows: PickRow[] }[]`: groups, keeping the server's bin order
    inside each group.
  - `draftsFromShortages` (existing) skips kit rows. It gives kit part rows the note `for kit {kit} on {wo}` (Arabic in `ar.json`).
- **Page:**
  - store, day or work order;
  - bin order or "by job";
  - per row: tick to stage, with an editable quantity;
  - "Mark ready" per job, and "Mark all staged jobs ready";
  - the "To put back" section;
  - a print stylesheet (`@media print`) that hides navigation and keeps the table, right to left in Arabic.

- [ ] **Step 1: Write the failing tests:**
  - `byJob keeps bin order inside each job`;
  - `byJob orders jobs by first row`;
  - `draftsFromShortages skips kit rows and notes kit parts`;
  - `PickListsTab shows the put-back section when rows exist` (through `renderHtml`).
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web pickList`, `WT=$WT $H/cmx-web PickListsTab` and `WT=$WT $H/cmx-web shortages`.
  Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run both. Expected: PASS.
- [ ] **Step 5:** Commit `feat(web): pick lists and short kits`.

### Task 17: Web: Transfers page and the transfer form

**Files:**
- Create:
  - `web/src/pages/inventory/TransfersTab.tsx`;
  - `web/src/pages/inventory/ShipmentDialogs.tsx` (new shipment, receive, send back, close short);
  - `web/src/pages/inventory/transferMode.ts`.
- Modify: the transfer forms in `InventoryPage.tsx` and `PartDetailPage.tsx`: "Arrives now" / "Ship (arrives later)", and the
  destination list from `/inventory/stores/destinations`.
- Test: `web/src/pages/inventory/transferMode.test.ts`

**Interfaces:**
- Produces:
  `export function defaultMode(fromSiteId: string | null, toSiteId: string | null, serial: boolean): 'now' | 'ship'`:
  'now' for serial parts and for the same site, else 'ship'.
- **Page:** shipments filtered by store and status, with the value in transit. Receive works per line with a quantity.

- [ ] **Step 1: Write the failing tests:**
  - `defaultMode ships between sites`;
  - `defaultMode is now within a site`;
  - `defaultMode is now for serial parts`.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web transferMode`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run it. Expected: PASS.
- [ ] **Step 5:** Commit `feat(web): transfers through transit`.

### Task 18: Web: unit conditions

**Files:**
- Modify:
  - `web/src/pages/inventory/UnitsPage.tsx`: condition column and filter;
  - `web/src/pages/inventory/PartUnits.tsx` and the unit view: condition and "Set condition" (`inventory.manage`, only when the
    setting is on). The "register a found unit" form gains a condition choice, default New, when the setting is on (§6.2);
  - `web/src/pages/inventory/units.ts`.
- Test: `web/src/pages/inventory/units.test.ts` (add)

**Interfaces:**
- Produces: `export function unitLabel(serial: string, conditionLabel?: string | null): string`, giving "SN 4471 · Refurbished".
  The caller passes the translated condition, or null when it is unknown or the setting is off, which leaves it out.

- [ ] **Step 1: Write the failing tests:**
  - `unitLabel shows the condition`;
  - `unitLabel leaves it out when unknown`.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web units`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run it. Expected: PASS.
- [ ] **Step 5:** Commit `feat(web): unit conditions`.

### Task 19: Phone: requests, parts ready, count lists, conditions

**Files:**
- Modify:
  - `web/src/tech/types.ts`;
  - `web/src/tech/JobPage.tsx`: the "Parts ready" badge;
  - `web/src/tech/StockPages.tsx`:
    - `JobParts` at 60: "Request parts" (part search or scan, quantity, needed-by, store fixed when the line exists), request
      states, and cancel;
    - `CountPage` at 195: the cycle list in bin order with ticks.
  - `web/src/tech/JobUnits.tsx`: condition in the fit picker through `unitLabel`;
  - `web/src/tech/overlay.ts`: queued requests add to the planned quantity and show "Requested"; queued cancels remove them;
  - `web/src/tech/changeLabel.ts`: labels for `part.request` and `part.request.cancel`;
  - `web/src/tech/TechApp.tsx`: routes only if the request form needs its own page;
  - the locales.
- Test: `web/src/tech/overlay.test.ts`, `web/src/tech/labels.test.ts`, `web/src/tech/StockPages.test.tsx`,
  `web/src/tech/outbox.test.ts` (all additions)

**Interfaces:**
- Consumes: the jobs feed marks and the bundle's `kind`/`items`/`condition` (Tasks 9, 11 and 13); the push link `/tech/jobs/{id}`
  (Task 10).
- Produces:
  - queued change types `part.request` with payload `{ partId, storeId?, quantity, neededBy? }`;
  - `part.request.cancel` with payload `{ requestId }`.

- [ ] **Step 1: Write the failing tests:**
  - `overlay: queued request adds to planned and shows Requested`;
  - `overlay: queued cancel removes the request`;
  - `labels: part.request and part.request.cancel`;
  - `StockPages: cycle count page lists parts in bin order with ticks`;
  - `outbox: part.request replays after reconnect`.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web tech`. Expected: FAIL (the new tests).
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run `WT=$WT $H/cmx-web tech`. Expected: PASS.
- [ ] **Step 5:** Commit `feat(phone): part requests, parts ready, cycle lists, unit conditions`.

### Task 20: Docs and help guides

**Files:**
- Create: `docs/STORES_AND_KITS.md`
- Modify: `docs/TECHNICIAN_APP.md`, `docs/SERIAL_PARTS.md`, `CHANGELOG.md`

- [ ] **Step 1:** Write `docs/STORES_AND_KITS.md`: kits, ABC and cycle counts, pick lists and staging, shipments, and unit
  conditions. Include P1's working-day rule in plain words. Then the four help guides, in the form `NAMEPLATES_AND_SPECIFICATIONS.md`
  uses:
  - "Make and assemble a kit";
  - "Set up cycle counting";
  - "Pick and stage parts";
  - "Ship stock to another store".
- [ ] **Step 2:** Update `docs/TECHNICIAN_APP.md` (part requests, parts ready, cycle-count lists) and `docs/SERIAL_PARTS.md` (unit
  conditions and values).
- [ ] **Step 3:** Add the 0.34.0 entry to `CHANGELOG.md`. Do not touch `VERSION`.
- [ ] **Step 4:** Commit `docs: 0.34.0 stores and kits`.

### Task 21: Real-data check on a throwaway MEG copy, and the visual check (controller)

- [ ] **Step 1:** On the local Docker stack, import the restored MEG 4CSQL database into a throwaway organization, as
  `client-import-0297` describes. Never print database passwords.
- [ ] **Step 2:** Switch cycle counting on through the API. Record:
  - the time the switch-on request took (expected under 30 s);
  - classes per store, against the spec's trial of A 35 / B 343 / C 1,294 on issues (counts will differ: the scope is now stock or
    usage);
  - each store's keep-up number (MGM-SP about 33);
  - due lines per working day for the first 14 days (expected level: no working day above twice the average and none above the
    daily number).
  - Post nothing.
- [ ] **Step 3:** Visual check in the browser pane, in English and Arabic:
  - Settings › Inventory;
  - the parts list class filter;
  - the part page (kit panel, store lines);
  - Cycle counts;
  - Pick lists (and print preview);
  - Transfers;
  - the units list.

  Phone view (`/tech/`, mobile size): request parts offline then online, the parts ready badge, the cycle count list.
- [ ] **Step 4:** Record the numbers as rulings in the decisions log. Remove the throwaway organization.

### Task 22: Full gate and final review (controller)

- [ ] **Step 1:** `WT=$WT BRANCH=feature/kits-abc-0.34.0 bash $H/gate.sh` (server in halves). Read `$H/gate.log`. Expected: every
  exit 0, and counts above R1's by the new tests.
- [ ] **Step 2:** Run `cmx-ci`, CI's exact Release build. Expected: Build succeeded, Passed!
- [ ] **Step 3:** One fresh whole-branch review (`git diff 709f0be..HEAD`) against the spec's goals, anti-goals, "Done means" and the
  Review Focus. Fix what it finds, with tests, and re-gate.

### Task 23: Release and deploy (only on the owner's explicit word)

- [ ] **Step 1:** Ask the owner. Without a clear yes, stop here and report the branch head, the gate result and Task 21's numbers.
- [ ] **Step 2:** Rebase onto local main if it moved, and re-gate if it did. Merge `feature/kits-abc-0.34.0` into local main with
  `--no-ff`, and check the merged tree equals the gated head. With GitHub Desktop closed, run
  `RELEASE_DRIVE_DIR="<Drive 01 CMMS/1000 CMX/00 Development>" scripts/release.sh 0.34.0`.
- [ ] **Step 3:** Fast-forward `~/Documents/GitHub/CMMSX` from `~/Projects/CMMSX` main and push with GitHub Desktop. Watch CI and
  "Deploy to AWS" until both finish. On a failure, diagnose, fix on main with a test, and push again.
- [ ] **Step 4:** No new stack parameters or secrets. Confirm `https://cmx.cworks.com.eg/api/health` reports 0.34.0, and fetch tag
  `v0.34.0` into both copies.
- [ ] **Step 5:** Update the roadmap artifact (`P6YWMzRa8oCcQfQdVdSwe7`): 0.34.0 live, and the next card "next".
- [ ] **Step 6:** Report what is live. Nothing changes for any organization until an administrator sets it up.
