# CMX 0.30.0: client security controls (design)

**Approved by the owner on 30 Nov 2026 ("Approve design").** Nothing is built yet. The roadmap card is in the private artifact "Maximo Parity
Roadmap" (`v: "0.30.0"`). Marked **(my call)** = a choice made while writing this document, for the owner to check.

## 1. Why

CMX is about to be sold to clients moving off 4CSQL, and enterprise buyers check security first. 0.29.0 secured the platform
(firewall, headers, backups) and 0.29.4 gave CWorks a console with two-step sign-in. 0.30.0 gives each **client's administrator** the
same kind of controls over their own organization, lets CWorks **show** its security in public, and closes the security items left
over from earlier releases. It is the roadmap's "secure foundation" milestone.

Success looks like: a client administrator can require two-step sign-in for their administrators (web and phone), limit sign-in to
their networks, set session limits, see their security at a glance, run and download a quarterly access review, and get a monthly copy
of their data; CWorks can hand a client a deletion certificate and point anyone at a public trust page.

## 2. Decisions taken with the owner (30 Nov 2026)

| # | Question | Decision |
|---|---|---|
| D1 | Who must use two-step sign-in on release day | **Nobody until the organization's administrator opts in.** Administrators are reminded at sign-in; the security page shows who has no two-step. |
| D2 | Passkeys | **On the web now; in the phone app later** (with the iOS app, 0.39.0). Phone users use the 6-digit code. |
| D3 | Does a requirement apply in the Android app | **Yes, the same rule.** |
| D4 | Trust page | **Inside CMX** at `cmx.cworks.com.eg/trust`, English and Arabic. Claude drafts the text from the stack's facts; **the owner approves it** before release. |
| D5 | How two-step is built | **Approach A**: reuse the 0.29.4 console pattern (section 5). |
| D6 | Release shape | **One release, one branch, built in two halves**: sign-in first, then governance. |
| D7 | SCIM | **Left out** until company sign-in (SSO) comes back. Proposed in the first message; the owner did not object. |
| D9 | Trust page under an unattended release | **Ships hidden until the owner approves the text.** `/trust` says it is coming soon and nothing links to it while `Trust:Published` (GitHub variable `CMMS_TRUST_PAGE_PUBLISHED`) is off; on the owner's OK the variable is set and the app redeployed. `/trust/verify` works either way. |
| D10 | Security contact | **Empty for now.** `security.txt` stays off (404) and the trust page says to contact CWorks until `CMMS_SECURITY_CONTACT` is set. |
| D8 | Who allowed networks cover | **Office users, on every device** (web and Android app). Technicians and requesters sign in from anywhere. Decided after the builder check found that an app exemption could be faked. |

## 3. Goals, non-goals, anti-goals

**Goals**
1. Two-step sign-in (authenticator app; passkeys on the web) that an organization can require for groups of people, with recovery codes.
2. Allowed networks per organization; e-mails for a sign-in from a new device or a new country.
3. Session limits (idle and maximum), sign out everywhere, and an administrator forcing a person out.
4. A security page: two-step coverage, administrators, API key age, inactive people, and a quarterly access review (printable PDF and JSON).
5. A monthly export option and a deletion certificate.
6. A public trust page (plus `security.txt` and a public verification page).
7. The carry-overs listed in section 8.

**Non-goals**
- SCIM provisioning and identity-provider groups (wait for SSO).
- Passkeys inside the Android app (0.39.0).
- "Remember this device" for two-step **(my call)**: the console has none either; passkeys are the comfortable path on the web.
- Server-made PDFs. As decided in 0.23.0, "PDF" means the browser's **Save as PDF** from a print page.
- Restoring an export into a blank organization. The roadmap card's "done" line mentions it, but there is no importer for CMX's own
  export yet; it fits with the importer work (0.46.0) **(my call, owner to confirm)**.
- The other 0.29.4 polish items (invite switch default, `/login?email`, backup-days doc, TouchOnce markers, bare download error,
  `release.sh` drive folder) unless they touch code this release changes anyway.

