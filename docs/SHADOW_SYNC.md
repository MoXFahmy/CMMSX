# 4CSQL shadow sync (0.45.0)

For CWorks operators. Shadow sync lets a client keep doing its real work in 4CSQL for weeks or months while CMX shows the same, current
data, so people learn CMX on their own data. On switch day CWorks does one last copy and the client moves over. The design is
[docs/superpowers/specs/2026-12-08-4csql-shadow-sync-design.md](superpowers/specs/2026-12-08-4csql-shadow-sync-design.md); the one-off
move from a backup file, which this builds on, is [LEGACY_MIGRATION.md](LEGACY_MIGRATION.md); the screens are in
[CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#data-import).

## What it is, and what it is not

**It is** a copy kept in step. CMX reads the client's **live** 4CSQL database over a private network with a login that can only read, once
every night and whenever an Owner presses **Sync now**, and brings its own records in line:

- New records are added, changed records are updated, and records deleted in 4CSQL are removed from CMX (behind the removal guard,
  below). A work order's labour, costs, tasks, notes, status history, step results and assignees follow 4CSQL too, and so does the stock
  ledger. Record ids stay the same from night to night, so printed QR labels, saved links and the phone's copy keep working.
- Each sync ends with a **comparison**: per kind of record, how many 4CSQL has and how many CMX has.
- The client's people sign in to CMX and **look**: browse, print, export, run reports and use the phone app to look. They change
  nothing (they may manage their own people, see below). A separate **practice copy** is where they try changing things.

**It is not:**

- Writing back to 4CSQL, or working in both systems. 4CSQL stays the master until switch day. CMX never changes the 4CSQL database, its
  tables or its settings.
- A way to add data in CMX. In a shadow client CWorks adds no data of its own: the console refuses Excel workbooks and a support visit
  cannot change work data. Missing data goes into 4CSQL and arrives with the next sync.
- A copy of everything. Attachments (4CSQL keeps only `C:\` links), and people's 4CSQL logins and passwords, do not come across
  (see [LEGACY_MIGRATION.md](LEGACY_MIGRATION.md#what-does-not-come-across)): people are invited to CMX as usual.
- Automatic for PM. CMX makes no PM work orders, reminders or e-mails for a shadow client while 4CSQL is the master: schedules take their
  next due dates and counters from 4CSQL, and **Go live** makes one work order for each schedule that fell due.

The whole path, in the order you do it:

1. The network path (once, with the owner's approval of the infrastructure change).
2. The read-only login on the client's SQL Server (with the owner's OK).
3. In the console: create the client, save and test the link, check the data, start shadow sync.
4. Invite the client's people. Make the practice copy.
5. Watch the nightly reports for some weeks.
6. Switch day.

Only an **Owner** (a CWorks operator with the Owner role) saves, tests or removes a link, checks, starts, syncs, stops or goes live.
**Support** sees that a link is saved and when it was last used, never its details, and sees the syncs and their reports.

## 1. The network

The 4CSQL database servers CWorks hosts are in the same AWS account and Region as CMX, and CMX reaches a server through a **VPC peering**. It is
switched on by four repository variables, `CMMS_LEGACY_VPC_ID`, `CMMS_LEGACY_VPC_CIDR`, `CMMS_LEGACY_ROUTE_TABLE_ID` and
`CMMS_LEGACY_SQL_SG_ID`, all four or none. What they are, what the next deploy creates from them and how to check it are in
[DEPLOY_AWS.md](DEPLOY_AWS.md#4csql-shadow-sync-0450); this page does not repeat that.

Three things to know besides the variables:

- **Port 1433 is reached only from the import machine.** The deploy adds one inbound rule to the 4CSQL server's security group, TCP 1433
  from the import machine's group and nothing else. Never open 1433 to the internet.
- **The server's own firewall must allow it too.** The Windows firewall on the 4CSQL server (and any network ACL) must allow TCP 1433
  from CMX's network, `10.60.0.0/16`. That is not part of the CMX stack: CWorks' server administrator adds it on the server, with the
  owner's OK. Without it Test link says "The 4CSQL server didn't answer."
- **Do not change the route or the rule by hand.** The route to the 4CSQL range and the rule on the server's group are written into
  resources outside the CMX stack (the 4CSQL VPC's route table and the server's security group). A manual change there causes drift,
  and the deploy fails if a route to that range already exists. Change them only by changing the variables and deploying.

The server's SQL Server must also listen on TCP (on the port you will type into the link, 1433 unless changed) and be able to make an
encrypted connection with **TLS 1.2**. CMX always connects encrypted, and trusts the server's own certificate because the path is private.

## 2. The read-only login

CMX reads with a SQL Server login that can only read, one per client, named `cmx_shadow_<client>`. It is created **once**, by CWorks'
server administrator, **with the owner's OK**. It is a change to the client's server, so CMX never makes it. CMX itself never changes the
4CSQL database or its settings.

Run this on the client's SQL Server (replace `<client>` and `<4CSQL database>`; use a strong password of 20 or more characters and keep
it out of chat, e-mail and this repository):

```sql
USE [master];
CREATE LOGIN [cmx_shadow_<client>]
    WITH PASSWORD = N'<strong password, 20+ characters>',
         CHECK_POLICY = ON, CHECK_EXPIRATION = OFF,
         DEFAULT_DATABASE = [<4CSQL database>];
DENY VIEW ANY DATABASE TO [cmx_shadow_<client>];

USE [<4CSQL database>];
CREATE USER [cmx_shadow_<client>] FOR LOGIN [cmx_shadow_<client>];
ALTER ROLE [db_datareader] ADD MEMBER [cmx_shadow_<client>];
ALTER ROLE [db_denydatawriter] ADD MEMBER [cmx_shadow_<client>];
```

On servers older than SQL Server 2012 (no `ALTER ROLE ... ADD MEMBER`), use this for the last two lines:

```sql
EXEC sp_addrolemember N'db_datareader', N'cmx_shadow_<client>';
EXEC sp_addrolemember N'db_denydatawriter', N'cmx_shadow_<client>';
```

Why this form: `DENY VIEW ANY DATABASE` hides other clients' database names from the login on a shared server, and `db_denydatawriter`
makes writing impossible even if someone later grants the login more. `CHECK_EXPIRATION = OFF` keeps the password from expiring in the
middle of a sync schedule.

**Check it** before saving it in CMX, still on the client's server, **in the 4CSQL database** (the `USE` line matters: in `master` the login has no user and the check can show 0 falsely):

```sql
USE [<4CSQL database>];
EXECUTE AS LOGIN = N'cmx_shadow_<client>';
SELECT IS_SRVROLEMEMBER('sysadmin'),
       HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'INSERT'),
       HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'UPDATE'),
       HAS_PERMS_BY_NAME(DB_NAME(), 'DATABASE', 'DELETE');
