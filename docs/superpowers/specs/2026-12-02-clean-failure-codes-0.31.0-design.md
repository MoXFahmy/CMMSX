# CMX 0.31.0: Clean failure codes (design)

Status: APPROVED by the owner 2 Dec 2026 ("Approved, write plan"). Written 2 Dec 2026 on branch `feature/code-quality-0.31.0` (cut from main `3029904`, tag `v0.30.2`). This is the first release of the Maximo parity roadmap after it was re-sorted (artifact version 10). There it is called "Work intelligence" and it was 0.32.0 before the re-sort. Decisions marked **(owner)** are the owner's. Everything else is the designer's call and open to correction.

## Why

**(owner)** The goal is "cleaner failure codes so reliability reports can be trusted."

Three reports read the symptom, cause and remedy recorded on completed work: Failure analysis (breakdowns by failure code), the Failure tree (symptom → cause → remedy), and the later releases built on them (FMEA in 0.39.0, Health in 0.37.0, Condition Insight in 0.49.0). Today the codes behind those reports go wrong in three ways:

- **Missing.** An organization can switch on only one rule, `RequireFailureCodeForBreakdowns`, which makes a *cause* required on *breakdown* work. A symptom and a remedy are never required.
- **Ordered by the wrong symptom on the phone.** The phone's completion screen offers a symptom, but orders its cause list by the job's original symptom (`job.symptomId`, `web/src/tech/JobPage.tsx` ~line 348), not by the one the technician just picked. It also can't clear a symptom: it is sent only when set and changed.
- **Wrong.** A person picks whatever gets them past the screen. Nothing compares the code with the notes or with what the asset usually has.
- **Inconsistent.** Two technicians code the same fault differently. Smart ordering (0.14.0) sorts the lists by codes often recorded together across the whole organization, but nothing says "last time on this pump it was coded X".

Success: a manager can open Failure analysis or the Failure tree and see both the codes and how far to trust them. Most new completions get the right code from a suggestion. Doubtful ones reach a supervisor, who fixes them without reopening the work. The past year's codes have been through the same check.

## What already exists (and is reused)

| Piece | Where | What it does today |
|---|---|---|
| Codes | `Core/Work/Work.cs`: `Symptom`, `FailureCode` (the cause), `Remedy` | Organization lists with Arabic names. A work order and a request each hold one of each (a request holds a symptom only). |
| Smart ordering (0.14.0) | `Api/Features/Codes.cs` `PairsAsync`, `GET /api/code-pairs`; phone bundle `CodePairs` | Symptom→cause and cause→remedy pair counts over two years of completed work, used to order the drop-downs. |
| AI report (0.15.0) | `Api/Features/Ai/AiReport.cs`, `POST /api/ai/report` | One press, counted against the AI allowance, turns the technician's notes into work done, cause details, three codes, hours and parts. It reads the notes only: no history and no confidence. |
| Diagnose (0.15.0) | `Api/Features/Ai/AiDiagnose.cs` | Reads past work on the asset and on similar assets (same maker and model first). Not touched by this release. |
| Completion checks | `WorkOrderEndpoints.cs` ~line 665 | The organization's completion rules (notes, labour, steps, readings, cause on breakdowns). |
| Activity log (0.25.0) | `CmmsDbContext` audit entries | Every change to a work order is recorded automatically. |
| Home tiles (0.22.0) | `web/src/pages/home/counters.ts` | Any saved list view can be pinned to the home page as a count. |
| Platform jobs (0.29.0) | `Api/Features/PlatformJobs.cs` | A daily and hourly job over every organization. Each job must be safe to repeat. |

## Goals