**Anti-goals** (failure even if it technically works)
- Anything changes for an organization before its administrator sets it up (CMX's standing rule).
- An organization locks out its last administrator with no way back. Every lock has a recovery path (section 6.9).
- A second way to a session that skips the new checks.
- Keeping visitors' IP addresses. CMX keeps none today (0.29.0); 0.30.0 keeps only a **country** per sign-in.
- New English-only text in the Arabic interface.

## 4. Constraints

- Builds on: the client sign-in in `Features/AuthEndpoints.cs` (password → `CompleteSignInAsync` → a `UserSession` row and the
  `sid` in the cookie, checked in `Infrastructure/Sessions.cs`), the console's `Totp`, `Base32`, `RecoveryCodes`, `NetworkAllowList`,
  `OperatorAuth` (pending ticket pattern), `OrganizationExports*`, `ClientDeletion`, Settings › Security (`SecuritySettings`, 0.25.0),
  the devices list (`DeviceEndpoints`), `VisitorAddress` (CloudFront-Viewer-Address), `SignInGuard`, the activity log.
- The Android app is a Capacitor web view around `https://cmx.cworks.com.eg/tech/`; its sign-in page **is** the web sign-in page. It
  identifies itself with `4CCMMS-Android/<version>` in the user agent. Phone sign-ins last 30 days by design (offline queue).
- Clients make their own roles, so groups are defined by **permissions**, as 0.29.4 did for user types.
- ASP.NET Core Identity 10 (`AddIdentityCore`, `IdentityUserContext<AppUser, Guid>`); .NET 10 Identity has **built-in passkeys**
  (`SignInManager.MakePasskeyRequestOptionsAsync`, `PerformPasskeyAssertionAsync`, `UserManager.AddOrUpdatePasskeyAsync`), which
  needs Identity's store schema version 3 (a new passkeys table).
- Everything in English and Arabic. Server text goes through `Translator.T`; the guard tests for English-only messages and fixed
  left/right stay green.
- **Release order:** 0.29.7 (client data import) is being built in parallel and ships first. This branch is rebased onto main once
  0.29.7 is merged; expect an EF model-snapshot conflict. The gate runs again on the combined code. No merge, push or release without
  the owner's OK.

## 5. Approaches considered (for two-step sign-in)

- **A. Reuse the console pattern (chosen).** Password → a 5-minute pending ticket → code, recovery code or passkey → CMX's own
  `UserSession`. The TOTP and recovery-code code moves to a shared place and gets the 0.29.4 hardening. Passkeys use .NET 10's
  built-in checks. One sign-in design that has been reviewed and is live; one session system.
- **B. ASP.NET Identity's own two-factor.** Less code at first, but Identity stores the authenticator key and the recovery codes as
  plain text in its token table, and its two-factor cookies bypass CMX's device sessions and the one-session rule. Making it safe means
  overriding most of it.
- **C. Passkey first.** Passkeys replace password and code. The Android app can't use passkeys yet, and every person would learn a
  new sign-in. Wrong order for this release.

## 6. Part 1: sign-in

### 6.1 Who must use two-step

Settings › Security › **Two-step sign-in** (permission `settings.manage`) has four ticks. Nothing is ticked on release day (D1).

| Group | Who (by permission, from all their roles) |
|---|---|
| **Administrators** | `users.manage` or `settings.manage` |
| **Approvers** | `purchasing.approve` or `purchasing.approveRequests` |
| **Buyers** | `purchasing.create` |
| **Everyone** | every person who signs in (overrides the other three) |

- Service accounts and API keys are never covered.
- Saving shows a count before it takes effect: "12 people will be asked to set up two-step at their next sign-in; 3 already use it."
- A person covered by a group must use two-step **at their next sign-in** on the web or the Android app (D3). Their current sessions
  keep running **(my call)**; the security page lists "signed in without two-step" with a **Sign them out** button.
- A person who gains a covered permission later (role change) is asked at their next sign-in.
- Anyone may turn on two-step for themselves even when it isn't required.
- **Administrators are reminded (D1):** while no group is ticked, a person with `settings.manage` sees a dismissable note after sign-in
  ("Protect your organization: require two-step sign-in for administrators") once a week at most, linking to the setting **(my call)**.

### 6.2 Methods

- **Authenticator app:** RFC 6238 (SHA-1, 6 digits, 30 s), the console's `Totp`, issuer "CMX" and the person's e-mail (or name when
  there is no e-mail) as the account. A code is accepted for the current step ±1 and never twice (`LastTotpStep`).
- **Recovery codes:** 10 one-time codes `XXXX-XXXX`, shown once at setup, downloadable as a text file, replaceable ("Make new codes"
  ends the old ones). Stored as a **keyed hash** (section 6.8).
- **Passkeys (web only, D2):** Identity 10's passkeys with user verification **required**. A passkey sign-in counts as two-step on its
  own (something you have plus a fingerprint, face or PIN), the industry norm. Several passkeys per person, each named ("MacBook Touch
  ID"). The passkey button is hidden in the Android app and on any host other than `App:PublicUrl`'s (a passkey is tied to the
  domain; the old CloudFront address still answers).
- A person who is required to use two-step must have **an authenticator app**; passkeys are an extra **(my call)**, because the phone
  app can't use passkeys yet and covered people may sign in there.

### 6.3 Setting it up

- **My account › Two-step sign-in** (from the menu that holds Devices):
  - Set up the authenticator app: QR code, the secret as text, and on the phone an **Open in authenticator app** link (`otpauth://`),
    because a phone can't scan its own screen. Confirm with a first code. Then the recovery codes.
  - Add or remove passkeys (web), rename them.
  - Make new recovery codes.
  - Turn two-step off, only when no group covers the person; needs the current password and a code.
- **At sign-in, when required but not set up:** after the right password the person goes straight into the same setup (holding the
  pending ticket), and the setup ends in a session. They can't skip it.
- E-mails to the person (system e-mails, when they have an address) **(my call)**: two-step turned on, turned off, reset by an
  administrator, recovery codes replaced, passkey added. Each is in the activity log as well.

### 6.4 The sign-in flow

1. `POST /auth/login` checks the password exactly as today: per-address guard, lockout, suspended organization, sign-up pending,
   then **allowed networks** (6.5), then password expiry/rules (renew first).
2. If the person has two-step, or is required to: no session yet. The answer is `403 {code: "two-step", methods: [...]}` (or
   `"two-step-setup"`) and a **pending ticket** cookie (5 minutes, its own path under `/api/auth/two-step`, holding the person, when the
   password was right, the security stamp, and the sign-in's options: keep me signed in, technician view, end other sessions).
3. `POST /auth/two-step` with a code or a recovery code, or the passkey ceremony, then `CompleteSignInAsync` as today.
4. **One session per person** (0.25.0) asks its question **after** the second step, and the answer is sent without typing the code
   again (the verified ticket carries it).
5. **Every path to a session goes through this gate**: sign-in, renew-password, passkey sign-in, and the sign-up owner's e-mail link
   (no requirement can exist for a brand-new organization, but the gate still runs). A guard test scans the source and fails if any
   other code calls `SignInAsync`/`SignInWithClaimsAsync`/`PasskeySignInAsync` for the app's cookie.
6. Wrong codes count toward the person's lockout (Identity's 8 tries / 10 minutes) and the per-address guard. A ticket from before the
   person's last successful sign-in, or with a stale security stamp, is refused.
7. **Passkey sign-in** ("Sign in with a passkey" on the web sign-in page, after the e-mail is typed **(my call)**; no username-less
   sign-in) runs the same checks from step 1 except the password ones. When the person's password has expired, or an administrator
   asked for a new one, the page asks for a **new password without the old one** before the session starts **(my call)**: a passkey
   with a fingerprint, face or PIN is stronger proof than the old password, and otherwise the session would be refused on its first
   request (`Sessions.ValidateAsync` refuses expired passwords). Renewing with only a password still needs the old password and,
   when the person has two-step, the second step first.
8. The technician view and the Android app use the same pages; the phone shows only code and recovery code.

### 6.5 Allowed networks per organization

Settings › Security › **Allowed networks**:
- A list of public address ranges (CIDR or single addresses, IPv4/IPv6), parsed by the console's `NetworkAllowList` rules.
- Empty = from anywhere (today).
- **Who it covers (D8, owner, 30 Nov): office users, on every device.** "Office user" is 0.29.4's user type (anyone whose roles go
  beyond technician and viewer; see `CLIENT_CONSOLE.md`). They sign in, and use CMX, only from the listed networks, on the web and in
  the Android app alike. Technicians and requesters sign in from anywhere (field work on mobile data). The rule follows the **person**,
  not the device, because the app is recognised only by its user agent, which anyone with a password can fake.