REVERT;
```

All four numbers must be **0**. These are the same four checks **Test link** makes, so a login that passes here passes there.

**CMX refuses any login that can write.** Test link, a check, an import and every sync all run those four checks before reading. If any is 1
(a `sysadmin`, or a login that may insert, update or delete) the job ends with "This login can change the 4CSQL database. Use a login that
can only read (db_datareader)." and nothing is read. Never save `sa` or an application login.

## 3. Save and test the link

In the console, open the client, **Data import**, **Live link** (an Owner sees the form):

1. Enter the server's address, the port (1433 when you leave it), the database's name, the login and the password. **Save**. They go
   straight into a secret in AWS Secrets Manager (`cmms/legacy-link/<organization id>`); nothing about the link is kept in the database
   or shown again, in the console, an answer, a log or an e-mail.
2. **The password is typed again on every save.** The console never holds it, so any change to the link, even to one field, needs the
   password again. The field's hint says "Saved. Type it again with any change."
3. **Test link.** The import machine connects (only its network reaches the 4CSQL server), confirms the database is 4CSQL (it has the
   `workorders` and `assets` tables) and reports, to Owners only: SQL Server's version and edition, the database's name and size, the
   4CSQL version, and whether snapshot isolation is on (see *Reading 4CSQL*).

A change to the link, or a new link, needs a **new check** (below): a check older than the link's last save does not count.
While shadow sync is on, the link can be saved again with a **new login or password**, for example after the 4CSQL login's password was
changed (this is the fix for "4CSQL refused the login…" during nightly syncs). The next sync uses it; run **Test link** after saving. A save that
points the link at **another server, port or database** is refused with "While shadow sync is on, the link can take a new login or password, not
another server or database. Stop shadow sync first." Nothing is saved or logged then. CMX tells the two apart without reading the saved details
back: each save keeps a keyed hash of the server, port and database (never the details themselves, and never shown), and a server or database
that differs only in capital letters or spaces at either end counts as the same. The link cannot be removed until shadow sync is stopped, and a
client in shadow sync cannot **Use the link of** another client ("Stop shadow sync first.").

### What the link's messages mean

Every failure to open the link shows one of these fixed texts. What SQL Server or the network said is never shown or logged, because it
can name the server, the login or the database.

| Text | What to look at |
|---|---|
| The 4CSQL server didn't answer. Check the network path and that SQL Server is running. | The four variables and the deploy; the Windows firewall on the server (TCP 1433 from `10.60.0.0/16`); SQL Server running and listening on that port; the address and port typed in the link. |
| 4CSQL refused the login. Check the login and password saved in the link. | The login name and password (type both again); the login exists, is enabled and has a user in the 4CSQL database. |
| The 4CSQL server's SQL Server can't make an encrypted connection with TLS 1.2. Update SQL Server on that server first. | The server's SQL Server version, and that TLS 1.2 is enabled on that server. CWorks' server administrator updates it. |
| This login can change the 4CSQL database. Use a login that can only read (db_datareader). | The login is not the one in section 2: redo section 2 and its check. |
| This backup doesn't look like a 4CSQL database. | The database name: it has no `workorders` and `assets` tables. |
| The live link was removed. | The link or its secret is gone (it was removed while a job waited). Save the link again. |
| The link's saved details couldn't be read. Save the link again. | Secrets Manager refused or failed the read. The server log has its own words ("the link's secret couldn't be read"); check that the app's role may read `cmms/legacy-link/*` ([DEPLOY_AWS.md](DEPLOY_AWS.md#4csql-shadow-sync-0450)), then save the link again. |

A link lost **during** a sync (the server went down mid-run) ends that sync with "The 4CSQL server didn't answer…". Nothing is removed
from CMX, because removals only run after every read finished. The next night tries again.

## 4. Check the data from the link

In **Move from 4CSQL** choose **Live link**, then **Check**. The check reads the live database into an empty database of the import
machine's own, measures the room the data takes, and writes a report. **Nothing is written to the client's organization.** It needs only a
saved link. Running **Test link** first is good practice: it finds a wrong login or a closed network path in seconds. **Start shadow sync**
(section 5) is the step that needs a check of the link that passed.

- The result is the same as for a backup: the size measured and the report's warnings. A check that measures more than **200 MB** makes
  the first import and any later sync wait for the night window (**22:00 to 06:00 Cairo time**); a **Final sync** is the one exception.
- Starting shadow sync needs a **Done** check of this link made at or after the link was last saved ("Check the data from the live link
  first." otherwise).
- A check from the link is allowed at any time, also while shadow sync is on, because it does not touch the organization. A check or an
  import **from a backup** is refused while shadow sync is on ("Stop shadow sync first."), and an import from the link is refused ("Use
  Sync now.").

Set the client's **time zone** in CMX before you start shadow sync. A mirrored due time takes the organization's zone when it is first given, and a later change of zone does not re-derive it until its date changes.

## 5. Start shadow sync

**Start shadow sync** (an Owner) needs: a link of the client's own (not a shared one), a passed check of it, and the usual rule for a
first import: the client is active, not read-only, not live, and holds no work data yet or is being set up, with room under the 9 GB
limit. It queues the **first import** from the link, at night if the check measured more than 200 MB. That import puts the organization
into the **setup stage**, which is what shadow mode is: the setup stage plus a sync schedule (see
[LEGACY_MIGRATION.md](LEGACY_MIGRATION.md#the-setup-stage-and-go-live)). The Owner who pressed it is the person e-mailed if syncs keep
failing. A practice copy cannot start shadow sync ("A practice copy can't run shadow sync.").

While it is on:

- **Every night** the scheduler queues one sync for each shadow client, in the night window. A client with a check or import already open
  is skipped and tried again at the next pass inside the window. One job runs at a time across all clients, so all clients' syncs have to fit
  in the night. A small client such as OFOQ Midar takes about a minute; a MEG-size client takes about 12 minutes or more.
- **Sync now** (an Owner) queues a sync straight away. A large link still waits for the night.
- **Sync now and apply removals** is the same, and also lets this one sync through two holds (below).
- **Final sync** runs at any hour, whatever the link's size, for switch day.
- **Stop shadow sync** ends the schedule and stops a sync still waiting; one already running goes on. Everything stays: the copied data,
  the setup stage and the link.
- A sync needs room: the database's used size plus the larger of 50 MB and a tenth of the last check's size must fit under the limit.
- The console lists the **newest 30 syncs**, and separately the newest 20 checks, imports and link tests. The history keeps 30 syncs; older ones are
  deleted after the night's announcement.
- **E-mail.** A sync does not e-mail per job (no "done" mail each night). When syncs fail two nights in a row, the Owner who started
  shadow sync gets **one** e-mail for that streak; the next one comes only after a sync has succeeded and failed twice again.

### Reading 4CSQL

- When the 4CSQL database already allows **snapshot isolation**, the reads run in one snapshot transaction, so the copy is consistent
  and reading cannot hold up the people working in 4CSQL. Test link tells you whether it is on.
- Otherwise the reads are ordinary reads, run at night, and a record that changes during a sync is put right by the next one. Switching
  snapshot isolation on is a change to the client's database, so it is CWorks' server administrator's call with the owner's OK; CMX never
  switches it.
- Large links sync at night for this reason as well: a **Sync now** in office hours on a large link is queued for the night.

## 6. The report and the comparison

Open a sync's report on the client's page (the client's own administrators see the last sync's time and result in Settings › Import).
It lists, by kind, what was created, updated and **removed**, anything **left in CMX** (held, below), the **comparison**, the stock
warning and the warnings (the first 200 on screen, all in a `.txt`).

The comparison has twelve rows: sites, locations, assets, people, work requests, work orders, open work orders, PM schedules, parts, stock
on hand, suppliers and purchase orders. For each: how many 4CSQL has (counted from the rows the importer is meant to bring), how many CMX
has (counted from the records that carry a 4CSQL key), and **Matches** or **Differs**. On switch day every row except stock must match.

### Rows that can differ for a known, harmless reason

Do not chase these:

- **A record CMX keeps because other records still use it.** If 4CSQL deleted a record that a live CMX record still points to (a kept
  work order or schedule that still names it), CMX keeps it until the records that use it go. That row shows CMX with more than 4CSQL
  meanwhile, and the report says "other records still use them".
- **PM schedules, CMX one above 4CSQL.** A plain PM schedule whose 4CSQL task vanished stays in CMX, so the PM schedules row can show
  CMX one above 4CSQL for good.
- **Stock on hand is a warning, not a mismatch.** CMX's stock is compared with 4CSQL's own stored balance for each part (not with its
  ledger, which would always match). 4CSQL's stored balance can disagree with its own history (MEG's open question). The report says
  "Stock differs on N parts (warning only)" and lists the parts with 4CSQL's balance, CMX's on-hand and CMX's ledger total. It never blocks
  switch day.

Any other row that differs two syncs in a row is worth a look (section 11).

### The removal guard: what is held, and why

Removals happen only in the last stage of a sync, after every read finished, and only for records that carry a 4CSQL key. Records CMX
made itself (people's accounts, invitations, roles, site access, settings) are never touched. The synthetic default site, the nameplate
field definitions and the default store are never removed either. For one kind of record the sync **removes nothing** when any of these
holds, and the report says so under **Left in CMX**, as for example "Work requests: 15 not removed (4CSQL returned none)":

| Console text | Why it was held | Does "apply removals" lift it? |
|---|---|---|
| (4CSQL returned none) | 4CSQL returned no rows for a kind that holds records in CMX | Yes, for that sync only |
| (more than 10 % at once) | the removals would be more than 10 % of the kind and more than 20 records | Yes, for that sync only |
| (4CSQL couldn't be read) | the 4CSQL table was skipped or its read failed (the report's warnings say which; a login that may not read a table shows as SQL error 916, 229 or 230) | **No, never.** A skipped table is never removed. Fix the read and sync again |
| (other records still use them) | live CMX records still point to them | **No.** They stay until nothing uses them |

A held kind also gets none of the additions staged for it in that run. A real mass deletion in 4CSQL is the only reason to press **Sync now
and apply removals**: read the held lines first, and apply only when 4CSQL's emptiness is real. The console confirms it, and the operator
log records "Removals let through".

## 7. What the client's people can do

While a client is in shadow sync:

- **A banner** on every screen: "Your data is copied from 4CSQL every night (last copy: *date and time*). Keep working in 4CSQL;
  changes open in CMX on switch day." (the date is left out until the first copy ends). In Arabic too. The owner checks the Arabic.
- **They look, not change.** A change to work data is refused with "Changes open in CMX on switch day. Keep working in 4CSQL for now." (Arabic too). For a CWorks support visit the text is "This client's data comes from 4CSQL until switch day, so work data can't be changed here. Add it in 4CSQL." Printing, exports and reports work.
- **The client's administrators manage their own people**: invite people, change roles and site access, link a person's login to an
  employee record (on the People page the employee's own details are look-only, and only the sign-in link can be set), manage devices and their own notifications. This is so CWorks does not have to visit for every new user. Nothing else
  changes. A sync never touches these records, because they carry no 4CSQL key, and it keeps a login linked to an employee.
- **They cannot start a sync.** They see the last sync's time and report in Settings › Import.
- **The phone app is look-only.** A change on the phone is refused at once, with "Changes open in CMX on switch day. Keep working in
  4CSQL for now.", and nothing waits in the offline queue, so nothing is replayed on switch day on top of work entered in 4CSQL (see
  [TECHNICIAN_APP.md](TECHNICIAN_APP.md#shadow-sync-0450)).

## 8. The practice copy

People learn by changing things, which shadow mode does not allow, so each client gets a **practice copy**: a separate organization
that holds a copy of its data and in which anything may be changed.

1. **New client**, a **Trial**, named like "*client* (practice)".
2. On its page, turn the **Practice copy** switch on (an Owner). A client in shadow sync cannot be marked.
3. In **Data import › Live link**, **Use the link of** the real client and press **Use this link**. The secret is shared, not typed again.
   Only a practice copy may do this, and only from a client that has a link of its own.
4. **Check** from the link, then **Import** from the link.
5. Press **Go live** on the practice copy, so people can change things freely.
6. Create its people **with a password on the user form**, not by invitation, with **different e-mails** from the real client's people:
   one e-mail belongs to one organization. A practice organization sends no e-mail at all, account e-mails included.

**A practice copy sends nothing outside CMX.** No e-mail (reminders, overdue notices, account e-mails, purchase orders to suppliers, whose
addresses come from 4CSQL), no phone push. Queued e-mails and pushes are marked "Practice copy: not sent.", **Send to supplier** and **Send
test e-mail** answer "This is a practice copy: nothing is sent to anyone." PM work orders and in-app notifications still happen inside it,
because that is part of what people practise. Its banner reads "Practice copy: nothing here is real, and nothing is sent to anyone."

**To refresh it,** delete the practice copy (the usual background delete) and make it again. Do this before switch day: **Go live on the
real client removes its link, and with it the link of every practice copy that shares it.** After that a practice copy cannot be refreshed.

## 9. Switch day

1. Agree a date with the client.
2. **CWorks stops entries in 4CSQL**, outside CMX: set the 4CSQL database read-only, or disable the client's own 4CSQL logins. Do not
   disable `cmx_shadow_<client>`: CMX must still read for the last sync.
3. In the console, **Final sync** (an Owner). It runs at once, at any hour, however large the link.
4. When it ends, check the comparison: every row except stock on hand must **Match**. A held line under **Left in CMX** that you did not
   expect needs a look; **Sync now and apply removals** if the deletions are real. Go live also warns when the last sync's comparison
   differs (stock excepted).
5. Press **Go live** (an Owner). It ends the setup stage, creates **one work order for each PM schedule due** since the last sync (not one
   per missed occurrence), closes 4CSQL imports, and refuses while a check, import or sync is waiting or running.
6. **Go live removes the link by itself**: the nightly schedule stops, and the secret (and the links of practice copies sharing it) is
   deleted. If that removal fails after Go live was saved, which is rare, the operator log shows "Legacy link remove failed", the console
   still shows a saved link, and **Remove** under *Live link* on the client's Data import section finishes the job.
7. Keep 4CSQL read-only for reference for some weeks, then switch it off, and later the RDP server and its machine. That is CWorks
   operations, outside CMX. Also ask CWorks' server administrator to drop the login `cmx_shadow_<client>` from the client's SQL Server.

## 10. Limits

- **One job at a time**, across all clients (checks, imports, tests and syncs). Dozens of small clients fit in a night; many MEG-size ones
  do not.
- **Room:** the 9 GB database limit is unchanged, and a sync needs the room described in section 5.
- **A sync stops after 8 hours.**
- **Attachments, logins and passwords** do not come across.
- **Only records with a 4CSQL key** are ever changed or removed by a sync.
- A sync reads the whole database each night; it does not read only what changed.
- **Rolling CMX back past 0.45.0.** Press **Stop shadow sync** on every client in shadow sync first. Versions before 0.45.0 do not know
  shadow mode, and 0.45.0 changed the database, so the database is also restored to a point before the 0.45.0 deployment, as *Roll back*
  in [DEPLOY_AWS.md](DEPLOY_AWS.md#day-to-day-operations) says. The links' secrets (`cmms/legacy-link/…`) stay in Secrets Manager: delete
  them there if the rollback is for good.

## 11. When something goes wrong

- **A sync failed.** Open its report: the job's error is one of the fixed texts in section 3, or "The import machine hit an error: …". A
  link failure is the network, the login or the server; try **Test link**. The next night tries again, and after two failed nights the Owner
  who started shadow sync is e-mailed once. An error that is none of the link's shows only its type: ask a developer, with the job's time.
- **A row of the comparison differs.** If it is one of the three known cases (section 6), leave it. Otherwise look at the sync's warnings
  and **Left in CMX**. Press **Sync now**: a record that changed during the last sync is put right by the next one.
- **A kind is held.** Read the text beside it (section 6). "4CSQL couldn't be read" is a table that failed: look at the warning for its
  SQL error number and fix the grant, or the server. "4CSQL returned none" and "more than 10 % at once" are lifted by **Sync now and apply
  removals** once you know the deletion is real.
- **Test link says the login can change the database.** Redo section 2, including the check as the login.
- **Go live is saved but the link is still shown.** Press **Remove** under *Live link* (section 9, step 6).
- **A 4CSQL deletion did not arrive.** It may be in use (CMX keeps a record other records still use), held by the guard, or its table was
  not readable. The report says which.
- **People cannot change anything.** That is shadow mode. For changes, use the practice copy; for real changes, 4CSQL.

## 12. Security and audit

- The link's details exist only in the secret `cmms/legacy-link/<organization id>`. The app may create, replace and delete it and never
  reads it; the import machine may read it and nothing else. Removing a link, or deleting the client, deletes the secret.
- The machine's log carries the job's id, stages, timings and counts only: never the server, the login or the password. Link failures
  log a code and SQL Server's error number.
- The **operator log** records: link saved, changed, tested, shared and removed (and a failed removal), shadow sync started and stopped,
  Sync now, Final sync, Removals let through, and the practice mark.
- The permissions the stack needs for the secrets, and the network, are in [DEPLOY_AWS.md](DEPLOY_AWS.md#4csql-shadow-sync-0450).

## The owner's checklist for the first client (OFOQ Midar)

Things the owner does or approves; they are not done by CMX:

1. **Approve and set the four network variables** (section 1; they are the owner's approved infrastructure change and are set in
   GitHub), then **a deploy** creates the peering, the routes and the inbound rule. Check that the peering shows **Active**.
2. **Create the read-only login** on the Database Server for the client's database (section 2), run by CWorks' server administrator with
   the owner's OK, and give CWorks the login's name. Add the server's Windows firewall rule for TCP 1433 from `10.60.0.0/16`.
3. **Check the Arabic texts** (the banners and the phone's refusal in section 7 and the practice copy's).
4. **The separate card "Lock down the 4CSQL servers' internet exposure"** (RDP and SQL ports open to the internet, unencrypted disks) is
   outside this release.
5. Pick the switch-day date with the client (section 9).
