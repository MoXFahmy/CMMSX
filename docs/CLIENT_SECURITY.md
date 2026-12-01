# Client security controls (0.30.0)

This page is for the administrators of a client organization, and for the CWorks staff who help them. It describes the security
controls each organization can switch on from release 0.30.0: two-step sign-in, allowed networks, sign-in alerts, session limits,
the security page, quarterly access reviews, monthly copies of your data, the deletion certificate, and the public trust page.

**Nothing changes for your organization until an administrator sets it up.** Every control below starts switched off or at
today's behaviour. People sign in as they did before, with the same session lengths, from any network.

Where each control is:

| I want to | Go to |
|---|---|
| Make people sign in with a code as well as a password | Settings › Security › Rules › [Two-step sign-in](#two-step-sign-in) |
| Let office users in only from our networks | Settings › Security › Rules › [Allowed networks](#allowed-networks) |
| Be told when an account is used from a new device or country | Settings › Security › Rules › [Sign-in alerts](#sign-in-alerts) |
| Sign people out after a time without use | Settings › Security › Rules › [Sign-in length](#sign-in-length-and-signing-people-out) |
| See who is protected, and who is not | Settings › Security › [Overview](#the-security-page) |
| Check who has access, every quarter | Settings › Security › [Access reviews](#quarterly-access-reviews) |
| Get a copy of our data every month | Settings › Your data › [Prepare a copy every month](#monthly-copies-of-your-data) |
| Help someone who lost their phone | [If someone is locked out](#if-someone-is-locked-out) |
| Prove a review or a deletion | [Verifying a code](#verifying-a-code) |

## The defaults

| Setting | Default | Who it covers |
|---|---|---|
| Two-step sign-in required | Nobody | The groups you tick (below). Anyone may turn it on for themselves |
| Allowed networks | Empty (anywhere) | Office users, on every device |
| Sign-in alerts | Off | Every person with an e-mail address |
| Sign out after no use | 12 hours | Browser sign-ins, the technician view included. Not the Android app |
| Longest sign-in | No maximum | The same |
| Monthly copy of your data | Off | The organization |
| Access review | Never forced; reminders start only after the first review is signed off | The organization |

Each change is written to the activity log, with who made it, and the setting's page shows "Last changed by". API keys cannot
change any of these settings.

## Two-step sign-in

Two-step sign-in asks for a code from an authenticator app as well as the password. The code changes every 30 seconds, so a stolen
password alone no longer opens the account.

### Who must use it

Settings › Security › Rules › **Two-step sign-in** has four ticks. They need the permission *Manage settings*. A person's group
comes from all their roles together, never from a role's name.

| Group | Who is in it |
|---|---|
| **Administrators** | Anyone who can manage users or manage settings |
| **Approvers** | Anyone who can approve purchase orders or purchase requests |
| **Buyers** | Anyone who can create purchase orders |
| **Everyone** | Every person who signs in. This covers the other three |

- Before it saves, the page says how many people will be asked: "12 people will be asked to set up two-step at their next
  sign-in; 3 already use it."
- A person covered by a group is asked **at their next sign-in**, on the web and in the Android app. A person who gains a covered
  permission later (a role change) is asked at their next sign-in after that.
- People who are signed in already are **not** signed out. The security page lists them under "Signed in without two-step", with a
  button to sign them out.
- Service accounts and API keys are never asked.
- Anyone may turn two-step on for themselves, whether or not a group covers them.
- While no group is ticked, an administrator who can manage settings sees a note after signing in ("Protect your organization:
  require two-step sign-in for administrators"). It can be dismissed and comes back at most once a week.

### What a person uses

| Method | Where | Notes |
|---|---|---|
| **Authenticator app** | Web and Android app | A 6-digit code, new every 30 seconds (the standard time-based kind). A code works once. The code of the step just before or after is accepted, so a slow clock does not matter |
| **Recovery codes** | Web and Android app | Ten one-time codes shown once when two-step is set up, like `ABCD-EFGH`. They can be copied or downloaded as a text file. Each works one time instead of the authenticator code |
| **Passkeys** | **Web only** | A fingerprint, face or screen lock. A passkey counts as both steps. A person may have several and gives each a name. Passkeys are not offered in the Android app |

A person who must use two-step needs the **authenticator app**. Passkeys are an extra, because the Android app cannot use them yet.

### Setting it up

The person opens the menu with their name (top right) › **Two-step sign-in**:

1. **Set up the authenticator app.** Scan the QR code, or on a phone press *Open in authenticator app* (a phone cannot scan its own
   screen), or type the key by hand. Type the first code to confirm.
2. **Save the recovery codes.** They are shown only once.
3. Optionally **add passkeys** (web).

At sign-in, a person who is required to use two-step but has not set it up goes straight into the same steps after the right
password. They cannot skip them, and a session starts only when they finish. The set-up has 15 minutes to finish; a sign-in that
stops at the code step waits 5 minutes for the code.

Other things the person can do on that page:

- **Make new recovery codes.** The old codes stop working at once.
- **Replace the authenticator app** (a new phone).
- **Turn two-step off**, only when no group covers them. It needs the password and a code.

Changing any of these needs a code from the authenticator app or a recovery code, unless the person signed in with a code in the
last 15 minutes. The person is e-mailed when two-step is turned on or off, when an administrator or CWorks resets it, when recovery
codes are replaced and when a passkey is added, and each of these is in the activity log.

### Wrong codes

Eight wrong passwords or codes in a row lock the person out for 10 minutes. Wrong codes also count toward the limit for the network
they come from, as wrong passwords do ([SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#1-what-protects-cmx)).

## Allowed networks

Settings › Security › Rules › **Allowed networks**. A list of public address ranges, one per line, like `203.0.113.0/24`, or single
addresses. IPv4 and IPv6 both work.

- **Empty means anywhere**, as today.
- **It covers office users, on every device**: the web and the Android app alike. An office user is anyone whose roles go beyond
  technician and viewer ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#plans-and-user-types)). Technicians and requesters can sign in from
  anywhere, so field work on mobile data carries on. The rule follows the person, not the device, because an app can only be
  recognised by what it says about itself, which anyone with a password could copy.
- A person whose roles change from technician to office user is covered from their next request.
- **API keys:** one extra tick, *Apply to API keys too*, off by default.
- **Lock-out protection:** a list that does not include the address you are saving from is refused, with that address shown.
- **Private ranges are refused** (`10.x`, `172.16`–`172.31`, `192.168.x`, `127.x`). When CMX cannot see a visitor's real address
  it sees a private one, so a private range would let such requests in. A request whose address CMX cannot tell counts as **not
  on the list**.
- **At sign-in**, the network is checked after the password, so a stranger learns nothing about your organization. The answer is
  "Sign-in to this organization isn't allowed from your network. Ask your administrator."
- **Later requests** from outside the list are refused, but the session is **not ended**: the person is told to connect from the
  office network or VPN and can try again, signed in.
- If a saved list turns out to hold no usable public range, office users are refused rather than let in. CWorks can clear the list
  (see [If someone is locked out](#if-someone-is-locked-out)).

## Sign-in alerts

Settings › Security › Rules › **Sign-in alerts**. Off by default. Switching it on saves at once.

When on, a person is e-mailed (in their language) when their account is signed in to from a **device they have not used before**,
or from a **country none of their last 90 days' sign-ins came from**. The e-mail says when, the device, the country, and "if this
wasn't you, change your password and sign out everywhere", with a link.

- A person's first device is never reported, and switching alerts on does not alert for devices already known. So nothing is sent
  on the day you switch it on.
- People with no e-mail address are not e-mailed.
- A device is recognised by a cookie. CMX keeps only a hash of it. A device not used for 180 days is forgotten, so coming back on
  it is a new device again.
- The country is shown in the person's devices list ("Chrome on Windows · Egypt").

## Sign-in length and signing people out

Settings › Security › Rules › **Sign-in length**. **Web only**: the limits apply to every browser sign-in, the technician view
included. The Android app keeps its own 30 days and is not affected.

| Limit | Choices | Default |
|---|---|---|
| **Sign out after no use for** | 15 minutes, 30 minutes, 1, 2, 4, 8 or 12 hours | 12 hours |
| **Longest sign-in** | 8 hours, 12 hours, 24 hours, 3, 7 or 30 days | No maximum |

- *No use* counts from the person's last action. Requests a page makes by itself, such as checking for new alerts, do not count as use.
- *Longest sign-in* counts from the moment the person signed in, however much they use CMX.
- A change reaches people who are already signed in within a minute.
- The sign-in page then says why: "You were signed out after 30 minutes without use."

**Sign out everywhere.** Any person can open the menu with their name › **Devices** and choose *Sign out all other devices* or
*Sign out everywhere, including here*.

**An administrator can force someone out.** With the permission *Manage users* (and for people inside their own access), use
the **Sign out everywhere** button on the person's row in Settings › Users. It ends every sign-in the person has, any sign-in in progress, and
any password link already e-mailed to them. You may also tick **reset their two-step** (the person is e-mailed) and **make them
choose a new password** at the next sign-in. The action is in the activity log.

## The security page

Settings › Security has three tabs: **Overview**, **Rules** and **Access reviews**. The Overview and the access reviews are for
administrators who can see **every site**; an administrator limited to some sites cannot open them.

The **Overview** shows:

- how many people use two-step, and for each ticked group who has not set it up yet;
- your administrators, with whether they use two-step and when they last signed in;
- API keys with their age, last use and expiry; keys made more than **90 days** ago are flagged;
- quiet accounts: active people who have not signed in for **90 days**, and invitations unused for **30 days**, each with a
  **Deactivate** button;
- people signed in now without the two-step your rule asks for, with **Sign the others out** (you stay signed in);
- the last access review and when the next is due;
- a link to the public trust page, once it is published.

**Rules** holds the password rules, one session per person and activity-log retention that were already there, plus the controls above.

## Quarterly access reviews

A review is a signed record that an administrator went through everyone who can sign in and decided whether each should keep access.

1. **Start a review** (Settings › Security › Access reviews; needs *Manage users* and access to every site). It lists every person,
   active or invited: name, e-mail, type (office, technician or requester), roles, sites, two-step methods, last sign-in. It also
   lists every service account with its API keys (prefix, age, last use, expiry, read-only).
2. For each row choose **Keep**, **Changed** (opens the person so you can edit them) or **Deactivate** (done at once, and the
   person is signed out), with an optional note. A review can be saved and continued later.
3. When every person has a decision, **Sign off**. The review is then fixed and cannot be changed.

A signed review is kept as a snapshot with a **fingerprint** (a SHA-256 of the snapshot) and a **verification code**. From the
review you can:

- **Download JSON**: the snapshot, fingerprint and code in one file.
- **Print (Save as PDF)**: the same, with the fingerprint and the link `…/trust/verify?code=…`. Times and days use your
  organization's time zone.

**Due date.** The next review is due **3 months after the last sign-off**, counted in your organization's date. **Reminders start
only after the first review is signed off**, so switching nothing on sends nothing. When the review falls due, one e-mail goes to the
people who can manage settings, and the Overview shows it as overdue.

**If a person is anonymised later**, their name inside old reviews is rewritten and the review says so. The file then no longer
matches its fingerprint, but the verify page still confirms what was signed.

## Monthly copies of your data

Settings › **Your data** already lets administrators who see every site prepare a full copy of the organization's data (a zip with
every record and file, kept for **7 days**, one copy every 24 hours).

**Prepare a copy every month** does it for you. It is off by default.

- **The first copy comes on the next 1st of the month**, in your organization's time zone, not the day you switch it on. After that
  a copy is made on the 1st of each month.
- It counts as a copy for the one-a-day rule, so if someone prepared a copy in the last 24 hours it waits a day.
- When it is ready, the administrators who can manage settings and see every site get an e-mail linking to the Your data page. The
  link needs a sign-in. Download within 7 days.
- The switch works while the organization is Active or Read-only (a client who is leaving can still switch it on). Administrators
  limited to some sites cannot change it.
- **The Ireland copy of an export zip expires.** The files bucket is copied to Ireland, and an export zip in it is hidden at 30 days
  and gone with its lock at about **35 days (about five weeks)**. Your data itself is kept in Ireland as before; only the extra zip goes.

## The deletion certificate

When CWorks deletes an organization at the end of a subscription, the console can print a **Certificate of deletion**. It shows the
organization's name and id, when it was created and deleted, who deleted it (CWorks), how many records of each kind were removed,
the export used (or why there was none), when the files in London were erased, when old file versions in London are gone, when the
database copies are gone, whether CWorks has purged the file copies kept in Ireland, and a verification code.

- It is **provisional** until the Ireland file copies are purged **and** no file was left behind. After that it is **final**. The
  Ireland purge is done by CWorks within 35 days (about five weeks) of the deletion.
- It is printed from the console (Save as PDF), or e-mailed by a CWorks Owner to an address typed at that moment. **The address
  is not kept.** The e-mail has the same text and the verify link.
- Anyone with the code can confirm it on the verify page, which shows the same summary.

## Verifying a code

Go to `/trust/verify` on the CMX address, or follow the link on a printed review or certificate, and type the code
(`XXXX-XXXX-XXXX-XXXX`; capitals, small letters, dashes and spaces do not matter). No sign-in is needed.

- For an **access review** it shows the organization, who signed off, when, how many people were reviewed and the fingerprint.
- For a **deletion certificate** it shows the client's name, when it was deleted, whether the Ireland purge is done, the date the
  database copies are gone by, and whether the certificate is final.
- A code that matches nothing says so. It does not say whether the code ever existed. Each network address may try **30 times in
  15 minutes**.

To check a downloaded review file by hand, take the exact text of the `snapshot` value in the file: its SHA-256 (lower-case
hexadecimal) must equal the `fingerprint`. A developer can do this in one command. The verify page only confirms that a review with
that code and fingerprint was signed; it never shows the people in it.

The code is part of the link (`?code=`). It is not secret in the way a password is: it only confirms a summary. It can appear in
the logs of browsers and proxies on the way.

## The public trust page

`/trust` on the CMX address is a public page, in English and Arabic, with no sign-in. It says where data lives (London, with copies
in Ireland), how it is protected in transit and at rest, backups and recovery targets, the access controls on this page,
data rights, sub-processors, how AI is used, and how to report a security problem.

**It stays hidden until CWorks has approved the text.** Until then `/trust` says "This page is coming soon" and nothing links to it.
Once published, it is linked from the sign-in page and from the security page. `/trust/verify` works either way. The page and
`/.well-known/security.txt` show the contact address only when CWorks has set one.

## If someone is locked out

| Situation | Way back |
|---|---|
| Lost the phone, has recovery codes | Sign in with a recovery code (it works once), then set up the new phone: menu › Two-step sign-in |
| Lost the phone and the codes | An administrator with *Manage users* opens **Sign out everywhere** on the person's row and ticks **reset their two-step**. The person signs in with their password and sets up again |
| It is the administrator themselves, or the last administrator | Another administrator does the same. If there is none, a CWorks **Owner** presses **Reset two-step** beside that administrator's name on the client's page in the console |
| An allowed-networks list locks everyone out | A CWorks **Owner** presses **Clear allowed networks** on the client's page in the console |
| Forgot the password | **Forgot password** on the sign-in page, as before. It sends one link per person every 5 minutes |

A reset removes the person's authenticator app, recovery codes and passkeys, and signs them out on every device. It does **not**
change their password. They are e-mailed that it happened. CWorks support always asks the person to confirm it is them first, and
both the console's operator log and the organization's activity log record that CWorks did it. The console's Support role cannot
do either; only an Owner can ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#helping-a-client-that-is-locked-out)).

## What CMX keeps, and what it does not

- **Never an IP address.** The address a visitor comes from is used in memory to apply the limits and the allowed networks, and is
  not written to the database, the activity log or the application log.
- **A country per sign-in**, two letters, kept on the session and shown in the devices list.
- **A hash of the device cookie**, not the cookie, with the device's name, first and last seen and last country.
- **The authenticator secret**, encrypted with a key kept outside the database. **Recovery codes** only as keyed hashes, so a copy of
  the database cannot show them.
- **Link e-mails** (invitations, password resets, sign-up confirmations) hold their one-time link in an encrypted column that is
  erased once the e-mail is sent.
- **The access reviews** you signed, with the names and e-mail addresses of the people in them at that time.
- **A deletion certificate's e-mail address** is not kept after the e-mail is sent.

## For CWorks

**In the console** (Owner role; Support can look but not press):

| Where | What | Logged |
|---|---|---|
| Client page › Administrators › **Reset two-step** | Removes a client administrator's two-step, ends their sign-ins, e-mails them. Works only on someone in the Administrators group (users or settings manager) | Operator log, and the client's activity log as "CWorks support" |
| Client page › **Clear allowed networks** | Empties the list and the API-keys tick; takes effect within a minute everywhere | Both logs |
| Client page › Administrators › **Sign out everywhere** (Support too) | Signs an administrator out everywhere | Operator log |
| Deletions › **Certificate** | Prints a deletion's certificate; **E-mail** (Owner) sends it to a typed address | Operator log (`EmailedDeletionCertificate`, no address) |
| My sign-in › **Make new recovery codes** | Operators with codes in the old format see a banner until they make new ones ([CLIENT_CONSOLE.md](CLIENT_CONSOLE.md#renewing-recovery-codes)) | Operator log |

**Settings that are CWorks' to set** (repository variables, see [DEPLOY_AWS.md](DEPLOY_AWS.md#settings)):

- `CMMS_SECURITY_CONTACT`: where people report a security problem. Empty means no `security.txt`, and the trust page tells people
  to contact CWorks.
- `CMMS_TRUST_PAGE_PUBLISHED`: `true` shows the trust page. Set it only after the owner has approved the text.

**Keys and recovery.** Recovery codes and authenticator secrets depend on the master key in AWS Secrets Manager. It is replicated to
Ireland and must be promoted in a rebuild ([SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#5-rebuild-in-ireland)).

**Alarms** that concern these controls: link e-mails capped for an organization, and the SES bounce and complaint rates
([SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md#alarms)).
