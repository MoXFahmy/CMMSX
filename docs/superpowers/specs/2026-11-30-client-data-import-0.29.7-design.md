# CMX 0.29.7: client data import (design)

**Approved by the owner on 30 Nov 2026 ("Approve design").** Choices the owner made are marked **(owner)**; everything else is
Claude's call and is marked **(my call)** so the owner can check it while reading. Nothing is built yet.

## 1. Why

CWorks is moving its clients off 4CSQL, the Windows product, onto CMX, sold by subscription. 0.29.4 gave CWorks a console to create
and run each client's organization. Moving a client's data in still needs someone at the command line with the database open: the
4CSQL importer is a console program, and the Excel import can only be run by the client's own administrator. 0.29.7 moves both into
the console, so CWorks staff can rehearse a client's move and then switch the client over without touching AWS or a terminal.

Success: an Owner uploads a client's 4CSQL backup in the console, sees a report of what will come across and how much room it takes,
imports it into a trial organization for the client to check, and on switch-over day imports a fresh backup into the client's real
organization and presses Go live. All the while, every other client keeps working normally. MEG-size clients (290,000 work orders) are expected soon,
so this must work at that size from the start **(owner)**.

## 2. Decisions taken with the owner (30 Nov 2026)

| # | Question | Decision |
|---|---|---|
| D1 | What the release covers | **Moving a client's 4CSQL `.bak` into a CMX organization, plus the Excel import, both from the console** (scope set on 28 Nov in the 0.29.4 design). |
| D2 | Switch-over shape | **Rehearse, then switch.** An early backup goes into a trial organization for the client to check, and that trial is then deleted. On switch-over day a fresh backup goes into the real organization, which nobody has used yet. No "top-up" imports into an organization people already work in. |
| D3 | Size of the first clients | **A MEG-size client soon.** The database's 10 GB cap has to be dealt with in this release. |
| D4 | Where the import runs | **Approach A: a short-lived import machine with its own SQL Server** (section 5). |
| D5 | How to make room under the cap | **Approach X: make room inside the free edition** (compression, one activity line per import, a size check). Moving to a paid edition comes later, when revenue pays for it. |
| D6 | When a migrated organization starts working | **A setup stage, ended by Go live.** From its first 4CSQL import until an Owner presses **Go live**, the client's people can look but not change anything. Automatic PM work orders and reminders wait. Console imports are allowed. Go live ends 4CSQL imports for good (section 6.3). |
| D7 | When large imports run | **Large ones at night.** An import the check measures above about 200 MB waits for a night window (22:00–06:00 Cairo time, a setting) and starts by itself. Small ones run at once. A run is stopped after 8 hours (section 6.5). |

The owner did not object to these proposals from the conversation, which this document keeps as **(my call)** items: Owners
only start migrations; the backup is kept 7 days and never copied to Ireland; the report is kept in the client's import history and
its administrators see it; attachments and logins don't come across. D6 and D7 were answered after a builder's read of the first
draft; the same read led to the background deletion in 6.7 **(my call)**.

## 3. Goals, non-goals, anti-goals

**Goals**
1. From a client's page in the console, an Owner uploads a 4CSQL backup (MEG's is 2.6 GB), runs a **check** (nothing written to the
   live database, a full report and the room it will take) and then an **import** into that organization.
2. Rehearsal and switch-over work as in D2, using the console's trial organizations, a setup stage ended by **Go live** (D6), and
   a deletion that copes with a MEG-size trial.
3. A MEG-size import completes, with progress shown, while every other client keeps working at normal speed: large imports run at
   night (D7) in small transactions.
4. There is room for MEG-size clients inside SQL Server Express's 10 GB cap: MEG takes about half of today's 1.1 GB, and no import
   can push the database past a set limit.
5. From the same page, an Owner runs the existing Excel workbook import for the client: template, check, import, problems workbook.
6. The client's administrators can see what was imported into their organization (counts and warnings) in Settings › Import.

