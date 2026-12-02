# CMX 0.30.1: CWorks support access (design)

**Approved by the owner on 1 Dec 2026 ("Approve as 0.30.1").** Choices the owner made are marked **(owner)**; everything else is
Claude's call and is marked **(my call)**; the owner read and approved them with the document. Nothing is built. It is built as
**0.30.1**, after 0.30.0 is live (section 11).

## 1. Why

CWorks staff need to get inside a client's CMX organization for two reasons: to **help** (fix a setting, a PM schedule, a role, a
record the client got wrong) and to **train** (drive the client's own data on a projector while their people watch). Today the only
way in is a normal user account inside that client. That has three problems:

- **One e-mail address belongs to exactly one organization** (`AppUser.NormalizedEmail` has a globally unique index,
  `CmmsDbContext.cs:434`), so CWorks needs a different address for every client.
- **It takes one of the client's paid office seats** (`Seats.cs`), and the client sees it as just another person.
- The alternative, borrowing the client administrator's password, is worse: CWorks' changes then look like the client's own.

The console (`/operator`, 0.29.4) already gives every CWorks person their own sign-in with a phone code, the Owner and Support roles,
an operator log and an allowed-networks list. It can see a client's counts, dates and settings, but it can't open the client's data.
This feature adds that door: **Open client** in the console, no client password, no extra e-mail, no seat, and the client always told.

Success looks like: a CWorks operator opens MEG Engineering from the console, works in it with full administrator access, and leaves.
Every change shows in MEG's history as "CWorks (Mohamed)". MEG's people saw a banner while CWorks was inside, MEG's administrators
got one e-mail that day, and the visit is in MEG's activity log and in the console's operator log. No seat was used and no MEG
password or address was involved.

## 2. Decisions taken with the owner (1 Dec 2026)

| # | Question | Decision |
|---|---|---|
| D1 | Must the client agree before CWorks goes in? | **No: CWorks can always go in, and the client is always told** (a banner while CWorks is inside, a line in their activity log, an e-mail to their administrators). |
| D2 | What may CWorks change inside? | **Everything, always**: full administrator access from the start of every visit. |
| D3 | Which console roles may open a client? | **Owners and Support**, both. |
| D4 | The identity actions (set a person's password, change a sign-in e-mail, reset two-step, API keys, Settings › Security) | **Allowed.** Support visits can do everything an administrator can, these included. |
| D5 | How it is built | **Approach A**: one hidden "CWorks support" account in each organization (section 5). |

The owner did not object to these proposals from the conversation, which this document keeps as **(my call)**: no seat and never shown
as a person; the client's own sign-in rules don't apply to CWorks (CWorks' own do); a visit ends on **Leave**, when the console session
ends, or when the operator opens another client; web only; it follows the client's stage (read-only clients open look-only); at most one
e-mail a day per client. **Changed after the builder check (my call):** suspended clients can't be opened at all (renew first), instead
of opening look-only as played back, because suspension already ends every session and refuses every sign-in (section 6.4).

## 3. Goals, non-goals, anti-goals

**Goals**
1. **Open client** in the console for Owners and Support: one click puts the operator's browser inside the client's organization with
   full administrator access, under their own name.
2. No client password, no new e-mail address, no seat, no visible user row.
3. The client is always told: a banner on every page while a visit is on, a start and an end line per visit in the activity log, every
   change attributed to "CWorks (name)", and an e-mail to the client's administrators at most once a day.
4. The visit is protected by CWorks' own sign-in (password, phone code, CWorks' allowed networks) and dies with the console session.
5. The console keeps a list of each client's visits, and the operator log records each one.

**Non-goals**
- A client-side switch to allow or refuse CWorks **(owner, D1)**.
- A look-only mode or a "make changes" step **(owner, D2)**.
- Support visits in the **Android app** (no password to type there; the console is web only) **(my call)**. The banner still shows in
  the app to the client's own people, because the app uses the same pages.
- "View as this person" (seeing exactly what one client user sees, for "why can't Ahmed see X?"). A good later idea; not now.
- Screen sharing, co-browsing or recording visits.
- Changing how the console's own sign-in works.

**Anti-goals** (failure even if it technically works)
- A visit, or a change made in one, that the client can't see afterwards.
- CWorks taking a seat, or appearing as a person: in Users, people pickers, assignments, approval routing, e-mails, push, seat counts,
  the console's usage figures, or "last administrator" checks.
- A way into a client that skips CWorks' own sign-in: a support visit that outlives the console session, works after the operator is
  deactivated or reset, or works from outside CWorks' allowed networks.
- Weakening any rule for the client's own people (0.25.0 and 0.30.0 settings keep applying to them exactly as before).
- New English-only text in the Arabic interface.

## 4. What exists today, and constraints

- **Client sign-in** is ASP.NET Identity's application cookie. Claims carry the user id (`NameIdentifier`), `tenant_id` and
  `full_name` (`Infrastructure.cs`, `ClaimNames`). The session id lives in the cookie's **properties**, not its claims, because Identity's
  security-stamp refresh rebuilds the claims (`Sessions.cs` header comment). Every request runs `Sessions.ValidateAsync`.
- **Permissions** come from the database: `PermissionService.GetAsync(userId)` loads the person's roles; the system Administrator role
  gives every permission, including ones added by later releases.
- **Who acted** comes from `HttpTenantContext.UserName` (the `full_name` claim) into the activity log (`AuditLog`, `db.Actor`), and many
  records copy the actor's name when written (see "Copies of the name" in `SECURITY_AND_ACTIVITY.md`).
- **Service accounts** (0.26.0) are `AppUser` rows with `IsServiceAccount`; `People()` (`Identity.cs:160`) leaves them out, and that one
  filter feeds seats, user lists, pickers, approval levels, e-mail recipients (`EmailOutbox.UserIdsWithPermissionAsync`), subscription
  reminders and the console's usage. The hidden support account follows the same pattern.
- **The console** uses its own cookie scheme (`cmx.op`, path `/api/operator`), its own `OperatorSession` (8 hours at most, 30 minutes
  idle, ended when revoked or the operator is deactivated), and `NetworkAllowList` (`CMMS_OPERATOR_ALLOWED_NETWORKS`).
- **The console already acts inside a client** in one place: Excel imports run as "CWorks (operator's name)" (`ConsoleExcelEndpoints`).
  "CWorks (name)" is therefore the established way CWorks shows in a client's history.
- **The subscription gate** (`SubscriptionGate`) refuses changes while the client is read-only, suspended, or in the setup stage
  (`organization-setup`, 0.29.7).
- **0.30.0 (client security controls) is being built now** on `feature/security-0.30.0` and changes `Sessions.ValidateAsync`, the login
  path, Settings › Security and the console. It adds per-organization two-step requirements, allowed networks for office users, session
  limits, sign-in alerts, a security page with an access review, and the console's Owner-only **Reset two-step** for a client's
  administrator. **This feature is built after 0.30.0 is live, on top of it** (section 11).
- **Guard tests** (`AuditScopeTests`, `NameColumnTests`) must list every new table and name column; 0.29.7 failed CI twice for missing
  them. Run the db-free test classes before any push.
- Owner's standing rules: never print database passwords; keep the owner's e-mail address out of code and docs; no merge, push or
  release without the owner's explicit word.

## 5. Approaches

| | Approach | Trade-off |
|---|---|---|
| **A (chosen, owner D5)** | **One hidden "CWorks support" account per organization.** Created on the first visit. No password, no e-mail, every permission. The console signs the operator's browser into the normal client app as that account, with the operator's name and console session attached to the visit. | Least new code: every screen, permission and log works unchanged. Costs a short list of places that must leave the account out (section 6.6). A few screens that look a name up from a user id show "CWorks support" rather than the operator; the activity log and record history show "CWorks (Mohamed)". |
| B | One hidden account per operator per organization ("CWorks (Mohamed)" in each client). | The right name on every screen, but many hidden rows, cleanup when operators leave, and every client's hidden list grows. |
| C | No account: the client app accepts the console's own sign-in. | No extra rows, but every place that expects a signed-in person (comments, assignments, created-by, permissions, sessions, `/me`) changes. Riskiest, and it collides with 0.30.0's sign-in rewrite. |

## 6. The design

### 6.1 The hidden support account

- One `AppUser` per organization, marked as the support account (a new flag beside `IsServiceAccount`). Full name **"CWorks support"**
  (the same in Arabic: it is a brand name) **(my call)**. No password, no e-mail, no phone, no employee record, no site or branch limit.
- **Created on the first Open client** for that organization, not at provisioning and not by a migration, so nothing changes for a
  client CWorks never opens **(my call)**.
- **Every permission, always,** decided in `PermissionService` like the system Administrator role, but **not through the client's
  roles**: the account holds no role, so it never shows as a member of Administrator, and no client role change can strip it **(my call)**.
- It can't sign in by password, can't hold API keys or devices of its own outside a visit, and can't be edited, deactivated, anonymised
  or deleted through the client's API (refused like service accounts are). It is deleted with the organization.

### 6.2 Opening a client (console)

- The client's page in the console gets **Open client**, for **Owners and Support (owner, D3)**. A small dialog:

  ```
  Open MEG Engineering as CWorks support
  You'll have full administrator access. Every change shows in their history as "CWorks (Mohamed)".
  Their administrators are told by e-mail (once a day) and their people see a banner while you're inside.
  This browser is signed out of any CMX organization it's signed in to.
  Reason (optional, shown to the client)  [ Training session for the stores team        ]
                                                                    [Cancel] [Open client]
  ```

  The reason is optional, up to 200 characters **(my call)**. It goes into the client's activity log, the e-mail and the operator log.
- **Refused** when the client is suspended or due for deletion ("Reactivate the client first."), being deleted (a `ClientDeletion`
  exists) or a pending sign-up. Allowed for every other stage (section 6.4). Outside CWorks' allowed networks the whole `/api/operator` API already answers 404.
- On success the browser goes to the client app's home page as the support account.
- The client's page gets a **Visits** list: the last 20 visits (operator, started, ended and how, reason) **(my call)**.

### 6.3 The visit

- **One visit = one client session** (`UserSession` of the support account), linked to a new **support visit** record: organization,
  operator id and name, the operator's console session, started, ended, how it ended (Left, Console signed out, Console session ended,
  Operator deactivated or reset, Opened another client, Network), and the reason **(my call: a separate table, so the console's Visits
  list, the e-mail rule and the access review need no scan of sessions)**.
- **The operator's name and visit live in the cookie's properties (or are read from the session row), not in its claims**, for the same
  reason as `sid`: Identity's security-stamp refresh rebuilds the claims, and would put "CWorks support" back in `full_name`.
  `HttpTenantContext.UserName` gives **"CWorks (Mohamed)"** for every request of the visit.
- **The client cookie is a browser-session cookie** (not persistent) **(my call)**. One browser holds one client sign-in, so opening a
  client replaces any client sign-in already there, and opening a second client ends the first visit.
- **On every request** of a support session, `Sessions.ValidateAsync` also checks, at the same cache rhythm as today (at most 60 s
  stale):
  - the linked console session is still alive: not revoked, the operator still active, within the **8-hour maximum** counted from the
    console sign-in;
  - **idle time counts use in either place**: working inside the client touches the console session (at most once a minute, as the
    console does), so an hour of work inside MEG doesn't trip the console's 30-minute idle limit;
  - the request comes from **CWorks' allowed networks** (`NetworkAllowList`, when set).
  If any check fails, the visit ends and the request is refused with the usual signed-out signal.
- **Leave** (in the operator's strip, 6.5) ends the visit, clears the client cookie and returns to the client's page in the console.
  **Signing out of the console** ends all of that operator's visits. **Reset sign-in** or deactivating an operator ends theirs.
- Two operators can be in the same client at once; each has their own visit and name.

### 6.4 What CWorks can do inside

- **Everything an administrator can (owner, D2 and D4)**, on every site, including setting passwords, changing sign-in e-mails,
  resetting two-step, API keys and service accounts, roles, Settings › Security, imports and the organization export.
- **The client's stage still decides changes** **(my call, played back and not corrected)**:

  | Stage | A support visit |
  |---|---|
  | Active, Ending soon | Full access. |
  | Being set up (0.29.7) | **Full access**: CWorks is the one setting the client up. The setup gate lets support sessions through. |
  | Being set up, while a 4CSQL **import** of this client is running | **Look only** until it ends **(my call)**: the import machine is writing into the same organization. Refused with "A 4CSQL import is running into this organization. Changes open when it ends." |
  | Read-only | Look only. To change things, renew the client in the console first. |
  | Suspended, Due for deletion | **Can't be opened** **(my call, changed after the builder check)**. Entering Suspended revokes every session of the organization (`Subscriptions.cs`) and the web assumes a suspended organization is never signed in, so a look-only path would be new machinery for little use. Reactivate first. A visit already on when the client becomes suspended ends with everyone else's sessions. |

- **Allowed networks saved during a visit (my call, from D4).** 0.30.0 refuses to save a list that doesn't contain the saver's own
  address. In a visit that address is CWorks', which says nothing about the client's networks, so **that check is skipped for support
  visits** and replaced by a tick the operator must set: "I've checked that this list includes the client's office networks. If it
  doesn't, their office users can't sign in." The change is logged as "CWorks (name)" like any other. If it still locks the client out,
  the way back is the console's Owner-only **Clear allowed networks** (0.30.0, 6.9).

- Automatic jobs, e-mails to the client's people and push notifications triggered by CWorks' changes behave as for any administrator's
  change: they go to the client's people, never to the support account.

### 6.5 How the client is told

1. **Banner (owner, D1).**
   - The operator sees a strip on every page of the client app: **"You're in MEG Engineering as CWorks support (Mohamed) · Leave"**.
   - The client's own people, on the web, in the technician view and in the Android app, see while any visit is on:
     **"CWorks support (Mohamed) is working in your organization."** (English and Arabic). With two operators inside it names both.
   - **No new polling (my call, after the builder check).** On the office web it rides on the alert bell's existing check (every 2
     minutes), so it appears and goes within about 2 minutes. The technician view and the Android app learn it at their own refresh
     (every 15 minutes, or the next sync). Adding a once-a-minute call from every field phone on mobile data, against one production
     task, isn't worth it: the e-mail and the activity log are the dependable signals; the banner is a courtesy.
2. **Activity log.**
   - A security event when a visit starts ("CWorks support visit started", with the operator's name and the reason) and when it ends
     (with how it ended).
   - Every change in between is attributed to **"CWorks (Mohamed)"**, with source **Web**.
   - The activity log's person filter shows the support account once, as **CWorks support**, covering every visit.
3. **E-mail (owner, D1).** A system e-mail (not subject to e-mail opt-outs) to the client's administrators (people who can manage
   settings), in the organization's language:
   - "CWorks support (Mohamed) opened your CMX organization at 10:12 to help you. Reason: … Every change they make is listed in your
     activity log as CWorks (Mohamed)."
   - **At most one per organization per day** in the organization's time zone: the first visit of the day sends it; later visits that day
     don't **(my call)**. The activity log has every visit.
   - **Not sent while the client is being set up** (CWorks is expected inside then) **and not for Internal organizations** (CWorks' own)
     **(my call)**. The banner and the activity log still apply.
4. **Settings › Security** gets one plain line **(my call)**: "CWorks support can open your organization to help you. Every visit and
   change is in your activity log. [See visits]". The link opens the activity log filtered to CWorks support.
5. **0.30.0's access review** (the quarterly printable and JSON) gains a section **CWorks support visits** for its period: operator,
   started, ended, reason, number of changes **(my call)**.
6. **The trust page** (0.30.0, `/trust`, still hidden until the owner approves its text) should say that CWorks staff can open a client's
   organization to help, that every visit and change is shown to the client, and that the visit needs CWorks' own two-step sign-in. The
   owner approves that text with the rest of the page.

### 6.6 Where the support account is left out

The same places that leave out service accounts, through `People()` or its equivalent, plus a few that only matter for an account with
every permission:

- **Seats and usage**: plan limits, Settings › Users seat line, the console's usage figures.
- **People lists and pickers**: Settings › Users, People, every "assign to", requester, approver, contact and person picker, request
  types, approval levels, PM and work-order assignees, contract contacts, work groups, the planning board.
- **Routing and notifications**: approval routing and "My approvals" (it is never asked to approve, though a visit can approve a record
  in front of it), e-mail recipients (`UserIdsWithPermissionAsync` and friends), push, subscription reminders, 0.30.0's two-step nudges.
- **Administrator counts**: "last administrator" protections and 0.30.0's security page lists (administrators, people without two-step,
  inactive people) and access review lists of people.
- **0.25.0 and 0.30.0 sign-in rules**, which apply to the client's own people only: one session per person, password rules and expiry,
  two-step requirement, allowed networks (the account counts as an office user by its permissions), session limits, sign-in alerts and
  known devices. CWorks' own rules (6.3) apply instead.
- **Devices**: its sessions never appear in anyone's devices list or "sign out everywhere".
- **The organization export** (0.29.4): the account is left out of the people in the zip; activity entries keep "CWorks (name)"
  **(my call)**.
- **Anonymise, edit, deactivate, delete, set password, invite**: refused on the support account itself.

### 6.7 Logs

- **Operator log** (console): `ClientOpened` (client, reason) and `ClientVisitEnded` (client, how, duration). Owners and Support see it as
  today.
- **Client activity log**: as in 6.5. Both logs name the operator.

### 6.8 Consequences the owner accepted

- **A CWorks person can take over a client account** (D4): set a client person's password and sign in as them; from then on, their actions
  show as that person. Setting the password is logged as "CWorks (name)", and 0.30.0's sign-in alerts (when the client turned them on)
  e-mail the person about the new device.
- **Support inside a client can do more than Support in the console**: for example reset an administrator's two-step from inside the
  client (0.30.0, 6.7) although the console's own **Reset two-step** button is Owner-only, or download the organization export although
  the console's export is Owner-only. The documentation says so plainly.
- **The client can't refuse or end a visit** (D1). They see it, and can raise it with CWorks.

## 7. Data changes

- `AppUser`: the support-account flag.
- A new **support visits** table (platform-level, holding the organization id): operator id and name, console session id, client session
  id, started, ended, how ended, reason. Listed in `AuditScope` and `NameColumns` (guard tests).
- `UserSession`: a link to its support visit (null for everyone else).
- No change to existing rows; the support account is created lazily.

## 8. Documentation

- `CLIENT_CONSOLE.md`: a section **Opening a client**: who can, what the client sees, the stage table, how a visit ends, the accepted
  consequences in 6.8, and that the browser's own client sign-in is replaced.
- `SECURITY_AND_ACTIVITY.md`: **CWorks support visits**: the banner, the log lines, the e-mail, the person filter.
- The 0.30.0 trust page text (owner approves), the CHANGELOG, and the roadmap artifact once live.

## 9. Testing and acceptance

1. An Owner and a Support operator each open a client; the client app works as an administrator on every site; no seat is counted; the
   account appears in no list, picker or e-mail recipient list.
2. A change made in a visit shows "CWorks (name)" in the activity log and the record's history; after a security-stamp refresh it still
   does.
3. The visit ends on Leave, console sign-out, console session end (8 hours; 30 idle minutes counting client use), operator deactivated
   or reset, opening another client, and a request from outside CWorks' allowed networks.
4. The stage table in 6.4, including the setup stage with and without a running import.
5. The client's 0.25.0 and 0.30.0 rules (one session per person on, allowed networks set, two-step required, short session limits) don't
   block the visit, and still apply to the client's own people.
6. The banner shows to the client's people on the office web within about 2 minutes (the bell's check) and goes after Leave; the
   technician view shows it at its next refresh; the operator's strip shows with Leave. Saving allowed networks in a visit needs the
   tick, and skips 0.30.0's own-address check.
