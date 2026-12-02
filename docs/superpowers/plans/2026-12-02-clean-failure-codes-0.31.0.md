# CMX 0.31.0 Clean Failure Codes Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Make failure codes trustworthy. Completion suggests symptom, cause and remedy from history, with a confidence. Organizations
choose which codes are required. Fixed rules flag doubtful completions into a supervisor's "codes to check" list. Supervisors confirm or
correct codes without reopening work. An administrator can check the past 12 months after seeing a count. The two failure reports show
how much of their work is flagged or checked.

**Architecture:**
- **One rule in two places.** A pure suggestion rule (`CodeSuggest.Rank`) runs in C# for flags and in TypeScript (`codeSuggest.ts`) for
  display. A shared JSON file of cases keeps the two in step.
- **History.** It comes live from completed work in four tiers: asset, model, category, organization. `CodeHistory.Build` turns jobs
  into tiers in memory, and the live endpoint, the phone bundle, the completion check and the past check all use it.
- **Flags.** Pure rules (`CodeCheckRules.Evaluate`) produce flags, which are stored in `WorkOrderCodeChecks` from the one shared
  status-change path, `WorkOrderEndpoints.ChangeStatusAsync`.
- **The past check.** It is a queued `CodeCheckRun`, built by a background worker on the `OrganizationExportWorker` pattern.

**Tech Stack:** ASP.NET Core 10 minimal APIs, EF Core 10 / SQL Server, xUnit + `SkippableFact` + `ApiFixture`, React 19 + Mantine 8 +
react-query + Vitest (no DOM, `renderHtml` from `@/test/render`).

**Spec:** `docs/superpowers/specs/2026-12-02-clean-failure-codes-0.31.0-design.md` (approved 2 Dec 2026). "§N" means the spec's section
"The design" §N. Read the spec before any task. Plan against main `3029904` (tag `v0.30.2`).

## Global Constraints

- **Where things are:**
  - Worktree `WT=/Users/mohamedfahmy/Projects/CMMSX/.worktrees/code-quality-0.31.0`, branch `feature/code-quality-0.31.0`.
  - Helpers `H=/Users/mohamedfahmy/Projects/cmx-helpers`, always with `WT=$WT`.
- **Commands:**
  - Server tests: `WT=$WT $H/cmx-test "FullyQualifiedName~<Class>"`.
  - Migration: `WT=$WT $H/cmx-ef <Name>`.
  - Web tests: `WT=$WT $H/cmx-web <filter>`.
  - Web build: commit first, then `BRANCH=feature/code-quality-0.31.0 $H/cmx-web-build`.
- **How tests run:**
  - Never run `npm` on the Mac.
  - **Run one SQL-backed command at a time.** Implementers run only filtered tests.
  - The full suites are the controller's. They run in halves (A–L, M–Z by `FullyQualifiedName`) with xUnit MaxParallelThreads 2–3.
  - If tests stall, drop only leftover `CmmsTest_%` databases.
- **Commits and releases:**
  - Every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
  - **No merge, push, release or deploy without the owner's explicit word** (Task 17 waits for it).
- **Secrets and privacy:**
  - Never print, log or commit the database password, keys, tokens or TOTP secrets.
  - Logs carry ids and exception type names only.
  - Keep the owner's e-mail out of code and docs. Refer to Drive as "Drive `01 CMMS/1000 CMX`".
- **Owner decisions** (spec, marked (owner)):
  - Technician suggestions **and** a supervisor list.
  - Flagged only; never blocks completing or closing beyond the organization's required-code setting.
  - The past 12 months can be checked; an administrator starts it after a count.
  - Approach A (live from history).
  - The trimmed scope.
- **Exact values (spec):**
  - **History:**
    - window **3 years**;
    - tier cap **200** newest jobs (tiers 1–3);
    - organization tier **300** most-used combinations;
    - **3** last jobs.
  - **Suggestions:**
    - at most **3**;
    - a tier needs **3** coded jobs;
    - **High** = share ≥ **60 %** and count ≥ **3** and tier Asset or Model;
    - **Medium** = share ≥ **30 %**;
    - else **Low**.
  - **Rules:**
    - `UnusualPair` needs **10** jobs with both codes of the pair in the tier;
    - the past check covers **12** months;
    - it saves in batches of **500**.
  - **Checked work:** `Type` Breakdown or Corrective, or `AssetWasDown`.
- **Words:**
  - Server text for clients goes through `Translator.T(...)`, with Arabic in `server/FourC.Cmms.Api/Localization/ar.json` (keys are the
    English text). Web strings go in `web/src/locales/en.json` and `ar.json`.
  - `ArabicCoverageTests`, `locales.test.ts` and `alignment.test.ts` must stay green.
- **Server test conventions:**
  - Server tests are `[SkippableFact]`/`[SkippableTheory]` beginning
    `Skip.IfNot(fx.Enabled, "Set CMMS_TEST_SQL to run integration tests.");`. Db-free tests are plain `[Fact]`.
  - Use `Loop.cs` (`OrgAsync`, `UserAsync`, `EmployeeAsync`, `Ok`, `Id`, `DbAsync`) and `TestSettings.SetSettingsAsync`.
  - Write history straight to the database as `CodePairTests.AddWorkAsync` does.
