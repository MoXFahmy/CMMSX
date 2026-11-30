# Client console (0.29.4)

The console is where CWorks runs CMX as a subscription service. From it, CWorks staff (called **operators**) create each client's
organization, set how many people the client pays for, see how much the client uses, and end access cleanly when a subscription
ends. It lives at `/operator` on the same address as the app. It is for CWorks staff only: it never shows a client's work
orders, assets, files or people, only counts, dates, settings and the administrators' names and e-mail addresses.

This page is for the CWorks administrator who sets the console up and runs it. Billing stays manual: CMX enforces dates and
limits, and takes no payments.

Sign-up is closed. See [Public sign-up is closed](#public-sign-up-is-closed).

## Contents

1. [The first operator](#the-first-operator)
2. [Operator roles](#operator-roles)
3. [How operators sign in](#how-operators-sign-in)
4. [Limiting where the console can be reached from](#limiting-where-the-console-can-be-reached-from)
5. [Plans and user types](#plans-and-user-types)
6. [The subscription cycle](#the-subscription-cycle)
7. [What read-only means](#what-read-only-means)
8. [Export a client's data](#export-a-clients-data)
9. [Delete a client](#delete-a-client)
10. [The Ireland purge](#the-ireland-purge)
11. [Public sign-up is closed](#public-sign-up-is-closed)
12. [Settings](#settings)
13. [After the first deploy](#after-the-first-deploy)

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
| **Owner** | Everything: create clients, change plans and dates, suspend and reactivate, export, delete, mark the Ireland purge done, add and manage operators, reset another operator's sign-in. |
| **Support** | See the client list, each client page, usage, the deletion records and the operator log. Resend an administrator's invitation. Sign a client's administrator out everywhere. Nothing else. |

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

## How operators sign in

- E-mail, **password** of 12 to 128 characters, and a **6-digit code** from an authenticator app on every sign-in. (The code is
  the standard time-based kind: 6 digits, changing every 30 seconds.) There is no "remember this device".
- **10 recovery codes** are shown once at setup. Each can be used one time, instead of the authenticator code.
- **Lockout:** after 5 wrong passwords or codes, the account is locked for 15 minutes. Anyone who knows an operator's e-mail
  address can keep that operator locked out by trying again; the allow-list below is the protection against it.
- A **session lasts 8 hours** at most and ends after **30 minutes** without use.
- Operators are separate from every client account. A client password never opens the console, and an operator password never
  opens a client.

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
  copy, where it stays until the client is deleted and purged (the purge covers it).
- Large organizations: the zip is built in the server's temporary disk and then uploaded to S3 in one piece, so the size is
  limited by the temporary disk and by S3's single-upload limit of **5 GB**. If an export fails for size, tell a developer.

## Delete a client

Only an **Owner** can delete, and only when the client is **Suspended** or **Due for deletion**.

1. Download the export first. It is deleted together with the organization.
2. Press **Delete**, and **type the client's name** to confirm.
3. The delete needs an export finished in the **last 30 days**. Otherwise tick **Delete without an export** and give a reason;
   the reason is recorded.

**What happens at once:** every record of the organization and every file (attachments, logo, imports and its export zips) is
erased in London. People's sessions end. The deletion cannot be undone.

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

A very large delete can take longer than the load balancer allows for one request (it may show a timeout in the browser). The work
still finishes. Open the **Deletions** list to check.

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

Afterwards an Owner presses **Mark as purged** on the deletion record, which saves the date.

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

- **SES sandbox:** until AWS grants production access, verify the first operator's address and every new client
  administrator's address in SES, or the invitations fail ([DEPLOY_AWS.md](DEPLOY_AWS.md#sending-e-mail)).
- **Ordinary e-mail for console-created clients:** with sign-up closed (the default), clear `CMMS_MAIL_ALLOWED_ORGS` or set it
  to `*`. Otherwise the clients you create get no ordinary notification e-mails. Invitations, password resets and subscription
  reminders are system e-mails and still go out.

1. **Try the console on a throwaway client.** Create a client, press **Delete** on it after suspending it, and confirm that
   deleting works from start to finish **through CloudFront and the web firewall**. The delete request carries a body, and a
   firewall or proxy rule that refuses a `DELETE` with a body would only show up here.
2. Run the Ireland purge as a dry run on that client (see above).
3. Check that the setup e-mail reached the first operator, and that sign-in works from an allowed address and answers 404 from
   a disallowed one, if you set the allow-list.
