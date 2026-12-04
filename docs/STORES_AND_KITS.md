# Stores and kits (0.34.0)

0.34.0 brings the store room closer to what a busy store needs: **kits** (a part made of other parts), **ABC classes** and
**cycle counting** (a few lines counted every working day), **pick lists** with a **staging bin**, **shipments** between stores (stock
in transit), **condition** for serial units, and **part requests** from the phone.

This page has four step-by-step guides, then the details.

**Step-by-step guides**

- [Make and assemble a kit](#make-and-assemble-a-kit)
- [Set up cycle counting](#set-up-cycle-counting)
- [Pick and stage parts](#pick-and-stage-parts)
- [Ship stock to another store](#ship-stock-to-another-store)

**The details**

- [Kits](#kits)
- [ABC classes and cycle counting](#abc-classes-and-cycle-counting)
- [Pick lists, staging and "parts ready"](#pick-lists-staging-and-parts-ready)
- [Shipments and stock in transit](#shipments-and-stock-in-transit)
- [Unit condition](#unit-condition)
- [Part requests from the phone](#part-requests-from-the-phone)
- [Defaults and settings](#defaults-and-settings)

## What is on and off

Nothing changes for an organization until an administrator sets it up.

- **Kits** exist only when someone makes one. Parts that nobody turns into a kit work as before.
- **Cycle counting** is **off by default**. Until an administrator switches it on in Settings › Inventory, no part has a class or a
  count date, and the **Cycle counts** tab is not shown.
- **Unit condition** is **off by default**. With it off, every serial unit counts as new and every unit move costs the part's full
  average cost, as before. Nothing changes value on its own.
- **Staging** changes nothing until someone stages. With nothing staged, reservations and the *Short for work* list are exactly as
  they were.
- **Shipments** are a choice on the transfer form. Transfers between two stores of the same site still arrive at once by default
  (see [Shipments and stock in transit](#shipments-and-stock-in-transit)).
- **Part requests** from the phone are open to anyone who can do the job. A request only adds to the job's planned parts.

Everything works in English and Arabic.

**Web and phone.** Receiving shipments, assembling kits and the pick list are on the web only. The phone gets part requests, the
"parts ready" notice, the cycle-count list and each unit's condition in the unit picker. **Receiving a shipment on the phone is not
in this release.** Phones already receive purchase orders.

## Who may do what

| You can | You need |
|---|---|
| Make a part a kit, change what goes into it, set a part's ABC class by hand, recalculate classes, set a unit's condition by hand | *Manage inventory* |
| Assemble or break kits, use the pick list, stage and mark jobs ready, ship, receive, send back or close short, start a cycle count | *Issue and move stock* |
| See the Cycle counts tab and the Transfers tab | *View inventory* |
| Switch cycle counting and unit condition on, set the shares, intervals, daily lines and the shipment prefix | *Manage settings* |
| Request parts on the phone | *Execute work orders* (anyone who can do the job) |
| Cancel a request | The person who made it, until something is issued against it |

There are no new permissions. Site limits apply as everywhere in CMX: you see the stores, jobs and stock of your sites. A shipment
is the exception at its two ends (see [Shipments and stock in transit](#shipments-and-stock-in-transit)).

## Make and assemble a kit

A kit is a part with a list of other parts inside it, for example "Pump service kit" made of 2 seals, 1 gasket and 4 bolts. Do this
once, then assemble kits whenever the store has the parts.

**Make the kit** (you need *Manage inventory*):

1. Open the part (or make a new part for the kit). A kit can't be serial-tracked or a shelf-life part.
2. Open the **Kit** tab and press **Make this a kit**.
3. Press **Add a part** for each part that goes inside. For each, enter **Per kit**, how many go into one kit. The dialog shows the
   **Cost of one kit**.
4. Press **Save**.

**Assemble kits** (you need *Issue and move stock*):

1. On the kit's **Kit** tab, press **Assemble**.
2. Choose the **Store**, enter **How many kits** and the **Date**. The dialog shows the cost of one kit.
3. Press **Assemble**. The parts leave the store and the kits are added to it, in one step.

If a part inside is short, nothing is posted and the message names the short parts. If taking the parts would leave other jobs short,
CMX lists those jobs and asks first. The button then reads **Make them anyway**.

**Break kits apart:** on the same tab press **Break apart**, choose the store, how many kits and the date. The kits leave the store
and their parts go back in. It is refused when the store hasn't got that many kits.

**Use the kit.** Plan it on a job like any part. The job gets one line for the kit, and the store keeper issues it from the
assembled kits in stock. You can also put a kit on a PM template.

**When a kit is short.** The *Short for work* list shows the kit with a **Kit** mark. Instead of the select box it has an **Assemble**
button, which opens the kit's tab. Under it are the parts needed to assemble the missing kits, with how many are available and how
many are short. Those parts can be selected for a purchase request, marked "for kit … on WO-…". Kits themselves never appear in the
purchase proposal.

## Set up cycle counting

You need *Manage settings*. Do this when you want the store to count a few lines each working day instead of the whole store at once.

1. Open Settings › **Inventory**.
2. Under **Cycle counting**, tick **Count stock in cycles**.
3. Check **Class A share** and **Class B share** (80 % and 15 %). **Class C (the rest)** shows what is left.
4. Check **Days between counts** for each class (A 30, B 90, C 365).
5. Under **Lines a day, by store**, leave a store empty to count as many lines as keep up with the days above. The box shows what
   that is: "keeps up at 33". Type a number to set the daily number yourself.
6. Press **Save**.

Saving does three things together: it records the setting, gives every part in every store its class, and gives each a count date. If
anything fails, nothing is saved. The first calculation runs at once.

A store keeper then opens Inventory › **Cycle counts** (see [ABC classes and cycle counting](#abc-classes-and-cycle-counting) for what
the page shows):

1. For the store, press **Count today's parts**. CMX opens a stock count named `<store code> cycle <yyyy-MM-dd>`, holding the parts due
   today.
2. People count on the phone: the count shows **To count: 0 of 33 done**, in bin order, with a tick on each part counted. They can
   also count on the web.
3. Open the count again with **Continue the count**, check the differences and post it, as with any stock count.

If nothing is due, CMX says "Nothing is due for counting in this store today." and creates no count.

## Pick and stage parts

You need *Issue and move stock*. A pick list is what a store keeper sets aside for the jobs due, in the order of the shelves.

**Once, for the store:** open the store (Inventory › Stores) and give it a **Staging bin**, the bin where parts for jobs are set aside
(for example "STG"). This is optional. Without one, the pick list tells you to set one.

**Each day:**

1. Open Inventory › **Pick lists**. Choose the **Store**. **Day** starts on today.
2. Read the list. It is in **Bin order**, with the job number on each row, so one walk picks everything. **By job** groups the rows
   per job. **Print** gives a clean sheet.
3. As you take a part off the shelf, tick the row. The **Quantity** box starts at what is still to issue (never more than the store
   can give the job). Change it if you set aside less. This **stages** the line.
4. When a job's parts are in the staging bin, press **Mark ready** on the job, or **Mark all staged jobs ready** for every staged job.
   The job's assigned technicians and team members get a push on their phones, and the job shows **Parts ready**.
5. When the technician collects the parts, issue them as usual: on the web, or the technician taps *Used* on the phone. Issuing
   clears the staged mark.

**One job only:** on a work order, press **Pick list**. The list then shows that work order only. **Show the day** goes back.

**To put back.** Under the list, **To put back** shows staged parts no job needs now: the job was closed, or its plan was cut. Each
row says what to take out of the staging bin and the bin it goes back to. Press **Put back** when it's done. No stock moves.

## Ship stock to another store

You need *Issue and move stock*. Use a shipment when stock takes time to arrive, for example between two sites.

**Ship:**

1. Open Inventory › **Transfers** and press **New shipment**.
2. Choose the store it leaves (**From store**) and the store it goes to (**To store**). You may choose any active store of the
   organization, even at a site you can't see. You see only its code, name and site.
3. Enter the **Date**. Choose a part, a **Quantity** and, for a shelf-life part, the **Batch**. Press **Add a part** for more lines.
   Add a note if you want.
4. Press **Ship**. The stock leaves the sending store at once. It is now in transit and in neither store.

If shipping would leave other jobs short, CMX lists them and asks first. The button then reads **Ship anyway**.

From a single part, the normal **Transfer** form has the same choice: **Arrives now** or **Ship (arrives later)**.

**Receive** (you need to be able to see the receiving store):

1. Open Inventory › **Transfers**, and open the shipment (numbers start `TR-`).
2. Press **Receive**. Enter what arrived for each line. It starts at what is still in transit. Enter the **Date**.
3. Press **Receive**. The stock enters the receiving store at the cost it left with.

Receive in parts as the stock arrives. You can't receive more than is still in transit.

**If it doesn't arrive.** Pick the right end of the story:

- **Send back** puts everything still in transit back into the sending store (for a cancelled shipment).
- **Close short** writes everything still in transit off as lost, and needs a **Reason**. The sending store's balance ends where it
  started and the loss shows in its ledger at the cost the stock left with.

Both are done by someone who can see the **sending** store, because they post into it.

## Kits

- A kit is a part with **This is a kit** set and a list of parts inside it, with how many go into one kit. It keeps everything a part
  has: number, name, Arabic name, unit, group, barcode, photo, bins and stock in stores. It can be planned, reserved, issued,
  returned, counted and moved like any part.
- **Rules.** A kit needs at least one part inside. A kit's parts can't be kits, serial parts or shelf-life parts. A kit can't be
  serial-tracked or a shelf-life part. A part inside a kit can't be switched to serial or shelf-life while it stays inside.
- **A part can't stop being a kit while any store holds assembled kits**, at any site, even one you can't see. A manager limited to one
  site who is refused for this reason asks a colleague who can.
- **Editing the list** changes what future assemblies use. Kits already assembled keep the cost they were made at.
- **Assembling** takes each part inside out of the store (quantity × kits, at its average cost) and puts the kits in at one cost: the
  parts' total cost divided by the number of kits. It is all or nothing.
- **Breaking** takes the kits out at their average cost and puts the parts back. The value comes back in full: each part's share
  follows its average cost × quantity, scaled so that the parts add up to exactly what the kits were worth. When all the parts have
  no cost, the shares follow the quantities.
- **Parts allowed below zero.** If a part is set to allow negative stock, assembling a kit from it isn't refused for lack of stock,
  just as issuing that part isn't.
- **History.** The **Kit** tab lists every assembly and break (date, store, kits, cost of one kit and the reference
  `KIT-<kit part number>-<yyyyMMdd>`), and the parts this part goes into ("Goes into these kits"). In the ledger the moves show as **Kit out**
  and **Kit in**.
- **Reports.** Kits appear in stock valuation at their own average cost. Kit out and kit in are not usage, so they don't count for
  ABC classes. The kit's own issues do.
- **Short kits.** A short kit is assembled, not bought: see [Make and assemble a kit](#make-and-assemble-a-kit). Short kits do not
  reserve the parts inside them.
- **Bought kits.** A ready-made kit from a supplier (a manufacturer's service kit, say) is an ordinary part. Kits are put together in
  the store.
- **Import.** Kits are set up on the web. There is no kit import sheet.

## ABC classes and cycle counting

**Classes.** With cycle counting on, each part in each store gets a class from how much value was issued over the **last 12 months**:

1. Issues to work or to a location, less returns, valued at the cost each move was made at. Kit moves, transfers, shipments and
   adjustments are not usage.
2. Parts are ranked by that value, highest first. The top share (default **80 %**) is **A**, the next (default **15 %**) is **B**, and the
   rest is **C**. A part's class follows the share of the parts ranked above it, so the top part is always A when it has usage.
   Parts with equal usage get the same class. Parts with no usage, or no cost, are C.
3. Only parts that have stock, or had usage in the last 12 months, are classed. Serial parts and shelf-life parts are never classed,
   because counts leave them out: units are checked on the part's **Units** tab, batches in the office.

Classes are calculated:

- at once when cycle counting is switched on;
- from the 1st of each month, in the organization's time zone (in the nightly job);
- when someone presses **Recalculate classes** (on the parts list or the Cycle counts page).

Recalculating never touches stock. It writes only classes and count dates.

**By hand.** On a part's page, each store line shows its **Class** and **Next count** date. With *Manage inventory*, the pencil beside
the class offers **Set the class** (A, B or C). A class set by hand is marked **set by hand**, and recalculation leaves it alone.
**Back to automatic** frees it. The parts list (for one store) has a class column and a filter.

**A part that becomes serial or shelf-life** loses its class and next count date. When it was last counted is kept.

**Count dates, spread out.** Each part in a store has a fixed place in its class's cycle, so the work is spread over the days instead
of arriving all at once. This is what keeps switching cycle counting on, and a full stock-take, from flooding a store:

- **First placing** (when cycle counting is switched on, or when a part first gets a class): the part's first slot on or after today,
  or, if it was counted before, the slot nearest a full interval after that count, never before today.
- **After a cycle count posts:** the count's date plus the class's interval. A part counted on its slot stays on it, so it comes up
  exactly at its frequency: an A part counted on its slot 30 days ago is on today's list.
- **After any other count posts** (a full count or the web stock-take): the slot nearest the count's date plus the interval, so a full
  stock-take doesn't make everything due on the same day a year later.
- **When a part's class changes:** the slot nearest its last count plus the new interval, never before today. If the part is already
  overdue, it stays overdue: its date is not pushed back.
- **Days off.** A date that falls on a day the organization doesn't work (from its working hours) moves **forward** to one of the next
  working days, never backwards and never before today. Which one is fixed for each part and store, so the same part always moves
  the same way. CMX doesn't simply use the next working day: with Friday and Saturday off, that would put three days of slots on
  Sunday. A part may therefore be counted up to about a working week after its exact cycle day.
- **Turning cycle counting off** keeps classes and dates and hides the page. Turning it back on gives dates only to parts that have
  none. Changing an interval while it is on re-places that class's parts as for a class change.

**Lines a day.** With the box empty, a store's daily number keeps up with the cycles. The keep-up number is, for each class, the
parts in the class divided by its interval in days, added over A, B and C, then multiplied by 7 and divided by the working days a
week, and rounded up. Example: a store with about 8,500 classed parts, almost all C, with Friday and Saturday off, keeps up at about
33 lines a working day.

**The Cycle counts page** (Inventory › Cycle counts, when cycle counting is on). For each store:

- the daily number (**33 lines a day**), **Due today** and **Overdue**;
- **Next four weeks**: the lines falling due each week, split A, B and C;
- the **Classes** table: parts and value in each class.

**Count today's parts** opens a stock count of kind Cycle, named `<store code> cycle <yyyy-MM-dd>`. Its list holds the parts due
today or overdue: overdue first, then A before B before C, then bin order. The list stops at the daily number.

- **The list is fixed when the count starts.** A part made inactive, serial or shelf-life before posting is skipped at posting, with
  no error, and the post says which. A full count or stock-take works as before.
- **A store has one open cycle count at a time.** On a store that has one, the button reads **Continue the count**. A count left open
  from an earlier day is the one that opens.
- **Posting** works as for any count: only counted lines adjust stock, and a person always posts. Parts on the list left uncounted
  keep their due date and come back the next day. Parts not on the list can still be counted and posted.
- **Every posted count resets the clock** for the parts it counted. The web stock-take now sends every line with a count entered, not
  only the ones that differ, so parts confirmed correct are recorded as counted. A line that matches the balance posts no adjustment.
- Count dates and "today" use the organization's local day, not UTC.

## Pick lists, staging and "parts ready"

**The pick list** (Inventory › Pick lists) is for one store, and for one day or one work order (a round is one work order covering
many assets). It lists the planned parts in that store still to issue on open jobs you can see.

- **For a day:** the jobs whose planned start is on or before that day, or whose due date is on or before it when they have no planned
  start, plus open part requests needed by that day or earlier. Anything from before the day is marked **Late**.
- **For a work order:** that work order's planned parts in the store.
- **Each row shows:** the bin, the part, the job, **Still to issue**, **Available** (or **Short n**), **Needed** (the date), and
  **Requested by** when it came from a request.
- **Available** shares the store's stock over every open job at every site, but you see only the jobs of your sites. The *Short for
  work* list counts only your own sites, so a limited store keeper may see a different "short" on the two lists.

**Staging** is a mark, not a stock move.

- Ticking a row records the quantity as picked and staged on the job's planned line. **No stock moves.** Staged stock stays on the
  store's balance and stays reserved for the job.
- **Staged stock is served first.** When the store's stock is shared out to jobs, staged quantities come first, then the usual order of
  need. So a staged job is never shown short for what it has staged, and nobody else is offered stock sitting in the staging bin.
  This applies to the *Short for work* list, the pick list's **Available**, the "Issue anyway?" question and the phone's *Used*.
- **Mark ready** sets the job's **Parts ready** mark and sends the push to each assigned technician and team member who has the
  phone app, one message per person, in their language: "Parts for WO-123 are ready at MGM-SP, bin STG". Nobody gets a push for
  their own Mark ready. A job can be marked ready with rows still short. The push then says "Some parts for WO-123 are ready at …"
  and the short rows stay on the list. The **Parts ready** badge shows on the job, on the web and the phone. **Mark ready** needs
  something staged for the job: with nothing staged it says "Nothing is staged for this job yet." (**Mark all staged jobs ready** only
  takes jobs that have something staged.)
- **A request made after Mark ready.** The mark stays on the job, but a request the technician makes afterwards shows as
  **Requested** on the phone, not **Ready**, until the keeper marks the job ready again (which also sends the push again).
- **Issuing clears marks.** Issuing to a line, by anyone and from anywhere (the web, the phone, fitting a unit), lowers its staged
  quantity by the same amount. When a line has nothing left to issue, its staged mark clears. When every planned line of the job is
  issued, **Parts ready** clears.
- **To put back** lists staged quantities no longer needed: staged on jobs that are closed or cancelled, or above what the line still
  needs after its plan was cut.

The staging bin is a text on the store, not a quantity kept per bin. The store's bins stay a text on each part's stock line.

## Shipments and stock in transit

A **shipment** has a number (the prefix starts `TR-`), a sending and a receiving store, a shipped date, who shipped it and a note. Its
status is **In transit**, **Partly received**, **Received**, **Sent back** or **Closed short**, following the quantities.

- **Shipping** posts a transfer out for each line, so the stock leaves the sending store at once, at its average cost. Nothing is
  posted into the receiving store yet. **Stock in transit counts in neither store.**
- **Receiving** posts a transfer in to the receiving store, at the line's cost, with the batch and expiry carried over. Shortages and
  reservations at the receiving store see the stock only once it is received.
- **Send back** and **Close short** are described in [Ship stock to another store](#ship-stock-to-another-store).
- **Default.** The transfer form starts on **Ship (arrives later)** when the two stores are at different sites, and on **Arrives now**
  when they share a site. Until both stores are chosen it stays on **Arrives now**. You can change it.
- **Arrives now to another site.** A person who can't see the receiving store (it is at another site) can't move stock there at once.
  CMX says "That store is at another site. Ship the stock instead." Shipping works.
- **A store with open shipments.** While a shipment from or to a store is in transit or partly received, the store can't be deleted,
  moved to another site or switched off: "Receive or send back this store's open shipments first." Once the shipments are received,
  sent back or closed, it can.
- **Serial parts can't be shipped.** They keep the instant unit transfer, by choosing the units on the part's Units tab.
- **Several parts** can go on one shipment, from the Transfers page.
- **Who sees it.** A shipment is visible to anyone who can see either store. A store keeper limited to one site may ship to any store
  of the organization. Receiving needs sight of the receiving store only: a receiver who can't see the sending store can still
  receive.
- **The reserved-stock question** is asked per part: if one part is split over two lines, CMX adds the lines up before asking.
- **Where it shows.**
  - The **Transfers** page lists shipments by store and status, with the **Value in transit** (at the cost each line shipped at).
  - A part's page shows "5 pcs on the way to MAIN".
  - Stock valuation has an **In transit** line for each receiving store. Stock in transit is valued at the part's current average cost,
    like everything else on the report, so shipping and receiving leave the total unchanged.
  - The stock behind a receipt's average-cost calculation includes stock in transit.
  - The purchase proposal counts stock in transit to a store as on order for that store, so nobody orders what is already on its way.
  - The *Short for work* list shows "n on its way" on a short line when stock of that part is in transit to that store.

## Unit condition

Serial units can be **New**, **Refurbished** or **Used**, each worth its own share of the part's value. Only serial units have a
condition. Parts counted by quantity don't. See [SERIAL_PARTS.md](SERIAL_PARTS.md#unit-condition-and-value-0340) for how it works on units.

It is **off by default** (Settings › Inventory › **Track the condition of units**). The rates are **Refurbished is worth 80 %** and
**Used is worth 50 %** of the part's value. New is always 100 %.

## Part requests from the phone

A technician can ask for parts from the job's page on the phone. The request is added to the job's planned parts and shows on the pick
list with the technician's name. The steps and rules are in [TECHNICIAN_APP.md](TECHNICIAN_APP.md#part-requests-parts-ready-and-count-lists-0340).

On the server, a request **adds** its quantity to the job's planned line for the part, creating the line when there is none. When the
job already used parts beyond its plan, the new plan is the larger of what was planned and what was issued, plus what was asked. A part
already planned on the job keeps the store of its line, even if it was planned from another store (before 0.34.0 this could make a
second line, which was refused).

## Defaults and settings

| Setting (Settings › Inventory) | Default |
|---|---|
| **Count stock in cycles** | Off |
| **Class A share**, **Class B share** | 80 % and 15 % (class C is the rest, 5 %), over the last 12 months of usage |
| **Days between counts**: A, B, C | 30, 90, 365 |
| **Lines a day, by store** | Empty: as many as keep up |
| **Track the condition of units** | Off |
| **Refurbished is worth**, **Used is worth** | 80 % and 50 % (New is always 100 %) |
| **Shipment number prefix** | `TR-` |

Other fixed values: a cycle count is named `<store code> cycle <yyyy-MM-dd>`; kit moves carry the reference
`KIT-<kit part number>-<yyyyMMdd>`. The settings live in the organization's settings. The page (Settings › Inventory) shows to anyone who
can view inventory or manage settings, and only *Manage settings* can change it. The page tells you "Fill in every number first." when a number is blank, and the server checks the
shares, intervals, rates and daily lines and says which one is wrong.