- **Guard tests that must stay green:** `AuditScopeTests`, `NameColumnTests`, `GuardFilterLiftTests`, `ArabicCoverageTests`.
  - `GuardFilterLiftTests` checks `IgnoreQueryFilters`/`AllSites` uses. The one new deliberate `AllSites()` (flag history at the work
    order's site, §1) carries a comment citing the spec and is added to that test's allowed list if it has one.
- **Decisions log.** The controller records rulings made during the build in Drive
  `01 CMMS/1000 CMX/00 Development/CMX 0.31.0 decisions made during the build.md` (R1…, each with "cost if wrong"). Any threshold
  change goes there.

New server code lives in `server/FourC.Cmms.Api/Features/CodeQuality/` (namespace `FourC.Cmms.Api.Features.CodeQuality`). New
entities live in `server/FourC.Cmms.Core/Work/CodeCheck.cs`.

## Review Focus

1. **A work order with no asset, or an asset with no category, maker or model.** Suggestions must fall back cleanly: tier 1 only when
   there's an asset, tier 2 only when category, maker and model are all set (compared trimmed, case-insensitive), tier 3 only with a
   category, else tier 4. No crash, no empty-string model matching another empty model. Tests in Task 2 (`Build_skips_tiers_without_keys`)
   and Task 1 (case `organization_only`).
2. **A code made inactive, or deleted (soft) since it was recorded.** It is left out of suggestions but still counts in totals. A
   supervisor's correction may keep the current inactive code but not pick another inactive one. The phone's codes are accepted as
   today (`anyState`). Tests in Task 1 (case `inactive_left_out_but_counted`) and Task 5 (`Correction_rejects_other_inactive_codes`).
3. **Reopen and recomplete.** A flag must follow the final codes, a reviewed row must not be re-flagged when nothing changed, and a
   switched-off organization must write nothing. Tests in Task 4 (`Recompleting_follows_the_final_codes`, `Switch_off_writes_nothing`).
4. **A person limited to fewer places than the site** (one site of several, or a branch of the site) completing work or opening
   suggestions. Flags must count the whole site. The suggestion endpoint, the strip and the bundle must count only what that person may
   see. Tests in Task 2 (`Viewer_sees_only_their_places`) and Task 4 (`Flags_ignore_the_completers_limits`).
5. **Arabic.** Code names come back in the viewer's language in `lastJobs`. Chip reasons and check reasons are translated, and the
   chips read right to left. Tests in Task 2 (`Last_jobs_use_the_viewers_language`) and Task 10 (`CodeSuggestions` renders in `ar`).

---

### Task 0: Baseline (controller)

**Files:** none changed.

- [ ] **Step 1:** Confirm `$WT` is on `feature/code-quality-0.31.0`, with only the spec and plan commits on top of main `3029904`
  (`git -C $WT log --oneline -5`).
- [ ] **Step 2:** `WT=$WT BRANCH=feature/code-quality-0.31.0 bash $H/gate.sh` (server in halves A–L, M–Z), then read `$H/gate.log`.
  Expected: `SERVER_EXIT=0`, `WEB_EXIT=0`, `BASH-N-OK`, `SHELLCHECK-OK`, `ACTIONLINT-OK`, and the security check passing. Record the
  server and web test counts as R1.

### Task 1: The suggestion rule (C#) and the shared cases

**Files:**
- Create: `server/FourC.Cmms.Api/Features/CodeQuality/CodeSuggest.cs`
- Create: `server/FourC.Cmms.Tests/Data/code-suggest-cases.json`. Copied to output by
  `<None Include="Data\**" CopyToOutputDirectory="PreserveNewest" />` in `FourC.Cmms.Tests.csproj`, if not already there.
- Test: `server/FourC.Cmms.Tests/CodeSuggestRuleTests.cs` (db-free)

**Interfaces:**
- Produces:
  ```csharp
  public enum CodeKind { Symptom, Cause, Remedy }
  public enum CodeTier { Asset = 1, Model = 2, Category = 3, Organization = 4 }
  public enum SuggestConfidence { Low = 1, Medium = 2, High = 3 }
  public sealed record HistoryRow(Guid? SymptomId, Guid? CauseId, Guid? RemedyId, int Count, DateTimeOffset LastUsed);
  public sealed record CodeHistoryTiers(IReadOnlyList<HistoryRow> Asset, IReadOnlyList<HistoryRow> Model, IReadOnlyList<HistoryRow> Category, IReadOnlyList<HistoryRow> Organization);
  public sealed record CodeSuggestion(Guid CodeId, SuggestConfidence Confidence, CodeTier Tier, int Count, int Of);
  public static class CodeSuggest
  {
      public const int MaxSuggestions = 3, MinJobs = 3, HighShare = 60, MediumShare = 30, HighCount = 3;
      public static IReadOnlyList<CodeSuggestion> Rank(CodeHistoryTiers h, CodeKind kind, Guid? symptomId, Guid? causeId,
          IReadOnlySet<Guid> inactive, int max = MaxSuggestions);
  }
  ```

**The rule** (the spec's §1, made exact):
- **Rows that count** for a kind are those whose code of that kind is set, under a condition:
  - for Cause with `symptomId` given, only rows with that `SymptomId`;
  - for Remedy with `causeId` given, only rows with that `CauseId`;
  - Symptom is never conditioned.
- **Tier:** `Of` = the sum of `Count` over the rows that count. The tier is the first of Asset, Model, Category with `Of ≥ MinJobs`;
  otherwise Organization (even with `Of` < 3; `Of` = 0 → empty list).
- **Ranking:** sum `Count` per code within the tier. Order by count descending, then the newest `LastUsed`, then `CodeId.ToString()`
  ordinal.
- **Inactive codes:** leave them out of the output, but keep them in `Of`. Take `max`.
- **Confidence:**
  - **High** when `count*100 ≥ HighShare*Of`, `count ≥ HighCount` and the tier is Asset or Model;
  - else **Medium** when `count*100 ≥ MediumShare*Of`;
  - else **Low**.

- [ ] **Step 1: Write the shared cases file.** It is a JSON array. Each case has these fields:
  - `name`;
  - `history`: `{asset, model, category, organization}`, each an array of
    `{symptomId, causeId, remedyId, count, lastUsed}`. Ids are short labels such as `"S1"` or `"C2"`, or null;
  - `kind`: `"Symptom" | "Cause" | "Remedy"`;
  - `symptomId`, `causeId` (labels or null);
  - `inactive` (labels);
  - `expect`: an ordered array of `{codeId, confidence, tier, count, of}`, with enum values spelled as the C# names.

  No case may depend on the final `CodeId` tie-break, because labels and GUIDs sort differently. Cases, by name:
  - `asset_tier_high`: asset S1→C1 ×4, S1→C2 ×1. Cause given S1 → `[C1 High Asset 4/5, C2 Low Asset 1/5]`.
  - `falls_to_model_when_asset_thin`: asset 2 coded, model 6 → tier Model.
  - `category_caps_at_medium`: only category, C1 5 of 6 → `C1 Medium Category`.
  - `organization_only`: all tiers below 3, organization C1 ×1 → `[C1 Medium Organization 1/1]`.
  - `cause_conditioned_on_symptom`: rows for S1 and S2. Cause given S2 counts only the S2 rows.
  - `cause_without_symptom_counts_all`.
  - `remedy_conditioned_on_cause`.
  - `symptom_never_conditioned`: symptom kind with causeId given → ignored.
  - `inactive_left_out_but_counted`: C1 ×4 inactive, C2 ×1 → `[C2 Low Asset 1/5]`.
  - `tie_broken_by_last_used`.
  - `high_needs_three`: asset C1 ×2 of 3 → Medium.
  - `empty_history` → `[]`.
  - `at_most_three`: five causes → three.
- [ ] **Step 2: Write the failing test `CodeSuggestRuleTests.Shared_cases`** (`[Theory]` over the file's case names). It maps each label
  to a deterministic Guid (MD5 of the label), runs `CodeSuggest.Rank`, and asserts the expected list exactly (ids mapped back to labels).
  Add `Max_returns_up_to_five` (max: 5 returns five).
- [ ] **Step 3:** Run `WT=$WT $H/cmx-test "FullyQualifiedName~CodeSuggestRuleTests"`. Expected: FAIL (type not found).
- [ ] **Step 4:** Implement `CodeSuggest.Rank` and the types above in `CodeSuggest.cs`.
- [ ] **Step 5:** Run the same command. Expected: PASS.
- [ ] **Step 6: Commit** `0.31.0: code suggestion rule and shared cases`.

### Task 2: History in tiers and `GET /api/work-orders/{id}/code-history`

**Files:**
- Create: `server/FourC.Cmms.Api/Features/CodeQuality/CodeHistory.cs`
- Modify: `server/FourC.Cmms.Api/Program.cs` (or wherever `MapCodeEndpoints` is called): call `CodeHistory.Map(api)` next to it.
- Test: `server/FourC.Cmms.Tests/CodeHistoryBuildTests.cs` (db-free), `server/FourC.Cmms.Tests/CodeHistoryTests.cs` (SQL)

**Interfaces:**
- Consumes: Task 1's `HistoryRow`, `CodeHistoryTiers`.
- Produces:
  ```csharp
  public sealed record HistoryJob(Guid Id, Guid? AssetId, Guid? CategoryId, string? Manufacturer, string? Model,
      Guid? SymptomId, Guid? CauseId, Guid? RemedyId, DateTimeOffset CompletedAt);
  public sealed record HistoryKey(Guid? AssetId, Guid? CategoryId, string? Manufacturer, string? Model)
  { public string? ModelKey { get; } } // "{categoryId}|{maker}|{model}" lower-cased, trimmed; null unless all three set
  public sealed record CodeName(Guid Id, string Code, string Name);
  public sealed record LastJob(Guid Id, string Number, string Title, DateTimeOffset CompletedAt, CodeName? Symptom, CodeName? Cause, CodeName? Remedy);
  public sealed record CodeHistoryDto(List<HistoryRow> Asset, List<HistoryRow> Model, List<HistoryRow> Category, List<HistoryRow> Organization, List<LastJob> LastJobs);
  public static class CodeHistory
  {
      public const int WindowYears = 3, TierCap = 200, OrganizationCap = 300, LastJobsCount = 3;
      public static IQueryable<WorkOrder> Done(IQueryable<WorkOrder> q, DateTimeOffset now);   // Completed or Closed, CompletedAt >= now - 3 years
      public static CodeHistoryTiers Build(IEnumerable<HistoryJob> nearby, IReadOnlyList<HistoryRow> organization, HistoryKey key, Guid? exclude);
      public static List<HistoryRow> Group(IEnumerable<HistoryJob> jobs);                       // drops jobs with no code at all
      public static List<HistoryRow> OrganizationRows(IEnumerable<HistoryJob> jobs, Guid? exclude); // in memory, top 300
      public static Task<List<HistoryRow>> OrganizationRowsAsync(IQueryable<WorkOrder> done, Guid? exclude, CancellationToken ct);
      public static Task<List<HistoryJob>> NearbyAsync(IQueryable<WorkOrder> done, HistoryKey key, Guid? exclude, CancellationToken ct); // 3 queries, newest 200 each, distinct
      public static Task<HistoryKey?> KeyAsync(IQueryable<WorkOrder> workOrders, Guid workOrderId, CancellationToken ct);
      public static Task<List<LastJob>> LastJobsAsync(IQueryable<WorkOrder> done, Guid assetId, Guid? exclude, CancellationToken ct); // names in the viewer's language (Bilingual.Arabic)
      public static void Map(RouteGroupBuilder api);
  }
  ```
- **Endpoint:**
  - `GET /api/work-orders/{id}/code-history` → `CodeHistoryDto`, under `Permissions.WorkOrdersView`.
  - It uses the viewer's own view (`db.WorkOrders` with the global filters), and answers 404 when the work order isn't visible.
  - `lastJobs` is empty without an asset.
- **`Build`:**
  - Tier 1 = jobs with `AssetId == key.AssetId` (only when set).
  - Tier 2 = jobs with the same `ModelKey` (only when not null).
  - Tier 3 = jobs with `CategoryId == key.CategoryId` (only when set).
  - Each tier leaves out `exclude`, takes the newest `TierCap`, and is `Group`ed (count, max `CompletedAt` per symptom/cause/remedy
    triple).

- [ ] **Step 1: Write failing db-free tests** in `CodeHistoryBuildTests`:
  - `Build_tiers_by_asset_model_category`;
  - `Build_skips_tiers_without_keys`: no asset → tier 1 empty; maker set but model null → tier 2 empty; `"Grundfos "` matches
    `"grundfos"`;
  - `Build_caps_each_tier_at_newest_200`;
  - `Build_leaves_out_the_excluded_job`;
  - `Group_drops_uncoded_jobs_and_keeps_last_used`.
- [ ] **Step 2: Write failing SQL tests** in `CodeHistoryTests`:
  - `Tiers_count_completed_work_only`: open and cancelled work, and work older than 3 years, are absent.
  - `Viewer_sees_only_their_places`: a user limited to site 1; same-category work at site 2 is absent from every tier and from
    `lastJobs`; a site-2 work order answers 404.
  - `Last_jobs_are_three_newest_on_the_asset`.
  - `Last_jobs_use_the_viewers_language`: an `Accept-Language: ar` client gets the codes' `NameAr`.
  - `Organization_rows_keep_300_most_used`.
- [ ] **Step 3:** Run `cmx-test "FullyQualifiedName~CodeHistory"`. Expected: FAIL.
- [ ] **Step 4:** Implement `CodeHistory.cs` and map the endpoint.
- [ ] **Step 5:** Run again. Expected: PASS. Also run `GuardFilterLiftTests`. Expected: PASS.
- [ ] **Step 6: Commit** `0.31.0: code history tiers and endpoint`.

### Task 3: Required codes

**Files:**
- Modify: `server/FourC.Cmms.Core/Tenancy/Tenant.cs`: add `RequiredCodesSetting` and `TenantSettings.RequiredCodes`.
- Create: `server/FourC.Cmms.Api/Features/CodeQuality/RequiredCodes.cs`
- Modify: `server/FourC.Cmms.Api/Features/WorkOrderEndpoints.cs`:
  - `StatusInput` gains `bool? ClearSymptom = null`;
  - the completion check around line 678 uses the new rule;
  - the `Completed` case applies `ClearSymptom`.
- Modify: `server/FourC.Cmms.Api/Features/TechActions.cs`: `StatusPayload` gains `bool? ClearSymptom = null`, passed through.
- Modify: `server/FourC.Cmms.Api/Features/AdminEndpoints.cs`, the `PUT /api/settings` handler: validate the new setting and keep the old
  bool in step.
- Modify: `server/FourC.Cmms.Api/Localization/ar.json`
- Test: `server/FourC.Cmms.Tests/RequiredCodesRuleTests.cs` (db-free), `server/FourC.Cmms.Tests/RequiredCodesTests.cs` (SQL)

**Interfaces:**
- Produces:
  ```csharp
  public sealed class RequiredCodesSetting { public bool Symptom { get; set; } public bool Cause { get; set; } public bool Remedy { get; set; }
      public List<WorkType> WorkTypes { get; set; } = []; public bool WhenAssetWasDown { get; set; } }
  // TenantSettings: public RequiredCodesSetting? RequiredCodes { get; set; }   (null = derived from RequireFailureCodeForBreakdowns)
  public static class RequiredCodes
  {
      public static RequiredCodesSetting Effective(TenantSettings s); // null → { Cause = old flag, WorkTypes = old flag ? [Breakdown] : [] }
      public static List<(string Field, string Message)> Missing(RequiredCodesSetting r, WorkType type, bool assetWasDown, Guid? symptomId, Guid? causeId, Guid? remedyId);
  }
  ```
- **When the rule applies:** `r.WorkTypes.Contains(type) || (r.WhenAssetWasDown && assetWasDown)`.
- **Fields and messages (exact):**
  - `symptomId`: **"Choose a symptom for this work."**
  - `failureCodeId`: **"Choose a cause for breakdown work."** when `type == Breakdown` (the existing text), else **"Choose a cause for
    this work."**
  - `remedyId`: **"Choose a remedy for this work."**
- **Saving `RequiredCodes`** also sets `RequireFailureCodeForBreakdowns = Cause && WorkTypes.Contains(Breakdown)`.
- **The completion check** uses `input.X ?? w.X`, with symptom = `ClearSymptom == true ? null : input.SymptomId ?? w.SymptomId`, and
  `input.AssetWasDown ?? w.AssetWasDown`.

- [ ] **Step 1: Write failing tests.**
  - `RequiredCodesRuleTests` (db-free):
    - `Effective_follows_the_old_flag`;
    - `Missing_lists_each_required_code`;
    - `Asset_down_applies_to_any_type`;
    - `Not_required_type_passes`.
  - `RequiredCodesTests` (SQL):
    - `Old_flag_means_cause_on_breakdowns`: a breakdown without a cause → 400 with the exact text under `failureCodeId`;
      corrective → 200;
    - `Symptom_and_remedy_required_for_corrective`: both errors;
    - `Saving_new_setting_keeps_old_flag_in_step`;
    - `Phone_completion_follows_the_rule`: the tech action is rejected with the same message;
    - `Cleared_symptom_is_saved`: `clearSymptom: true` on completion nulls `SymptomId`.
- [ ] **Step 2:** Run `cmx-test "FullyQualifiedName~RequiredCodes"`. Expected: FAIL.
- [ ] **Step 3:** Implement as above, and add the three new texts to `ar.json`.
- [ ] **Step 4:** Run again, then `FailureCodeModelTests`, `RemedyTests`, `TechCodeTests` and `ArabicCoverageTests`. Expected: PASS.
- [ ] **Step 5: Commit** `0.31.0: required codes setting`.

### Task 4: The code check: entity, catch-all ticks, rules, check at completion

**Files:**
- Create: `server/FourC.Cmms.Core/Work/CodeCheck.cs` (entity and enums)
- Modify: `server/FourC.Cmms.Core/Work/Work.cs`: `Symptom`, `FailureCode` and `Remedy` implement the new `ICatchAllCode`
  (`bool IsCatchAll { get; set; }`).
- Modify: `server/FourC.Cmms.Core/Tenancy/Tenant.cs`: `TenantSettings.CodeCheckEnabled { get; set; } = true`.
- Modify: `server/FourC.Cmms.Core/Data/CmmsDbContext.cs`:
  - add the `DbSet<WorkOrderCodeCheck> WorkOrderCodeChecks`;
  - add a unique index `(TenantId, WorkOrderId)` and an index `(TenantId, Status)`;
  - store `Reasons` as comma text, max 100.
- Modify: `server/FourC.Cmms.Api/Features/PeopleEndpoints.cs`:
  - `LookupInput` gains `bool? IsCatchAll = null`;
  - `ApplyLookup` sets it for `ICatchAllCode`;
  - `LookupRow` returns `isCatchAll` for those lists.
- Create: `server/FourC.Cmms.Api/Features/CodeQuality/CodeCheckRules.cs`, `server/FourC.Cmms.Api/Features/CodeQuality/CodeCheckService.cs`
- Modify: `server/FourC.Cmms.Api/Features/WorkOrderEndpoints.cs`:
  - call the check at the end of the `Completed` case of `ChangeStatusAsync` (web, phone and bulk all pass through it);
  - call it in the work order update handler when a completed work order's code changes.
- Migration: `WT=$WT $H/cmx-ef CleanFailureCodes0310`
- Test: `server/FourC.Cmms.Tests/CodeCheckRulesTests.cs` (db-free), `server/FourC.Cmms.Tests/CodeCheckCompletionTests.cs` (SQL)

**Interfaces:**
- Consumes: Task 1 `CodeSuggest`, `CodeHistoryTiers`; Task 2 `CodeHistory.Done/NearbyAsync/OrganizationRowsAsync/Build/KeyAsync`.
- Produces:
  ```csharp
  public enum CodeCheckStatus { Flagged = 1, Confirmed = 2, Changed = 3, Cleared = 4 }
  public enum CodeCheckSource { Completion = 1, PastCheck = 2, Manual = 3 }
  public enum CodeCheckReason { Missing = 1, UnusualPair = 2, PassedOver = 3, CatchAll = 4, NoNotes = 5 }
  public class WorkOrderCodeCheck : TenantEntity
  {
      public Guid WorkOrderId { get; set; } public CodeCheckStatus Status { get; set; } public List<CodeCheckReason> Reasons { get; set; } = [];
      public Guid? SymptomId { get; set; } public Guid? CauseId { get; set; } public Guid? RemedyId { get; set; }      // codes when flagged, or as reviewed
      public Guid? SuggestedSymptomId { get; set; } public SuggestConfidence? SuggestedSymptomConfidence { get; set; }  // likewise Cause, Remedy
      public CodeCheckSource Source { get; set; } public DateTimeOffset FlaggedAt { get; set; }
      public DateTimeOffset? ReviewedAt { get; set; } public Guid? ReviewedById { get; set; } public string? ReviewedByName { get; set; }
  }
  public sealed record CodeCheckInput(WorkType Type, bool AssetWasDown, Guid? SymptomId, Guid? CauseId, Guid? RemedyId, string? CompletionNotes,
      CodeHistoryTiers History, IReadOnlySet<Guid> CatchAll, IReadOnlySet<Guid> Inactive);
  public sealed record CodeCheckOutcome(List<CodeCheckReason> Reasons, CodeSuggestion? Symptom, CodeSuggestion? Cause, CodeSuggestion? Remedy);
  public static class CodeCheckRules
  {
      public const int UnusualPairMinJobs = 10;
      public static bool IsChecked(WorkType type, bool assetWasDown);   // Breakdown or Corrective, or asset down
      public static CodeCheckOutcome Evaluate(CodeCheckInput i);
  }
  public static class CodeCheckService
  {
      public static Task EvaluateAsync(CmmsDbContext db, TenantSettings settings, WorkOrder w, CodeCheckSource source, DateTimeOffset now, CancellationToken ct);
  }
  ```
- **Rules** (§4, exact):
  - **`Missing`:** `(Type == Breakdown || AssetWasDown) && (CauseId == null || (SymptomId != null && RemedyId == null))`.
  - **`UnusualPair`:** for the pair (symptom, cause) when both are set, and for (cause, remedy) when both are set: take the first of tiers
    Asset, Model, Category whose rows with both codes of the pair set sum to ≥ 10. Fire if that tier has no row with this exact pair.
    No such tier → no fire.
  - **`PassedOver`:** for each kind with a chosen code, rank (Cause conditioned on the chosen symptom, Remedy on the chosen cause). Fire
    when the top suggestion is High and differs from the chosen code. An empty code never fires it.
  - **`CatchAll`:** any chosen code is in `CatchAll`.
  - **`NoNotes`:** any code is set and `CompletionNotes` is null or whitespace.
  - The outcome's suggestions are each kind's top suggestion under the same conditioning (null when none).
- **`EvaluateAsync`:**
  - Does nothing when `!settings.CodeCheckEnabled`.
  - History is the work order's site: `db.WorkOrders.AllSites().Where(x => x.SiteId == w.SiteId)`, with a comment citing spec §1. Use
    `Done`, then `NearbyAsync` and `OrganizationRowsAsync` with `exclude = w.Id`, then `Build`.
  - Catch-all ids: active and inactive codes with `IsCatchAll`. Inactive ids come from the three lists.
  - Row changes:

    | Existing row | A rule fired | No rule fired |
    |---|---|---|
    | none or `Cleared` | `Flagged` (new or reused), source given | nothing |
    | `Flagged` | refresh reasons, codes, suggestions, `FlaggedAt`, `Source` | `Cleared` |
    | `Confirmed`/`Changed`, codes equal to the row's | keep | keep |
    | `Confirmed`/`Changed`, codes differ | `Flagged` (refresh, clear review fields) | `Cleared` |
    | any, work not checked (`IsChecked` false) | `Flagged` → `Cleared`, others kept | same |

- [ ] **Step 1: Write failing db-free tests** in `CodeCheckRulesTests`:
  - `Missing_on_breakdown_without_cause`;
  - `Missing_when_symptom_but_no_remedy_and_asset_down`;
  - `Corrective_without_codes_is_not_missing`;
  - `UnusualPair_needs_ten_jobs`: 9 → no, 10 → yes;
  - `UnusualPair_checks_cause_remedy_too`;
  - `PassedOver_only_against_high`;
  - `PassedOver_never_for_an_empty_code`;
  - `CatchAll_in_any_kind`;
  - `NoNotes_whitespace_is_empty`;
  - `Clean_job_has_no_reasons`;
  - `Preventive_is_not_checked`.
- [ ] **Step 2: Write failing SQL tests** in `CodeCheckCompletionTests`:
  - `Breakdown_without_cause_is_flagged` (one row: `Flagged`, `[Missing]`, `Completion`);
  - `Clean_completion_writes_no_row`;
  - `Phone_completion_is_checked`;
  - `Flags_ignore_the_completers_limits`: the same job completed by a user limited to a branch of the site, set up as
    `GuardFilterLiftTests` does, gets the same reasons as by the admin;
  - `Recompleting_follows_the_final_codes`: flagged → reopen → fix → `Cleared`; confirmed + recomplete with the same codes → still
    `Confirmed`; with different codes and a rule → `Flagged`;
  - `Switch_off_writes_nothing`;
  - `Editing_codes_on_completed_work_rechecks`;
  - `Catch_all_tick_round_trips` on `/api/failure-codes`, `/api/symptoms` and `/api/remedies`.
- [ ] **Step 3:** Run `cmx-test "FullyQualifiedName~CodeCheck"`. Expected: FAIL.
- [ ] **Step 4:** Implement the entity, settings and ticks. Run `cmx-ef CleanFailureCodes0310`, and check that the migration adds only
  the table, its indexes and the three `IsCatchAll` columns (default false).
- [ ] **Step 5:** Implement the rules and the service, and hook them in.
- [ ] **Step 6:** Run `CodeCheck`, `GuardFilterLiftTests`, `AuditScopeTests`, `CodeListTests` and `TechCodeTests`. Expected: PASS.
- [ ] **Step 7: Commit** `0.31.0: code check at completion`.

### Task 5: Supervisor review: confirm, correct, list filter

**Files:**
- Create: `server/FourC.Cmms.Api/Features/CodeQuality/CodeCheckEndpoints.cs` (mapped next to `CodeHistory.Map`)
- Modify: `server/FourC.Cmms.Api/Features/WorkOrderEndpoints.cs`:
  - `WorkOrderFilter.CodeCheck` (string);
  - `FilterAsync`;
  - `WorkOrderListItem` gains `CodeCheckStatus? CodeCheckStatus = null, List<CodeCheckReason>? CodeCheckReasons = null`;
  - the detail answer gains `codeCheck`.
- Modify: `server/FourC.Cmms.Api/Localization/ar.json`
- Test: `server/FourC.Cmms.Tests/CodeCheckReviewTests.cs`

**Interfaces:**
- Consumes: Task 4's entity and enums.
- Produces:
  - `PUT /api/work-orders/{id}/codes`, body `CodesInput(Guid? SymptomId, Guid? CauseId, Guid? RemedyId)`. It sets exactly these;
    null clears.
  - `POST /api/work-orders/{id}/code-check/confirm`.
  - `POST /api/work-orders/code-check/confirm`, body `{ ids: Guid[] }` (limited by `Bulk.Ids`), which answers
    `{ confirmed: int, skipped: BulkSkip[] }`.
  - All three need `Permissions.WorkOrdersClose` and use the viewer's view (invisible → 404 or skipped).
  - `CodeCheckDto(CodeCheckStatus Status, List<CodeCheckReason> Reasons, CodeCheckSource Source, DateTimeOffset FlaggedAt, DateTimeOffset? ReviewedAt, string? ReviewedByName)`
    is put on the work order detail as `codeCheck` (null when there is no row or the row is `Cleared`).
  - Filter values: `codeCheck=flagged` (row `Flagged`), `reviewed` (`Confirmed` or `Changed`), `any` (a row that isn't `Cleared`).
    With `CodeCheckEnabled` false, any value returns no rows.
- **Exact texts:**
  - status other than Completed or Closed: 409 **"Only completed or closed work can have its codes corrected here."**
  - confirm with no flagged row: 409 **"There is nothing to confirm on this work order."**
- **A correction:**
  - checks each code with `Codes.CheckAsync(…, currentId: w.X)`, so the current code may stay even if inactive and another inactive
    code is refused;
  - changes only the three codes on the work order;
  - creates the row if there is none (`Source = Manual`);
  - sets `Status = Changed`, the code snapshot, and `ReviewedAt/ById/ByName`.
- **Confirm** sets `Status = Confirmed`, the snapshot of the current codes, and the review fields.

- [ ] **Step 1: Write failing tests:**
  - `Technician_cannot_review`: 403 on all three;
  - `Only_completed_or_closed`: an open work order → 409 with the text;
  - `Correction_changes_only_codes`: `Status`, `CompletedAt`, `ClosedAt`, notes and costs are unchanged, and the activity log has the
    work order's code change;
  - `Closed_work_corrected_without_reopening`;
  - `Correcting_unflagged_work_creates_a_manual_row`;
  - `Correction_rejects_other_inactive_codes`;
  - `Confirm_and_bulk_confirm`: counts, and skips for not-flagged and invisible ones;
  - `List_filter_values`: flagged, reviewed, any;
  - `List_is_empty_when_switched_off`;
  - `Detail_carries_code_check`.
- [ ] **Step 2:** Run `cmx-test "FullyQualifiedName~CodeCheckReview"`. Expected: FAIL.
- [ ] **Step 3:** Implement. Add the two texts to `ar.json`.
- [ ] **Step 4:** Run again, plus `ActivityLogTests` and `ArabicCoverageTests`. Expected: PASS.
- [ ] **Step 5: Commit** `0.31.0: supervisor review of codes`.

### Task 6: The past 12 months: count, then flag

**Files:**
- Modify: `server/FourC.Cmms.Core/Work/CodeCheck.cs`: add `CodeCheckRun`, `CodeCheckRunMode`, `CodeCheckRunStatus`.
- Modify: `server/FourC.Cmms.Core/Data/CmmsDbContext.cs`: add the `DbSet<CodeCheckRun> CodeCheckRuns`, with `Counts` stored as JSON.
- Create: `server/FourC.Cmms.Api/Features/CodeQuality/PastCodeCheck.cs`, `server/FourC.Cmms.Api/Features/CodeQuality/CodeCheckRunWorker.cs`
- Modify: `CodeCheckEndpoints.cs` (the run endpoints), `Program.cs` (register the worker next to `OrganizationExportWorker`),
  `server/FourC.Cmms.Tests/ApiTests.cs` (`b.UseSetting("CodeCheck:AutoRun", "false")`), and `ar.json`.
- Migration: `WT=$WT $H/cmx-ef CodeCheckRuns0310`
- Test: `server/FourC.Cmms.Tests/PastCodeCheckTests.cs`

**Interfaces:**
- Consumes: Tasks 2 and 4 (`CodeHistory.Group/OrganizationRows/Build`, `CodeCheckRules`, the row-change table of Task 4).
- Produces:
  ```csharp
  public enum CodeCheckRunMode { Count = 1, Apply = 2 }
  public enum CodeCheckRunStatus { Queued = 1, Running = 2, Done = 3, Failed = 4 }
  public class CodeCheckRun : TenantEntity { public CodeCheckRunMode Mode { get; set; } public CodeCheckRunStatus Status { get; set; }
      public Guid? RequestedById { get; set; } public string RequestedByName { get; set; } = ""; public DateTimeOffset RequestedAt { get; set; }
      public DateTimeOffset? StartedAt { get; set; } public DateTimeOffset? FinishedAt { get; set; } public int Total { get; set; }
      public Dictionary<CodeCheckReason, int> Counts { get; set; } = []; public string? Error { get; set; } }   // Error: exception type name only
  public static class PastCodeCheck
  {
      public const int Months = 12, Batch = 500;
      public static Task<(int Total, Dictionary<CodeCheckReason, int> Counts)> RunAsync(CmmsDbContext db, CodeCheckRunMode mode, DateTimeOffset now, CancellationToken ct);
  }
  public sealed class CodeCheckRunWorker(IServiceScopeFactory scopes, IConfiguration config, ILogger<CodeCheckRunWorker> log) : BackgroundService
  { public Task<bool> RunNextAsync(CancellationToken ct); }   // CodeCheck:AutoRun (default true), CodeCheck:PollMilliseconds (default 5000)
  ```
- **Endpoints** (`Permissions.SettingsManage`):
  - `GET /api/code-check/runs/latest` → the latest run, or 204.
  - `POST /api/code-check/runs`, body `{ mode: "Count" | "Apply" }` → 201 with the run.
  - The check switched off → 409 **"The code check is off for this organization."**
  - A run `Queued` or `Running` → 409 **"A check is already running."**
- **`RunAsync`:**
  - The worker gives it a context built on `new FixedTenantContext(run.TenantId, run.RequestedById, run.RequestedByName, "CodeCheck")`.
    `RunAsync` reads over `AllSites()`.
  - Selection: checked work completed in `[now - 12 months, now]` with no row, or with a row that is `Flagged` with `Source` `PastCheck`.
  - Per site, it loads that site's `Done` jobs once as `HistoryJob`s. For each selected job it filters the nearby jobs in memory, takes
    `OrganizationRows(siteJobs, job.Id)`, and calls `Build` (exclude job), then `Evaluate`.
  - **Count:** totals only, no writes.
  - **Apply:** applies Task 4's row changes with `Source = PastCheck`, saving every 500.
  - `Total` = the jobs with at least one reason. `Counts` = jobs per reason.
- **The worker:**
  - On start, it marks runs left `Running` as `Failed` (`Error = "Stopped"`).
  - It claims the oldest `Queued` run with a conditional update (`Status == Queued`), which allows one run per organization at a time.
  - It sets `StartedAt`, runs, and sets `Done` with the totals, or `Failed` with the exception type name.
  - A run's creation is recorded by the activity log (`CodeCheckRun` is a `TenantEntity`).

- [ ] **Step 1: Write failing tests** (they run the worker with `RunNextAsync`):
  - `Count_writes_nothing`: the counts per reason match the planted jobs, and no rows are written;
  - `Apply_covers_twelve_months_only`: a 13-month-old job is not flagged;
  - `Count_and_apply_agree`;
  - `Second_apply_adds_nothing_new`;
  - `Rerun_picks_up_catch_all_ticked_since`;
  - `Reviewed_and_completion_rows_are_left_alone`;
  - `Cannot_start_when_off`;
  - `Only_settings_people_can_start` (403);
  - `One_run_at_a_time`;
  - `Runs_left_running_fail_on_start`.
- [ ] **Step 2:** Run `cmx-test "FullyQualifiedName~PastCodeCheck"`. Expected: FAIL.
- [ ] **Step 3:** Implement the entity and run `cmx-ef CodeCheckRuns0310` (check that only the new table is added). Then implement
  `PastCodeCheck`, the worker, the endpoints and the registration.
- [ ] **Step 4:** Run again, plus `AuditScopeTests`. Expected: PASS.
- [ ] **Step 5: Commit** `0.31.0: past 12 months check`.

### Task 7: Report figures

**Files:**
- Modify: `server/FourC.Cmms.Api/Features/ReportEndpoints.cs`:
  - `Kpi` gains `string? ListQuery = null`;
  - `FailureTreeAsync` and `FailureParetoAsync`.
- Modify: `server/FourC.Cmms.Api/Localization/ar.json`
- Test: `server/FourC.Cmms.Tests/CodeCheckReportTests.cs`

**Interfaces:**
- Consumes: Task 4's rows.
- Produces:
  - When `a.Settings?.CodeCheckEnabled != false`, both reports add two KPIs over the report's own work orders:
    - **"Flagged, still to check"** (`ListQuery` = the tree's base query + `&codeCheck=flagged`);
    - **"Checked by a supervisor"** (`+ &codeCheck=reviewed`).
  - The Pareto rows gain a `flagged` column (**"Flagged"**, number) per bar. Its KPIs link with the tree's base query form for the same
    period and site.
  - Flagged work stays counted under its recorded code (§6).

- [ ] **Step 1: Write failing tests:**
  - `Tree_shows_flagged_and_checked_with_links`;
  - `Pareto_has_flagged_per_bar`;
  - `No_figures_when_switched_off`.
- [ ] **Step 2:** Run `cmx-test "FullyQualifiedName~CodeCheckReport"`. Expected: FAIL.
- [ ] **Step 3:** Implement. Add the three labels to `ar.json`.
- [ ] **Step 4:** Run again, plus `FailureTreeTests`, `ReportArabicTests` and `BilingualReportTests`. Expected: PASS.
- [ ] **Step 5: Commit** `0.31.0: report figures for code checks`.

### Task 8: AI report reads history and gives a confidence

**Files:**
- Modify: `server/FourC.Cmms.Api/Features/Ai/AiReport.cs`
- Test: `server/FourC.Cmms.Tests/AiReportTests.cs` (existing fake client)

**Interfaces:**
- Consumes: Task 2 (`CodeHistory` in the viewer's view, `LastJobsAsync`) and Task 1 (`CodeSuggest.Rank(…, max: 5)`).
- Produces:
  - `AiReportResult` gains `string? SymptomConfidence, string? CauseConfidence, string? RemedyConfidence`, each `"low" | "medium" | "high"`,
    or null when the code is null or the value is unknown.
- **Prompt:**
  - It gains a section headed **"Past work on this asset"**: the tier used, the top five codes per kind with counts, and the last three
    jobs' numbers and codes.
  - Instructions gain: "Prefer codes that match both the notes and the past work; when they disagree, follow the notes and give a lower
    confidence."
  - Schema: add `symptomConfidence`, `causeConfidence` and `remedyConfidence`, each `OrNull(enum low|medium|high)`.

- [ ] **Step 1: Write failing tests:**
  - `Prompt_carries_past_work`: the fake client records the prompt, which contains "Past work on this asset" and the last job's number;
  - `Confidence_is_returned_per_code`;
  - `Unknown_confidence_becomes_null`.
- [ ] **Step 2:** Run `cmx-test "FullyQualifiedName~AiReportTests"`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run again. Expected: PASS.
- [ ] **Step 5: Commit** `0.31.0: AI report uses history`.

### Task 9: The suggestion rule in TypeScript

**Files:**
- Create: `web/src/components/codeSuggest.ts`, `web/src/components/codeSuggest.test.ts`

**Interfaces:**
- Produces:
  ```ts
  export type CodeKind = 'Symptom' | 'Cause' | 'Remedy';
  export type CodeTier = 'Asset' | 'Model' | 'Category' | 'Organization';
  export type Confidence = 'Low' | 'Medium' | 'High';
  export type HistoryRow = { symptomId: string | null; causeId: string | null; remedyId: string | null; count: number; lastUsed: string };
  export type CodeHistoryTiers = { asset: HistoryRow[]; model: HistoryRow[]; category: HistoryRow[]; organization: HistoryRow[] };
  export type CodeSuggestion = { codeId: string; confidence: Confidence; tier: CodeTier; count: number; of: number };
  export function rankCodes(h: CodeHistoryTiers, kind: CodeKind, symptomId: string | null, causeId: string | null, inactive: ReadonlySet<string>, max?: number): CodeSuggestion[];
  export function reasonKey(s: CodeSuggestion): { key: string; values: { count: number; of: number } }; // 'codes.reason.asset' | '.model' | '.category' | '.organization'
  ```
  The same rule and constants as Task 1. The final tie-break is `codeId` string ordinal.
- **Locale texts (en):**
  - `codes.reason.asset` **"{{count}} of the last {{of}} jobs on this asset"**;
  - `codes.reason.model` **"{{count}} of {{of}} jobs on this model"**;
  - `codes.reason.category` **"{{count}} of {{of}} jobs on this kind of asset"**;
  - `codes.reason.organization` **"{{count}} of {{of}} jobs in the organization"**.
  - Arabic in `ar.json`.

- [ ] **Step 1: Write the failing test `codeSuggest.test.ts`.** It reads `../server/FourC.Cmms.Tests/Data/code-suggest-cases.json`
  with `fs` (path from `process.cwd()`, which is `web/`) and asserts `rankCodes` equals `expect` for every case. Add
  `reasonKey picks the tier's key`.
- [ ] **Step 2:** Run `WT=$WT $H/cmx-web codeSuggest`. Expected: FAIL.
- [ ] **Step 3:** Implement. Add the locale keys.
- [ ] **Step 4:** Run `cmx-web codeSuggest`, then `cmx-web locales`. Expected: PASS.
- [ ] **Step 5: Commit** `0.31.0: suggestion rule for the web`.

### Task 10: Office web: chips, last-time strip, codes to check, list, reports

**Files:**
- Create:
  - `web/src/components/CodeSuggestions.tsx` (chips);
  - `web/src/components/LastJobsStrip.tsx`;
  - `web/src/pages/work/CodeCheckPanel.tsx`;
  - `web/src/pages/work/CorrectCodesModal.tsx`.
- Modify:
  - `web/src/pages/work/WorkOrderDetailPage.tsx` (the completion form around line 511, the panel, a "Correct codes" action);
  - `web/src/components/aiReport.ts` (confidence);
  - `web/src/pages/work/WorkOrdersPage.tsx` (filter, column, bulk "Codes are right");
  - `web/src/components/list/apiQueries.ts` (`codeCheck`);
  - `web/src/pages/reports/ReportsPage.tsx` (a KPI card with `listQuery` is a link, the same way rows link);
  - `web/src/api/types.ts`;
  - the locales.
- Test: `web/src/components/CodeSuggestions.test.tsx`, `web/src/pages/work/CodeCheckPanel.test.tsx`, plus additions to existing list
  and report tests.

**Interfaces:**
- Consumes: Task 9's `rankCodes`/`reasonKey`; the endpoints of Tasks 2 and 5; Task 7's `listQuery`; Task 8's confidences.
- Produces:
  - `CodeSuggestions({ suggestions, names, onPick }: { suggestions: CodeSuggestion[]; names: Record<string, string>; onPick: (id: string) => void })`:
    - High → a filled badge button, Medium → an outline badge button, Low → plain dimmed text button;
    - the reason is a tooltip and `aria-label`;
    - nothing is preset.
  - `LastJobsStrip({ jobs, folded }: { jobs: LastJob[]; folded?: boolean })`: each line is `number · date · symptom → cause → remedy`,
    linking to `/work-orders/{id}`.
  - The completion form fetches `code-history` once on opening. Causes are ranked with the form's current symptom, and remedies with its
    current cause. Inactive ids come from the code lists already loaded by `CodeSelect`.
  - `CodeCheckPanel` shows on Completed or Closed with `codeCheck.status === 'Flagged'`:
    - one line per reason: `codeCheck.reason.Missing` **"A breakdown without a cause, or a symptom without a remedy"**,
      `UnusualPair` **"This combination has never been recorded on this kind of asset"**, `PassedOver` **"A strong suggestion was passed
      over"**, `CatchAll` **"A catch-all code was used"**, `NoNotes` **"Codes without notes"**;
    - the recorded codes, the suggestions and the strip;
    - **"Codes are right"** and **"Correct the codes"**, only with `workorders.close`.
  - A **"Correct codes"** menu action appears on any Completed or Closed work order for `workorders.close`.
  - List:
    - filter **"Code check"**: Flagged / Reviewed / Any;
    - column **"Code check"**: status and reason tags;
    - bulk **"Codes are right"** when the filter is `flagged`.
  - Report KPI cards with `listQuery` link to the work order list.

- [ ] **Step 1: Write failing tests:**
  - `CodeSuggestions renders three levels differently and presets nothing`;
  - `CodeSuggestions in Arabic reads right to left`;
  - `CodeCheckPanel lists reasons and hides buttons without close permission`;
  - `apiQueries passes codeCheck`;
  - `a report KPI with listQuery links to the list`.
- [ ] **Step 2:** Run `cmx-web "CodeSuggestions|CodeCheckPanel|apiQueries|Reports"`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run again, then `cmx-web alignment` and `cmx-web locales`. Expected: PASS.
- [ ] **Step 5: Commit** `0.31.0: office screens for code checks`.
- [ ] **Step 6:** Run `BRANCH=feature/code-quality-0.31.0 $H/cmx-web-build`. Expected: a clean build. Commit any build fixes on top.

### Task 11: Settings: required codes, catch-all ticks, code check and the past check

**Files:**
- Create: `web/src/pages/settings/CodeCheckSettings.tsx`, `web/src/pages/settings/CodeCheckSettings.test.tsx`
- Modify:
  - `web/src/pages/settings/SettingsPage.tsx` (line 209's switch becomes the required-codes group, and add `CodeCheckSettings`);
  - the editor used for `/failure-codes`, `/symptoms` and `/remedies` (in `ListsSettings.tsx` or wherever `MapLookup` lists are edited),
    which gains a **"Catch-all"** tick and column;
  - `web/src/api/types.ts`;
  - the locales.

**Interfaces:**
- Consumes: Task 3's `requiredCodes`, Task 4's `codeCheckEnabled` and `isCatchAll`, Task 6's run endpoints.
- Produces:
  - **Required codes group:** **"Required codes"** with ticks **Symptom / Cause / Remedy**, **"For these kinds of work"** (multi-select of
    work types with the organization's labels) and **"Also when the asset was down"**. It saves `settings.requiredCodes`.
  - **`CodeCheckSettings`:**
    - the switch **"Flag doubtful codes for supervisors"** (`codeCheckEnabled`);
    - a **"Check the last 12 months"** button → `POST` with `Count`;
    - after a done count, the text **"{{total}} jobs would be flagged"** with per-reason lines, and **"Flag these jobs"** →
      `POST` with `Apply`;
    - the latest run's status, who asked and when;
    - a refresh every 3 s while `Queued` or `Running`;
    - everything disabled when the switch is off.

- [ ] **Step 1: Write failing tests:**
  - `required codes save as one object`;
  - `count first, then flag`: no "Flag these jobs" before a done count;
  - `buttons off when the check is off`.
- [ ] **Step 2:** Run `cmx-web "CodeCheckSettings|SettingsPage"`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run again, plus `cmx-web locales`. Expected: PASS.
- [ ] **Step 5: Commit** `0.31.0: settings for codes`.

### Task 12: Phone: history in the bundle, chips, symptom fixes, required codes

**Files:**
- Modify: `server/FourC.Cmms.Api/Features/TechEndpoints.cs`. The bundle gains `CodeHistory` and per-job `historyKey`, and
  `CompletionRules` gains `RequiredCodes = RequiredCodes.Effective(settings)`. Keep `FailureCodeOnBreakdown` for older cached phones.
- Modify: `server/FourC.Cmms.Api/Features/CodeQuality/CodeHistory.cs`: add `BundleAsync`.
- Modify:
  - `web/src/tech/types.ts`;
  - `web/src/tech/JobPage.tsx` (the complete modal around lines 254–350);
  - `web/src/tech/complete.ts` (if the payload is built there).
- Test: `server/FourC.Cmms.Tests/TechCodeTests.cs` (add), `web/src/tech/jobCodes.test.ts` (create)

**Interfaces:**
- Consumes: Task 2 (`Build`, `Group`, `OrganizationRowsAsync`, `LastJobsAsync`), Task 3, Task 9, and Task 10's `CodeSuggestions`
  and `LastJobsStrip`.
- Produces:
  ```csharp
  public sealed record CodeHistoryBundle(Dictionary<Guid, List<HistoryRow>> Assets, Dictionary<string, List<HistoryRow>> Models,
      Dictionary<Guid, List<HistoryRow>> Categories, List<HistoryRow> Organization, Dictionary<Guid, List<LastJob>> LastJobs);
  public static Task<CodeHistoryBundle> BundleAsync(IQueryable<WorkOrder> done, IReadOnlyList<HistoryKey> keys, CancellationToken ct);
  // per job: historyKey = { assetId, modelKey, categoryId }
  ```
- **`BundleAsync`:**
  - It uses the viewer's view.
  - One grouped query per tier (`GroupBy(key).SelectMany(g => g.OrderByDescending(CompletedAt).Take(200))`). If EF can't translate
    that, loop per key, with at most 50 keys per tier, and record a ruling.
  - Organization rows once.
- **Phone screen:**
  - The chips are the same as the web's, with the reasons folded into the tooltip.
  - The cause options and the cause chips use the **picked** `symptom`, not `job.symptomId`.
  - Clearing a symptom the job had sends `clearSymptom: true`.
  - The required-codes check uses `completionRules.requiredCodes`, else the old `failureCodeOnBreakdown`.
  - Codes filled by "Fill with AI" show their confidence (Task 8) with the same three looks as the chips.
  - The strip is folded: **"Last time: {{n}} jobs"**.

- [ ] **Step 1: Write failing tests.**
  - Server:
    - `Bundle_carries_code_history_once_per_key`: two jobs on one asset → one `Assets` entry;
    - `Bundle_history_matches_the_endpoint`: same rows as `code-history` for the same viewer;
    - `Completion_rules_carry_required_codes`.
  - Web (`jobCodes.test.ts`):
    - `cause options follow the picked symptom`;
    - `chips equal rankCodes on the bundle`;
    - `clearing the symptom sends clearSymptom`;
    - `required codes block completion with the server's messages`.
- [ ] **Step 2:** Run `cmx-test "FullyQualifiedName~TechCodeTests"` and `cmx-web jobCodes`. Expected: FAIL.
- [ ] **Step 3:** Implement.
- [ ] **Step 4:** Run both again, plus `cmx-test "FullyQualifiedName~TechTests"` and `cmx-web tech`. Expected: PASS.
- [ ] **Step 5: Commit** `0.31.0: phone suggestions and symptom fixes`.

### Task 13: The seeded check ("Done means")

**Files:**
- Create: `server/FourC.Cmms.Tests/CleanCodesSeededTests.cs`

**Interfaces:**
- Consumes: everything above (it runs the real endpoints and the worker).

**The seed** (written straight to the database, as `CodePairTests` does). It is fixed by a seeded `Random(310)`:
- one organization, one site;
- 3 categories, each with 2 models (maker and model set), 5 assets per model, so 30 assets;
- 8 symptoms, 10 causes and 8 remedies, one cause and one symptom ticked catch-all ("Other");
- about 400 completed Corrective or Breakdown jobs over the last 11 months. Each model has a dominant symptom→cause→remedy (70 %), a
  second one (20 %) and noise (10 %), always with notes;
- 20 planted errors, 5 of each:
  - an `UnusualPair` cause never used on that model;
  - a catch-all code;
  - empty notes;
  - the second-best cause chosen where the asset's tier is High (`PassedOver`).

- [ ] **Step 1: Write the test `Done_means_on_the_seed`.** It asserts:
  1. For each non-planted job on an asset with other history, `CodeSuggest.Rank` over `CodeHistory.Build(…, exclude: job)` has the
     recorded cause in the top 3 for **≥ 70 %** of them.
  2. After a `Count` run then an `Apply` run (`RunNextAsync`), every planted job is flagged with its planted reason, **≤ 10 %** of the
     clean jobs are flagged, and the count's total equals the apply's.
  3. A second `Apply` adds no rows.
  4. For five jobs, the admin's `/api/tech/bundle` history rows equal `/code-history`'s.
- [ ] **Step 2:** Run `cmx-test "FullyQualifiedName~CleanCodesSeeded"`. Expected: PASS. If 1 or 2 fails, tune the thresholds within
  the spec's ranges in both rule files and the shared cases, record a ruling, and run Tasks 1, 4 and 9's tests again.
- [ ] **Step 3: Commit** `0.31.0: seeded done check`.

### Task 14: Docs, changelog and roadmap (controller)

**Files:**
- Modify:
  - `docs/FAILURE_ANALYSIS.md`: suggestions, required codes, the code check, a **"Codes to check" section for supervisors** (how to
    save and pin the list), the past check (count, then flag) and the report figures;
  - `docs/TECHNICIAN_APP.md`: chips, the strip, the symptom fixes;
  - `docs/AI_ASSISTANT.md`: history and confidence;
  - `docs/ROADMAP.md` (if it lists releases);
  - `CHANGELOG.md`.

- [ ] **Step 1:** Write the docs. Keep the owner's e-mail out of them.
- [ ] **Step 2:** Update the roadmap artifact (https://claude.ai/artifact/P6YWMzRa8oCcQfQdVdSwe7) per spec §7:
  - 0.31.0 is renamed "Clean failure codes", with the goals as its ships list;
  - add the "Work intelligence" card (request suggestions, generated descriptions, solutions library, duplicate guard) after Ask CMX,
    suggested 0.35.1.

  Tell the owner the number is theirs to settle.
- [ ] **Step 3: Commit** `0.31.0: docs`.

### Task 15: Full gate and final review (controller)

- [ ] **Step 1:** `WT=$WT BRANCH=feature/code-quality-0.31.0 bash $H/gate.sh` (server in halves). Read `$H/gate.log`. Expected: every
  exit 0, and counts above R1's by the new tests.
- [ ] **Step 2:** Run `cmx-ci`, CI's exact Release build. Expected: Build succeeded, Passed!
- [ ] **Step 3:** One fresh whole-branch review (`git diff 3029904..HEAD`) against the spec's goals, anti-goals and the Review Focus.
  Fix what it finds, with tests, and re-gate.

### Task 16: Count-only on real data and a visual check (controller)

- [ ] **Step 1:** On the local Docker stack, import the restored EGA and MEG 4CSQL databases into two throwaway organizations, using
  the 0.29.7 client import (as `client-import-0297` describes). Never print database passwords.
- [ ] **Step 2:** In each organization: Settings › Work › "Check the last 12 months" (count only). Record the totals and the
  per-reason counts as a ruling, and send them to the owner before release. If one reason dominates (for example `Missing` on imported
  breakdowns), say so plainly. The owner decides whether to tune.
- [ ] **Step 3:** Visual check in the browser pane, in English and Arabic:
  - completion chips and strip;
  - the codes-to-check panel and correction;
  - the list filter and pinning;
  - the report figures;
  - the settings page.

  On the phone view (`/tech/`, mobile size): chips, the picked-symptom ordering, and clearing a symptom.

### Task 17: Release and deploy (only on the owner's explicit word)

- [ ] **Step 1:** Ask the owner. Without a clear yes, stop here and report the branch head, the gate result and Task 16's counts.
- [ ] **Step 2:** Rebase onto local main if it moved, and re-gate if it did. Merge `feature/code-quality-0.31.0` into local main with
  `--no-ff`, and check the merged tree equals the gated head. With GitHub Desktop closed, run
  `RELEASE_DRIVE_DIR="<Drive 01 CMMS/1000 CMX/00 Development>" scripts/release.sh 0.31.0`.
- [ ] **Step 3:** Fast-forward `~/Documents/GitHub/CMMSX` from `~/Projects/CMMSX` main and push with GitHub Desktop. Watch CI and
  "Deploy to AWS" until both finish. On a failure, diagnose, fix on main with a test, and push again.
- [ ] **Step 4:** Confirm `https://cmx.cworks.com.eg/api/health` reports 0.31.0, and fetch tag `v0.31.0` into both copies.
- [ ] **Step 5:** Report what is live and what the owner checks:
  - tick the catch-all codes;
  - set the required codes;
  - run the past check on one client (count first);
  - complete one job on a phone and see the chips.
