# CMX 0.29.4 — Client console (design)

Agreed with the owner on 28 November 2026. Choices the owner made are marked **(owner)**; everything else is Claude's call and is
marked **(call)** so the owner can check it while reading.

## Intent

CMX is moving from a product CWorks installs (4CSQL, on Windows) to a cloud service CWorks sells by subscription. CWorks needs to
run that business from inside CMX: create each client's organization, decide how many people the client pays for, see how much
each client uses, and end access cleanly when a subscription ends — without editing the database by hand, which is the only way
today. This release builds that console. The next release (0.29.5) adds importing a client's data from it.

## Goals

- CWorks staff ("operators") have their own console at `/operator`, separate from every client account, protected by an
  authenticator code on every sign-in.
- Operators create client organizations (trial or paid) with user limits and subscription dates, and invite the client's first
  administrator.
- Each client pays per user, by type **(owner)**: office users and technicians each have a limit; requesters are free and
  unlimited; API keys and system accounts never count. CMX enforces the limits.
- Operators see each client's usage at a glance and in detail.
- The subscription cycle runs itself **(owner)**: reminders 30, 14 and 7 days before the end; read-only for 14 days after the end;
  then suspended (every session on every device ends); 90 days later the operator is asked whether to delete. Operators can suspend
  or reactivate at any time.
- Public sign-up closes **(owner)**: only operators create organizations; trials are organizations an operator creates with an end
  date and small limits.
- People join by e-mailed invitation and can reset a forgotten password themselves **(owner)**.
- A full organization export exists (needed before deletion), and deletion leaves a record.

## Non-goals

- Taking payments or issuing invoices: billing stays manual; CMX enforces dates and limits only.
- Plan tiers that switch modules (purchasing, contracts, AI) on and off — possible later, not now.
- Importing client data (4CSQL or Excel) from the console: release 0.29.5 (see the end).
- Restoring an export into a blank organization (0.30.0, client data rights).
- Two-step sign-in for client users (0.30.0); this release builds it for operators only, in a way 0.30.0 can reuse.

## Anti-goals (a failure even if it "works")

- Any live client losing access or data because of the upgrade. Every existing organization starts as paid, unlimited, with no end
  date; nothing changes for them until an operator sets a plan.
- Operators reading a client's records. The console shows counts, dates and settings — never work orders, assets, people's
  details beyond the administrators' names and e-mails, or files.
- A client operator account that can be reached with a client password, or a client account that can reach the console.
- A person silently cut off: limits stop *adding* people, never remove anyone; reaching a limit shows a plain message.
- Losing a technician's offline work: changes queued on a phone while the organization is read-only are kept, not discarded.
- An e-mail or IP address in any log line (the 0.29.0 rule).

## Constraints

- Same app, same database, same deploy pipeline (`deploy-aws.yml`); no new AWS service except what a setting needs.
- Organization data stays isolated by the existing tenant filters; the console reads across organizations only through queries
  written for it, reviewed against the guard tests (`GuardFilterLiftTests`).
- Client-facing texts (limit messages, read-only banner, reminder e-mails, sign-in refusals) in English and Arabic. The console
  itself is English only **(call)**: its users are CWorks staff.
