# Migrating from 4CSQL

CWorks moves a customer's 4CSQL database into an organization in the cloud edition in two ways:

- **From the console (0.29.7), the way to use.** An Owner uploads the customer's `.bak`, checks it, imports it, and presses
  **Go live** when the customer is happy. Nobody opens a terminal or touches AWS. The steps are below.
- **From the command line**, with the `FourC.Cmms.LegacyImport` tool. It still works and is the way on Azure and on a developer's
  machine. See [The command line](#the-command-line).

Both run the same importer. It works with 4CSQL 6.6x – 6.108 schemas (it reads with `SELECT *` where it can, and optional tables
and columns may be missing). It has been run end to end against three customer databases on **4CSQL 6.108.1.1**, from the command
line and from the console; see *Results* below.

**From a live link (0.45.0).** For a client that keeps working in 4CSQL for weeks or months first, CMX can read the client's **live** 4CSQL
database over a private network with a read-only login, and keep its copy in step every night until switch day. That is a third way, and
it has its own runbook: [SHADOW_SYNC.md](SHADOW_SYNC.md). It brings records deleted in 4CSQL across too, which the backup path below does not.

What the importer does with each 4CSQL table is under [Mapping](#mapping). The screens themselves are described in
[CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#data-import).

## Moving a client from the console

Only an **Owner** uploads, checks, imports, stops, removes a backup or presses Go live. **Support** sees the section, the progress
and the reports. Everything is on the client's page, in **Data import**, and everything an operator does there goes in the
operator log.

### Rehearse, then switch

1. **Rehearsal.** Create the client as a **Trial** (New client, an end date). Upload an early backup, check it and import it.
   The trial is now *being set up* (below). Invite the client's people and let them look through their data. If they want to
   try working in it too, press Go live on the trial. Afterwards suspend the trial and delete it with **Delete without an
   export**, reason "rehearsal". The delete runs in the background in small steps (KandilGlass's trial, about 146,000 rows, took
   12 seconds on the Mac; a MEG-size trial, about 2.3 million rows, 2 min 35 s). Other clients keep working meanwhile, but while a
   MEG-size trial's work orders are being removed a save can wait up to a few seconds, so delete a large trial when few people are
   working ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#delete-a-client)).
2. **Switch-over day.** The client stops using 4CSQL and sends a fresh backup. Upload it to the client's real organization (new,
   empty) and check it. A small import runs at once; a large one runs that night. A corrected backup can be checked and imported
   again while the organization is still being set up. When the client is happy, press **Go live**.

There are no "top-up" imports into an organization people already work in.

### The steps

1. **Upload** the backup. The file must end in `.bak` and be at most **15 GB** (SQL Server Express restores at most 10 GB of
   data, so a larger file fails anyway). The browser sends it straight to S3 in 100 MB parts, so CloudFront's 60-second limit
   and the app's 25 MB limit do not apply; the page shows progress and retries a failed part. The file is kept **7 days**, never
   copied to Ireland, and **Remove now** deletes it at once. There is one backup per organization: uploading another replaces
   it. Upload and Remove are refused while a check or import of that client is waiting or running.
2. **Check.** Nothing is written to the client's organization, so a check can run at any hour. The import machine (a short-lived
   AWS task with its own SQL Server) restores the backup, imports it into an empty CMX database of its own and measures how much
   room the data takes. The result is a **report**: counts per kind of record (created and updated), every warning, the 4CSQL
   version and the time it took, and a line such as "Passed · 1 warning · adds about 0.1 GB (database: 0.2 of 9 GB)". A check
   of a MEG backup takes about 12 minutes on the Mac.
3. **Import.** It starts only when all of these hold; the page says which one does not:
   1. A check of **this** backup passed.
   2. The client is **Active** or **Ending soon**: not read-only, suspended or due for deletion.
   3. The client is being set up, or holds no work data yet (no assets, locations, work orders, requests, PM schedules, parts,
      stock or purchasing records, deleted ones included). People, invitations and settings do not count. After Go live: never.
   4. **Room.** The database's data size plus the size the check measured stays under `Import:DatabaseLimitMb` (9 GB by default).
      A refusal reads "This import needs about 0.5 GB; the database has 0.3 GB left under its limit."
4. **Watch.** The line shows the stage and the count ("Importing work orders · 120,000 of 290,225 · started 22:00"), with
   **Stop**. The Owner who started a check or import gets an e-mail when it finishes, fails or is stopped, about a minute after
   it ends (sooner if the client is deleted first). A failure's reason is on the client's page, not in the e-mail. The report stays on the page. For an import it is also shown to the client's administrators, in Settings › Import
   ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#data-import)).

**One check or import runs at a time, across all clients.** A second waits ("Waiting for another import to finish").

**Large imports run at night.** An import whose check measured **more than 200 MB** (`Import:LargeImportMb`) waits for the night
window, **22:00–06:00 Cairo time** (`Import:NightStart`, `Import:NightEnd`, `Import:NightTimeZone`), and starts by itself; the
page says when. The Owner can cancel it before then. If the queue kept it busy until the window closed, it moves to the next night.
An import that has started when the window closes carries on: stopping half-way would be worse. Small imports (EGA and
KandilGlass size) start at once. A run is stopped after **8 hours** (`Import:MaxRunHours`) and marked failed; so is a machine that
does not start within 15 minutes or goes silent for 10 minutes.

**What the machine does.** It downloads the backup, confirms it is a SQL Server backup, restores it, confirms it is a 4CSQL
database, then runs the check or the import and reports progress to the job's record. When it ends, everything in it is gone.
Its log (CloudWatch) carries only the job's id, stages and timings; warnings and record numbers stay in the job's record.

**A backup file that holds several backups.** SQL Server Management Studio appends a new backup to an existing file by default.
CMX restores the **newest full backup** in the file and the report says so ("This backup file holds 3 backups; the newest (taken
2026-11-28 14:02) was used."). A differential backup in the file is not read.

### The setup stage and Go live

An organization's **first 4CSQL import puts it into setup**; it stays there until an Owner presses **Go live**.

- The client's people can sign in, look, print and export, but change nothing. The page shows the banner "CWorks is moving your
  data from 4CSQL. You can look around; changes open when CWorks finishes." (English and Arabic). Changes queued on a phone wait
  and are sent after Go live. The screens notice a new import within 30 seconds, so a first refusal can come that long after it
  starts.
- Automatic jobs that change data wait, as for a read-only organization: PM work orders, reminders and overdue e-mails, contract
  renewals. The client's own Settings › Import is refused. Only the console imports into it: 4CSQL imports and Excel workbooks.
- The subscription cycle carries on. If the organization becomes read-only or suspended, that wins.
- **Go live** ends the setup stage for good and closes 4CSQL imports. It is refused while a check or import is waiting or
  running. Each PM schedule that fell due during setup gets **one** work order, not one per missed occurrence; the rest follow
  their 4CSQL next due dates. The client's activity log records Go live.

### Running it again

A stopped or failed import is **finished by running it again**: use the same backup or a newer one, while the organization is
still being set up. The importer matches every record by its 4CSQL key, so it adds a work order's assignees, labour, costs, notes,
status history and tasks to any work order that does not have them yet, not only to work orders created in that run. A re-run ends
as if the import had run once. (The old advice, to delete the organization and start again, is gone.) **Stop** ends the machine; whatever
was saved stays.

Limits to know about:

- **Records deleted in 4CSQL between two backups stay in CMX** after a re-run. That is fine on switch-over day, since the
  organization has not been used.
- **An organization imported by the old command-line tool (before 0.29.7) can't be re-imported safely.** The new importer keys
  status history and work order tasks differently (`woaudit:` and `jobtask:`), so a second import would add them again. The console
  refuses such an organization anyway (it holds work data and is not being set up). The command line does **not** check: do not
  point it at one. Import into a new organization instead.
- After an import, the check line still shows what the check measured, and the database it is compared with now holds that data.
  Checking and importing the same backup into a second client therefore counts it twice. That is the safe side, and only matters
  near the 9 GB limit.

### Excel workbooks

**Download template**, **Check a workbook** and **Import a workbook** in the same section run the usual Excel import for that
client, as "CWorks (your name)", with every site visible and with the usual limits (25 MB, 20,000 rows a sheet, 50,000 a file,
all or nothing). They are allowed while the client is Active, Ending soon or being set up. See [CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#data-import).

### What does not come across

- **Attachments.** 4CSQL keeps only links, and the files are not in the backup: **60,740 of MEG's 60,741 attachment links point
  to `C:\` paths** on someone's computer. Bringing the files would need the client to send them separately, in a later release.
- **People's 4CSQL logins and passwords.** People are invited again.
- Cost centres, per-step acceptable limits, 4CSQL's report definitions and the purchase-order receiving log
  (see [Not yet imported](#not-yet-imported)).

## The command line

The command-line importer still works, and `--dry-run` is still there. Differences from the console:

- **`--dry-run` is the command line only.** The whole import runs in one transaction on the target, rolled back at the end. On a
  live database that holds MEG's whole import uncommitted for the run, so use the console's **check** instead.
- It does **not** put the organization into the setup stage, check the room or wait for the night: the organization works
  normally, and its PM schedules start generating, as soon as the import ends. Use it on a database nobody else is using.
- It still writes one activity-log line per run, and a re-run finishes a stopped or failed import in the same way.

### Steps

1. Restore the customer's `.bak` on any SQL Server 2019+ (SQL Server upgrades 2008 R2 – 2014 backups automatically).
   If `RESTORE` reports the media as incomplete/incorrectly formed, the file was copied before the backup finished;
   ask the customer for a fresh copy (or see `repair_bak_trailer.py` in the analysis notes for the trailer-only case).
2. Run a dry run into an existing organization (everything is rolled back):
   ```bash
   dotnet run --project server/FourC.Cmms.LegacyImport -- \
     --source "Server=...;Database=CustomerDb;User Id=...;Password=...;TrustServerCertificate=True" \
     --target "<cloud connection string>" --tenant <organization-slug> --dry-run
   ```
3. Run for real — either into an existing organization (`--tenant`) or create one:
   `--create-tenant "Customer name" --admin-email admin@customer.com --admin-password '...'`.
4. Read the report: created/updated counts per record type and the warnings (see *Warnings worth reading*).

Connection strings and passwords can be passed as environment variables (`CMMS_IMPORT_SOURCE`, `CMMS_IMPORT_TARGET`,
`CMMS_IMPORT_ADMIN_PASSWORD`) to keep them out of shell history.

**Re-running** works as for the console (above): after a run that completed, or one that failed part-way, run it again into the
same organization and it finishes the job. The exception is an organization imported before 0.29.7.

### Running it with Docker (no .NET on the machine)

With the local stack from the README running (`docker compose up`), restore and import entirely in containers:

```bash
# 1. Copy the backup into the SQL Server container, then RESTORE DATABASE ... WITH MOVE for each file
#    (RESTORE FILELISTONLY FROM DISK = '/var/opt/mssql/backup/Customer.bak' lists the logical file names)
docker cp Customer.bak cmmsx-sql-1:/var/opt/mssql/backup/Customer.bak

# 2. Build the importer once
docker run --rm -v "$PWD/server":/repo:ro -v cmmsx-importer:/out mcr.microsoft.com/dotnet/sdk:10.0 \
  sh -c 'cp -r /repo /src && dotnet publish /src/FourC.Cmms.LegacyImport -c Release -o /out'

# 3. Import (CMMS_IMPORT_SOURCE / _TARGET / _ADMIN_PASSWORD set in the shell)
docker run --rm --init --memory 4g --network cmmsx_default -v cmmsx-importer:/out \
  -e CMMS_IMPORT_SOURCE -e CMMS_IMPORT_TARGET -e CMMS_IMPORT_ADMIN_PASSWORD \
  mcr.microsoft.com/dotnet/sdk:10.0 dotnet /out/FourC.Cmms.LegacyImport.dll --create-tenant "Customer" --admin-email admin@customer.com
```

- `--init` matters: without it the .NET process is PID 1 and, if it crashes, it spins at 100 % CPU instead of exiting.
- `--memory 4g` keeps a large import from starving SQL Server. The importer saves in batches and streams the PM step
  table, so MEG (290,000 work orders, 3.7 million step rows) fits in 4 GB. Keep SQL Server capped too
  (`SQL_MEMORY_MB` in docker-compose, default 3 GB): uncapped, it is the process the kernel kills when memory runs out.

### The console flow on a developer's machine

`docker compose --profile import up` adds an `import` service that plays the import machine: it polls for the checks and imports
the console starts (`legacy-import --poll`) and restores their backups into the stack's own SQL Server. Uploads go through the app
and into its files volume, because there is no S3. Set `Command Timeout=3600` in the connection string for long statements, and
keep `SQL_MEMORY_MB` at 3072. Never run `--poll` where the scheduler starts AWS tasks (`Import:Runner` is `Ecs`).

## Mapping

| 4CSQL | Cloud edition |
|---|---|
| `site` | Site (code, name) |
| `department` (shown as Department / Section / Sub-site) | Top-level **Area** location under its site. 4CSQL lets a section and a location share a code (4 in MEG, e.g. `MGM_GAR`); the cloud edition needs codes unique per site, so the location gets a suffix (`MGM_GAR-2`) and a warning |
| `location` | Location under its department area (or the site root) |
| `assetcategories` | Asset category |
| `assets` | Asset — number, description (first line → name), site/location, category, status, criticality, model, serial, manufacturer, Op No, dates, prices, estimated life, downtime cost, warranty/contract, notes |
| `assets.NameplateInfo1..30` | Custom fields (only those with data). Labels come from the customer's own captions (`ObjectCaptions`, e.g. "Additional Info 1" renamed "Rated Power") |
| `sibling` (AssetNo = parent, Sibling = child) | Asset parent/component link (cycles are skipped and reported) |
| `assetstransfer` | Transfer history (from/to reconstructed in date order); transfers of assets deleted in 4CSQL are skipped and counted in one warning |
| `assetstatus` | Active, Inactive, In storage, Under repair (Sent for repair), Disposed |
| `relable` Site/Location/Asset | Organization terminology |
| `worktrade` | Trades |
| `failurecause` | Failure codes |
| `employees` | People (workforce records: number, name, position, contact, trade, site, hourly/overtime rate, contractor flag). Logins and passwords are **not** migrated — invite users afresh. |
| `worequest` | Work requests (status: Open → New, WO raised/Closed → Approved and linked to the work order, Cancelled) |
| `workorders` | Work orders — number kept as-is; first line of the problem description becomes the title; type/priority/status mapped by their descriptions (Waiting for parts/approval/access → On hold with that reason, Acknowledged → In progress, WO Raised → Open); received/required/actual dates, action taken, cause, prevention, failure code, downtime, requester |
| `assigntoworkorder` | Assignees |
| `workorderlabor` | Labour (normal + OT1–OT4 hours; the rate is derived from the legacy total cost so historical costs are preserved) |
| `direct` | Other costs (description, qty, price, supplier, PR/invoice reference) |
| `jobtask` | Work order tasks |
| `workorders.Notes` | A comment on the work order |
| `WOStatusAudit` | Status history (who and when). Consecutive 4CSQL statuses that map to the same cloud status are folded into one change |
| `pmchecklist` + `checklistelements` | PM tasks with ordered sub-tasks |
| `checklistInv` | PM task parts lists (part and quantity per task; planned on every generated work order). Rows whose task or part isn't found are skipped and counted in a warning |
| `pmschedule` | PM schedules. `TypePMgen` 1/2 → fixed interval by scheduled/actual date; 3 → nth weekday (`WeekofMonth` 0–4 → 1st–last, `DayofWeek` VB 1 = Sunday); 4 → fixed date; 5 → fixed date with whole-month work period. `TypePM` 1 → the asset, 2 → the location, **3 → the section** (`SectionNo`, i.e. the department's Area location; a `PhyLocationNo`, when also set, wins). Interval = `FreqUnits` × `Frequency` days (weeks and years kept as such; 4CSQL "months" of 28 days are kept as exact days). `PeriodDays` → work period, `NextDate` → next due, `PMCounter` → generation count |
| `pmschedule.IsMultipleAsset` + `PMScheduleAssets` | **PM round** (multi-asset PM): one schedule covering the listed assets in `SeqNo` order; each cycle generates one work order with the task's steps repeated per asset. A list spanning several sites is split into one round per site, coded `<PM no>-<site>` (4 in MEG), and each historical work order links to the part for its site. Leftover `PMScheduleAssets` rows on schedules without the flag are ignored |
| `multiplepm` | Multiple-PM rules (task + every Nth) |
| `pmmeters` | A meter on the asset **and** a meter-based schedule (incremental: interval/next due; threshold: limits with lower/upper tasks; time-based → whichever comes first) |
| `readings` | Meter reading history; the latest becomes the current reading |
| `workorders.PMNo` / `TaskNo` / `PMTarStartDate` | Link from historical work orders to their PM schedule |
| `workorderelements` | PM checklist steps recorded on work orders (per asset on rounds). **Step results** are imported: steps with a reading, finding or remark (`readings` → Reading; `findings` and `Remarks` → Remarks, joined with " · "), plus every step of work orders that are still open so they can be finished after cut-over; a step counts as done when its work order is completed. The rest is only a copy of the PM task and is not copied. For round work orders, the assets their steps were recorded for become the work order's asset list (else the schedule's list) |
| `suppliers` | Suppliers (code, name, contact, address, phone, e-mail, active; services, account no. and fax go to notes) |
| `substore` | Stores (code, description, site); the `isDefault` store receives records with no store |
| `stockcode` | Parts — number, description, unit, attribute group → part group, standard price (`Price2`), average cost (`AvgPrice`), lead time, critical, shelf item, allow negative balance, manufacturer, barcode, specification, preferred supplier; `Status` other than `A` → inactive; SAP no. → notes |
| `stockcode_levels` | Store levels (min, re-order level, max, re-order qty); parts without store levels get one in the default store from the part's min/max |
| `stock_alternative`, `stock_code_supplier` | Alternate parts; preferred supplier when the part has none |
| `receive` / `issue` / `return` / `adjustment` | The stock ledger, with dates, prices, references (MRN / IWT), batches and expiry. `Transfer` rows become transfer out / transfer in between stores. Issues and returns are linked to their work orders. Balances per store are recomputed from the ledger; a part with a 4CSQL balance but no history gets an opening-balance adjustment |
| `purchase_req_master` + `purchase_req_details` | Purchase orders (PO number, or `PR-<no>` when no PO was raised). Status: delivery status 3/2 → Received / Partly received, cancelled (status 4, authorisation 3 or a cancel date) → Cancelled, authorised → Approved, verified / partly authorised / numbered → Awaiting approval, else Draft. Currency from `currency_rate`, `conv_rate` → exchange rate (international → local, as in the User's Guide), GST % + Tax % → tax, freight + delivery + misc → shipping, lump discount folded into each line's discount; lines keep part, store, work order and received quantity |

## Results

### Counts (2026-11-18, local Docker, 4CSQL 6.108.1.1)

| | EGA | KandilGlass | MEG |
|---|---|---|---|
| Backup | 239 MB | 301 MB | 2.6 GB |
| Sites · areas · locations · assets | 3 · 8 · 269 · 1,409 | 7 · 48 · 59 · 1,592 | 4 · 72 · 169 · 1,675 |
| Work orders · labour · status changes | 37,950 · 26,403 · 76,434 | 29,536 · 1,673 · 70,876 | 290,225 · 324,755 · 651,362 |
| Work requests | 4,367 | 7,555 | 42,053 |
| PM schedules (of which rounds) | 1,089 (1) | 146 (9) | 2,352 (298, 4 split by site) |
| Round work orders with their assets | 4 | 130 | 86,338 |
| Step results | 1,547 | 14,774 | 367,127 |
| Parts · stock movements · suppliers | — | 1,869 · 0 · 0 | 24,368 · 37,742 · 229 |
| Purchase orders | 0 | 0 | 0 |

Arabic text (EGA uses the Arabic code page 1256; MEG stores Arabic in Unicode columns) comes across intact.
None of the three databases has purchase orders, so that part of the importer is still verified only against a
synthetic 4CSQL database (transfers, returns, shelf-life batches, foreign currency, cancelled and partly received
orders, unknown parts and work orders).

### Sizes and times through the console (2026-11-30, the Mac, Docker)

The three real backups went through the console end to end: upload, check, import, the client's view of the setup stage, and
Go live. The import machine was a container with a 4 GB limit; SQL Server had 3 GB and ran under emulation, so these figures are
pessimistic. The times are the job's own, from start to finish.

| | EGA | KandilGlass | MEG |
|---|---|---|---|
| Backup | 239 MB | 301 MB | 2.6 GB |
| Check | 77 s | 64 s | 11 min 51 s |
| Room the check measured | 104 MB | 91 MB | **978 MB** |
| Import | 67 s | 65 s | 11 min 46 s |
| What the database really grew by | about 103 MB | (trial, deleted afterwards) | about 922 MB |
| Warnings | 1 | 3 | 46 |
| Large (above 200 MB, waits for the night)? | no | no | yes |

- **The planning figure is about 1 GB for a MEG-size client**, not the 0.5 GB the design hoped for. Page compression and one
  activity line per import together saved about 11 % against the 1.1 GB uncompressed estimate. The check's figure is a little
  above what the import really adds, which is the safe side for the room rule.
- **Other clients are not held up.** While a script saved a work order in another organization every 2 seconds, the slowest save
  during the MEG import took 0.79 s (95 % under 0.51 s; 29 ms with nothing running), and none failed. Once, during the MEG check's
  restore, a save took 1.25 s: on the Mac the restore shares one SQL Server with everything else, which is not so on AWS.
- **Memory:** the import machine peaked at 2.2 GB of its 4 GB, SQL Server at 2.6 GB.
- **Deleting a trial:** KandilGlass's, 145,674 rows, finished 12.4 seconds after the delete was accepted. A MEG-size trial
  (MEG imported again, then deleted: 2,272,568 rows in 47 tables, the biggest 583,974 work order assets, 535,206 status changes,
  367,127 tasks, 324,755 labour lines and 290,225 work orders) finished **2 min 35 s** after the delete was accepted (about 14,700
  rows a second, as fast as KandilGlass's, so the time grows with the size and no faster). The delete request itself answered in
  1.8 s. Meanwhile another organization saved a work order every 2 seconds: 77 saves, none failed, median 14 ms, 95 % under 0.58 s,
  three over a second (1.3 s, 2.9 s and **4.0 s**). The slow ones came while the trial's work orders themselves were being removed:
  both organizations' rows share pages in two work-order indexes (by asset and by number), and a save waited for a batch's page
  locks (no lock grew to a whole table). Before and after the delete the same saves took at most 0.16 s.
- **PM schedules at Go live:** none of these three had a schedule that fell due during setup (every active date-based schedule
  imported with a due date in the future), so Go live moved 0. The rule is covered by tests.
- Times on AWS (2 vCPU, 8 GB machine; the live database as the target) are recorded here after the first-deploy checklist in
  [DEPLOY_AWS.md](DEPLOY_AWS.md#first-deploy-of-0297-the-checklist) has been done.

MEG's 46 warnings were: 20 × "Part N: 4CSQL balance … but its transactions add up to …" (the stock-balance question below),
12 store levels for an unknown part, 2 issues of an unknown part, and renamed location codes and labels.

### Warnings worth reading

- *Location X: code already used in site S; imported as X-2* — a section and a location shared a code.
- *PM X: its assets are in N sites; imported as …* — a round was split per site.
- *Part X: 4CSQL balance A but its transactions add up to B* — the stored balance and the ledger disagree. **MEG:**
  `stockcode.StockBalance` is 0 for all but 492 of 24,370 parts, while the receive/issue/return/adjustment history leaves
  stock on 18,518 of them. The importer keeps the ledger's result. Confirm with the customer which figure is right
  before cut-over (e.g. open part 1202678 in 4CSQL: its history adds up to 102).
- *This backup file holds N backups; the newest (taken …) was used.* — the file had several backups; check that the newest is the
  one the client meant.
- *This backup file holds N backups; the newest full backup (taken …) was used. Differential or log backups after it in the file
  were not applied (M): send a full backup taken after the last change.* — only full backups are restored, so the changes in the
  later backups are missing. Ask the client for a fresh full backup and check it again.
- *Legacy query of {table} skipped, treated as empty (SQL error N)* — an optional table or column is missing in this 4CSQL version
  (208: no such table, 207: no such column), or a query failed (-2: a timeout; 916, 229, 230: the login may not read it). Check it is
  expected. Since 0.45.0 the line gives SQL Server's error number, never its words (they can name the login or the database).

## Not yet imported

User logins (invite users afresh), **attachments** (`ExtFiles`: 60,741 rows in MEG, of which 60,740 are `C:\` paths to files that
are not in the backup), purchase-order receiving log (`Trans`; receipts come from `receive`), cost centres, per-step acceptable
limits (`workorderelements.aLimits`), and the legacy report definitions.