- One extra tick, off by default: **also API keys**.
- A person whose roles change from technician to office user is covered from their next request.
- Checked **after** the password is right, like a suspended organization, so a stranger learns nothing about the organization. The
  answer: "Sign-in to this organization isn't allowed from your network. Ask your administrator."
- On later requests from outside the list, the request is refused (403 with a header the web turns into the same message); the session
  is not ended, so it works again back on an allowed network **(my call)**.
- **Lock-out protection:** saving a list that doesn't include the address you're saving from is refused, with that address shown.
- Private ranges are refused when saving (behind CloudFront a missing viewer address falls back to a private one; see
  `CLIENT_CONSOLE.md`).
- The visitor's address is `VisitorAddress.Ip` (CloudFront-Viewer-Address), used in memory only, never stored.

### 6.6 Sign-in alerts (new device, new country)

Settings › Security › **Sign-in alerts**, off by default (D1 rule). When on:
- **New device:** sign-in sets a random device key in a long-lived cookie (`cmx.device`, HttpOnly, Secure, 400 days). CMX keeps only
  its SHA-256 in a new **KnownDevices** table (person, key hash, device name, first and last seen, last country).
- **New country:** the country comes from CloudFront's `CloudFront-Viewer-Country` header (added to the origin request policy). A
  country the person hasn't signed in from in the last 90 days counts as new. No address is kept.