- Tests first for every behaviour, as in earlier releases. One migration, safe on live data.
- Release with `scripts/release.sh 0.29.4` after 0.29.3 (the Control Room UI) is merged. The build starts only once 0.29.3 is
  on main (its scheduled build runs on 29 November and waits for the owner's review); this branch is then rebased, and the
  console's screens use 0.29.3's tokens and components directly, with no later restyle pass.

## Approaches

1. **Two releases: console (0.29.4), then import (0.29.5)** — chosen by the owner. The console can be used sooner, and the riskier
   cloud-restore work is tested on its own.
2. One combined release — rejected: nothing usable until all of it is done.
3. Console only, migrations as a manual AWS procedure — rejected: every migration would need someone at the command line.

## The design

### Operators and the console

- **Operator accounts** are their own records, not users of any organization **(call)**. Roles **(call)**:
  - *Owner*: everything below.
  - *Support*: sees the client list and usage, resends an administrator invitation, signs a client's administrator out
    everywhere; cannot create clients, change plans or dates, suspend, reactivate, export or delete.
- **Sign-in**: e-mail + password + a 6-digit code from an authenticator app (RFC 6238 TOTP), with 10 one-time recovery codes
  shown once. No "remember this device". Sessions last 8 hours, idle timeout 30 minutes **(call)**. Sign-in refusals reuse the
  existing guard and are logged without addresses.
- **First operator** **(call)**: a deploy setting names one e-mail address; at start-up, if no operator exists, CMX e-mails that
  address a single-use link (valid 24 hours) to set a password and an authenticator. The setting does nothing once an operator
  exists. Further operators are invited from the console by an owner.
- **Network restriction** **(call)**: an optional list of allowed address ranges for `/operator` (a deploy setting); empty = any.
- **Everything is logged**: each console action (who, what, which client, before → after, when) in an operator log shown in the
  console. Changes a client should know about (plan, limits, dates, read-only, suspension, reactivation) also appear in that
  client's own activity log as "CWorks".

### Clients and plans

Each organization gets a plan **(owner)**:

| Field | Notes |
|---|---|
| Kind | Trial, Paid or Internal (CWorks' own organizations; never reminded, never suspended automatically) |
| Office users limit, Technicians limit | whole numbers; empty = unlimited |
| Starts on, Ends on | dates in the organization's time zone; Ends on empty = no end |
| Notes | free text for CWorks (e.g. contract number) |

**Creating a client** (owner operators): name, short address name (slug), default language, kind, limits, dates, and the first
administrator's name and e-mail. CMX creates the organization with its usual starting lists and roles and sends the administrator
an invitation (in the organization's language) to set a password. A trial is created the same way with Kind = Trial.

**Upgrade of existing organizations**: Kind = Paid, no limits, no end date; CWorks' own demo organizations can be switched to
Internal by an operator.

### User types and limits **(owner: option 1)**

A person's type comes from what their roles let them do **(call)**, not from role names (clients create their own roles):

- **Requester**: every permission they have is in the requester set (create and follow own requests; see locations and assets).
- **Technician**: every permission is within the default Technician role's set plus the default Viewer role's set (carry out
  work, record readings and stock moves, raise requests and purchase requests, and look at anything a viewer can, reports and
  purchase orders included). So read-only people count at the technician rate **(owner)**.
- **Office user**: anything beyond that.
- Inactive and anonymised people, API keys and system accounts don't count.

Enforcement, on the server:

- Adding a person, reactivating one, or changing their roles is refused when it would take the organization over its limit for
  that type, with a message that names the type and the limit ("Your plan includes 5 office users. Ask CWorks to add more."), in
  English and Arabic.
- Editing a role so that its people would move up a type is refused the same way when the move would exceed a limit (the message
  says how many people it would move).
- Lowering a limit below current use is allowed: nobody loses access; the organization is flagged *over limit* in the console
  and can't add people of that type until it is back under.
- The organization's Settings › Users page shows "4 of 5 office users · 12 of 15 technicians · 31 requesters".

### Usage

- **Client list**: name, kind, state, ends on, office users and technicians used/limit, people active in the last 30 days, last
  sign-in anywhere, storage used, work orders created in the last 30 days, AI actions and cost this month; sortable and
  filterable (ending soon, over limit, read-only, suspended, trials).
- **Client page**: the same, with the plan, the dates, the administrators (names and e-mails only), devices signed in, a
  12-month history of users and work-order counts, and the operator log for that client.
- All numbers come from data CMX already keeps (people and roles, sessions, attachment sizes, AI call log, work orders) **(call)**;
  a nightly job stores one usage row per organization per day for the history.

### Subscription cycle **(owner: numbers)**

States: *Active* → *Ending soon* (30 days before Ends on) → *Read-only* (from Ends on, 14 days) → *Suspended* → *Due for deletion*
(90 days after suspension) → *Deleted*. A daily job moves organizations along and sends e-mails. Kind = Internal and no Ends on:
never moves.

- **Reminders** 30, 14 and 7 days before Ends on: e-mail to the organization's administrators (people allowed to manage settings)
  in the organization's language, and to the operators' notification address. Each reminder is sent once.
- **Read-only**: everyone can sign in, look things up, print and export; nothing can be changed. The server refuses every change
  with a clear code; web and phone show a banner ("Your CMX subscription ended on 1 Mar. You can view and export your data until
  15 Mar. Contact CWorks to renew."). The phone keeps queued changes and says they will be sent when the subscription is
  renewed. Automatic jobs that change data (PM generation, contract renewals) pause; reminders and e-mails about overdue work stop.
- **Suspended**: no one can sign in (message: "This organization's CMX subscription has ended. Contact CWorks."); every session on
  every device is ended at once; API keys stop; all automatic jobs skip it. Data is kept.
- **Due for deletion**: listed in the console; nothing happens without an owner operator.
- **Suspend now / Reactivate** (owner operators), with a reason, at any time **(call)**:
  - A manual suspension (for example for non-payment while Ends on is months away) holds until someone presses Reactivate;
    changing the dates does not lift it.
  - Reactivate asks for a new Ends on (or "no end") whenever the current one has passed, so the organization always returns
    to Active with a future end date. There is no second read-only period.
  - Moving Ends on into the future returns an organization from any state the dates put it in (Ending soon, Read-only,
    Suspended) to Active; that is how a late renewal is recorded.
- **Coming back after a pause** **(call)**: PM schedules move forward to their next due date from today instead of creating a
  work order for every occurrence missed while the organization was read-only or suspended; the client's activity log says
  how many were skipped on each schedule. A contract renewal that fell due during the pause runs once.

### Export and deletion

- **Full export** (owner operators, and the client's administrators while Active or Read-only): a background job builds a zip —
  one readable JSON file per kind of record (everything the organization owns), the files themselves, and a short read-me —
  stored privately and downloadable for 7 days by link from the console or the client's settings.
- **Delete** (owner operators, only when Suspended or Due for deletion, typing the organization's name to confirm): removes all
  of the organization's records and files, its exports included.
  - It needs either a completed export from the last 30 days or a ticked "Delete without an export" with a reason; both are
    recorded. The console reminds the operator to download the export first, since it goes with the organization **(call)**.
  - A **deletion record** is kept: organization name, dates, who asked, counts removed, and when the backup copies are gone.
  - Database backups expire on their own; the record states the date (the longest is the monthly snapshot, about 12 months).
  - Files copied to Ireland are kept there on purpose: the app cannot delete them, which is the protection against mistakes
    and attacks, and deletions in London are not copied across. So Ireland copies need a manual step **(call)**. The record
    shows "Ireland file copies: waiting for purge" with the command for the AWS administrator: a script beside `setup.sh` that
    removes every version of that organization's files in Ireland. The operator marks it done, and the record shows the date.
    Export zips are stored under the organization's own files so the same purge covers them.

### Closing public sign-up

Sign-up is off by default (`Auth:AllowRegistration` false); the sign-in page loses "Create an organization". The e-mail-confirmed
self sign-up from 0.29.0 stays in the code behind that setting. Invitations replace it.

### Invitations and passwords **(owner)**

Today a client administrator types each person's first password, and there is no "Forgot password". This release replaces that:

- **Invite by e-mail**: client administrators add a person with name, e-mail and roles, without a password; CMX e-mails a
  single-use link (in the person's or the organization's language) to set one. The link expires (7 days **(call)**) and can be
  resent; until it's used the person shows as "Invited". Invited people count against the limits like active ones (otherwise
  invitations would get around them) **(call)**. The console's first-administrator invitation and Support's "resend" use the
  same mechanism; for someone who already has a password, a resend works as a reset.
- **Forgot password**: a link on the sign-in page (web and phone) sends a single-use reset link (valid 1 hour **(call)**). The
  answer on screen is the same whether or not the address exists. Using the link ends that person's other sessions.
  Requests are rate-limited and logged without addresses. People in a suspended organization get no link.
- The old way (an administrator typing a password) stays available for people without e-mail, such as shared
  workshop accounts **(call)**.
- All of these e-mails are in English and Arabic.

## Next release: 0.29.5 Client data import **(owner)**

From a client's page in the console, two paths:

- **Migrate from 4CSQL**: upload the client's `.bak`; CMX restores it into a temporary database beside the live one, runs the 4CSQL
  importer (dry run first, then for real) into the organization, shows the report, and removes the temporary database.
- **New client import**: start CMX's existing Excel workbook import for the client (assets, locations, parts, PM and more, with
  the downloadable template); the client's administrator can also run it from their own settings.

## Left to the builder

- Where each piece lives, the exact data model (one migration), and the operator authentication scheme (a separate cookie scheme
  and path is expected), within the decisions above.
- The precise permission sets for Requester and Technician, taken from the default roles, and how a role edit is measured.
- The export format's details (file per entity, naming, size limits) and where the zip is stored (the existing private files
  bucket).
- Exact wording of messages and e-mails, in plain language, with Arabic for client-facing ones.
- Splitting into tasks; the console's screens follow the Control Room design (0.29.3).
