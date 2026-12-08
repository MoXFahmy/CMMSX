# CMX: 4CSQL shadow sync, first client OFOQ Midar (design)

Status: approved by the owner on 8 Dec 2026. Branch `feature/shadow-sync`, cut from main 8a1b47f4 (Release v0.43.0).
Release number: the owner's call (it does not belong inside 0.44.x, which is Help 2 and its fix release).

## Why

CWorks hosts its 4CSQL clients on AWS: each client uses 4CSQL over RDP, with the application and its SQL Server database on AWS.
The owner wants to move these clients to CMX **without a one-day switch**. For a few months each client keeps doing its real work in
4CSQL while CMX shows the same, current data. People learn CMX on their own data, and the owner and the client can see that the
numbers match. Then 4CSQL is switched off.

The owner asked for "CMX and 4CSQL on the same live database". CMX keeps every client in one database of its own, laid out
differently, so it cannot sit on 4CSQL's tables. The way to meet the wish is a **link**: CMX reads the client's live 4CSQL database
and keeps its own copy in step.

The first client is **OFOQ Midar**, which is small: a water station and an irrigation station (asset lists and about 20 PM checklists
in Drive `01 CMMS/00 4C/00 Projects/00 ElOfoq - Midar`).

This changes one decision from 30 Nov 2026 (0.29.7, D2: "rehearse then switch, no top-up imports"). It changes it **only for clients
in shadow mode**: the rehearse-then-switch path stays as it is.

## Goals

1. A client's CMX organization follows its live 4CSQL database: once every night, and when an Owner presses **Sync now**.
2. After a sync, everything that came from 4CSQL matches 4CSQL as it was read. That covers new records, changed records and records
   deleted in 4CSQL, including work order details (labour, costs, tasks, notes, status history, step results) and the stock ledger.
3. CMX never writes to the client's 4CSQL database or server. It reads with a login that can only read.
4. In shadow mode the client's people sign in to CMX and look: browse, print, export, run reports, and use the phone app to look.
   They change nothing. This is the existing setup stage.
5. People can practise changing things in a separate **practice copy**.
6. Each sync shows a **comparison**: per kind of record, how many 4CSQL has and how many CMX has, and whether they match.
7. On switch day: one last sync, **Go live**, and the link is removed.

## Non-goals