- A sign-in from an unknown device or a new country e-mails **the person**: when, device name, country, and "If this wasn't you,
  change your password and sign out everywhere" with a link. A system e-mail, in their language **(my call)**.
- A person's first ever device after release is recorded silently, so release day sends nothing. Turning alerts on doesn't alert for
  devices already known.
- The country is also stored on each `UserSession` and shown in the devices list ("Chrome on Windows · Egypt").
- Known devices unused for 180 days are pruned nightly; anonymising a person deletes theirs.

### 6.7 Session controls

Settings › Security › **Sessions** (web only; the Android app keeps its 30 days, unchanged):
- **Sign out after inactivity:** 15 min, 30 min, 1 h, 2 h, 4 h, 8 h, or 12 h (today's, the default).
- **Maximum session length:** none (today, the default), 8 h, 12 h, 24 h, 3 days, 7 days, 30 days. Counted from sign-in.
- When an organization sets either, they apply to **every browser session including the technician view**, which today can ask for
  30 days. Only the Android app is exempt **(my call)**. The app is recognised by its user agent, which a person could fake; that is
  acceptable, because these limits protect a shared computer, not against someone who has the password.
- Enforced server-side in `Sessions.ValidateAsync` (new `NotAfter` on the session; idle from `LastSeenAt`, touched often enough for the
  chosen limit, at most every `limit / 10`). The sign-in page then says "You were signed out after 30 minutes without use."
- **Sign out everywhere:** the person's own devices dialog gets "Sign out everywhere, including here" next to "Sign out other devices".
- **An administrator forcing someone out** (`users.manage`, within their access): on the person's row, **Sign out everywhere** ends
  every session and pre-session sign-in (as `SignedOutBefore` does), with optional **and reset their two-step** and **and make them
  choose a new password at next sign-in**. Logged; the person is e-mailed when two-step is reset.
- The Android app obeys all of these (a revoked session wipes its copy, as today).

### 6.8 Hardening carried from 0.29.0 and 0.29.4

1. **Recovery codes: keyed hash.** HMAC-SHA-256 with a server key that lives outside the database (derived from `Security:MasterKey`, label `cmx/recovery-codes/v2`; *corrected during the build, was `Security:HashKey`*), over the code
   normalised as today. Client codes use it from the start. Operators' existing codes still verify in the old format; the console asks
   each operator to **Make new recovery codes** until they have **(my call)**.
2. **Data-protection key ring encrypted outside the database.** New keys are encrypted (AES-256-GCM, a small `IXmlEncryptor` /
   `IXmlDecryptor`) with a wrapping key derived from `Security:MasterKey` (label `cmx/key-ring/v1`; *corrected during the build, was a separate `Security:KeyRingKey`*). Existing keys stay readable, so operators' authenticator secrets and
   every protected value keep working; a new default key is created at release so the active key is encrypted, and values protected by
   the old key are re-protected under the new one where the code reads them anyway. Not set (local, Azure) = unchanged, documented.
3. **Both keys survive a rebuild in Ireland (my call).** Both derive from **one master key**, kept in **one Secrets Manager secret** (generated by the app stack,
   encrypted by AWS with KMS) **replicated to Ireland** (`ReplicaRegions`). A disaster rebuild (`SECURITY_AND_BACKUPS.md` §5) reads the
   promoted replica, so restored databases still open every authenticator secret, recovery code and protected token. A London-only KMS
   key would have made every second step fail after a regional rebuild, operators' included. The rebuild runbook and the quarterly
   rehearsal gain this step. If the deploy role can't create the replica, `setup.sh` (owner-run) adds it, and the build stops to say so.
4. **No raw tokens stored in e-mails.** Link e-mails (invitation, password reset, sign-up confirmation, operator setup) are stored with a
   placeholder and the token **protected** in a separate column; the sender fills it in at send time and erases the protected token
   once the e-mail is sent or given up. On release, bodies of already-sent link e-mails lose their tokens.
5. **Per-organization cap on link e-mails that strangers can trigger** (Forgot password, resend confirmation, sign-up): 50 a day by
   default (`Mail:LinkEmailsPerOrgPerDay`). Beyond it nothing is queued, the request still answers "ok" (it must not reveal anything),
   and the log and a CloudWatch metric say so. **Invitations sent by an administrator or from the console are not capped (my call)**:
   go-live day may invite 80 technicians at once, and those senders are signed in, limited by the plan and logged.
6. **Per-person cooldown on reset links:** one Forgot-password link per person per 5 minutes; a second request in that window answers
   "ok" and sends nothing. An administrator's or operator's **Resend invitation** is not held back.
7. **SES reputation alarms:** bounce rate ≥ 5 % and complaint rate ≥ 0.1 % to the existing `cmms-alerts` topic.

### 6.9 Recovery (nobody gets locked out for good)

| Situation | Way back |
|---|---|
| Lost phone, has recovery codes | Sign in with a recovery code, then set up again. |
| Lost phone and codes | An administrator resets their two-step (6.7). |
| The administrator themselves (or the last one) | Another administrator; else a CWorks **Owner** in the console: **Reset two-step** on the client's administrator (logged in the operator log and the client's activity log as "CWorks support"). |
| Allowed networks lock everyone out | A CWorks Owner: **Clear allowed networks** on the client page (logged in both logs). |