1. When a person completes work, on the web or the phone, each of symptom, cause and remedy shows up to three suggestions. Each suggestion carries a confidence (high, medium or low) and a reason ("4 of the last 6 jobs on this pump"). The suggestions are worked out without Claude, so they cost nothing and work offline on the phone.
2. Completion shows the asset's last three completed jobs and their codes ("Last time on P-101").
3. The AI report also reads that history and returns a confidence for each code. It is still one press, counted as today.
4. An organization chooses which codes are required, and for which kinds of work. Today's single rule becomes one case of the new setting.
5. **(owner)** The technician gets suggestions, and the supervisor gets a short "codes to check" list. Fixed rules flag only the doubtful completions. Nothing blocks completing or closing beyond the organization's own required-code setting.
6. A supervisor can confirm or correct codes on completed and closed work without reopening it. Each correction is recorded in the activity log.
7. **(owner)** The same rules can run over the past 12 months of completed work, so the history the reports already show gets checked too. **(owner)** An administrator starts it after seeing a count of what would be flagged.
8. Failure analysis and the Failure tree show how much of the period's work is coded and how much is still to check.

## Non-goals

- **(owner, scope trimmed on 2 Dec; proposed by the designer and not objected to)** These card items move to a later release (see "Roadmap" below):
  - type, trade and priority suggestions on requests;
  - descriptions generated from the template;
  - the solutions library;
  - the duplicate guard on new requests.
  MTBF counts stops, not work orders, so duplicates don't skew it.
- Claude checking every completion. It would judge well, but it would use one press per completed job, and a busy site would use up the month's allowance in days.
- A tool to merge duplicate codes in a list. It would clean history in bulk; it stays a later idea unless imported lists prove messy.
- Changing what the Asset reliability (MTBF/MTTR) report counts.
- Re-coding history automatically. People decide every change.

## Anti-goals (a failure even if it technically works)

- **A flood of flags.** If most completions are flagged, supervisors stop opening the list. The rules must be tuned so clean work isn't flagged (see "Done means").
- **Suggestions that train people to tap the top one.** A low-confidence suggestion must look tentative. Nothing is ever filled in for the person; every suggestion needs a tap.
- **The AI allowance spent on anything automatic.** Only a person's press of the AI report uses it.
- **Leaking history across sites.** "Last time" and the suggestion counts use only work the person may see. Site and branch filters apply as on any list.
- **A supervisor's correction reopening the work, changing its dates or touching its costs.**

## Constraints

- Stack: ASP.NET Core 10, EF Core, SQL Server (RDS Express in production), React 19 + Mantine 8. The phone app is the `/tech/` view inside the Capacitor shell, so phones get the change with the deploy.
- Arabic and English: code names have Arabic forms (`IBilingualName`). Every new message has both, through `Translator.T` on the server and `web/src/locales/{en,ar}.json`.
- The phone works offline. Anything it needs at completion comes in its job bundle (`GET /api/tech/...`, `TechEndpoints.cs` ~line 160–200). A phone's codes are accepted even if made inactive since (`anyState`).
- Owner rules for the build:
  - no merge, push, release or deploy without the owner's word;
  - helpers run from `~/Projects/cmx-helpers` with `WT=<worktree>`;
  - one SQL-backed test command at a time;
  - server suites in halves (A–L, M–Z) with MaxParallelThreads 2–3;
  - npm only in Docker;
  - CI's exact Release build before release;
  - run the db-free test classes before any push.

## Approaches