- Writing back to 4CSQL, or working in both systems.
- Attachments. 4CSQL keeps `C:\` links, not files (as in 0.29.7). On hosted clients those files may sit on the RDP server, so a
  later release could bring them; not this one.
- Logins and passwords. People are invited to CMX again, as today.
- Switching off the RDP server or its EC2 machine. That is CWorks operations, outside CMX; the runbook says when.
- Setting up the network link for every future client automatically. OFOQ Midar comes first; the steps are written down so the next
  client repeats them.

## Anti-goals (a failure even if the feature works)

- Slowing down or blocking the client's 4CSQL while people work in it.
- A glitch, such as a table that fails to read or a timeout, deleting the client's data in CMX.
- The 4CSQL SQL Server port opened to the internet, or the link's password visible anywhere after it is saved.
- CMX creating PM work orders, reminders or e-mails while 4CSQL is still the master. That would give the client double work orders.
- A sync changing or removing anything that did not come from 4CSQL: people's accounts, invitations, roles, site access and
  settings. The one exception is terminology (what the client calls a site, a location or an asset), which follows 4CSQL's labels.
- The practice copy e-mailing or notifying the client's real people or suppliers.
- A phone change made during shadow mode replayed on switch day, which would double work already entered in 4CSQL.
- Other clients slowed down by syncs.

## Constraints (facts from the code and the live stack)

- **CMX's database:** one RDS SQL Server Express database (db.t3.micro, 20 GB) for every client, with a 9 GB limit for imports
  (`Import:DatabaseLimitMb`). The stack runs in London (eu-west-2), AWS account 514336067871, VPC `10.60.0.0/16` (`infra/aws/cmms.yml`
  parameter `VpcCidr`).
- **The import machine** (0.29.7) is a short-lived Fargate task: the app's image run as `legacy-import --job <id>`, next to a SQL Server
  2022 Express container of its own. It runs in the **public** subnets with a public IP (`Import__Subnets`, `AssignPublicIp: ENABLED`).
  Its security group `ImportMachineSecurityGroup` allows no inbound traffic and all outbound traffic. It reports progress through its
  job's row (`LegacyImportJob`) in the live database.
- **Jobs:** one check or import runs at a time, across all clients. An import whose check measured more than 200 MB waits for the
  night window (22:00–06:00 Cairo). A run is stopped after 8 hours. `LegacyImportRules.CanImport` decides whether an import may start:
  the backup's check passed; the client is active and writable; it is not live; it is being set up or holds no work data; and the
  database has room.
- **The importer** (`FourC.Cmms.Migration.LegacyImporter`) is a library. It takes a `SqlConnection` to a 4CSQL database, so a live
  database works as a source just like a restored backup. It reads in several passes: structure first (`Legacy.LoadAsync`), then
  work (`LoadWorkAsync`), PM steps streamed (`StreamStepsAsync`), then materials (`LoadMaterialsAsync`). Every imported record carries
  a `LegacyRef` (its 4CSQL key). On a second run:
  - Top-level records (sites, locations, assets, people, requests, work orders, PM schedules, parts and so on) are **updated**.
  - Work order details are **only added**: "A detail already there is neither created nor updated" (`WorkImport.cs`). Labour
    corrected in 4CSQL does not change in CMX.
  - Direct costs have no 4CSQL key and come across all together, **only if the work order has no costs yet**. A cost added later
    to a work order that already has costs never arrives.
  - Notes become one comment per work order, **added once** and never updated.
  - Stock ledger rows that were already imported are skipped. Balances are worked out again from the ledger.
  - Records deleted in 4CSQL **stay** in CMX.
- **The setup stage** (`Tenant.SetupSince`, 0.29.7) already gives look-only access: people sign in, look, print and export. Phone
  changes wait in the queue. Automatic jobs that change data wait (PM work orders, reminders, overdue e-mails, contract renewals).
  Only the console imports into the organization. **Go live** ends the stage, creates one work order for each PM schedule that fell
  due during setup, and refuses further 4CSQL imports.
- **The 4CSQL server itself** has not been seen yet: both AWS connections in the design session were signed out, and the Mac has no
  AWS command-line tool. 4CSQL runs on SQL Server; the importer works with schemas 6.6x–6.108.

## Approaches

Considered with the owner on 8 Dec 2026:

- **A. Shadow copy, then switch (chosen by the owner).** 4CSQL stays the master. CMX copies from the live 4CSQL database every night
  and on demand, and stays look-only. There is a separate practice copy for trying changes. On switch day: last sync, then Go live.
  Nothing writes to the client's data; it builds on the importer that already brought EGA, KandilGlass and MEG across. About one
  release of work.
- **B. Hand over one job at a time.** For example, technicians close work orders in CMX while the office stays on 4CSQL, and CMX
  writes back into 4CSQL. People start real work in CMX sooner. But CMX would have to write into 4CSQL's tables and copy 4CSQL's
  rules (numbering, statuses, stock balances) without its code, putting the client's live data at risk. Several releases of work.
- **C. Switch in one weekend.** This is the 0.29.7 rehearse-then-switch path. Nothing to build, but there are no months side by side.
- **Two-way sync** with both systems open for work was dropped: both would create PM work orders and move stock. It is the riskiest
  and largest option.

Two "how" calls inside A (my calls):

- **Read the live database over a private network** (chosen), rather than have each 4CSQL server push a nightly backup file to S3.
  The backup route would reuse the 0.29.7 pipeline unchanged. But it needs a scheduled job and AWS credentials on every 4CSQL server,
  and "Sync now" could not trigger it. It stays the fallback if no private network path is possible for a client.
- **Update records in place by their 4CSQL key** (chosen), rather than wipe the organization and import again each night. Wiping is
  simpler, but record ids would change every night. That breaks printed QR labels, links people saved, the phone's copy, and people
  whose accounts are tied to workforce records.

## The design

### 1. The live link (one per client)

- On the client's page in the console, **Data import** gets a **Live 4CSQL link** part, for Owners only. It holds the server address,
  port, database name, login and password.
  - Saving stores them in AWS Secrets Manager, one secret per client (`cmms/legacy-link/<organization id>`). The password is never
    shown again.
  - Support sees that a link exists and when it was last used, not its details.
- **Test link** asks the import machine to connect, confirm that the database is 4CSQL (it has `workorders` and `assets`), and
  report the 4CSQL version and the database's size. The machine runs the test because only the machine's network reaches the 4CSQL
  server; the app's own task does not.
- **The login** is a SQL Server login that can only read the 4CSQL database (`db_datareader` there, nothing else). It is created once
  on the client's SQL Server. That is a change to the client's server, so it is done with the owner's OK. The connection is encrypted.
- **The network path** is private: the import machine reaches the 4CSQL SQL Server through a peered VPC, a shared VPC or PrivateLink,
  depending on where the server is (decided after looking, see *Rollout*).
  - The 4CSQL server's security group allows port 1433 only from the import machine (its security group, or the CMX VPC range).
  - Port 1433 is never opened to the internet.
  - The infrastructure change is written so the next client repeats it, either as `cmms.yml` parameters or as a `setup.sh` step.
- Removing the link deletes the secret. Deleting the client deletes it too.

### 2. A check from the link

**Check** takes the link as its source exactly as it takes a backup. The machine connects, imports into an empty CMX database of its
own, measures the room the data takes, and writes the report. Nothing is written to the client's organization. The first import from
the link needs a passed check of the link, as an import from a backup needs a passed check of that backup.

### 3. Shadow mode

- **Start shadow sync** (Owner) needs a saved link, a passed check of it, and the existing rule: the client is being set up or holds
  no work data. It runs the first import (at night if the check measured more than 200 MB). That import puts the organization into
  the setup stage, as today. Shadow mode is the setup stage plus a sync schedule.
- **The banner** in shadow mode reads: "Your data is copied from 4CSQL every night (last copy: <date and time>). Keep working in
  4CSQL; changes open in CMX on switch day." In English and Arabic; the owner checks the Arabic.
- **Every night**, each shadow client gets one sync in the night window. Syncs queue behind other checks and imports, one at a time.
- **Sync now** (Owner) queues a sync straight away. The large-import rule still applies: if the last check measured more than 200 MB,
  the sync waits for the night.
- **E-mail** goes to the Owner who started shadow mode only when syncs fail **two nights in a row**. A nightly "done" e-mail would be
  noise (my call).
- **The client's administrators** see the last sync's time and report in Settings › Import. They cannot start a sync (my call).
- **Stop shadow sync** (Owner) ends the schedule. The organization stays in setup with the data of the last sync.

**What people can do in shadow mode** (it lasts months, not a weekend, so a few setup-stage rules change for shadow organizations only;
my calls, made from the anti-goals):

- **The phone app is look-only.** In the setup stage today, a phone change is paused and queued (`web/src/tech/api.ts`, the 423
  "setup" answer), then sent after Go live. Over months that queue would replay work already entered in 4CSQL. In shadow mode:
  - the server answers a phone change with a shadow refusal of its own;
  - the phone refuses the change at once, saying "Changes open in CMX on switch day. Keep working in 4CSQL for now.", and queues
    nothing;
  - the builder confirms what older phone app versions do with that answer.
- **The client's administrators manage their own people.** They can invite people, change roles and site access, and manage devices
  and their own notification settings, so CWorks does not have to visit for every new user. This needs a shadow-mode exception list
  next to `SubscriptionGate.Allowed`. Everything else stays look-only. A sync never touches these records, because they carry no
  4CSQL key. If linking a person's account to an imported workforce record changes that record, the sync keeps the link.
- **CWorks adds no data of its own.** 4CSQL is the only source while it is the master. For shadow organizations the console refuses
  Excel workbooks, and support visits cannot change work data. Missing data goes into 4CSQL and comes across with the next sync.
  Otherwise an Excel record with the same code as a 4CSQL record would be taken over by the importer, and the comparison would never
  match.

### 4. What a sync does (the importer's mirror mode)

A sync runs the importer against the link with **mirror** on. Mirror is used only for shadow syncs; the first import is a normal
import.

- New records are added and changed records are updated, as today.
- **Work order details are mirrored**: labour, tasks, status changes, the notes comment, assignees, direct costs, step results and a
  round's assets. Each is added, updated or removed so that it matches 4CSQL.
  - Direct costs have no 4CSQL key, so a work order's costs are replaced together whenever 4CSQL's set differs from CMX's.
  - The notes comment is updated in place.
- **The stock ledger is mirrored**, and balances are worked out again from it, as today.
- **Records deleted in 4CSQL are removed** from CMX the way CMX normally deletes them, for every kind of record that carries a 4CSQL
  key.
- **Only records with a 4CSQL key (`LegacyRef`) are ever changed or removed by a sync.** Everything else is left alone.
- **The removal guard.** For one kind of record, a sync removes nothing when any of these holds:
  - its 4CSQL query was skipped or failed;
  - 4CSQL returned no rows while CMX holds some;
  - the removals would come to more than 10 % of that kind and more than 20 records.

  In those cases the report says what was held back and why. The Owner can press **Sync now and apply removals** to let them through
  once.
- **PM:** schedules take their next due dates and counters from 4CSQL. CMX creates no PM work orders, because the organization is in
  setup.
- **Reading 4CSQL:**
  - When the 4CSQL database already allows snapshot isolation, the reads run in one snapshot transaction, so the copy is consistent.
  - Otherwise they are ordinary reads at night. A record that changes during a sync is put right by the next one.
  - CMX does not change the 4CSQL database's settings.

### 5. The sync report and the comparison

- Each sync keeps the existing report (created and updated counts, warnings, time) and adds **removed** counts and anything the
  removal guard held back.
- It adds a **comparison** table. For each of sites, locations, assets, people, requests, work orders (all and open), PM schedules,
  parts, total stock on hand, suppliers and purchase orders, it shows:
  - how many 4CSQL has, counted from the rows the importer is meant to bring;
  - how many CMX has, counted from the records with a 4CSQL key;
  - whether they match.
- **Stock on hand** is compared against 4CSQL's own stored balance per part (`stockcode.StockBalance`), not against its ledger. The
  importer works CMX's balances out from the ledger, so a ledger comparison would always match and prove nothing. 4CSQL's stored
  balance can disagree with its own history (MEG's open question). Parts that differ are listed with both figures and the ledger's
  total. The stock row is a warning, not a switch-day blocker; every other row must match on switch day (my call).
- The report shows on the client's page in the console and in the client's Settings › Import. The last 30 syncs are kept (my call).

### 6. The practice copy

- A Trial client named "<client> (practice)", made with the existing **New client**. It is imported once from the same link:
  **Use the link of** another client, so the secret is shared rather than typed again.
- Then the Owner presses **Go live** on the trial, so people can change things freely.
- To refresh it, delete the trial (the existing background delete) and import again.
- **The practice copy sends nothing outside CMX** (my call). It is marked as practice, and a practice organization sends no e-mail
  (no reminders, no overdue notices, no purchase orders to suppliers, whose addresses come from 4CSQL) and no phone push. PM work
  orders and in-app notifications still happen inside it, because that is part of what people practise. Its banner reads "Practice
  copy: nothing here is real, and nothing is sent to anyone."
- The new pieces are "use another client's link" and the practice mark.
- Whether one person can be invited to both organizations with the same e-mail is for the builder to confirm. If not, the practice
  copy uses separate invitations.

### 7. Switch day

1. Agree a date with the client.
2. CWorks stops entries in 4CSQL by setting the 4CSQL database read-only or disabling its logins. This is a runbook step, done
   outside CMX.
3. **Final sync**: a Sync now with mirror on, allowed at any hour.
4. Check that the comparison matches.
5. Press **Go live** (existing). It ends the setup stage and creates one work order for each PM schedule due since the last sync.
6. Go live **removes the link** by itself: the schedule stops and the secret is deleted.
7. Keep 4CSQL read-only for reference for some weeks, then switch it off (CWorks operations, in the runbook).

### 8. Security and audit

- **The operator log** records: link saved, changed, tested and removed; shadow sync started and stopped; Sync now; final sync;
  removals let through.
- **Access to the secrets:**
  - The import machine's role may read only `cmms/legacy-link/*` secrets.
  - The app's role may create, change and delete them.
  - The builder sets the exact permissions.
- **Logs:** the machine's log carries the job's id, stages, timings and counts only (as today). It never carries the server address
  or the login.

### 9. Limits

- **One job at a time.** All shadow clients' syncs must fit in the night. OFOQ Midar takes about a minute; a MEG-size client takes
  about 12 minutes or more. Dozens of small clients fit.
- **Room:** the 9 GB limit is unchanged.
- **Failed syncs:** if the 4CSQL server is down, the sync fails and the next night tries again. The Owner gets an e-mail after two
  failures in a row.

## Rollout for OFOQ Midar

1. Reconnect AWS access, then look, read-only, at OFOQ Midar's 4CSQL server. Find out:
   - which account, region and VPC it is in;
   - whether it is EC2 in a VPC or something outside a VPC, such as Lightsail;
   - whether its address range overlaps CMX's `10.60.0.0/16`;
   - its SQL Server version and edition, and whether that version accepts TLS 1.2 from the Linux client;
   - the database's size, the 4CSQL version, and whether snapshot isolation is on.

   **The build plan is written after this step**, so it plans one network path, not every possible one.

   **Found on 8 Dec 2026 (read-only look through the AWS connector):**
   - The 4CSQL servers are in **CMX's own account** (514336067871) and **region** (London, eu-west-2), in the account's default VPC
     `vpc-e19d0489`, `172.31.0.0/16`. That does not overlap CMX's `10.60.0.0/16`, and there is no peering yet. So the private path is
     **VPC peering in the same account and region**: it is simple, and security groups can name each other across it.
   - The 4CSQL databases are on one shared Windows EC2 machine, **"Database Server"** (`i-08cf14c6b2b12c373`, t2.medium, private IP
     `172.31.27.254`). It has been running since June 2023, so the scheduler that starts the RDP servers each morning at 06:00 Cairo
     does not stop it at night. The RDP servers are "Alfa WS 2019", "Dorra WS2019 new" and "MEG-WS2019". There is no machine
     named after OFOQ Midar, so its database is presumably on the Database Server too.
   - The Database Server's security group `sg-00441677c9abf2f78` ("launch-wizard-2") allows port 1433 only from `172.31.16.0/20`,
     `18.134.232.84/32` (Alfa WS 2019's public IP) and `18.170.221.133/32` (not identified). The default VPC's subnets use its main
     route table `rtb-153c767d`. CMX's import machine runs in CMX's `PublicRouteTable` subnets.
   - **Not visible from AWS:** the database's name, its size, the SQL Server version and edition, and whether snapshot isolation is
     on. These servers have no SSM agent, and port 1433 is not reachable from outside. **Test link** reports these facts; the owner
     can also read them in SQL Server Management Studio.
   - Noticed in passing, outside this design: the AWS connector is signed in as the account's root user; port 3389 (RDP) is open to
     the whole internet on the Database Server and the RDP servers; the Database Server's disks are not encrypted.
2. Choose the network path. The owner approves the infrastructure change before it is made. If no private path is possible, the
   backup-file fallback (see *Approaches*) comes back to the owner as a decision before it is built.
3. Create the read-only login on the client's SQL Server, with the owner's OK.
4. Build, test and release the feature.
5. In the console: create OFOQ Midar's client, save and test the link, check, start the shadow sync.
6. Invite OFOQ Midar's people. Make the practice copy.
7. Watch the nightly reports for some weeks.
8. Switch day (section 7).

## Left to the builder

- The exact network setup once the server has been seen, and how the link test runs (for example a new kind of machine job).
- Where the link and shadow-mode fields live (on `Tenant`, or a new entity), and a "Sync" kind of job.
- The mirror algorithm for each detail table, batch sizes, and speed on a MEG-size client.
- The room rule for syncs: no new check each night, but a guard on growth.
- Tests on a synthetic 4CSQL database changed between syncs: every kind added, changed and deleted; the removal guard; a failed read.

## Calls made for the owner (check these while reading)

1. Read the live database over a private network; a nightly backup file pushed to S3 is only the fallback.
2. Update records in place by their 4CSQL key, never wipe and re-import (record ids, QR labels and links stay the same).
3. Removal guard: nothing of a kind is removed when its read failed or returned nothing, or when more than 10 % and more than
   20 records would go. **Sync now and apply removals** lets them through once.
4. E-mail only after two failed nights in a row; client administrators see syncs but cannot start one.
5. The phone app is look-only in shadow mode and queues nothing.
6. Client administrators may manage people, roles, site access, devices and their own notifications during shadow mode.
7. CWorks adds no data of its own in shadow mode: no Excel workbooks, no support-visit edits to work data.
8. The practice copy sends no e-mail and no phone push to anyone.
9. Stock is compared with 4CSQL's stored balances; a stock difference warns but does not block switch day.
10. The last 30 sync reports are kept.
11. The build plan is written after OFOQ Midar's server has been looked at.
