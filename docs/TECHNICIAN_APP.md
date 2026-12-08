# Technician app

The technician view (`/tech`, and what the Android app opens) is for people who do the work: it shows their open jobs
and keeps working with no signal. Office users keep using the full app.

## Who can use it

An account linked to an employee (People › edit the person › *Linked login*) with permission to view work orders. *My jobs*
shows the open work orders that employee is assigned to (up to 300, earliest due first). Accounts with no employee see
"Your account isn't linked to an employee"; *Technician view* appears in the user menu only for linked accounts.

## Getting started on a phone

1. Install the Android app (or open `/tech` in the phone's browser).
2. Sign in with *Remember me* ticked while you have a connection. The phone then keeps a copy of your jobs, their
   checklists, planned parts, recent comments, and the assets, locations and meters of the sites you work at (People ›
   the person's sites; all sites when none are set).
3. From then on the app opens from that copy, with or without signal.

## What works offline

| You can | Offline |
|---|---|
| See my jobs, steps, parts, notes for the technician | Yes (from the last copy) |
| Tick steps, enter readings and remarks | Yes |
| Log hours, add comments, take photos or pick them from the gallery | Yes (photos are shrunk to 1600 px) |
| Start, put on hold, complete with signatures, symptom, cause and remedy | Yes (causes and remedies most used together first, with suggestions) |
| Scan or type an asset/location number; meter readings; raise a request (with what you saw) | Yes |
| Use parts on a job, give them back, look up stock, count a store, receive a delivery | Yes (see *Parts and stock*) |
| Mark the asset stopped or back running, add a PM checklist, attach a video or document | Yes |
| Log hours for the crew, cancel the job, create a work order | Yes, with the permission (see below) |
| Take nameplate photos, then check and save a reading | Photos, checking and saving: yes. The reading itself needs a connection (0.32.0) |
| Request parts for a job, cancel a request, count a cycle-count list (0.34.0) | Yes (see *Part requests, parts ready and count lists*) |
| Check a tool out or return it, log hours for the whole crew (0.41.0) | Yes (see *Qualifications, tools and the crew (0.41.0)*) |

Changes wait on the phone (also when the app is closed) and are sent in order as soon as it is online again: the app
tries every 30 seconds, at once when the signal returns, and when you tap *Refresh now* on the **Sync** page. The copy of
your jobs is refreshed every 15 minutes while online.

**When the office changed the same thing.** If someone else changed a checklist step after you did offline, your change
is held on the Sync page with "Changed by …". *Apply mine anyway* sends yours; *Discard* drops it. Anything the server
refuses (for example a job that was cancelled or closed in the meantime) shows there with the reason, with *Retry* and
*Discard*. Completing a job someone already completed adds your notes as a comment instead; a *Start* or *Hold* sent
after the job was completed doesn't reopen it. If the server itself fails on a change 5 times, that change is set aside
the same way so the rest can go.

**Times.** Work done offline is recorded at the time you did it (up to 30 days back), not when it was sent: steps,
readings, comments, hours, the start and the completion of the job.

## Sharing a phone and old tabs

The technician view remembers which person it loaded, and says so on its calls to the server after it knows who is signed in. If the sign-in on the phone or
in the browser has changed since (someone else signed in, or CWorks support opened the organization in that browser), the server
refuses the call before it reads anything, and the page reloads from `/tech/` onto the person signed in now. If it shows "This
tab belongs to another sign-in. It will reload.", that is all it is. The same person signing in again changes nothing.

**A change waiting on the phone is only ever sent as the person who made it.** Say Ali queues a change offline and Sara then signs
in on the same phone. Ali's change is neither sent as Sara nor lost: the server refuses it as another person's, and the change
stays on the Sync page, untouched, for Ali. When Ali signs in again it is sent as before. This check is now made before the server
reads the change at all.

The Android app shows the cloud's technician view, so phones get this when the new version is deployed, with nothing to install. A
phone still showing an older copy of the page keeps the old behaviour until the page updates.

## Parts and stock

The phone keeps a copy of the parts and stock of the stores at your sites, refreshed with your jobs. **Stock** (top of
*My jobs*) searches it by part number, name or barcode; scanning a part's QR label opens the part.

- **On a job, *Parts*:** *Used* on a planned part, or *Add a part*. The part is in your hand, so it is issued straight
  away, even if it takes parts reserved for another job (the answer names that job). What the store's stock can't
  cover is added to the job's planned parts: it shows as short on the store keeper's list (*Inventory › Short for
  work*) and the answer says "Only … in the store; the rest is on the store keeper's list." Stock never goes below
  zero unless the part allows it, as in the office. *Give back* returns parts to the store (never more than were
  issued to the job). A shelf-life part is added to the job's parts instead: the store keeper issues it with its batch.
- **Without permission to issue stock** (*Inventory: transact*), *Used* asks for the parts instead: they are added to
  the job's planned parts and the store keeper issues them.
- **A part's page:** stock per store and bin, what is reserved, and *Issue to a job* (store keepers).
- **Stock counts:** the office opens a count for a store (*Inventory › Stock counts › New stock count*). It appears on
  the phone under *Open stock counts*; scan or search each part and enter the quantity counted, offline too. Several
  people can count the same store; the latest count of a part wins. Back in the office, the count shows what is in
  stock, what was counted and the difference; *Post* turns the differences into stock adjustments, *Cancel count*
  drops it with nothing changed. Stock received or issued after a part was counted is kept: posting sets the part to
  what was counted plus what moved since (the drawer shows that figure under the count). Shelf-life parts are counted
  per batch in the office, not on the phone.
- **Receive a delivery** (people who may receive purchase orders): pick the order and the line, enter the quantity,
  never more than is still to come.

## On the job

- **The asset's stop:** *Asset stopped* and *Back running*, with the time it happened (not in the future). If the
  asset is already down from another job, yours joins that stop with a note.
- **Add a checklist:** copies a PM checklist's steps into the job.
- **Video or document:** MP4, MOV, WebM, PDF, Word, Excel or text, up to 50 MB each. They wait on the phone like
  photos and are sent when there is a signal. One that doesn't get through on a slow connection after 3 tries is set
  aside on the Sync page (*Retry* on Wi-Fi, or *Discard*), so the changes after it still go.
- **Hours for the crew:** with *Log hours for others* (Maintenance Managers have it), *Log hours* asks whose hours;
  pick anyone on the job's crew.
  Since 0.41.0 a team lead can do it too, and the sheet has **Whole crew** (see below).
- **Cancel the job:** with permission to close work orders; pick the reason when the organization uses cancel reasons.
- **Smart checklists (0.13.0):** each step asks for what it needs — OK / Not OK / N/A, a number (with its level shown as you type),
  a meter reading (pick the meter if the step doesn't name one) or text — all offline. Safety steps come first: the other steps and
  *Start* wait until they are answered. *All OK* answers the remaining plain steps; the camera button on a step takes a photo for that
  step (needed before completing when the step asks for one). Follow-up work for a Not OK answer or an alert/alarm reading is raised
  when the change reaches the office, and shows on the step after the next refresh.
- **Group jobs (0.12.0):** a job that belongs to a work group shows *Group GRP-00012* and the group's comments
  (read-only; write them on the web). Its due date comes from the group.
- **Work template documents (0.12.0):** a job made from a work template lists the template's manuals and procedures
  under its files; they open when the phone is online and are not kept for offline use.
- **The site on jobs and places (0.29.5):** a job, and a place you scan or open, now shows its site as well as the location
  path (for example "Cairo plant › Building A › Room 3"). A request raised offline goes through the same place check as on
  the web when it syncs. A request from a scanned asset is sent with the asset alone (the server takes its location from the asset);
  if a change is still refused, the phone shows the refusal as a failed change.
- **New work order** (under *My jobs*, and at the bottom of a job), for people who may create work orders: what needs doing, priority, and the
  asset or location. It is assigned to you and works offline.

## Fingerprint unlock and notifications (Android app 0.11.0)

- **Unlock with fingerprint or face:** switch it on under **Sync**. The app then asks for it when it opens and after 5
  minutes away. It doesn't replace the sign-in: you stay signed in for 30 days as before.
- **Notifications:** the app asks once for permission. You then get a notification when a job is assigned to you or
  your request is approved; tapping a job notification opens the job, and tapping a "Request approved" notification opens
  the request in the full CMX web page inside the app. A phone only gets notifications while its person is signed in to
  the technician app (people without an employee record get them from 0.39.0). This needs the 0.11.0 app and the server set up for push (see
  *Push notifications* in docs/DEPLOY_AWS.md).

Both need the Android app from 0.11.0 on; older apps and the browser keep working without them.

## Dictation and Fill with AI (0.15.0)

When the organization switched the AI assistant on (Settings › Organization › AI assistant), the completion sheet has:

- a **microphone** next to *Work done* (Android app 0.15.0 and later): it listens once in the app's language, Arabic or
  English, and adds what it heard. It uses the phone's own speech recognition; the audio never leaves the phone. The first
  time, Android asks for the microphone.
- **Fill with AI** (needs a connection): fills work done, cause details, symptom, cause and remedy from the notes, marked
  *From AI — check before completing*. Suggested hours show as a ticked *Log N h for me* and parts as ticked *Use N ×
  part*; untick what isn't right. The ticked ones are sent with the completion as ordinary hours and parts, offline too.

Offline the button says it needs a connection and the notes stay; completing never needs AI. On a server older than 0.15.0
the button doesn't show. See [AI_ASSISTANT.md](AI_ASSISTANT.md).

## Symptom, cause and remedy on the completion sheet (0.31.0)

The completion sheet's **Symptom**, **Cause** and **Remedy** fields now help you choose, all from the copy of your jobs the
phone already keeps, so it works the same offline.

- **Suggestion chips.** Under each field, after *Suggested*, up to three codes taken from past work on this asset, then
  this model, this kind of asset and the whole organization. Tap a chip to fill the field; nothing is ever filled in for you.
  The chip shows how sure CMX is: a **filled** chip is high confidence, an **outlined** one medium, and **plain grey text**
  low. Press a chip to read the reason ("4 of the last 6 jobs on this asset"). In Arabic the chips run right to left.
- **Causes follow the symptom you pick.** The cause list and the cause chips go by the symptom chosen on this sheet, not
  the one the job had when it was raised, and the remedy list and chips go by the cause chosen. Change the symptom and they
  re-order at once.
- **Clearing a symptom works.** If the job already had a symptom and you clear the field, completing the job clears it
  (before, the old symptom stayed).
- **Last time: n jobs.** A folded line above the codes. Tap it to see the asset's last finished jobs and the codes they got
  (plain lines: the phone has no work order pages to open).
- **Required codes.** If the organization requires codes for this kind of work, the fields are marked required and
  completing says which is missing: "Choose a symptom for this work.", "Choose a cause for this work." (for breakdown work
  "Choose a cause for breakdown work."), "Choose a remedy for this work." The messages are the same as on the web, and the
  server checks again. If you mark the asset as down, a rule that applies when the asset was down counts it.
- **Fill with AI** now shows how sure the AI was of each code it filled in: a violet mark, filled, outlined or light for
  high, medium or low. Check before completing, as before.

A flag from the code check (see [FAILURE_ANALYSIS.md](FAILURE_ANALYSIS.md#the-code-check-0310)) never stops you completing.
The phone gets all this with the server, with nothing to install; a phone that hasn't refreshed its copy of the jobs since the
deploy shows no chips until it does (every 15 minutes while online).

## Read nameplate (0.32.0)

A technician photographs an asset's plate and CMX proposes its brand, model, serial number and ratings. Nothing is saved until the
technician taps **Save ticked values**. The full guide, with the review screen's rules, is in
[NAMEPLATES_AND_SPECIFICATIONS.md](NAMEPLATES_AND_SPECIFICATIONS.md#read-a-nameplate-for-technicians).

- **Where.** **Read nameplate** is on a job (for the job's asset) and on the place page a scan opens. It shows only when the
  organization has the AI assistant on and nameplate readings available, and the person has *Edit assets* or *Record nameplates*
  (Technician and Maintenance Manager roles have it). Otherwise the page says "Nameplate readings aren't available now."
- **Photos.** 1 to 3, from the camera or the gallery, shrunk to 1600 px like other photos. "Fill the frame with the plate. Avoid
  glare."
- **Offline.** The photos and the press wait on the phone ("Will read when you're back online") and go to the server when there is
  a signal. The reading is made there, and the result comes with the phone's next refresh. A saved reading is checked and saved
  offline too: the save waits in the queue and is sent in order, after its photos.
- **The result.** A notice says "Nameplate for P-101 is ready to check" and opens it. Waiting readings are also listed on *My
  jobs* under **Nameplates to check**. The phone lists only your own readings. A reading someone else started shows on the web
  asset page.
- **The review screen.** One row per value with a tick. **Check** marks a value that wasn't clear (not ticked). "was 15 → plate
  18.5" marks a value that differs from what the asset has now (not ticked). A number without its unit is never ticked. Editing a
  value ticks it. **Also on the plate** starts ticked and only adds lines.
- **If a save is refused.** The change shows on the **Sync** page as **Not accepted**, with the reason (a bad value, no
  permission, an asset you can't see, a value that changed since the reading, or someone saved the reading first). It never shows
  as done. *Retry* or *Discard* it there.
- **If a reading failed.** The reading shows why it failed, with **Try again**, **Discard** and **Take new photos**. **Try again**
  becomes your reading and counts as another press. **Discard** deletes it and its photos.
- **30 days.** A reading nobody saves or discards in 30 days is discarded, and its photos are removed.

The phone gets this with the server and needs nothing installed. A phone that hasn't refreshed its copy since the deploy shows the
button after its next refresh (every 15 minutes while online).

## Part requests, parts ready and count lists (0.34.0)

Nothing here changes until the store uses it. A phone gets all of it with the server and needs nothing installed. A phone that hasn't
refreshed its copy since the deploy shows it after its next refresh (every 15 minutes while online). The store-side guides are in
[STORES_AND_KITS.md](STORES_AND_KITS.md).

### Request parts

On a job, *Parts*, tap **Request parts**. Anyone who can do the job (*Execute work orders*) may, with or without permission to issue
stock.

1. Search for the part, or scan its label.
2. Choose the **Store**. It starts on the job's store. When the job already plans this part, the store of that planned line is used and
   can't be changed ("The job already plans this part from this store.").
3. Enter the quantity. Optionally set **Needed by**. Leave it empty for the job's start day.
4. Tap **Send request**.

A request waits on the phone like any other change and is sent when there is a signal. Sent twice, it counts once.

- **A request adds to the job's plan.** With 4 planned and a request for 2, the job plans 6. If the job has already used parts beyond its
  plan, the request is counted from what was used.
- **The store keeper sees it** on the pick list for the day it is needed, "asked by" your name, even when the job's planned start is
  later.
- **The job shows each request** as **Requested**, then **Ready** after the store keeper marks the job ready (a request you make after that stays **Requested** until the keeper marks the job ready again), then **Used** once the
  parts are issued. Requests by someone else on the same job show "asked by someone else".
- **Cancel** your own request with the **Cancel** button on it, until something is issued against it. Cancelling lowers the planned
  quantity by the request's own amount, never below what was issued. Other requests and the planner's own quantity are untouched. A
  request still waiting on the phone is simply discarded.
- **Without permission to issue stock**, *Used* still asks for the parts as in 0.11.0, and now also records a request for the amount
  the plan went up by, if any.

### Parts ready

When the store keeper marks a job's parts ready, each assigned technician and team member with the app gets a notification: "Parts for
WO-123 are ready at MGM-SP, bin STG". If some rows are still short it says "Some parts for WO-123 are ready at …". Tapping it opens the
job, which shows a **Parts ready** badge. You get no notification for your own marking. The text comes in the phone's language.

### Cycle-count lists

A cycle count (opened in the office with **Count today's parts**) appears under *Open stock counts* like any count. Its page lists the
parts to count, in bin order, with **To count: 3 of 33 done** and a tick on each part counted. Tap a part, enter the quantity and save,
offline too. You can also count a part that isn't on the list. Serial and shelf-life parts are never on a list: count units and batches
in the office.

### Unit condition

When the organization tracks unit condition, the *Fit a unit* picker shows each unit's condition, for example "SN 4471 · Refurbished".
When it doesn't, nothing is shown.

Receiving shipments is **not** on the phone in this release. Do it on the web. Phones still receive purchase orders.

## Safety

- Each change is sent once, even if the connection drops halfway and the phone tries again.
- Changes belong to the person who made them: if someone else signs in on the same phone, the first person's changes
  wait until that person signs in again, and the server refuses to apply them under anyone else's name.
- **Signing out** (the door icon at the top of the technician view, or *Log out* in the full app) removes your jobs from
  the phone; changes not yet sent stay on it and are sent when you sign in there again. Signing out needs a connection.
- *Signed-in devices* (user menu; administrators: Settings › Users) lists phones and browsers with *Sign out*. A
  signed-out phone stops working within a minute; its waiting changes stay on it.
- A phone that has had no contact with the server for 30 days locks until you sign in again.

## Locks and the start check (0.40.0)

A job with permits or isolation points shows a **Safety** section with its permits (read-only) and its locks. Everything below works offline and is stored
with the time it really happened; on the next sync the office sees those times.

- **Apply** a lock: type the lock number (only while the job is Open, In progress or On hold). **Check** that isolation is proved (not after the lock
  came off). **Remove** the lock when the work is done, checked or not. A lock someone else already put on says who, with which lock and when.
- Once no lock is still on, **Sign off** (draw with a finger): "Locks removed; the equipment can go back to service". It stamps every removed lock
  with the time you signed. The drawing is kept with the job as "Locks removed — signed by {name}", not as the job's completion signature.
- **Start** shows what is missing: a permit that isn't issued yet, or a lock that isn't on and checked, besides the safety steps. A permit issued
  after your start time doesn't count for it. If the phone's copy is old, the office's answer at sync decides.
- **Complete** needs every lock to have gone on, been checked, come off and been signed off. **Cancel** is refused while a lock is on or a permit is
  Issued or Suspended. Removals and sign-offs are accepted even on closed work.
- If a permit is suspended or runs out, or a lock is added to running work, the job goes **On hold, "Waiting for a permit"**. The phone sees it at the
  next sync; step answers, hours and photos made meanwhile are still accepted, but a queued resume is refused at sync with the reasons; it stays in the
  Sync list as not saved, to retry once the permit is issued and the locks are on and checked, or to discard.
- Permits are requested, approved, issued and signed on the web (a phone browser works); the phone app shows them but doesn't change them.

## Qualifications, tools and the crew (0.41.0)

Guide: [QUALIFICATIONS_CREWS_AND_TOOLS.md](QUALIFICATIONS_CREWS_AND_TOOLS.md). The home screen's **My qualifications** shows once you have a qualification recorded,
and **My tools** once you hold a tool or one of your jobs has tools planned or out. A job's **Tools** shows once it has tools planned or out. Until then these
screens look as they did before.

- **My qualifications.** Your own licences, certificates and training: the number, the issue date, **Valid until** and your files. The list is kept for
  offline use. Names are shown in your language and sorted by it, offline too. The files open when you have signal. You can't change a record on the phone; ask the office.
- **My tools.** The tools out to you, with the job each is for and when it is due back.
- **Parts.** A tool part's page in Stock shows each unit *In the crib* or *Out to {name}*.
- **Tools on a job.** A job shows its **planned tools** and the tools **out** on it now. *Check out* offers the units of a planned tool that are in the crib at the job's
  site; *Return* asks for the hours used, in steps of 0.25. This needs the permission *Transact inventory*. The phone has no notes field on tool actions. A tool returned without a job is not charged: "Hours are not charged: this tool was not out for a job."
- **Whole crew.** In the hours sheet, **Whole crew** logs the same hours for each person you tick, at their own rate. Team leads and people with *Log hours for others* see it.
- Check-outs, returns and crew hours work **offline**. They wait in the queue and go when the phone is online.
- **Times.** Until the phone has been online once, a tool's times are shown in the phone's own time zone, not the organization's.
- **Due back.** The phone's picker allows up to 29 days ahead. The server allows 30.
- **Qualification warnings.** A job you make on the phone is checked when it syncs. If a permit type needs a qualification you don't hold, you are left off the job, and
  a note on the work order says so. A qualification the job only asks for gives a warning in the note.
- **Reminders.** When one of your qualifications is about to end, or has ended, you get a message on the phone and an e-mail.

## Map, nearest job and check-in (0.42.0)

Only when an administrator has switched maps on (**Settings › Organization › Maps**); otherwise nothing here shows. Full guide: [MAPS.md](MAPS.md).

- **List | Map** on My jobs. The map shows today's jobs, this week's or all of them; jobs that can't be placed are named under it. Press and hold to report a problem at that spot.
- **Nearest first** sorts the list by distance from one GPS fix, and **Open the nearest** opens the closest job. The distance is a straight line, not a road. The fix stays on the phone.
- **Directions** on a job or a round's asset hands the destination to the phone's maps app (a Google Maps link, used only when you tap it). A round also has **Walking order**: nearest asset first, with each hop and the total. It is a display only; the round's own order is never changed.
- **Chainage** shows on a job along a pipeline, road or cable ("At 7.250 km", "3.100–3.400 km (300 m)").
- **Check in** (when **Check-in at jobs** is on): one press records **only how far you are from the job**, never the position. A second press within 5 minutes adds nothing. A job with no position can't be checked in to.
- **Set to my position** on an asset or place page saves the phone's position (needs *Edit assets* or *Manage locations*).
- **The GPS permission.** The app asks for location the first time. Accuracy is kept in **whole metres**; a position worse than **100 m** is refused, and about 50 m or worse is marked **Rough position**. If you chose approximate location, allow precise location in the phone's settings, or pick on the map.
- **A new app (0.42.0) is needed for GPS only.** An older app keeps working and says "Update the app to use your position. You can still pick on the map."
- **Offline.** Jobs, positions and lines are kept on the phone and refresh at each sync. The map program is stored the first time the map opens with a connection, so open it once online. There are no offline map tiles: offline, the plain background shows. Positions and check-ins queue and go at the next sync; a position that lost to a newer one is dropped with a message.

## Help on the phone (0.43.0)

The phone has its own help, in English and Arabic, and it works without signal.

- **The "?" in the header** opens help from the bottom of the screen: the guides to the screen you are on, What's new when there is
  something you have not seen, the search and *All help*. A dot on the "?" means What's new has something you have not opened yet.
- **`/tech/help`**, also *Help and guides* on the **Sync** page: the search (English or Arabic words both work), your path of guides in
  order with a tick on each one read on this phone, What's new, and every phone guide by subject. Everyone sees the Technician path; a
  store keeper (stock rights without work-order rights) sees the Store keeper path first. With no connection, both paths show.
  *What's new* on the Sync page opens the release notes directly.
- **Do it now** in a guide opens the screen it explains. A guide about a job opens the job you came from, or My jobs with "Open a job first".
- **Offline.** The text of every guide, in both languages, is part of the app and always on the phone. The pictures of the phone guides, in
  the app's language, download after each good sync (three at a time, at most 8 MB per language; none while Android's Data Saver is on). The
  Sync page shows "Help pictures on this phone: 120 of 140 (6.1 MB)" and **Download now** to fetch the rest while online. A picture not yet on
  the phone shows a grey box, "Picture not on this phone yet"; the steps are still there.
- The pictures are kept apart from the app's own offline copy (in `cmms-help-v1-en` and `cmms-help-v1-ar`), so an app update does not fetch
  them again; only new or changed pictures download.

How the guides are written, checked and photographed: [HELP.md](HELP.md).

## Shadow sync (0.45.0)

While CWorks keeps a client's data in step with 4CSQL every night (see [SHADOW_SYNC.md](SHADOW_SYNC.md)), the client's data comes from 4CSQL
and the phone app is **look-only**. Jobs, assets, parts and stock show as usual, and the copy on the phone refreshes as always; a **change**
(starting a job, ticking a step, hours, comments, photos, readings, completing, requesting parts, creating a work order) is refused at once
with "Changes open in CMX on switch day. Keep working in 4CSQL for now." (Arabic: "ستُتاح التعديلات في CMX يوم الانتقال. واصل العمل في 4CSQL حالياً.").
**Nothing waits in the offline queue**, so nothing is sent later on switch day on top of work already entered in 4CSQL. This differs from
the setup stage of a first import (0.29.7), where changes wait and are sent after Go live. The banner on the phone shows when the data was last
copied. A phone still showing an older copy of the page queues the change first; when it is sent the server refuses it, and it shows on the Sync
page as refused, with the same words, to be discarded (only the setup stage's answer makes a phone pause and replay a change later). A **practice copy** is a separate organization where changes work normally.

## QR labels

*Print labels* on the asset list and the parts list (select rows first; selecting needs permission to edit assets or
parts), and on a location with the QR button (just that location, or it and everything below it). Each page is an A4
sheet of 3 × 8 labels of 70 × 37 mm, edge to edge (standard label stock), at most 500 labels at a time. In the print
dialog choose 100 % ("actual size") and margins *None*.

Each QR code holds a link to the record (`<app address>/q/asset/<id>`, and so on). Scanned in the technician view it
opens the record from the phone's copy; with any other phone camera it opens the page after signing in.

**Before printing labels in bulk, give the app its own address** (a custom domain). The links use the address the app
has when the labels are printed (the `App__PublicUrl` setting; on AWS this is the CloudFront address until a custom
domain is set). If that address ever changes, labels printed before then stop opening the page (the technician view
still recognises them).

## Upgrading from 0.3.1

Phones that signed in before 0.4.0 keep their old sign-in, which lasts 12 hours without use. Sign out and in again once
(with *Remember me*) to get the 30-day sign-in that lets the phone stay offline for days.

## Checking it on a phone

1. Install the APK, sign in with *Remember me*, open a job.
2. Turn on airplane mode. Start the job, tick a step, add a photo (camera and gallery), log hours, complete the job
   with a signature.
3. Close the app, open it again: the job and the waiting changes are still there.
4. Turn airplane mode off: within a few seconds the Sync page is empty and the work order in the full app shows the
   changes, with the signature on the job card.
5. Scan a printed label with the app's *Scan* tab.
6. From 0.11.0, offline on a job: mark the asset stopped and back running, use a part (more than the store has, to see
   the "store keeper's list" answer), give one back, attach a short video. In the office: the part is short under
   *Inventory › Short for work* and the stop is on the asset.
7. Open a stock count in the office, count two parts on the phone, post the count and check the adjustments.
8. Switch on *Unlock with fingerprint or face* (Sync page), close the app, open it: it asks for the fingerprint. With
   push set up on the server, assign a job to the phone's person in the office: the notification opens the job.