The console's Support role can't do either (Owner only), matching 0.29.4.

## 7. Part 2: governance

### 7.1 The security page

Settings › Security gets tabs **(my call on layout)**:
- **Overview** (needs `settings.manage` and access to every site): two-step coverage (N of M people, and per ticked group who hasn't set
  it up yet); administrators with two-step and last sign-in; API keys with age, last use and expiry, keys older than 90 days flagged;
  inactive people (active accounts with no sign-in for 90 days, invitations unused for 30) with **Deactivate**; people signed in without
  two-step where it's required; last access review and when the next is due.
- **Rules**: today's password rules, one session per person and activity retention, plus two-step, sessions, allowed networks and
  sign-in alerts. Each change is logged per setting, as today.
- **Access reviews**: section 7.2.
- A link to the public trust page.

### 7.2 Quarterly access review

- **Start a review** (needs `users.manage` and access to every site) lists every person (active and invited): name, e-mail, type
  (office, technician, requester), roles, sites and branches, two-step methods, last sign-in, created; and every service account with its
  keys (prefix, age, last use, expiry, read-only).
- Per row the reviewer marks **Keep** or **Changed** (opens the person to edit) or **Deactivate** (done at once), with an optional note.
  A review can be saved and continued. **Sign off** records the reviewer and the time.
