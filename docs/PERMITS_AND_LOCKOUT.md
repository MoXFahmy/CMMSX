# Permits to work, lock-out and hazards (0.40.0)

CMX now keeps the safety paperwork of a job beside the job. It records which energy has to be locked off, which lock went on where and when, and
that a supervisor issued a permit (hot work, confined space and so on) before anyone started. **Work that needs a permit can't start until the
permit is issued, and work with locks can't start until the locks are on and checked.**

**Nothing changes for you until you set it up.** The update adds no permit types, hazards or plans to an existing organization. A work order only
looks at its own permit requirements and lock rows, and an existing work order has none. New organizations get the standard lists when they sign up;
an existing one presses **Add the standard list** (below), and so does an organization made by a data import.

## Who can do what

Three new permissions, in the group **Permits and safety** (Settings › Roles). The Administrator role has all three. In existing organizations the
update gives them to the roles named **Administrator** or **Maintenance Manager**; **a renamed or custom role does not get them until you add them by
hand.**

| Permission | Lets a person |
|---|---|
| **Set up permit types, hazards, isolation points and safety plans** (`permits.manage`) | Edit the library and the plans on templates and assets; remove a permit requirement or a lock row from a work order. |
| **Approve permits** (`permits.approve`) | Approve a requested permit; cancel one before it is issued. |
| **Issue, suspend, close and re-issue permits** (`permits.issue`) | Issue and re-issue, suspend, close, record gas tests, and cancel a permit before it is issued. |

The rest uses permissions that already exist: asking for a permit, applying and checking locks and signing off use *Execute work orders*; seeing
permits, the board and the reports uses *View work orders*; adding hazards, permit types or points to one work order uses *Edit work orders*.
Technician roles are unchanged, and so are seat counts.

Four-eyes rules: the approver is never the person who requested the permit, the issuer is never the holder, and neither is the person who closes it.
The same person may request and issue, or approve and issue. **A permit is signed by a person**: a service account (API key) can read permits, request
them and cancel one before it is issued, but never approves, issues, suspends or closes a permit, records a gas test, or puts on, checks, takes off or
signs off a lock ("A permit is signed by a person." / "A lock is put on by a person.").

## Setting up (Settings › Permits and safety)

Three tabs. On the first two, **Add the standard list** adds what is missing and never changes what you have.

- **Permit types.** The standard list has five: **Hot work**, **Confined space entry**, **Electrical work**, **Work at height** and **Excavation**,
  in English and Arabic. Each type sets:
  - whether a **gas test** is needed, and its **readings** with their limits (up to 6; for example oxygen 19.5 to 23.5 %vol, flammable gas at most
    10 %LEL);
  - the **longest validity** in hours (1 to 168);
  - whether it **needs approval** before it is issued;
  - up to 20 **questions** answered at every issue (for example "Fire extinguisher at the work?");
  - up to 5 **extra signatures** (for example the fire watch).
  You can have up to 30 types. A type that open work still needs (a work order that isn't completed, closed or cancelled requires it, or a permit of
  the type is live) can't be deleted: "This permit type is used by open work. Make it inactive instead."
- **Hazards.** A hazard has a code, a name and its precautions (one per line, up to 800 characters per language), in English and Arabic: up to 200.
  The standard list has the common ones: electricity, moving parts, stored pressure, hot surfaces, fire and flammable materials, toxic or
  oxygen-poor air, falls from height and others. The translate button fills in Arabic.
- **Isolation points.** A point belongs to a **site**, and may sit at an asset or a location of that site. It has a code (unique on the site),
  *where it is*, its **energy type** (electrical, mechanical, hydraulic, pneumatic, chemical, thermal, gravity, process, radiation, other), the **lock
  type** (padlock, breaker lock, valve lock, plug lock, blind flange, other) and **how isolation is checked** (try to start, voltage test, pressure
  gauge, bleed point, visual, other) with notes. A point can't be deleted, made inactive or moved to another site while a lock on it is applied and
  not yet signed off ("This isolation point has a lock on it. Remove the lock first.").