7. The e-mail: once a day per client in its time zone; not during setup; not for Internal; English and Arabic.
8. The console's Visits list and operator log; 0.30.0's access review section.
9. Refused: opening a client that is suspended, due for deletion or being deleted; signing in to the support account by password;
   editing or anonymising it through the API.
10. Arabic: every new text, reviewed as usual.

## 10. Left to the builder

- Names of classes, endpoints, columns, flags and translation keys.
- Exactly how the client web learns that a visit is on (a field on an existing call is expected).
- How the support session's name reaches `HttpTenantContext` (cookie properties or a per-request lookup), as long as 6.3 holds.
- The banner's look within the Control Room UI.
- Which screens look a name up from a user id and therefore show "CWorks support"; list them in the docs rather than change them.
- Points the builder check raised, for the builder to settle (none changes the design):
  - **Several tabs:** after Open another client, an older tab carries the new client's cookie; it must land on the new client (or the
    sign-in page), never mix the two.
  - **A visit that ends by itself** (idle, 8 hours, network, operator reset): its end line in the client's activity log and the operator
    log is written when the end is noticed, by the next request or a housekeeping pass.
  - **No roles:** the support account holds no role, so the menu and the home page (both role-driven, 0.22.0) need the same answer as the
    Administrator role.
  - **0.30.0's "every sign-in goes through the gate" source scan** needs a named exception for the console's support sign-in, which
    goes through CWorks' own checks instead.
  - **Changes per visit** for the access review: counted from the activity log by the visit's session and time span.
- 0.30.0 was at task 7 of 24 when this was written: its networks, session limits and access review aren't built yet. Plan against
  0.30.0 as merged, not against its plan.

## 11. Where it fits in the roadmap

- **After 0.30.0 is live**, because it changes the same sign-in code (`Sessions.ValidateAsync`, the login checks), Settings › Security and
  the access review that 0.30.0 is building now. Building it in parallel would mean a hard merge in the sign-in path.
- **0.30.1 (owner, 1 Dec 2026)**, right after 0.30.0 and before 0.31.0 (Ask CMX), like the 0.29.x client-readiness releases. It is a
  medium release (roughly 10 to 12 build tasks).
- **The build plan is written once 0.30.0 is live**, against the code as merged (section 10), on this branch rebased onto main.
- **Owner's go-ahead (1 Dec 2026, "Build and release it all"):** once 0.30.0 is live, plan, build, merge, run `release.sh 0.30.1`, push and
  deploy without waiting for the owner, as was done for 0.30.0. Passwords, the owner's personal data, destructive AWS changes and the
  owner decisions above still go back to the owner.