- The signed-off review is stored as a **snapshot** (JSON) with its SHA-256 fingerprint and a random verification code.
- Downloads: the JSON (snapshot, fingerprint, code) and a **print page** (Save as PDF) showing the same with the fingerprint and
  `https://cmx.cworks.com.eg/trust/verify?code=…`. "Signed" means verifiable: the public verify page confirms the organization, reviewer,
  date, number of people and fingerprint **(my call)**.
- **Quarterly:** a review falls due 3 months after the last sign-off. Reminders start only once the first review is signed off (D1 rule):
  one e-mail to the people with `settings.manage` when it falls due, and the overview shows it as overdue.

### 7.3 Monthly export

- Settings › Data (where the on-demand export lives): **Prepare a copy every month**, off by default; same people as the on-demand
  export (administrators with access to every site, organization Active or Read-only).
- On the 1st of each month (the organization's time zone) the existing export worker builds one. It counts toward the "one copy every
  24 hours" rule as any copy does; if one was prepared in the last 24 hours, the monthly run waits a day.
- When ready, the administrators get an e-mail ("Your monthly copy of CMX data is ready. Download it within 7 days.") linking to the
  settings page (sign-in needed). Kept 7 days, as today **(my call)**.
- **Ireland copies of exports expire (closes 0.29.4's R15) (my call).** Every export zip is tagged when uploaded (the app role gains
  `s3:PutObjectTagging`), and a lifecycle rule in the Ireland bucket deletes tagged copies after 30 days. Without it, every monthly copy
  (a full zip with all attachments) would stay in Ireland until the client is deleted. The Ireland rule lives in `cmms-dr`, which the
  deploy role may not change, so **the owner runs `setup.sh` once** (documented in the release notes). The data itself is still
  replicated as before; only the extra zips expire.

### 7.4 Deletion certificate

- Each deletion record in the console gets a **Certificate of deletion** print page (Save as PDF) with a verification code: client name,
  client id, created, deleted, deleted by (CWorks), records removed by kind, the export used (or why none), London files erased, London
  old versions gone by, Ireland copies purged on, database backups gone by.
- Until **Mark as purged** is pressed, it is **provisional** ("Ireland copies pending"); afterwards final. The verify page shows the same
  summary.
- **E-mail it:** an Owner types an address at that moment; it isn't kept. A system e-mail with the certificate text and the verify link.
  Owner only.

### 7.5 Public trust page

- `https://cmx.cworks.com.eg/trust`, no sign-in, English and Arabic, linked from the sign-in page and the security page.
- Sections: where data lives (London, copies in Ireland); encryption in transit and at rest; backups and recovery targets (from
  `SECURITY_AND_BACKUPS.md`); access controls clients have (this release); data rights (export on demand or monthly, deletion
  certificate); sub-processors (AWS, Anthropic when AI is on, Google Firebase for push); AI (off by default, every call logged with its
  cost, sent to Anthropic's API under its commercial terms); how to report a security problem; last updated date.
- **Text:** Claude drafts both languages from the stack's facts; the owner approves before release (D4). The security contact address
  comes from a setting (`Trust:SecurityContact`), which **the owner supplies**.
- `/.well-known/security.txt` with the same contact and an expiry one year out.
- `/trust/verify?code=…` checks access-review and deletion codes, rate-limited per address.

### 7.6 The left-overs (re-checked 30 Nov against main 7f8741c)

Already fixed: 0.9.1-1, 0.9.1-4 (0.29.1), 0.25.0-5 (0.29.2). Each remaining item gets a test that fails before its fix, or a test
that proves it is already fixed.

| Item | Today | In 0.30.0 |
|---|---|---|
| 0.9.1-2 devices dialog says "No signed-in devices" for people outside the admin's access | Server now refuses with a message; web display unchecked | The dialog shows the refusal |
| 0.9.1-3 limited admin can't edit a user whose deleted places were all inside their access | Open | Fix |
| 0.9.1-5 limited editor sees outside places as "(deleted place)" | Looks fixed (hidden vs deleted labels) | Prove with a test |
| 0.9.1-6 the import loads every asset number for limited people | Numbers are loaded as hidden, for numbering | Check it leaks nothing; record as by design if so |
| 0.9.1-7 no test that a team covering every site keeps that when a limited person edits it | Open | Add the test (fix if it fails) |
| 0.25.0-1 log volume on bulk runs unmeasured | Open | Measure on a restored 4CSQL database once 0.29.7 is merged; record in the decisions file |
| 0.25.0-2 renew-password works for passwords that haven't expired | Open | Refuse unless expired or below the rules |
| 0.25.0-3 deleted employees can't be anonymised | Open | Allow it |
| 0.25.0-4 site settings logged as one block; "Last changed by" only on Security | Open | Per-setting log lines; "Last changed by" on each settings page |
| 0.25.0-6 two comments out of order; migration builds an index before filling its column | Open | Fix the comments; the applied migration stays as is |

## 8. Data and infrastructure changes

**Database (one migration on this branch, re-made after the rebase if the snapshot conflicts):**
- `AppUser`: protected authenticator secret, `TwoStepEnabledAt`, `LastTotpStep`, recovery code hashes, `MustChangePassword`.
- Identity passkeys table (store schema version 3).
- `KnownDevices` (new). `UserSessions`: `Country`, `NotAfter`.
- `AccessReviews` (new: tenant, started, signed off, reviewer, snapshot, fingerprint, verification code, status).
- `ClientDeletions`: certificate code, final-at.
- `OutboundEmails`: protected token.
- `Tenant`: last monthly export date. `SecuritySettings` (JSON) grows: two-step groups, allowed networks and their two ticks, idle and
  maximum session, sign-in alerts, last reminder dates. `TenantSettings`: monthly export on/off.
- `Operators`: recovery code format marker.

**AWS (`infra/aws/cmms.yml`, applied by the normal deploy):**
- Origin request policy: add `CloudFront-Viewer-Country`.
- One generated Secrets Manager secret holding the master key (`Security:MasterKey`; the recovery-code key and the key-ring key are both derived from it, HKDF-SHA-256), replicated to Ireland, passed to the task. *Corrected during the build: this section and 6.8 first named two separate keys, `Security:HashKey` and `Security:KeyRingKey`; the code has one master key.* A rebuild passes the promoted replica as the stack parameter `MasterKeySecretArn` (Task 2, R13).
- `s3:PutObjectTagging` for the app role on the export prefix.
- **`cmms-dr` (owner runs `setup.sh`):** the Ireland lifecycle rule for tagged export zips, and the secret replica if the deploy role
  can't create it.
- Two SES reputation alarms on `cmms-alerts`.
- New GitHub variable `CMMS_SECURITY_CONTACT` (the trust page's contact), shown in the deploy summary as set/not set only.

**Docs:** a new `docs/CLIENT_SECURITY.md` (for client administrators and CWorks), updates to `SECURITY_AND_BACKUPS.md`,
`CLIENT_CONSOLE.md`, `DEPLOY_AWS.md`, the CHANGELOG, and the roadmap artifact once live.

## 9. What stays the same

- Until an administrator changes a setting, signing in works exactly as in 0.29.6: no two-step, no network limit, no alerts, today's
  session lengths, no reminders except the weekly note to administrators (6.1).
- The Android app needs no new APK: everything arrives through the web pages it shows.
- API keys and service accounts are untouched unless "also API keys" is ticked under allowed networks.
- Technicians and requesters are never limited by allowed networks.
- The console's own sign-in is unchanged apart from the recovery-code hashing and the key ring.

## 10. Testing and "done"

- Server tests (xUnit, `ApiFixture`, `SkippableFact`) for every rule above, including: each path to a session goes through the gate
  (plus the source-scan guard test); codes replay-proof; groups by permission; networks after the password; alerts silent on first
  device; session limits for browser vs app; recovery paths; the keyed hash and old operator codes; outbox token erased after send; the
  cap and the cooldown; access review fingerprint and verify page; monthly export scheduling across time zones; certificate states.
- Passkey tests use a software authenticator (an ECDSA key building "none" attestation) against Identity's handler.
- Web tests (Vitest, no DOM) for the pure pieces: flow state, group counts, the network list check, setting labels, both languages.
- The full gate (`gate.sh`), then GitHub CI's exact Release build before any release.
- A visual check on local Docker in the in-app browser, English and Arabic and at 375 px: set up two-step, sign in with a code and a
  recovery code, the phone flow (Android user agent), required setup at sign-in, networks refusal, session limit, security page, access
  review print page, trust page. Passkeys checked with the browser's virtual authenticator if the in-app browser offers one; otherwise
  by the tests and a hand check by the owner after release.
- **Done (roadmap):** an organization can require two-step for administrators on web and phone; an access review downloads as a
  verifiable PDF and JSON; a monthly copy arrives; a deletion certificate can be printed and verified; the trust page is live in both
  languages with text the owner approved.

## 11. Build shape

One branch `feature/security-0.30.0`, subagent-driven with a review per task, a final whole-branch review and the full gate, as 0.29.4.
Order: hardening first (6.8, because 6.2 depends on it), then 6.1–6.7 and 6.9, then part 2, then left-overs, docs and the visual check.
Rebase onto main after 0.29.7 merges, re-run the gate on the combined code, and stop for the owner's OK before merging.

## 12. Left to the builder

- Names of classes, endpoints, columns and translation keys; where the shared two-step code lives (it moves out of `Features/Console`).
- The exact JSON shape of the access review snapshot and the canonical form hashed for its fingerprint.
- How often a session's last use is written for short idle limits (within the "limit / 10" bound).
- The layout of the new settings tabs and print pages, following the Control Room UI (0.29.3).
- How the old CloudFront host is recognised for hiding the passkey button.

## 13. Calls made while writing (for the owner to check)

1. No "remember this device" for two-step.
2. Required people need an authenticator app; passkeys are an extra.
3. Requiring two-step applies at next sign-in; current sessions keep running, with a "sign them out" button.
4. A weekly note to administrators while nobody is required to use two-step.
5. E-mails to the person when their two-step changes, and sign-in alerts sent as system e-mails.
6. Passkey sign-in after typing the e-mail; with an expired (or administrator-reset) password, a passkey person sets a new one without
   the old one.
7. Network refusals don't end the session.
8. Session limits cover the technician view in a browser; only the Android app is exempt.
9. Old operator recovery codes keep working until the operator makes new ones.
10. Access review "signed" = fingerprint plus a public verify page; reminders start after the first review.
11. Monthly copies kept 7 days, like on-demand ones.
12. Deletion certificate e-mailed to an address typed at the time and not kept.
13. Restoring an export into a blank organization stays out (fits with 0.46.0).
14. The key-ring wrapping key and the recovery-code hash key live in one Secrets Manager secret replicated to Ireland, instead of a
    London-only KMS key, so a regional rebuild doesn't break every second step.
15. The link-e-mail cap and the reset cooldown cover only what strangers can trigger; administrators' and operators' invitations aren't
    capped.
16. Export zips in Ireland expire after 30 days (0.29.4's R15), with one `setup.sh` run by the owner.