## Safety plans

A **plan** is a list of hazards, isolation points and permit types. The plan of a work template holds hazards and permit types. The plan of an asset
(**Asset › Safety**) holds hazards, isolation points and permit types; a point can only be added if it is on the asset's site. Up to 30 hazards, 30
points and 5 permit types per plan.

**A work order gets its own copy of the plans** (the template's and its asset's) when it is made, whether by hand, by a PM, from a request or a
group. Changing a plan later changes nothing on work already made: the work order's **Safety** tab says "The template's or asset's plan has items
this work order doesn't" and **Add from the plan** adds the missing items only.

- A **hazard** becomes a safety step ("Before starting") on the work order, so it is answered like any other safety step (see
  [SMART_CHECKLISTS.md](SMART_CHECKLISTS.md)), on the phone too.
- A **permit type** becomes a *required permit* of the work order.
- An **isolation point** becomes a lock row of the work order, with its own copy of the point's details.
- Points that are **not on the work order's site** are left out of the copy, and you are told how many. On a work order made in the background
  (PM, group, request) the sentence goes into its creation comment. After an asset moves to another site its plan stays as it was; points on the old
  site are marked **On another site**.

## The work order's Safety tab

It shows the hazards, the required permits with their permits and a **Request permit** button, and the locks with **Apply**, **Check**, **Remove**
and **Sign off**. A person with *Edit work orders* can add a hazard, permit type or point; removing a requirement or a lock row needs *Set up permit
types...*. **Start** and **Complete** are disabled with the reasons. A person who may only view sees all of it read-only.

Adding a permit type or lock point to work that is **already running**, or requesting a permit for it, puts it **On hold, "Waiting for a permit"**
until the permit and locks are in place (the screen warns you first: the pickers, **Add from the plan**, **Request permit** and the AI's **Add
ticked**). Adding a hazard never holds the work.

## Permits

A permit belongs to one work order. A work order can have one live permit of each type. Its number is **PTW-00001** (the sequence is shared by the
whole organization and follows the numbering settings).

**The life of a permit:** Requested, Approved, Issued, Suspended, Closed or Cancelled.

1. **Request** (anyone who may execute the work order). Asking for a type the work order didn't require adds the requirement, so the request always
   gates the work; on running work, a request puts it on hold until the permit is issued. Name the **holder**: an employee (their phone fills in when
   none is typed), or a contractor company (the first contractor of the work order is suggested). Not on closed or cancelled work.
2. **Approve** (*Approve permits*), when the type needs approval. Not by the requester. Approving, issuing and gas tests are refused once the work
   order is closed or cancelled; completed work still takes them.
