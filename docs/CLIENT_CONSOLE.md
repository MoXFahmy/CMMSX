# Client console (0.29.4, updated in 0.30.1)

The console is where CWorks runs CMX as a subscription service. From it, CWorks staff (called **operators**) create each client's
organization, set how many people the client pays for, see how much the client uses, and end access cleanly when a subscription
ends, and moves a client's data in from 4CSQL. It lives at `/operator` on the same address as the app. It is for CWorks staff
only: it never shows a client's work orders, assets, files or people, only counts, dates, settings and the administrators' names
and e-mail addresses. The one exception is the report of a 4CSQL backup or Excel workbook an operator uploaded: it names records
from that file (see [Data import](#data-import)).

This page is for the CWorks administrator who sets the console up and runs it. Billing stays manual: CMX enforces dates and
limits, and takes no payments.

Sign-up is closed. See [Public sign-up is closed](#public-sign-up-is-closed).

## Contents

1. [The first operator](#the-first-operator)
2. [Operator roles](#operator-roles)
3. [Opening a client](#opening-a-client)
4. [How operators sign in](#how-operators-sign-in)
5. [Limiting where the console can be reached from](#limiting-where-the-console-can-be-reached-from)
6. [Plans and user types](#plans-and-user-types)
7. [The subscription cycle](#the-subscription-cycle)
8. [What read-only means](#what-read-only-means)
9. [Data import](#data-import)
10. [Helping a client that is locked out](#helping-a-client-that-is-locked-out)
11. [Export a client's data](#export-a-clients-data)
12. [Delete a client](#delete-a-client)
13. [The Ireland purge](#the-ireland-purge) (the deletion certificate is under *Delete a client*)
14. [Public sign-up is closed](#public-sign-up-is-closed)
15. [Settings](#settings)
16. [After the first deploy](#after-the-first-deploy)

## The first operator

No operator exists on a new install, so the first one is named by a deploy setting.

1. In GitHub, **Settings → Secrets and variables → Actions → Variables**, add `CMMS_OPERATOR_BOOTSTRAP_EMAIL` with the
   address of the first operator (for example `you@example.com`).
2. E-mail must be switched on for the app (see *Sending e-mail* in [DEPLOY_AWS.md](DEPLOY_AWS.md)). Without it, nothing is
   sent and the app writes a warning to its log.
3. **While Amazon SES is in the sandbox, mail only reaches verified addresses.** Verify the first operator's address in SES
   (**SES → Identities → Create identity → Email address**, then open the link SES sends) before the deploy. The same applies to
   every new client administrator's address until AWS grants production access: console invitations to an unverified address
   fail.
4. Run the deploy workflow.
5. When the new version starts, CMX makes that address an **Owner** and e-mails it a setup link. **The link works for 24
   hours.** Open it, choose a password, scan the QR code with an authenticator app, type the first code, and save the 10 recovery
   codes it shows (they are shown once).

The new operator's name is the part of the address before the `@`. The console cannot change a name later. If it must change,
ask the AWS administrator to update it in the database:

```sql
UPDATE Operators SET FullName = 'New Name' WHERE NormalizedEmail = 'OWNER@EXAMPLE.COM';
```

Write the address in capital letters, as shown.

Good to know:

- If the link runs out unused, the next start of the app sends a fresh one. A new deploy, or a restart of the service, is enough.
- If the address was mistyped and that operator never finished setup, **changing the variable does nothing**: the unfinished
  row is still there. Ask the AWS administrator to remove it from the database, then deploy again with the right address:

  ```sql
  DELETE FROM Operators WHERE NormalizedEmail = 'WRONG@EXAMPLE.COM' AND TotpConfirmedAt IS NULL;
  ```

  Write the address in capital letters, as shown.
- Once **any** operator has set up an authenticator, the setting never runs again. Further operators are added from the console
  by an Owner. The variable can then be left as it is or removed.

## Operator roles

| Role | Can |
|---|---|
| **Owner** | Everything: create clients, change plans and dates, suspend and reactivate, export, delete, upload 4CSQL backups, check and import them, import Excel workbooks, press Go live, mark the Ireland purge done, add and manage operators, reset another operator's sign-in, reset a client administrator's two-step, clear a client's allowed networks, e-mail a deletion certificate, and open a client. |
| **Support** | See the client list, each client page (its Data import section, progress and reports included, and its Visits), usage, the deletion records and the operator log. Resend an administrator's invitation. Sign a client's administrator out everywhere. Print a deletion certificate. **Open a client** (full administrator access inside it; see [Opening a client](#opening-a-client)). Nothing else in the console. |

An Owner cannot demote or deactivate themselves, and the last active Owner cannot be demoted or deactivated by anyone.

### An operator lost their phone

- If they still have their **recovery codes**, they can sign in with one instead of the authenticator code (each code works
  once). They should then ask an Owner to reset their sign-in, so they can set up the new phone.
- If they have no codes, an **Owner** opens **Operators** and presses **Reset sign-in** on their row. This clears their
  password, authenticator and recovery codes, ends their sessions and e-mails them a new 24-hour setup link. An Owner cannot
  reset their own sign-in; ask another Owner.

### The last Owner lost both phone and codes

No one is left who can press **Reset sign-in**, so this needs a manual step in the database. Ask the AWS administrator. Pick the
case that fits:

- **Another operator (Support) exists.** Make them an Owner, then have them reset the lost Owner's sign-in from the console:

  ```sql
  UPDATE Operators SET Role = 'Owner' WHERE NormalizedEmail = 'SUPPORT-PERSON@EXAMPLE.COM';
  ```

- **No other operator exists.** Clear the lost Owner's sign-in, then deploy again with `CMMS_OPERATOR_BOOTSTRAP_EMAIL` set to
  that same address. At start, CMX sends a fresh setup link:

  ```sql
  UPDATE Operators
     SET PasswordHash = NULL, ProtectedTotpSecret = NULL, TotpConfirmedAt = NULL, LastTotpStep = NULL,
         RecoveryCodeHashes = '[]', FailedAttempts = 0, LockedUntil = NULL, SetupTokenHash = NULL, SetupTokenExpires = NULL
   WHERE NormalizedEmail = 'OWNER@EXAMPLE.COM';
  UPDATE OperatorSessions SET RevokedAt = SYSDATETIMEOFFSET()
   WHERE OperatorId = (SELECT Id FROM Operators WHERE NormalizedEmail = 'OWNER@EXAMPLE.COM') AND RevokedAt IS NULL;
  ```

Use capital letters for the address, as shown. Run these only on the real database, and only when it is the last Owner.

## Opening a client

**Open client** takes you into a client's organization to help. It is on each client's page, for **Owners and Support alike**.
Inside, you work as a hidden account called **CWorks support** with **full administrator access** on every site, whatever role
you hold in the console. The account has no password, is never listed among the client's people or in any picker, and does not
count as a user. Nothing you change is hidden: each change shows in the client's activity log and on each record's History as
**CWorks (your name)**, for example "CWorks (Mona)".

A few places look a person up by their account instead of keeping the name written with the change. There the account's own name,
**CWorks support**, shows without yours:
- the e-mail a person gets when an administrator signs them out everywhere with **Reset two-step** (who reset it);
- an asset's **Created by** and **Updated by**, and **Transferred by** in its transfers;
- a work request's **Decided by** (a request you raise without typing a requester names you, with no e-mail or phone);
- **Uploaded by** on a record's attachments and in **Settings › Storage**;
- the activity log's person filter, by design: choose **CWorks support** there to see every visit and change.

The activity log's lines and each record's History always name you.

### How to open one
1. Open the client's page and press **Open client**.
2. Optionally type a **reason**, up to 200 characters. The client sees it, so write it for them. The dialog repeats what happens next.
3. Press **Open client**. The page reloads into the client's app. A strip across the top reads "You're in {client} as CWorks support
   ({your name})", with **Leave**.
4. Press **Leave** when you are done. You return to the client's page in the console.

The client page's **Visits** list shows the last 20 visits: operator, start, end, how it ended and the reason. The operator log
holds two entries for each visit: **ClientOpened** (with the reason) and **ClientVisitEnded**.

### What the client sees
| Where | What |
|---|---|
| The app, for everyone signed in | A banner: "CWorks support ({names}) is working in your organization." It names everyone inside at that moment. It appears within about 2 minutes on the office web, and at the next refresh in the technician view. It goes when the last visit ends. |
| Activity log | Two lines, **CWorks support visit started** (with the operator's name and the reason) and **CWorks support visit ended** (how it ended and minutes), plus every change made in between as **CWorks (name)**. |
| E-mail | The organization's administrators (everyone who can manage settings) get an e-mail naming the operator, the time and the reason, **at most once a day** per organization (the organization's own time zone). **None** while the organization is being set up from 4CSQL, and **none** for an Internal organization. |
| Settings › Security | A line saying CWorks support can open the organization, and a **See visits** link. |
| The access review | A **CWorks support visits** section (see [SECURITY_AND_ACTIVITY.md](SECURITY_AND_ACTIVITY.md#cworks-support-visits)). |

The client cannot refuse, limit or end a visit. They see it, and can raise it with CWorks.

### Which stages you can open
| Client's stage | Open client |
|---|---|
| Active | Yes, full access. |
| Ending soon | Yes, full access. |
| Being set up from 4CSQL (before **Go live**) | Yes, full access, **unless a 4CSQL import is running** into it: then you can look but not change (the app says "A 4CSQL import is running into this organization. Changes open when it ends."). The import counts while it is Starting, Running or Stopping. Checks, and imports still queued or waiting for the night window, do not count. |
| Read-only | Yes, but you can look only, not change, as for the client's own people. |
| Suspended | Cannot open. Reactivate first. |
| Due for deletion | Cannot open. |
| Being deleted | Gone: cannot open. |

A sign-up that has not been confirmed cannot be opened either: the console answers "This organization hasn't confirmed its sign-up."

### Rules while you are inside
- **Opening replaces this browser's own client sign-in.** The browser holds one client sign-in. If it was signed in to a CMX
  organization (its own or another client), that sign-in ends. One console session has one open visit: opening another client ends
  the first visit.
- **Old tabs are refused.** A tab that belongs to another sign-in (an old tab of the first client, or of the browser's own earlier
  sign-in) is refused before anything is saved, and reloads to the app's start page under the sign-in the browser holds now. Each
  office-web tab says which visit and which person it loaded (the technician view says which person), so a tab is refused when
  either is no longer the one the browser holds. The same
  person signing in again does not refuse their other tabs.
- **The language belongs to the visit.** Every visit opens in the client's default language, so you see what the client sees. A
  language you pick inside the visit lasts until the visit ends. It is never saved on the CWorks support account, so it does not
  reach the next operator's visit. The console itself is always English and left to right, whatever language the browser last
  used in a client's app.
- **No test e-mail.** CWorks support has no e-mail address, so **Settings › Notifications** does not offer "Send me a test e-mail"
  inside a visit. If it is asked for anyway, the server answers "CWorks support has no e-mail address to send a test to. Ask one
  of the organization's administrators to send it."
- **CWorks' allowed networks apply to the whole visit** (see [Limiting where the console can be reached from](#limiting-where-the-console-can-be-reached-from)),
  on every request, not only when you open it. The **client's own** two-step, allowed networks, one-session-per-person,
  session-length and password rules do **not** stop the visit; they still apply to the client's own people.
- **Saving a list of the client's allowed networks** (Settings › Security) needs a tick: "I've checked that this list includes the client's
  office networks. If it doesn't, their office users can't sign in." The check that the list includes your own address is skipped, because
  your address is CWorks', not the client's. Clearing the list needs no tick.
- **The account has no sign-in settings of its own**: two-step, passkeys, password and devices are refused ("Not available in a
  CWorks support visit.").
- **The Android app is not used for visits.** A visit is a browser session started from the console.

### How a visit ends
The visit ends the moment any of these happens. Its client session is signed out, and both end entries are written.

| Shown in Visits as | Meaning |
|---|---|
| Left | You pressed **Leave** (or signed out inside the client). |
| Signed out of the console | You signed out of the console. |
| Console session ended | The console session ran past its **8 hours**, or sat **30 minutes** without use. Working inside the client counts as use (written at most once a minute); a page timer on its own does not. |
| Operator reset or deactivated | An Owner deactivated you, or reset your sign-in, since the session began. |
| Opened another client | You opened a different client from the same console session. |
| Outside CWorks' networks | A request came from outside CWorks' allowed networks. |
| Client suspended or deleted | The client was suspended, switched off or deleted during the visit. Suspending a client ends its open visits at once. |
| Open didn't finish | Open client saved the visit but the sign-in into the client's app did not finish (an error, or you closed the console tab). The visit ends at once and the client's log shows a started and an ended line. |

A visit whose session was signed out also ends at once, when its next request arrives. A visit nobody is using, or that no request was
there to end, is closed by an hourly job, so it never stays open. If ending a visit fails right after an operator was deactivated or
reset, or after a client was suspended, the change stands and the hourly job closes it.

### What you should know before giving this to staff
These are accepted, by design:
- **A CWorks person can take over a client account.** Full administrator access includes setting a client person's password and
  signing in as them; from then on their actions show as that person. Setting the password is logged as "CWorks (name)", and the
  client's sign-in alerts (if it turned them on) e-mail the person about the new device.
- **Support can do more inside a client than in the console.** For example, inside a client Support can reset an administrator's
  two-step or download the organization's export, though the console's own **Reset two-step** and export buttons are Owner-only.
  Give **Support** to people you would trust with a client's administrator role.
- **The client cannot refuse or end a visit.**

## How operators sign in

- E-mail, **password** of 12 to 128 characters, and a **6-digit code** from an authenticator app on every sign-in. (The code is
  the standard time-based kind: 6 digits, changing every 30 seconds.) There is no "remember this device".
- **10 recovery codes** are shown once at setup. Each can be used one time, instead of the authenticator code.
- **Lockout:** after 5 wrong passwords or codes, the account is locked for 15 minutes. Anyone who knows an operator's e-mail
  address can keep that operator locked out by trying again; the allow-list below is the protection against it.
- A **session lasts 8 hours** at most and ends after **30 minutes** without use.
- Operators are separate from every client account. A client password never opens the console, and an operator password never
  opens a client.

### Renewing recovery codes

From 0.30.0 recovery codes are stored as **keyed hashes**: the codes are checked with a key that lives outside the database (the
master key, [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#14-the-master-key-and-the-key-ring-0300)), so a copy of the database
cannot show or test them. An operator who set up before 0.30.0 holds codes in the old format. They keep working, but the console
shows a yellow banner at the top: "Your recovery codes use an old format. Make new ones."

1. Press **Make new recovery codes** in the banner.
2. Type the 6-digit code from the authenticator app. (A wrong code changes nothing and counts toward the lockout.)
3. All ten new codes are shown **once**. Save them, tick **I've saved these**, and press **Done**. The ten old codes stop working.

The banner goes once the codes are new. The operator log records `OperatorRecoveryCodesRenewed`. An operator who lost both phone and
codes cannot do this: use **Reset sign-in** as above.

## Limiting where the console can be reached from

Set the repository variable `CMMS_OPERATOR_ALLOWED_NETWORKS` to the public address ranges CWorks signs in from, in CIDR form,
separated by commas, for example `203.0.113.0/24,198.51.100.7`. A single address is allowed too. Empty means any address.

- From any other address, every `/api/operator/…` request answers **404**, as if the console did not exist. The `/operator`
  page itself still loads (it is part of the app) but holds no data.
- **Use public ranges only.** Never put private or VPC ranges (such as `10.x.x.x`) in it. Behind CloudFront, a request with no
  viewer address falls back to the proxy's own private address, and a private range in the list would let such requests in.
- A value that is not a valid range stops the app from starting, and the log says which part is wrong. Check the deploy summary
  and the application log after changing it.

## Plans and user types

Every organization has a **plan**:

| Field | Meaning |
|---|---|
| **Kind** | **Trial**, **Paid**, or **Internal** (CWorks' own organizations: never reminded, never suspended automatically). |
| **Office users limit**, **Technicians limit** | Whole numbers. Empty means unlimited. |
| **Starts on**, **Ends on** | Dates in the organization's own time zone. **Ends on is the first day the organization is read-only**; it is suspended 14 days after that. Empty means no end. A trial needs an end date. |
| **Notes** | Free text for CWorks, such as a contract number. |

A person's type comes from what their roles let them do, not from the role's name (clients make their own roles):

| Type | Who | Limited? |
|---|---|---|
| **Requester** | Everything they can do is: create and follow their own requests, and see locations and assets. | No, free and unlimited. |
| **Technician** | Everything they can do is within the default *Technician* role plus the default *Viewer* role: carry out work, record readings and stock moves, raise requests and purchase requests, and look at anything a viewer sees. Read-only people count here too. | Yes, by the Technicians limit. |
| **Office user** | Anything beyond that. | Yes, by the Office users limit. |

Who counts: active people and invited people who have not yet set a password. Inactive and anonymised people do not count, and
neither do API keys or service accounts.

**Limits stop adding people; they never cut anyone off.** Adding a person, reactivating one, or changing roles so that someone
moves up a type is refused when it would take the organization over its limit ("Your plan includes 5 office users. Ask CWorks to
add more."). If CWorks lowers a limit below current use, nobody loses access; the client is marked *over limit* and cannot add
that type of person until it is back under. **Settings → Users** in the client's own app shows "4 of 5 office users · 12 of 15
technicians · 31 requesters".

Organizations that existed before 0.29.4 became **Paid**, with no limits and no end date. Nothing changes for them until an
operator sets a plan.

## The subscription cycle

A daily job moves each organization along. Dates are counted in the organization's time zone, so a day starts on time wherever
the client is.

| Stage | When | What happens |
|---|---|---|
| **Active** | Until 30 days before Ends on. | Normal. |
| **Ending soon** | From 30 days before Ends on. | Reminders go out (below). |
| **Read-only** | From Ends on, for **14 days**. | People can sign in, look, print and export. Nothing can be changed. |
| **Suspended** | After those 14 days. | No one can sign in; every session on every device ends; API keys stop; automatic jobs skip the organization. Data is kept. |
| **Due for deletion** | **90 days** after suspension. | Listed in the console. Nothing happens unless an Owner deletes it. |

**Reminders** go out **30, 14 and 7 days before Ends on**, each once, by e-mail to the organization's administrators (people
allowed to manage settings), in the organization's language. Every reminder (30, 14 and 7 days) is also copied to CWorks when
`CMMS_OPERATOR_NOTIFY_EMAIL` is set.

Owners can also:

- **Suspend**, with a reason, at any time. A **manual suspension holds until someone presses Reactivate**. Changing Ends on
  does not lift it.
- **Reactivate**, which asks for a new Ends on (or "no end") whenever the current one has passed, so the client always returns to
  Active with a future end date.
- **Change Ends on.** Moving it into the future brings an organization back to Active from Ending soon, Read-only or Suspended.
  That is how a late renewal is recorded.

**Coming back after a pause.** Preventive-maintenance schedules skip forward to their next due date from today, instead of
creating a work order for every occurrence missed. The client's activity log says how many were skipped on each schedule. A
contract renewal that fell due during the pause runs once.

## What read-only means

- **On the web:** a banner says "Your CMX subscription ended on 1 Mar. You can view and export your data until 15 Mar. Contact
  CWorks to renew." (with the real dates, in English or Arabic). Every change is refused with a clear message.
- **On the phone:** technicians see the same banner. Changes already made on the phone stay queued, marked waiting (never
  failed), and are **sent after renewal**. Nothing is lost.
- **Automatic jobs** that change data pause: preventive-maintenance work orders, reminders and overdue e-mails, contract renewals
  and imports.
- **Suspended** is different: people who type the right password are told "This organization's CMX subscription has ended.
  Contact CWorks." A wrong password gets the usual "Invalid email or password.", so nothing reveals that the organization exists.

## Data import

The **Data import** section on a client's page moves the client's data in from 4CSQL, and runs the Excel workbook import for it.
CWorks staff do it all from the console; nobody needs a terminal or AWS. This page says who can do what and what the client sees.
The whole path, with sizes and times, is in [LEGACY_MIGRATION.md](LEGACY_MIGRATION.md#moving-a-client-from-the-console).

**Who can do what.** Owners upload, check, import, stop, remove a backup, import Excel workbooks and press Go live. Support sees
the section, the progress and the reports, and can do none of those. The client list shows **Being set up** beside a client that
has not gone live (it is also a filter), so none is forgotten. Every step goes in the operator log.

```
Data import                                              Being set up since 1 Dec · [Go live]
  Move from 4CSQL
    Backup   MEG.bak · 2.6 GB · uploaded 1 Dec 09:12 by Mohamed          [Upload another] [Remove now]
    Check    Passed 1 Dec 09:40 · 46 warnings · adds about 1 GB (database: 1.2 of 9 GB)   [Report] [Check again]
             [Import into MEG Engineering]   Large import: waits for the night window, 22:00–06:00 (Africa/Cairo)
  Excel workbook
    [Download template]  [Check a workbook]  [Import a workbook]
  History
    1 Dec 22:00  4CSQL import  Mohamed  12 min  Imported · 46 warnings   [Report]
```

**Uploading a backup.**

- The file must end in `.bak` and be at most **15 GB**. The browser sends it straight to the imports bucket in parts, with links the
  app signs for an Owner on an allowed network, for one object and one hour. It does not go through the app or CloudFront.
- It is kept **7 days** (the bucket deletes it) and is **never copied to Ireland**. **Remove now** deletes it at once. There is one
  backup per client: uploading another replaces it. A client's backup is also removed when the client is deleted.
- Upload and Remove are refused while a check or import of that client is waiting or running. An upload that stops half-way can be
  sent again; the bucket drops unfinished uploads after a day.

**Check, import and stop.**

- **Check** writes nothing to the client's organization and can run at any hour. **Import** needs a passed check of that backup, a
  client that is Active or Ending soon, a client that is being set up or holds no work data, and room under the database limit.
  When one of these fails, the page says which.
- One check or import runs at a time across all clients; the next waits. While one runs the line shows the stage and progress
  and an Owner can press **Stop**. A run is stopped after 8 hours. If it fails or is stopped, whatever was saved stays and
  running the import again finishes it.
- The Owner who started it gets an e-mail when it ends (English, like the rest of the console), usually within a minute, and also
  when the client is deleted before then (the deletion announces it first; the link then opens the Deletions list). A failure's
  reason is on the client's page and in the operator log, never in the e-mail: it can be SQL Server's own words, naming a record.
  When the import machine doesn't start, the reason ECS gave (or the setting that is missing) follows "The import machine didn't
  start. Try again." as "Reason: …".

**The night window.** An import whose check measured more than **200 MB** waits for the night, **22:00–06:00 Cairo time**, and starts
by itself; the page says when, and an Owner can stop it before then. Smaller imports run at once. One that has started when the
window closes carries on. Settings (below): `Import:NightStart`, `Import:NightEnd`, `Import:NightTimeZone`, `Import:LargeImportMb`.

**The setup stage and Go live.** From a client's first 4CSQL import until an Owner presses **Go live**, the client's people can
sign in and look, print and export, but change nothing; the page shows the banner "CWorks is moving your data from 4CSQL. You can
look around; changes open when CWorks finishes." (English and Arabic), and a phone keeps its changes waiting. Automatic PM work
orders, reminders and contract renewals wait too, and only the console imports into the client. **Go live** (with a confirmation)
ends the stage for good and closes 4CSQL imports for that client; each PM schedule that fell due during setup gets one work order.
It is refused while a check or import is running. If the client becomes read-only or suspended, that wins over setup.

**Excel workbooks.** **Download template**, **Check a workbook** and **Import a workbook** start the usual background Excel import
for the client: all or nothing, 25 MB, 20,000 rows a sheet, 50,000 a file. They run as "CWorks (your name)", see every site, and
are in English. A finished run shows its result and a **problems workbook** to download. They are allowed while the client is
Active, Ending soon or being set up, and refused while it is read-only or suspended. The section follows a run during the visit
that started it; the client's Settings › Import history lists it afterwards.

**What the client sees.**

- During setup, the banner above, and everything to look at. A first refusal can come up to 30 seconds after an import starts
  (the app keeps a client's standing for 30 seconds).
- In **Settings › Import** (administrators), the history lists the console's runs: Excel runs as before, and each 4CSQL import as
  "Moved from 4CSQL" with its report (counts and warnings). 4CSQL checks do not appear: they wrote nothing.
- In the **activity log**: one line for each 4CSQL import (counts and time, "CWorks") and one for Go live. Records that came across
  show "Imported from 4CSQL" in their history when they have no other. The old per-record lines are gone.

**What the console shows of a client's records.** Only the reports: the 4CSQL report (counts, warnings, which can name record
numbers) and the Excel problems workbook. Both come from the file the operator brought. Everything else is counts, dates and sizes.

**Settings.** App settings, not repository variables. The AWS template sets the `Import__…` ones for the app and the machine; the
rest have the defaults below ([DEPLOY_AWS.md](DEPLOY_AWS.md#the-4csql-import-0297) has the AWS ones).

| Setting | Default | Meaning |
|---|---|---|
| `Import:NightStart`, `Import:NightEnd` | `22:00`, `06:00` | The night window large imports wait for (`HH:mm`). |
| `Import:NightTimeZone` | `Africa/Cairo` | The window's time zone. |
| `Import:LargeImportMb` | `200` | A check measuring more than this makes the import wait for the night. |
| `Import:DatabaseLimitMb` | `9216` | The most data (9 GB) an import may take the database to; see [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#13-room-in-the-database-and-the-4csql-import-0297). |
| `Import:MaxRunHours` | `8` | A run still going after this is stopped and marked failed. |
| `Import:SchedulerAutoRun` | `true` | Off in tests only: the loop that starts, watches and announces checks and imports. |

## Helping a client that is locked out

Two buttons on a client's page, for Owners only (Support can look but not press them). Each asks you to confirm first and
writes an entry to the operator log and to the client's own activity log, as CWorks. What the client's administrators can do for
themselves, and the whole table of ways back in, is in [CLIENT_SECURITY.md](CLIENT_SECURITY.md#if-someone-is-locked-out).

### A client's administrator lost their phone

Their organization asks for a code from an authenticator app, or a passkey, and they can no longer give one. Their other
administrators can reset it from the Users page, but if there is no one else, press **Reset two-step** beside their name under
Administrators.

- Their authenticator app, recovery codes and passkeys are removed, and they are signed out on every device. Any password link
  already e-mailed to them stops working.
- Their password stays. Nothing makes them choose a new one.
- At their next sign-in with that password they set two-step up again if the organization requires it for administrators;
  otherwise they go straight in.
- They are e-mailed that two-step was reset by CWorks support (nothing is sent to an account with no e-mail address).
- It only works on a person who is one of the client's administrators: anyone who can manage users or manage settings, the same
  people the client's "Administrators" two-step group covers. Anyone else is refused, so it can't be used to take over an ordinary
  account. The client page lists the same people under Administrators.

Ask them to check it is really them before you press it, for example by calling the number you already have for the client.

### A client locked itself out

The organization saved an allowed networks list (the addresses its office users may sign in from) and now nobody can get in, for
example because the office's address changed. Press **Clear allowed networks** at the top of the client's page.

- The list is emptied and the "API keys obey the list" tick goes with it, so office users can sign in from anywhere again. It
  takes effect at once on the server that handles the press and within a minute on any other.
- Technicians and requesters were never held back by the list.
- Their activity log shows that CWorks cleared it, the same line their own administrators' saves leave.
- Their administrator can then set a new list from Settings, Security.

## Export a client's data

An export is a full copy of one organization: a zip with a short read-me, one readable JSON file for every kind of record
(**soft-deleted records included**) and every attached file and the logo. **It contains no secrets**: no password hashes, sign-in
tokens, push tokens, API key hashes, or e-mail texts.

- Owners start it from the client's page. The client's own administrators can start it from their settings while the
  organization is Active or Read-only. It is not available to API keys, or to administrators limited to some sites.
- A background job builds it. **One export runs per organization at a time**, and an organization can prepare **one copy every 24
  hours** (a copy that failed does not count). Asking sooner is refused, in the console and in the client's settings, with
  "A copy was prepared in the last 24 hours. You can prepare another one after …" and the time.
- The finished zip is kept privately and can be downloaded for **7 days**. Like every other file it is replicated to the Ireland
  copy. From 0.30.0 the zip is tagged as an export, and the Ireland copy expires by itself **within 35 days (about five weeks)**,
  once `setup.sh` has been run after 0.30.0 (it no longer waits for the client to be deleted and purged). Never tell a client
  "30 days": the copy is hidden at 30 days and its locked version goes at about 35.
- A client can also have a copy **made on the 1st of every month** (Settings › Your data › *Prepare a copy every month*, off by
  default). The same rules apply. The first copy comes on the next 1st, not the day it is switched on; a read-only client may
  switch it on; the administrators are e-mailed when it is ready ([CLIENT_SECURITY.md](CLIENT_SECURITY.md#monthly-copies-of-your-data)).
- Large organizations: the zip is built in the server's temporary disk and then uploaded to S3 in one piece, so the size is
  limited by the temporary disk and by S3's single-upload limit of **5 GB**. If an export fails for size, tell a developer.

## Delete a client

Only an **Owner** can delete, and only when the client is **Suspended** or **Due for deletion**.

1. Download the export first. It is deleted together with the organization.
2. Press **Delete**, and **type the client's name** to confirm.
3. The delete needs an export finished in the **last 30 days**. Otherwise tick **Delete without an export** and give a reason;
   the reason is recorded.

**What happens:** the delete answers at once and finishes in the background, in small steps (0.29.7). People's sessions end
straight away, and from then on the console treats the client as gone: its page and its actions answer "not found". The
**Deletions** list shows it as **Deleting… 300 of 1,200 records** (progress, counted in rows). A worker removes the organization's
rows in batches of 2,000, table by table, then every file (attachments, logo, imports, its export zips and its 4CSQL backup)
in London, then the organization itself, and last writes the deletion record and the operator log line `ClientDeleted`. Other
clients keep working meanwhile: on the Mac a MEG-size trial (2.3 million rows) went in 2 min 35 s, and another client's saves
during it took 14 ms at the median, but a few waited 1–4 seconds while the trial's work orders were being removed, so delete a
large client when few people are working. If the app restarts part-way, the next start finishes the deletion from where it
stopped. The deletion cannot be undone.

The delete is **refused while a 4CSQL check or import of the client is waiting or running** ("Stop this client's check or import
first."): stop it, or wait for it to end. A check or import that ended moments before the delete is still announced (operator log
line and e-mail) before the client's rows go.

**What stays:**

- A **deletion record**: the organization's name and short name, when it was created and deleted, who deleted it, how many
  records of each kind were removed, the export used (or the reason none was), and the dates below. It never holds a client's
  records.
- **Database copies** (backups) age out by themselves, about **365 days** after the deletion. The record shows the date
  (`Operator:DatabaseBackupDays` sets the number; the default is 365).
- **London file versions** (old copies kept by versioning) are gone **90 days** after the deletion.
- **Ireland file copies** stay until the AWS administrator runs the purge below.
- The **operator log** keeps what operators did, including the full names of client administrators it mentions (for example "resent
  an invitation to…"), after a client is deleted. That is a privacy choice for the owner of CMX to review.

**Mark as purged** (below) is for a deletion that has finished. Open the **Deletions** list to see which are still running.

### The deletion certificate

Every finished deletion has a **Certificate** button on its card in the **Deletions** list (any operator). It opens a print page
(print, or Save as PDF) with a verification code. It shows: the client's name and id; when it was created and deleted; who deleted it
(CWorks); the records removed by kind; the export used, or the reason there was none; when the London files were erased; when the
old file versions in London are gone; when the Ireland file copies were purged; and when the database copies are gone. Dates use the
client's own time zone.

- **Provisional or final.** It is provisional until an Owner has pressed **Mark as purged** (after the Ireland purge below) **and**
  no file was left behind. Files the storage refused to delete are not retried yet: the certificate then says "N files could not be
  erased" and stays provisional until a developer deals with them. Tell the client the Ireland copies go **within 35 days (about
  five weeks)**.
- **E-mail it.** An Owner presses **E-mail** and types the address at that moment. CMX queues a system e-mail with the same text and
  the verify link. **The address is not kept**: it lives only in the queued e-mail, is blanked once the e-mail is sent or fails for
  good, and is never written to the operator log (which records `EmailedDeletionCertificate` and the deletion's id only).
  Support can read the certificate but not e-mail it.
- **Verify.** Anyone can confirm the code at `/trust/verify` ([CLIENT_SECURITY.md](CLIENT_SECURITY.md#verifying-a-code)). It shows the
  same summary and whether it is final.
- An older deletion gets its code the first time its certificate is opened.

## The Ireland purge

Files are copied to Ireland on purpose, and the app cannot delete them there. That is the protection against mistakes and attacks.
So the AWS administrator removes a deleted client's Ireland copies by hand, with a script beside `setup.sh`.

Run it in **AWS CloudShell**, signed in with the administrator's own credentials (it needs `jq`, which CloudShell has):

```bash
bash dr-purge-org.sh <organization-id>                          # dry run: counts what it would delete, deletes nothing
bash dr-purge-org.sh <organization-id> --yes                    # deletes the Ireland copies
bash dr-purge-org.sh <organization-id> --yes --also-london      # and London's old versions now, not at 90 days
```

- `<organization-id>` is the **Client id** shown on the deletion record in the console (the card prints the whole command), not the deletion record's own id. If the script finds no file at all for the id, it says so: check that you used the client id.
- It does a **dry run by default**. Only `--yes` deletes.
- It **refuses when the organization still has live files in London** (a sign that the organization was not deleted), unless
  `--include-live` is also given. Use that only when the deletion record says some files could not be deleted.
- It looks for London in `eu-west-2` and Ireland in `eu-west-1`. Set `LONDON_REGION` or `DR_REGION` to change that. `APP_STACK`
  names the app's stack (default `cmms-app`).
- **Do the first real run as a dry run on a throwaway organization**, created and deleted just for the test.

Afterwards an Owner presses **Mark as purged** on the deletion record, which saves the date and, when no file was left behind, makes the
[deletion certificate](#the-deletion-certificate) final.

## Public sign-up is closed

**Public sign-up is closed by default**, everywhere: the AWS and Azure templates and both deployment workflows now start with
`Auth:AllowRegistration` set to `false`. The sign-in page no longer offers "Create an organization". **CWorks creates every
organization**, trials included: an operator creates a trial the same way as a paid client, with Kind = Trial and an end date.

Deployments that already set `CMMS_ALLOW_REGISTRATION` to `true` keep it open. To close it, delete the variable or set it to
`false` and deploy again.

People join an organization by **e-mailed invitation** (the link works for 7 days and can be resent), and anyone can use
**Forgot password** on the sign-in page (the link works for 1 hour). The old way, an administrator typing a first password, stays
for people without e-mail, such as shared workshop accounts.

## Settings

Repository variables read by the deploy workflow ([DEPLOY_AWS.md](DEPLOY_AWS.md) lists the others):

| Variable | Default | Meaning |
|---|---|---|
| `CMMS_OPERATOR_BOOTSTRAP_EMAIL` | empty | Address of the first operator. Used only while no operator has finished setup. Needs e-mail on. |
| `CMMS_OPERATOR_NOTIFY_EMAIL` | empty | Gets a copy of each client's reminders (30, 14 and 7 days). |
| `CMMS_OPERATOR_ALLOWED_NETWORKS` | empty | Public address ranges (CIDR, comma-separated) allowed to reach the console's API. Empty means any. |
| `CMMS_ALLOW_REGISTRATION` | `false` | Let visitors create organizations from the sign-in page. Closed since 0.29.4. |

The deploy summary says only whether each of the three console variables is set, never its value.

## After the first deploy

Release checklist (do these before the first client):

- **Don't delete clients during a deploy.** From 0.29.7 a deletion is finished by a background job. If an older server is still
  running during the deploy and a client is deleted then, the older server leaves the record open, and the new server completes it
  too: the operator log would show `ClientDeleted` twice. Delete clients before the deploy starts or after it finishes.

- **SES sandbox:** until AWS grants production access, verify the first operator's address and every new client
  administrator's address in SES, or the invitations fail ([DEPLOY_AWS.md](DEPLOY_AWS.md#sending-e-mail)).
- **Ordinary e-mail for console-created clients:** with sign-up closed (the default), clear `CMMS_MAIL_ALLOWED_ORGS` or set it
  to `*`. Otherwise the clients you create get no ordinary notification e-mails. Invitations, password resets and subscription
  reminders are system e-mails and still go out.

1. **Try the console on a throwaway client.** Create a client, press **Delete** on it after suspending it, and confirm that
   deleting works from start to finish **through CloudFront and the web firewall** (the delete answers at once and the
   Deletions list shows it under **Deleting…** until it ends). The delete request carries a body, and a
   firewall or proxy rule that refuses a `DELETE` with a body would only show up here.
2. Run the Ireland purge as a dry run on that client (see above).
3. Check that the setup e-mail reached the first operator, and that sign-in works from an allowed address and answers 404 from
   a disallowed one, if you set the allow-list.