- **A. Live from history (owner's pick).** The server works out suggestions when the completion form asks for them, from completed work on the asset, then its maker and model, then its category, then the organization's pairs. Flags are worked out once, at completion, and stored. The 12-month check is a one-time job using the same rules. The phone gets each job's history counts with its bundle.
  - **Why:** suggestions always reflect the latest work, and there's no new nightly table to keep in step. Smart ordering already runs this kind of query over two years.
- **B. Nightly table.** A nightly job counts code combinations per asset and category into a table, and everything reads from it.
  - **Rejected:** fastest reads, but suggestions are up to a day old, and there's another table and job to keep in step with code edits.
- **C. Claude checks each completion.** Best judgment, but it spends the allowance on every completion. It breaks an anti-goal.

**(owner)** Approach A.

## The design

### 1. History and suggestions

**The history behind a work order.** A new service, `CodeHistory`, in `Api/Features/Codes.cs` or a new `CodeQuality.cs`. Given a work order (its asset, the asset's maker, model and category, and its site), it collects the codes of completed and closed work in four tiers, most specific first:

1. The same asset.
2. Assets of the same category with the same manufacturer and model.
3. Assets of the same category.
4. The whole organization: today's smart-ordering pairs.

Every tier uses only work the caller may see, because the global query filters apply. The window is three years, which matches nothing else but gives a pump a few years of jobs; this is the designer's call. Each tier is capped at the newest 200 jobs. The work order itself is always left out.

**The suggestion rule** (`CodeSuggest.Rank`), the same for symptom, cause and remedy:

- **Conditioning.** Cause is counted only among past jobs with the chosen symptom, when one is chosen. Remedy is counted only among past jobs with the chosen cause, when one is chosen. Symptom is counted over all jobs in the tier.
- **Choosing the tier.** Use the first tier, in order, with at least 3 past jobs that have the code in question (under the condition). If none has 3, use tier 4, the organization's pairs.
- **Ranking.** Rank codes by count in that tier and take the top three. Ties go to the newest use.
- **Confidence of a code** (share = count / coded jobs in the tier):
  - **High:** share ≥ 60 % and count ≥ 3, in tier 1 or 2 only.
  - **Medium:** share ≥ 30 %, or high-by-share in tier 3 or 4.
  - **Low:** otherwise.
- **Reason, in the viewer's language.** For example "4 of the last 6 jobs on this asset", "7 of 12 jobs on this model", "often recorded after Vibration".
- **Inactive codes.** Leave them out of the suggestions; they still count toward the totals.

These starting thresholds are fixed by tests. The builder may tune them against the seeded data below, and must record the final values in the decisions log.

**The tier is chosen per kind and per upstream choice** (builder check, designer's call). The tier for causes depends on the symptom picked, so it is chosen on the page by the shared rule, not by the server.

**The endpoint.** `GET /api/work-orders/{id}/code-history`, under the work-orders view permission. It returns:

- for each of tiers 1–3, the grouped combinations of that tier's jobs: rows of `(symptomId, causeId, remedyId, count, lastUsed)`, where any of the three may be null;
- for tier 4, the same rows over the organization's completed work in the window that the person may see, keeping the 300 most used combinations;
- `lastJobs`: the newest three completed jobs on the same asset that the person may see, each with number, title, completed date and the three codes.

From these rows the rule can count a symptom alone, a cause under a symptom, or a remedy under a cause at any tier, and break ties by `lastUsed`. It does **not** return ranked suggestions or a chosen tier. The page ranks with the shared TypeScript rule, so changing the symptom re-ranks causes at once without another request.

Tier 4 replaces the use of today's smart-ordering pairs as a source. Those pairs carry no counts for a symptom alone and no dates. The drop-down ordering that uses them stays as it is.

**One rule, two languages.** The ranking runs in C# for flags and in TypeScript for display.
- Both read a shared file of test cases, `server/FourC.Cmms.Tests/Data/code-suggest-cases.json`, which the xUnit tests and the web unit tests both run.
- A change to one implementation that isn't made to the other fails a test.
- The TypeScript rule lives in `web/src/components/codeSuggest.ts`, used by both the work order page and `web/src/tech`.

**The phone.** The job bundle gains one `codeHistory` block that is shared, not repeated per job. A bundle can hold up to `TechEndpoints.MaxJobs` (300) jobs, and many share an asset, model or category. The block holds:
- tier 1 rows keyed by asset;
- tier 2 rows keyed by category + maker + model;
- tier 3 rows keyed by category;
- tier 4 rows once;
- `lastJobs` keyed by asset.

Each job points at its keys. Jobs without an asset use tier 4 only.

**History for flags is the work order's site, not the person** (builder check, designer's call). A person's view can be narrower than the site (a branch, a single site of several), and the 12-month check has no person at all. So the rules count history over all completed work at the work order's own site, ignoring the completing person's limits. That way a job is flagged the same whoever completed it, and live flags match swept ones.

The flag row stores only the suggested code and its confidence, never counts. When a supervisor opens a flagged job, the panel recomputes the suggestions and the "Last time" strip through the supervisor's own view, so no count from work they may not see is shown.

### 2. Completion screens

On the web (`WorkOrderDetailPage.tsx`, the completion form around line 511):
- Each `CodeSelect` shows the top three suggestions as chips under the field: the code, a confidence badge and the reason as a tooltip.
- High suggestions are a filled chip, medium outlined, and low plain grey text.
- A tap sets the field. Nothing is preset.
- "Last time on {asset}" is a three-line strip above the codes. Each line links to its work order.

On the phone (`web/src/tech/JobPage.tsx` around line 340):
- The same chips, in the same order.
- The symptom field it already has is fixed in two ways:
  - the cause list and the cause chips follow the symptom **picked** on the screen, not the job's original one;
  - clearing the symptom is sent as a clear. Today it is sent only when set and changed.
- The strip is folded by default ("Last time: 3 jobs ▾").

The **AI report** (`AiReport.cs`) changes in two ways:
- **Prompt:** it adds the work order's history summary (tier, the top five codes with counts per kind, and the last three jobs' codes) under a "Past work on this asset" heading. The instructions say to prefer codes that match both the notes and the history, and to explain any disagreement.
- **Schema:** it adds `symptomConfidence`, `causeConfidence` and `remedyConfidence` (`low`, `medium`, `high` or null).

The page shows these the same way as the chips. Applying the AI report still fills the fields as today, because that is the person's press.

### 3. Required codes

The setting `RequireFailureCodeForBreakdowns` (bool) becomes `RequiredCodes`, an object:

```
{ symptom: bool, cause: bool, remedy: bool, workTypes: ["Breakdown", ...], whenAssetWasDown: bool }
```

- **Migration:** an organization with the old flag on gets `{ cause: true, workTypes: ["Breakdown"] }`. Everyone else gets nothing required, so today's behaviour is unchanged.
- **Check:** the completion check (`WorkOrderEndpoints.cs` ~678) applies it, one message per missing code.
- **Phone:** it gets the setting in `CompletionRules` and checks it before sending.
- **Old phones:** a phone still sending the old shape is handled by the server's check alone.
- **Settings page:** the work section (`web/src/pages/settings/SettingsPage.tsx`) shows three ticks, the work types, and "also when the asset was down".

The designer's default for new organizations is nothing required, because CMX doesn't push rules on a fresh client.

### 4. Flags: the code check

**The new entity**, `WorkOrderCodeCheck : TenantEntity` in `Core/Work/CodeCheck.cs`:
- `WorkOrderId`, unique.
- `Status`: `Flagged`, `Confirmed` (codes kept), `Changed` (codes corrected), or `Cleared` (the work order was reopened and recompleted without a flag).
- `Reasons`: a list of a small enum (below), stored as text.
- The codes as they were when flagged.
- The top suggestion per kind at flag time.
- `Source`: `Completion`, `PastCheck` or `Manual` (a supervisor corrected codes on work that was never flagged).
- `FlaggedAt`, `ReviewedAt`, `ReviewedById`, `ReviewedByName`.

A row exists only once a rule has fired on the work order or a supervisor has corrected its codes. That keeps the table small, and "unchecked" just means "never flagged and never corrected".

**When the rules run:**
- At every move to Completed (web, phone, bulk), after the codes are saved, inside the same save.
- Recompleting reopened work runs them again:
  - a still-flagged row is replaced;
  - a reviewed row (`Confirmed` or `Changed`) is kept if the codes are unchanged, otherwise flagged again.
- Changing codes on completed work by any other path also re-runs them, except the supervisor's review below, which settles the row.

**Which work is checked:** work orders of type Breakdown or Corrective, plus any work order with `AssetWasDown`. Preventive and inspection work isn't checked unless the asset was down. The designer's call, because that is the work the failure reports read.

**The rules** (enum value, then what fires it):

| Reason | Fires when |
|---|---|
| `Missing` | Breakdown work, or work other than preventive where the asset was down, completed with no cause, or with a symptom but no remedy. These are the rows Failure analysis can't place. |
| `UnusualPair` | The cause has never been recorded with this symptom (or the remedy with this cause) in tiers 1–3, and that tier has at least 10 coded jobs. Thin history never fires it. |
| `PassedOver` | A high-confidence suggestion existed for a kind, and the code chosen was none of the suggestions shown for it. |
| `CatchAll` | A chosen code is marked as a catch-all in its list. Each code list gains an `IsCatchAll` tick, which administrators set on codes such as "Other" or "Unknown". It is a tick, not name matching, because names are bilingual and differ per client. |

Tuned on 3 Dec 2026 after the real-data count (owner, option D): no Missing on preventive work, and no 'codes without notes' reason. On 4CSQL data they flagged about half of all checked work.

**The past 12 months: an administrator starts it, after seeing the count (owner).** Nothing runs on its own. Running it on deploy day would miss catch-all ticks not yet set and history imported later, and could drop hundreds of jobs on a supervisor's list unseen.

- **Where.** Settings › Work, in a "Code check" section, for people who may change settings. The button is "Check the last 12 months".
- **Count first.** The button queues a *count-only* run. It writes no check rows and reports how many jobs would be flagged, in total and per reason. For example: "312 jobs would be flagged: 240 with no cause on a breakdown, 40 with a catch-all code, 32 with an unusual pair."
- **Then apply.** The administrator then presses "Flag these jobs". That queues an *apply* run, which evaluates afresh, so the final number can differ slightly from the count, and writes rows with `Source = PastCheck`.
- **Which jobs.** Checked work (below) completed in the 12 months before the run that has no check row, or whose row is still `Flagged` from an earlier past check. Its reasons are refreshed, so catch-all codes ticked since are picked up. Rows a supervisor reviewed (`Confirmed`, `Changed`), and flags from completion, are never touched.
- **Running again.** It can run again at any time, for example after an import or after ticking catch-all codes, and only adds or refreshes as above.
- **History.** Each job's history leaves the job itself out and uses work as it stands now. It is not rebuilt as it was on the completion day: simpler, and close enough for a look back. The designer's call.
- **The worker.** A new `CodeCheckRun` row per request: tenant, mode (`Count` or `Apply`), status (`Queued`, `Running`, `Done`, `Failed`), requested by and at, finished at, counts per reason, and total. A background worker on the same pattern as `OrganizationExportWorker` claims the oldest queued run, with one run per organization at a time.
- **How it works through the jobs.** The worker loads the organization's history once per site into memory, then evaluates in batches of 500 with a save per batch, for apply runs.
- **What the page shows.** The settings section shows the latest run and its counts, refreshed while it runs. Runs are recorded in the activity log.

**The switch.** The organization setting `CodeCheckEnabled` defaults to on for every organization, existing and new. Off means:
- no new flags at completion;
- the list filter and the report figures show nothing;
- the past check can't be started.

Suggestions and required codes don't depend on the switch.

### 5. "Codes to check": the supervisor's side

**The list.** The work order list gains a filter `codeCheck` with the values flagged, reviewed and any, and a column "Code check" showing the status and the reasons as short tags. Everything else is the existing list toolkit: the saved view, the export, and the home tile. A supervisor pins "Codes to check" to their home page with the existing pin.

There is no built-in view (builder check, designer's call). The list toolkit has no such thing, and saved views belong to each person. Instead, "Codes to check (N)" links on Failure analysis and the Failure tree, and in the work order page's panel, open the list filtered to `codeCheck=flagged`. A supervisor saves that as a view and pins it, as with any list. The help page shows how. Nothing appears for people who don't want it.

**Who reviews:** people with the close permission (`WorkOrdersClose`) at the work order's site. Others see the column and the tags but no review buttons.

**On the work order page**, completed or closed with a flagged row, a "Codes to check" panel shows:
- why it was flagged, one line per reason;
- the codes as recorded;
- the suggestions with confidence;
- the "Last time" strip.

There are two actions:
- **Codes are right:** `Status = Confirmed`.
- **Correct the codes:** three code fields, then save. `Status = Changed`.

**Unflagged work too** (builder check, designer's call). Any completed or closed work order shows a "Correct codes" action to people with the close permission, flagged or not. Correcting unflagged work creates a row with `Source = Manual` and `Status = Changed`, and it counts under "Checked by a supervisor".

Corrections go through a new endpoint, `PUT /api/work-orders/{id}/codes`:
- Requires the close permission.
- Allowed on Completed and Closed work only.
- Changes only the three codes and the row: never the status, dates, costs or notes.
- Creates the row when there is none.
- Recorded by the existing audit entries, like any work order change.

**Bulk.** From the list with `codeCheck=flagged`, selected rows can be confirmed together ("Codes are right" for N jobs) if the list toolkit's selection supports a bulk action. Otherwise the builder adds the bulk action to this list only. The 12-month check makes bulk confirming worth having.

### 6. Reports: how far to trust them

**Failure tree.** It already shows "With a symptom / With a cause / With a remedy" percentages. Add:
- "Flagged, still to check: N". It links to the work order list with the period, site and group filters and `codeCheck=flagged`.
- "Checked by a supervisor: N".

**Failure analysis.** Add the same two figures above the Pareto, and per bar a small count of its flagged jobs, so a manager sees which bars carry doubt.

Neither report hides flagged work: it is counted under its recorded code. Hiding it would make the report look cleaner than the data.

### 7. Roadmap

After approval, update the roadmap artifact:
- 0.31.0 is renamed "Clean failure codes" and its ships list is replaced with goals 1–8.
- The moved items (request type, trade and priority suggestions, generated descriptions, the solutions library and the duplicate guard) become a new card, "Work intelligence", placed after Ask CMX (0.35.0), because Ask searches the solutions library.
- Its number is settled with the owner when the card is placed. The designer suggests 0.35.1 so nothing else is renumbered again.

## Docs and release

- **`docs/FAILURE_ANALYSIS.md`:** suggestions, required codes, the code check, the past check (count, then flag), and the report figures.
- **`docs/TECHNICIAN_APP.md`:** the symptom field, the chips and the strip.
- **`docs/AI_ASSISTANT.md`:** the report's history and confidence.
- **`CHANGELOG.md`, `VERSION` 0.31.0 and the release notes:** as usual.
- **Help guides:** a page on "Codes to check" for supervisors.
- **Release:** a migration:
  - the two new tables (`WorkOrderCodeCheck`, `CodeCheckRun`);
  - the setting changes;
  - `IsCatchAll` on the three lists.

  No new stack parameters or secrets. Nothing runs over past work until an administrator starts it.

## Testing

**Server (xUnit; SQL-backed ones skip without `CMMS_TEST_SQL`):**
- The history tiers.
- Visibility: a second site's work never appears for a person limited to one site.
- The suggestion rule against the shared cases file.
- The required-codes migration (old flag on → `cause` on breakdowns).
- Each flag rule firing and not firing.
- Recompletion replacing or keeping a row.
- The codes endpoint:
  - permission;
  - Completed and Closed only;
  - nothing else changes;
  - the audit entry is written.
- The past check:
  - a count run writes no rows;
  - an apply run covers only the last 12 months;
  - a second run adds nothing new except refreshed still-flagged past rows;
  - reviewed rows and completion flags are left alone;
  - it can't be started with the check off;
  - only settings people can start it;
  - one run per organization at a time.
- Report figures.

**Web (Vitest in Docker):**
- `codeSuggest.ts` against the shared cases.
- Chips: filled, outlined and grey by confidence, and nothing preset.
- The phone sends the symptom.
- The required-codes check on the phone.

**Seeded data for "done":**
- A test organization with one site and 30 assets in three categories.
- About 400 completed jobs: mostly consistent codes per model, plus 15 planted errors (wrong cause for the symptom, "Other" codes, a passed-over high suggestion; empty notes were planted too until the 3 Dec tuning removed that reason).
- It lives in a test fixture, not in production data.

## Done means

On the seeded data:
1. For completions on assets with history, the recorded cause is among the top three suggestions at least 70 % of the time.
2. Every planted error is flagged.
3. No more than 10 % of the clean jobs are flagged.
4. The phone, offline, shows the same three suggestions in the same order as the web for the same work order and choices.

In addition:
- On the seeded organization, the past check's count run and its apply run agree on the total, and repeating the apply run adds nothing.
- A supervisor's correction on closed work leaves the status and dates as they were, and shows in the activity log.

## Designer's calls (for the owner to check)

1. **Which work is checked:** Breakdown and Corrective, or any with the asset down. Preventive and inspection work isn't checked.
2. **Window and caps:** a three-year history window, with each tier capped at the newest 200 jobs.
3. **Thresholds:** high ≥ 60 % (asset or model tier only), medium ≥ 30 %; `UnusualPair` needs 10 coded jobs in the tier.
4. **Catch-all codes** are marked by an administrator's tick, not by name.
5. **The code check is on by default** for every organization, for new completions only. The past check waits for an administrator **(owner)**. Required codes default to off for new organizations, and existing ones keep their rule.
6. **The past check uses history as it stands today**, not as it was on each job's completion day. A re-run refreshes past flags no one has reviewed yet.
7. **"Codes to check" is a built-in list view** that supervisors pin themselves; nothing is added to anyone's home page.
8. **Reports count flagged work under its recorded code** and show the doubt beside it.
9. **The moved card items** become a later "Work intelligence" card after Ask CMX (suggested 0.35.1).
10. **The phone's symptom field** (it has one since 0.15.0) is fixed: causes follow the symptom picked, and a cleared symptom is sent.
11. **Flags count history at the work order's own site**, whoever completed it. Supervisors see suggestions through their own view.
12. **Codes can be corrected on unflagged work too**, which creates a row marked `Manual`.
13. **There is no built-in list view.** Links from the reports and the work order open the filtered list, and supervisors save and pin it themselves.
14. **The tier is chosen on the page per kind**, from grouped history rows. The phone's history block is shared across jobs, keyed by asset, model and category.
15. **Before release, a count-only run against the restored 4CSQL databases** (EGA and MEG on the local Docker stack). It reports how many past jobs each rule would flag, and the owner sees the rates before anything ships.

## Left to the builder

- Whether `CodeHistory` lives in `Codes.cs` or a new file. The exact DTO shapes and the endpoint's compact arrays.
- The SQL for the tiers. One query per tier, or one grouped query, as long as the endpoint stays under 200 ms on the seeded data.
- How the chips look within Mantine (badge vs. chip), keeping the three levels clearly different and readable in Arabic, right to left.
- Bulk confirm: the existing list selection, if it can carry an action, or a new one on this list.
- Final thresholds after the seeded check. Any change is recorded in the decisions log (`00 Development/CMX 0.31.0 decisions made during the build.md` in Drive `01 CMMS/1000 CMX`).