3. **Issue** (*Issue, suspend, close and re-issue permits*). Not by the holder. The issuer:
   - answers every **question** Yes or Not applicable (a No refuses the issue);
   - records a **gas test** taken no more than 60 minutes before, with every reading inside its limits, when the type asks for one; a gas test sent
     with the issue must pass even when the type doesn't ask for one;
   - sets **valid until** (never in the past, never longer than the type's longest validity);
   - signs, and so do the receiver (the holder) and each extra role. Signatures are drawn with a finger or a mouse.
4. **Suspend** (the issuer side, or the holder's own user), with a reason. **Re-issue** repeats the questions, gas test and signatures as a new round.
5. **Close**: the holder's hand-back signature (the holder's name is filled in) and the issuer's. Not by the holder's own user ("You can't close a
   permit you hold."). **Cancel**: before it is issued, with a reason, by the requester, an approver or an issuer.

A **gas test outside its limits** recorded on an Issued permit suspends it at once, whenever it was taken ("Gas test out of limits: ..."). A gas test
can't be dated before the permit was requested, or more than 2 minutes ahead ("The test can't be before the permit was requested.", "The test can't be
in the future."), and has at most 6 readings besides the type's own. A permit **past its valid-until time
is Suspended** by a check that runs every minute ("Validity ended"); the start check does not wait for it, so an expired permit is refused at once. **30
minutes before the end**, the holder and the issuer are told.

When a permit leaves Issued while its work is running (suspended, expired, a failed gas test, closed) and no other Issued permit of the type covers
it, the work goes **On hold, "Waiting for a permit"**, with a note.

Everything on a permit is in the activity log. Two people changing a permit at once: the second is told "This permit was changed by someone else.
Reload to see the change."

**Print.** A permit prints from its page (A4 portrait, in the reader's language and direction): the number, type, work order, site, area, asset and
holder; validity in the organization's time zone; hazards and precautions; locks with their numbers; questions and answers; gas tests; signature
pictures with names and times; the latest suspension and the close.

## The start check and the completion check

**A move into In progress** (Start, resume from hold) is refused, with every reason listed, unless:
1. the safety steps are answered (as before 0.40.0);
2. each required permit type has a permit that is **Issued and valid at the time of the start**: the start's own time, so an offline start the
   phone queued at 08:55 is not covered by a permit issued at 09:00;
3. each lock row has been **applied and checked, and not removed**, by the time of the start.

The same check runs on the web, the phone, bulk status changes, group status changes and the automatic start that follows a ticked step or logged
hours (which silently waits). Bulk, group and phone refusals list every reason, in the reader's language. Messages look like "This work can't start until its permit is issued: Hot work: PTW-00012 is approved, not issued." and
"This work can't start until its locks are on and checked: MCC2-B14: not checked."

**A reopen** of completed or closed work follows the safety-steps rule as before. If only the permit and lock part fails, the work is **not refused**:
it goes **On hold, "Waiting for a permit"** with a note listing the reasons. A requester's refusal of finished work does the same.

**A move into Completed** needs each required permit type to have been issued at some time, and **every lock row to have had a full cycle**: applied,
checked, removed and the removal signed off ("Every lock must go on, be checked, come off and be signed off before the work is completed: ..."). A point
that turned out not to be needed must be removed from the work order first.

**Cancel and delete.** A work order can't be cancelled while a lock is on or a permit is Issued or Suspended ("Remove the locks and close the permit
first."). Cancelling work cancels its Requested and Approved permits ("Work order cancelled"). A work order that ever had a lock applied or a permit
issued can't be deleted ("This work order has safety records. Cancel it instead."). **Changing its site** is refused while it has lock rows or a
permit that isn't closed or cancelled.

## Lock-out

On the work order (web) or on the phone, each lock row goes through:

1. **Apply**: type the **lock number**; the time and the person are recorded. Only while the work order is Open, In progress or On hold. A lock
   already on says who put it on, with which lock and when, also when two people put it on at the same moment.
2. **Check**: someone records that isolation was proved by the point's method. Not before the lock went on, and not after it came off ("This lock is
   already off.").
3. **Remove**: when the work is done, checked or not. Always recorded, whatever the work order's status: a physical fact is never refused.
4. **Sign off**: offered once no lock is still on, on the web and the phone. A drawn signature says "Locks removed; the equipment can go back to
   service" and stamps every removed row; the picture is kept with the job as "Locks removed — signed by {name}". Applying a removed lock again starts
   a new cycle on the same row; the earlier cycle's sign-off stays on the record.

When another live permit relies on the same point, the answer says so ("PTW-00015 also relies on this point"). On the phone, apply, check, remove and
sign-off work **offline** and are stored with the time they really happened (see [TECHNICIAN_APP.md](TECHNICIAN_APP.md)).

## The permit board

**Permits › Board** shows the live permits by site and area (the top-level location of the work order's place, or "No area"), with status, work,
holder, time left, how many of the work order's locks are on, and **conflicts**: two live permits on different work orders whose locks sit on the
same point. A conflict is a warning, never a block. The board refreshes every minute. **Permits** in the menu lists all permits with filters; the
bell shows **Permits waiting for me** (requested ones for approvers, except their own requests; approved ones, and requested ones whose type needs no
approval, for people who may issue, except the permits they hold themselves; on their sites).

## AI suggestions

**Suggest with AI** on an asset's Safety tab, a template's Safety section and a work order proposes hazards, permit types and isolation points (a
template gets hazards and permit types only). It only proposes: every row is unticked, and **Add ticked** saves through the normal plan. New points are
proposed only to people who may *Set up permit types...*, and take the next free code on the site (IP-001, IP-002...). See [AI_ASSISTANT.md](AI_ASSISTANT.md#safety-plan-suggestions-0400).

## Reports and e-mail

Two reports in the new **Safety** group (*View work orders*), usable on dashboards like any report:
- **Permit register**: each permit with its type, status, work order, place, holder, requested, approved, issued, valid until, times suspended,
  closed, and hours issued; summary: issued, suspended at least once, expired, live now.
- **Lock-out log**: each lock with its point, energy, lock number, applied, checked, removed and signed off (who and when) and hours locked.

Two e-mails (and a push on the phone), in the reader's language and never to the person who acted: **Permit suspended** (including expiry and a failed
gas test) to the work order's assignees, the holder's user and the issuer; **Permit ends in 30 minutes** to the holder's user and the issuer. Requests
and approvals show only in the bell.

## Qualifications on permits (0.41.0)

A permit type can list **qualifications** (Settings › Permits and safety › Permit types: *Qualifications required*, up to 10). Work that needs the permit type then needs them.
Guide: [QUALIFICATIONS_CREWS_AND_TOOLS.md](QUALIFICATIONS_CREWS_AND_TOOLS.md).

- **Putting people on the job.** Someone without a qualification the type lists can't be assigned to a job that needs the permit. The work order shows a banner: "{person} has no valid {qualification}, which {type} needs. The permit can't be issued while they are on the job."
- **Issue and re-issue.** The holder and everyone assigned to the job must hold each qualification **on the day of issue and on the day the permit's validity ends**. If not, the issue is refused: "This permit can't be issued while people on the job lack a qualification it needs: {list}." Each person is named once for each qualification.
- **The holder is picked.** For a type with qualifications the holder is an employee from your list or a contractor company. A holder typed as a name only is refused: "Choose the holder from your people or a contractor company." Permits of other types keep a name-only holder.
- **Contractors.** A contractor company is not checked, because CMX does not keep a contractor's qualifications. The permit page says: "A contractor's qualifications aren't kept in CMX. Check them before you sign."
- A type with no qualifications is issued as before.

## Access

A permit follows its work order: whoever can't see the work order (a site or branch limit) can't see its permits, locks or conflicts. Hazards and
permit types are shared by every site; isolation points belong to a site.

## Demo Suit sample data

Loading the sample data now also makes the standard lists, two points on the sample pump (**MCC2-B14**, MCC-2 breaker 14, and **SUCT-VLV**, the
suction valve), a plan on the
pump, and three permits: one **Requested** on an open work order, one **Issued** (valid for 8 hours from loading) on running work with both locks on
and checked, and one **Closed** with its whole history. The signatures carry names but no pictures. The sample's history has no work in progress,
so the next open work order is started to carry the Issued permit. Organizations that already loaded the sample are unchanged. Since 0.41.0 the sample also sets the Electrical licence on the **Electrical** permit type, and the confined-space training on the **Confined space** type, so the sample electrician whose licence ended can't be put on the pump's electrical work. See [QUALIFICATIONS_CREWS_AND_TOOLS.md](QUALIFICATIONS_CREWS_AND_TOOLS.md#demo-suit-sample-data).

## Rules worth knowing

- **Retired items.** A hazard, permit type or isolation point that has been made inactive can't be newly added to a plan or a work order (it is refused
  as unknown) and is not copied. One already on a plan stays there.
- **A requirement stays while a permit is live.** A required permit type can't be removed from a work order while a Requested, Approved, Issued or
  Suspended permit of that type is on it ("This permit type has a live permit on this work order. Close or cancel the permit first."). A lock row that
  was ever applied can't be removed either ("This lock was used on this work order, so it stays on its record.").
- **Signatures stay.** The drawn signature of a permit or of a lock sign-off is part of the safety record and can't be deleted ("This signature is part
  of a safety record and can't be deleted."), also an earlier cycle's sign-off after its lock was put on again.
- **Duplicate.** Duplicating a work order does not copy its hazard steps; the new work order gets its hazards from its own safety plan, once each.
- **A queued lock action for a lock row that was removed later** is refused on sync: "This isolation point is no longer on the work order."
- **Expiry does not depend on e-mail.** The check that suspends an expired permit (at its valid-until time) and holds the running work runs whatever
  the organization's e-mail settings are; only the notices depend on them. If putting the work on hold fails, the check tries again on its next run,
  without a second notice. One permit's or organization's trouble never stops the rest.
- **Times are in the organization's time zone** on the permit list, the permit page (history, gas tests, signatures), the work order's Safety tab and the "valid until" box, as well as on the print. The phone's Safety section shows times on the phone's own clock.

## The start and completion messages in full

Each message lists its items, separated by semicolons.

**Start, permit part** ("This work can't start until its permit is issued: ..."), one item per required type, with the type's name first:
- "{type}: no permit requested"
- "{type}: {number} is requested, not issued"
- "{type}: {number} is approved, not issued"
- "{type}: {number} is suspended"
- "{type}: {number} has expired"
- "{type}: {number} was issued after this start"

**Start, lock part** ("This work can't start until its locks are on and checked: ..."), one item per lock row, with the point's code first:
- "{point}: not applied"
- "{point}: not checked"
- "{point}: removed"

**Completion, permit part** ("This work needs its permit before it can be completed: ..."). It lists only the name of each required permit type that
never had a permit issued, for example "Hot work". It does not use the start items above: a permit that was issued at some time and is now suspended or
expired does not block completion.

**Completion, lock part** ("Every lock must go on, be checked, come off and be signed off before the work is completed: ...") lists, per lock row:
- "{point}: never applied"
- "{point}: not checked"
- "{point}: still on"
- "{point}: removal not signed off"

Other sentences: "Reopened and put on hold: {reasons}." and "Put on hold: a permit or lock was added while the work was in progress." (the
hold notes); "Permit {number} suspended: {reason}" and "Permit {number} closed" (when a permit leaving Issued holds running work); "Remove the locks
and close the permit first." (cancel); "This work order has safety records. Cancel it instead." (delete).

## Limits

Hazards 200 per organization; a hazard's code 20 characters, name 100, precautions 800 per language. Permit types 30; per type 20 questions (300
characters each), 5 extra signatures (60 each), 6 gas readings (name 40, unit 10). Isolation point code 30 characters. Plans: 30 hazards, 30 points and
5 permit types per template, asset or work order. A hazard step is cut at 1,000 characters. **A permit's description 1,000 characters, the holder's name
200, the holder's phone 50, a reason (suspend or cancel) 500, a close note 500, a lock number 30.** AI suggestions: at most 10 hazards, 10 points and 3
permit types, each reason up to 200 characters.

## What it does not do

0.40.0 is built for one permit on one work order, signed on the web. These are left for later:
- **Permits that cover several work orders.** A permit belongs to exactly one work order.
- **Personal locks for each crew member, and group lock boxes.** There is one lock row per point per work order.
- **Isolation for testing** (putting energy back on in the middle of the job).
- **Signing permits and recording gas tests in the phone app.** The phone shows permits read-only; the web works in a phone browser.
- **Periodic gas re-tests with a reminder.** A gas test is taken at issue and re-issue and whenever someone records one.
- **A permit paper in print layouts, and a safety block on the job card.** The permit prints from its own fixed A4 page; hazards print as safety steps.
- **A second-person check of locks, as a setting.** The same person may apply and check a lock.
- **Simultaneous-operations rules** (types that may not be live in one area). The board only warns about shared isolation points.
- **Safety plans for the assets of a round.** A round copies the template's plan only.
- **Site prefixes for permit numbers, e-mails for requested and approved permits, and KPI tiles.**
- **HSE incidents and change control.**