**Non-goals**
- Topping up an organization people already work in with a later backup (D2).
- Moving to SQL Server Standard (D5). The documented move (restore a snapshot into a bigger instance) stays a manual step for later.
- Attachments. 4CSQL keeps only links: 60,740 of MEG's 60,741 point to files on someone's `C:\` drive, so the files are not in the
  backup. Bringing the files would need the client to send them separately: a later release **(my call)**.
- People's 4CSQL logins and passwords. People are invited again; the console already invites the first administrator.
- What the importer doesn't read today: cost centres, per-step acceptable limits, 4CSQL report definitions, the PO receiving log
  (see *Not yet imported* in `LEGACY_MIGRATION.md`).
- Running the 4CSQL migration from the console on Azure. The command-line importer stays for Azure and for anyone who prefers it.
- Restoring a CMX export into an organization (planned with the importer work in 0.46.0, per the 0.30.0 design).

**Anti-goals (a failure even if it "works")**
- **Another client slowed or blocked by a migration.** No long table locks, no memory pressure on the app, no stopping of the app.
- **A client's whole 4CSQL database left lying around.** The backup is never copied to Ireland, never kept beyond 7 days, and the
  restored copy exists only inside the short-lived machine.
- **The database filling up.** An import that would take it past the limit is refused before it writes anything.
- **Overwriting a client's own work.** Clients can't change anything while their organization is being set up, and 4CSQL imports
  end for good at Go live.
- **PM work orders appearing before the client is live**, or twice after a re-import. They wait for Go live.
- **A half-finished import that can't be repaired.** A stopped or failed import can be run again and ends as if it had run once.
- **Secrets or client data in logs.** No connection strings, passwords, e-mail or IP addresses, record numbers or warnings in
  CloudWatch; those stay in the job's record in the database (the 0.29.0 rule).

## 4. Constraints (what exists today)

- **Production** (measured or read from `infra/aws/cmms.yml`): one app task with 0.5 vCPU and 1 GB of memory. The database is RDS
  SQL Server **Express**, db.t3.micro, 20 GB disk, **10 GB cap per database** (writes fail past it; the `cmms-app-database-size`
  alarm fires at 7 GB). The app connects with the RDS master login. Both S3 buckets copy **everything** to Ireland, where the app
  can't delete. Tasks get a public IP, so they can pull public images.
- **Sizes measured on the Mac (SQL Server 2022 in Docker):**
  - 4CSQL restores (data): MEG 2.6 GB, KandilGlass 303 MB, EGA 241 MB.
  - One imported MEG organization in CMX: about **1.1 GB**. Of that, the importer's activity-log lines are 261 MB (674,784
    lines, 579,006 of them for work orders). Work orders are 275 MB, status changes 170 MB, work order tasks 168 MB and labour 97 MB.
  - An earlier MEG run needed about 4 GB of memory and 13 minutes.
- **The importer** (`server/FourC.Cmms.LegacyImport`) is a console program written as top-level statements, not referenced by the
  API, and mostly untested: only `RoundImport.cs` and `PmPartsRules.cs` are linked into the tests.
  - Its dry run is one big transaction rolled back at the end. On the live database that would hold MEG's whole import uncommitted.
  - It adds a work order's details (assignees, labour, costs, notes, status history, tasks) only to work orders created in the same
    run, so a re-run after a failure leaves work orders without them.
  - It writes through EF directly, so 0.29.5's "asset must be at the chosen location" check doesn't apply. That must stay so: MEG has
    3,772 work orders whose asset sits outside the work order's location.
- **The Excel import** (0.7.0, 0.26.0): background `ImportJob`s, one at a time per server, all or nothing, 25 MB a file,
  20,000 rows a sheet, 50,000 a file, 30-minute cap, paused while an organization is read-only.
- **The console** (0.29.4): `/operator`, Owner and Support roles, address allow-list on `/api/operator/*`, operator log, trial
  organizations, exports and deletion. Deletion (`OrganizationEraser`) removes everything in one transaction inside the request.
- **Automatic jobs:** PM work orders are generated every hour for every organization that isn't read-only or suspended
  (`AutoGeneratePm` is on by default; `PmGenerator` reads the `Writable()` filter). An imported organization would start generating
  from 4CSQL's next due dates within the hour.
- The app's security policy allows the browser to talk only to CMX itself (`connect-src 'self'`).
- **0.30.0** (client security) is designed and waits to be built on its own branch. It rebases onto main after 0.29.7 merges, so this
  release keeps its database and AWS changes small and self-contained.

## 5. Approaches

**Where the import runs**
- **A. A short-lived import machine with its own SQL Server (chosen, D4).** CMX starts a separate Fargate task for each check or
  import. Inside it, SQL Server Express (free, licensed for production) opens the backup, and the importer runs beside it. The task
  ends when the job does. The live database never holds the 4CSQL copy. The same pair of containers runs in Docker on the Mac. The
  cost: a second task definition in the template, and permission for the app to start it.
- **B. Restore onto the live database server** with RDS's native restore (the option group already has it), running only the
  importer in a short-lived task. One container fewer, but the copy sits beside clients' data on the 20 GB disk and the small CPU. It
  also can't run in the backup window, and competes with the weekly export for RDS's two task slots. Rejected.
- **C. Inside the app.** The app has 1 GB of memory and MEG needs about 4 GB, so this would take CMX down for every client. Rejected.

**Room under the 10 GB cap**
- **X. Make room inside the free edition (chosen, D5).** Page-compress the biggest history tables (Express allows it). Write one
  activity-log line per import instead of one per record. Refuse an import that would cross a limit. No monthly cost.
- **Y. Move to SQL Server Standard now.** No cap, but the licence alone is about $1.50 an hour for 4 vCPUs on AWS's price list,
  roughly $1,000–2,000 a month against about $20 today. Web edition is cheaper, but Microsoft limits it to public web workloads, and
  a client maintenance system likely doesn't qualify. Deferred.

## 6. The design

### 6.1 What the Owner sees

The client's page in the console gets a **Data import** section **(my call)**. A text sketch:

```
Data import                                              Being set up since 1 Dec · [Go live]
  Move from 4CSQL
    Backup   MEG.bak · 2.6 GB · uploaded 1 Dec 09:12 by Mohamed · removed on 8 Dec      [Upload another] [Remove now]
    Check    Passed 1 Dec 09:40 · 41 warnings · adds about 0.5 GB (database: 1.2 of 9 GB)  [Report] [Check again]
             [Import into MEG Engineering]   Large import: waits for the night window, starts at 22:00
  Excel workbook
    [Download template]  [Check a workbook]  [Import a workbook]
  History
    1 Dec 22:00  4CSQL import  Mohamed  52 min  Imported · 41 warnings   [Report]
    1 Dec 09:40  4CSQL check   Mohamed  24 min  Passed · 41 warnings     [Report]
```

While a job runs, the line shows its stage and progress, and the Owner can stop it:
"Importing work orders · 120,000 of 290,225 · started 22:00 · [Stop]".

- **Owners** upload, check, import, stop, remove backups and press Go live. **Support** sees the section, the progress and the
  reports, and can do none of those things **(my call)**.
- The client list shows **Being set up** beside such clients, so none is forgotten **(my call)**.
- Every action goes in the operator log: upload, check started and finished, import queued, started, finished or stopped, backup
  removed, Excel check and import, Go live.
- When a 4CSQL check or import finishes, fails or is stopped, the Owner who started it gets an e-mail (a system e-mail, English
  only, like the rest of the console). Checks can take an hour, and large imports run at night **(my call)**.

### 6.2 Rehearsal and switch-over

1. **Rehearsal.** The Owner creates a trial organization the usual way (New client, Kind = Trial, an end date), uploads an early
   backup, checks it and imports it. The trial is now being set up (6.3). The client's people are invited and look through their
   data. If the client wants to try working in it too, the Owner presses Go live on the trial. Afterwards the Owner suspends the
   trial and deletes it with **Delete without an export**, giving the reason "rehearsal". The delete runs in the background in small
   steps, so a MEG-size trial doesn't hold up anyone else (6.7).
2. **Switch-over day.** The client stops using 4CSQL and sends a fresh backup. The Owner uploads it to the real organization and
   checks it. A small import runs at once; a large one runs that night. A corrected backup can be checked and imported again while
   the organization is still being set up. When the client is happy, the Owner presses **Go live**.

### 6.3 The setup stage and Go live **(owner, D6)**

- **Starting it.** An organization's first 4CSQL import puts it into setup. That first import is allowed only if the organization
  holds no work data yet: no assets, locations, work orders, requests, PM schedules, parts, stock or purchasing records. People's
  accounts, invitations and settings don't count **(my call)**. Organizations the console creates for a migration are empty, so
  this always passes for them.
- **While it is being set up:**
  - The client's people can sign in, look, print and export, but change nothing. The existing read-only behaviour is reused, with
    its own banner (English and Arabic): "CWorks is moving your data from 4CSQL. You can look around; changes open when CWorks
    finishes." Changes queued on a phone wait, as in read-only, and are sent after Go live.
  - Automatic jobs that change data wait, as for a read-only organization: PM work orders, reminders and overdue e-mails, contract
    renewals.
  - Only the console imports into it: 4CSQL checks and imports, and Excel imports. The client's own Settings › Import is refused.
  - The subscription cycle carries on unchanged. If the organization becomes read-only or suspended, that wins.
- **Go live** (Owner, on the client's page, with a confirmation) ends the setup stage for good. 4CSQL imports are refused from then
  on. Each PM schedule that fell due during setup gets **one** work order at Go live, not one per missed occurrence. The rest follow
  their 4CSQL next due dates **(my call)**. The activity log records Go live.

### 6.4 Uploading a backup

- The browser sends the file **straight to S3** in parts (a multipart upload with links the app signs), not through the app.
  CloudFront's 60-second limit and the app's 25 MB limit stay as they are. The page shows upload progress, and a failed part is retried.
- The file goes to a new **imports bucket**:
  - private and encrypted;
  - **no copy to Ireland**;
  - objects deleted **7 days after upload**, and unfinished uploads after 1 day;
  - CORS open only to CMX's own address.
  The console's security policy adds that bucket's address for the `/operator` pages only **(my call)**.
- One backup per organization at a time: uploading another replaces it. **Remove now** deletes it at once. The upload must end in
  `.bak` and be at most **15 GB** **(my call)**. Larger files fail anyway: Express restores at most 10 GB of data.
- The link to upload is signed only for an Owner, from an allowed network (the console's existing allow-list), for one object, and
  for a short time.

### 6.5 Check and import

**The import machine.** Each check or import starts one Fargate task, built as follows **(my call)**:
- **Size:** 2 vCPU, 8 GB of memory, 60 GB of temporary disk.
- **Cost:** about $0.13 an hour, so a MEG run costs well under a dollar.
- **Containers:** two.
  - SQL Server 2022 **Express** from Microsoft's registry, at a pinned version. It is reachable only from inside the task.
  - The importer, which runs from the app's own image with a different start command, so no second image is built.
- **Steps:** download the backup, confirm it is a SQL Server backup, restore it into its SQL Server, then run the job and report
  progress to the job's record in the live database.
- **End:** when the task ends, everything in it is gone.

**Check** (writes nothing to the live database, so it runs at any hour):
- The machine creates an **empty CMX database on its own SQL Server**, imports the client's data into it in full, and measures how
  much room the organization takes there.
- The result is the full report and an exact size, with no transaction held on the live database (today's dry run would hold one).
- The report: counts per kind of record, every warning, the 4CSQL version, and how long it took.

**Import** (into the live organization):
- Starts only when all of these hold:
  1. A check of **this** backup passed.
  2. The organization is **Active** or **Ending soon**, not read-only or suspended.
  3. It is **being set up**, or holds no work data yet (6.3). After Go live, never.
  4. **Room.** The database's data size now plus the check's measured size stays under the **limit**: 9 GB by default, a setting.
     A refusal shows the numbers: "This import needs about 0.5 GB; the database has 0.3 GB left under its limit."
- **Large imports run at night (owner, D7).**
  - An import whose check measured more than **200 MB** waits for the night window, **22:00–06:00 Cairo time**, and starts by
    itself. The window, its time zone and the 200 MB threshold are settings **(my call)**.
  - The page says when it will start. The Owner can cancel it before then.
  - A large import still running at 06:00 carries on: stopping half-way would be worse.
  - Smaller imports (EGA- and KandilGlass-size) start at once.
- Then the machine restores the backup again and imports into the live organization.
- **One check or import at a time, across all clients** **(my call)**. A second one waits ("Waiting for another import to finish").
- **A run is stopped after 8 hours** and marked as failed **(owner, D7)**.
- If the machine dies (its heartbeat stops for 10 minutes), the job is marked failed, as background imports already are **(my call)**.

### 6.6 Keeping every other client working

- The importer saves in **small transactions**, each well under SQL Server's lock-escalation point (about 5,000 rows), so it never
  locks a whole table. Reading never waits, as today.
- Large imports run at night (6.5). Checks don't touch the live database at all.
- The app does none of the work: it signs upload links, starts and stops the machine, and reads the job's progress.

### 6.7 Deleting a large organization **(my call, from the builder's read)**

Today's delete (0.29.4, `OrganizationEraser`) removes everything in one transaction inside the request. For a MEG-size trial that
would lock tables for every client and time out. So:
- **Delete** moves the client to **Deleting…** and a background job removes its rows in small batches, table by table, then its
  files, then the organization. The deletion record is written when it finishes, with the same contents as today.
- The client is already suspended, so nobody can see it half-deleted. A restart resumes the delete where it stopped. The Deletions
  list shows progress.
- This applies to every deletion from the console, and to unconfirmed sign-ups if the builder finds it simpler to share one path.
  `CLIENT_CONSOLE.md` drops its "one transaction" wording. The 0.30.0 deletion certificate builds on the deletion record, which is
  unchanged.

### 6.8 A stopped or failed import

- **Stop** ends the machine at once; whatever was saved stays.
- **Running the import again** (same or newer backup, organization still being set up) **finishes the job**. The importer adds a
  work order's details to any work order that doesn't have them from 4CSQL yet, matched by legacy keys, not only to work orders
  created in the same run. A re-run after a failure ends the same as one clean run, and `LEGACY_MIGRATION.md`'s "delete and start
  again" advice goes **(my call)**.
- Records deleted in 4CSQL between two backups stay in CMX after a re-run. That's acceptable on switch-over day and noted in the docs.

### 6.9 Making room under the cap

- **Compression.** One migration rebuilds the biggest history tables and their indexes with page compression: work orders, the
  activity log, status changes, work order tasks, labour, work order assets, work requests and stock transactions. The final list
  comes from measuring the MEG organization first.
  - Express can only rebuild offline, so each table is briefly locked; production's tables are small today, so it takes seconds.
  - Future migrations that rebuild these tables keep the compression.
- **One activity line per import.** The 4CSQL importer stops writing an activity-log line per record. It writes one line per run
  instead, for example "Imported from 4CSQL by CWorks (Mohamed): 1,675 assets, 290,225 work orders, … in 52 min". A record's history
  shows "Imported from 4CSQL" for records that came across and have no other history **(my call)**. This also answers 0.30.0's open
  item on activity-log volume during bulk runs. The Excel import keeps its lines per record (at most 50,000).
- **The limit.** `Import:DatabaseLimitMb`, default 9,216 (9 GB), is checked before each import (6.5). The 7 GB alarm stays as it is.
- **Expected result:** MEG at about 0.5 GB instead of 1.1 GB. That is an estimate: an attempt to measure compression on the Mac ran
  out of memory, so the build measures it first and the docs record the real figure.

### 6.10 Excel import from the console

- **Download template**, **Check a workbook** and **Import a workbook** start the existing background import for that organization,
  with the existing limits and all-or-nothing rule. Each run shows progress and its result, and the problems workbook can be downloaded.
- The run is recorded as started by "CWorks (operator's name)", with no client user behind it. It sees every site **(my call)**.
- Allowed while the organization is Active, Ending soon, or being set up (6.3). Refused while it is read-only or suspended, as for
  the client's own Settings › Import.

### 6.11 What the client sees

- During setup: the banner (6.3), and everything to look at.
- Settings › Import history lists the console's runs too: Excel runs as today, and 4CSQL imports as their own lines with the report
  (counts and warnings) **(my call)**. 4CSQL checks don't appear: they wrote nothing to the client.
- The activity log shows the one line per 4CSQL import (6.9) and Go live.

### 6.12 Security and privacy

- The report and the Excel problems workbook show record numbers and names that the Owner uploaded. That is the one place the
  console shows a client's records, and only from the file the operator brought **(my call)**. Everything else on the page is counts,
  dates and sizes.
- **IAM:**
  - The machine's role can only read and delete objects in the imports bucket.
  - The app's role can sign uploads to that bucket, delete from it, and start, stop and describe tasks of the import task
    definition only, passing only that task's roles.
  - The permission boundary (`bootstrap.yml`) already allows this, so no manual AWS setup step is needed.
- **The machine's own SQL Server** takes no connections from outside the task. Its password comes from a secret the stack generates.
- **The machine's network:** public IP, no inbound rules, and the database's security group admits it on 1433.
- **Logs** (CloudWatch) carry only job ids, stages and timings. Warnings and record numbers stay in the job record.

### 6.13 Code shape

- The importer becomes a library inside the same project. Its entry point takes the source and target, the organization, a
  progress callback and a cancellation token, and returns the report as data. The command-line program becomes a thin wrapper, so
  `LEGACY_MIGRATION.md`'s commands keep working.
- The app image includes the importer. The machine runs the image with a start command that takes the job id.
- Locally, docker compose gets an import-machine service (a profile) that picks up waiting jobs. The whole console flow can then be
  tried on the Mac, with uploads going through the app when there is no S3. The AWS start-per-job path and the local polling path
  share all other code **(my call; the builder may choose a different local trigger)**.
- The setup stage reuses the read-only machinery: a separate flag on the organization, which the same write guard and the same
  "writable organizations" filter for automatic jobs (`Writable()`, used by `PmGenerator`) read.

## 7. Testing and acceptance

- Tests first for every behaviour, as in earlier releases.
- **CI (no customer data):** a small **synthetic 4CSQL database** built by a script in the tests, covering every table the importer
  reads. It covers:
  - check and import;
  - the re-run-after-failure rule (stop part-way, run again, compare with a clean run);
  - the setup stage: clients can't write, automatic jobs wait, the client's own import is refused, Go live makes one work order per
    overdue schedule, and 4CSQL imports are refused after Go live;
  - the first-import "no work data" rule, the room check and the night window;
  - one activity line per import;
  - the background deletion (interrupted and resumed, then the same deletion record as today);
  - the Excel path from the console.
- **On the Mac:**
  - the real EGA, KandilGlass and MEG backups through the whole console flow, with the machine in Docker;
  - MEG's organization size measured before and after compression;
  - MEG's import time on a 2 vCPU / 8 GB limit;
  - another organization saving work orders while MEG imports, with no waits;
  - a MEG-size organization deleted while another organization keeps saving.
- **On AWS, before the first client:**
  - a throwaway trial organization, with EGA's backup uploaded, checked, imported by day (small), set live, deleted and purged;
  - MEG checked by day and imported into a throwaway organization in the night window, which is then deleted. Its real run time
    on production's database server goes into `LEGACY_MIGRATION.md`;
  - the database size reading before and after.
- The MEG stock-balance question (`LEGACY_MIGRATION.md`) stays a question for that client before cut-over. The report shows it as a
  warning, as today.

## 8. Release

- `scripts/release.sh 0.29.7` with `RELEASE_DRIVE_DIR` set to the `00 Development` folder; the owner pushes from GitHub Desktop.
  No push, merge or release without the owner's OK.
- Docs:
  - `LEGACY_MIGRATION.md`: the console path, the setup stage, re-runs, sizes and times;
  - `CLIENT_CONSOLE.md`: Data import, Go live, background deletion;
  - `DEPLOY_AWS.md`: imports bucket, import machine, cost;
  - `SECURITY_AND_BACKUPS.md`: compression and the limit next to the 10 GB cap;
  - CHANGELOG.
- 0.30.0 rebases onto main after this merges.

## 9. Left to the builder

- Names, endpoints, the job record's shape (a new 4CSQL job record or the existing `ImportJob` extended), and the one migration.
- How the size is measured on the machine, and how progress is reported (stage names, counts).
- How the app starts the machine (ECS RunTask with the job id) and the local polling variant. What the machine does if a deploy
  changes the database while it runs.
- How a waiting large import is started when the night window opens (the existing hourly or daily job loop is fine).
- Batch sizes for the importer's transactions and for the background deletion.
- How Go live makes one work order per overdue schedule, within the PM generator's existing rules.
- The pinned SQL Server image version and whether to mirror it into ECR.
- Exact wording of console texts and e-mails (English), and of the client-facing banner and history lines (English and Arabic).
- Splitting into tasks. The console screens follow the Control Room design (0.29.3).

## 10. Calls made in this document, for the owner to check

1. Owners only start, stop, upload and press Go live; Support only watches.
2. Backup kept 7 days, never copied to Ireland, at most 15 GB.
3. One check or import at a time across all clients.
4. A first 4CSQL import needs an organization with no work data; later ones need it to be still being set up.
5. During setup the client can look but not change anything, and the client's own Settings › Import is refused.
6. At Go live, each overdue PM schedule gets one work order, not one per missed occurrence.
7. Night window 22:00–06:00 Cairo time, and "large" means above 200 MB, all settings; a large import running at 06:00 carries on.
8. A re-run finishes a stopped or failed import; "delete and start again" is no longer needed.
9. One activity line per 4CSQL import instead of one per record.
10. Limit of 9 GB, checked before each import.
11. Deletion from the console runs in the background in small steps (Deleting…), and resumes after a restart.
12. Client administrators see 4CSQL imports (not checks) in their import history.
13. The Owner who started a run gets an e-mail when it ends.
14. Attachments are left for a later release.
