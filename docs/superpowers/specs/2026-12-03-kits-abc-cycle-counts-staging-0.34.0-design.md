# CMX 0.34.0: Kits, ABC, cycle counts and staging (design)

Status: APPROVED by the owner on 3 Dec 2026. Branch `feature/kits-abc-0.34.0`, cut from main 709f0be (v0.32.0).

## Why

The Maximo parity roadmap card for 0.34.0 (it was 0.47.0 before the 2 Dec re-sort) brings the store room closer to Maximo Manage. Its Maximo counterparts are item kits, ABC analysis with count frequency, inventory usage staging, shipments and condition codes. The owner parked 0.33.0 (the iOS app) on 3 Dec 2026 and moved straight on to 0.34.0. The owner said "start 0.34.0" and picked approach A. They gave no reason beyond the roadmap, so this design takes the card's scope as written and makes the remaining calls itself. Each call is listed at the end for the owner to check.

The card's own test of done:
- stock in transit counts in neither store; and
- an A-class part is offered for counting at its frequency.

## What already exists (and is reused)

- **One way in and out of stock.** `StockLedger.PostAsync` writes one ledger entry per move and changes the store balance with one guarded update. Every type except Adjustment takes a positive quantity, and the type sets the direction. Only receipts recalculate the average cost.
- **Transfers are instant today.** `TransferAsync` posts the TransferOut and the TransferIn together. The TransferIn copies the cost of its TransferOut.
- **Reservations are worked out, never stored.** The `StockReservations` view takes each open job's planned parts (`WorkOrderPart`, one line per part per job: unique on job and part) and subtracts what has been issued. `Reservations.Shortages` shares a store's stock out to jobs in order of need (due date, planned start, number). The "Short for work" list (`/inventory/shortages`) shows what it leaves short.
- **The phone already asks for parts.** `PhoneStock.AskAsync` handles "Used" for someone without `inventory.transact`: it raises the job's planned quantity to at least what was issued plus what was asked, and the store keeper issues it. Its helper `PlanAsync` has a flaw found during this design: when the job already plans the part in another store, it adds a second line, which the unique index refuses.
- **The phone's offline queue.** `part.use`, `part.return`, `stock.issue`, `count.line` and `po.receive` are queued actions. Planned lines reach the phone in the jobs feed. The `/tech/stock` bundle is versioned by a hash of its whole content.
- **PM templates carry parts** (`PmTaskPart`). They are planned and reserved on every job the template makes. Assets also have spare-parts lists (`AssetPart`).
- **Stock counts** (0.11.0): the office opens a count for a store, people count on the phone, and the office reviews and posts it. Serial parts and shelf-life parts are refused in every count. The web stock-take sends only the lines whose count differs from the balance.
- **Serial units** (0.24.0): each piece is an asset with a part and a store, and has movements. Every unit move (fit, remove, found, sent for repair, back from repair, transfer, scrap) posts at the part's average cost.
- **Push** (0.11.0): `PushOutbox` queues one message per person alongside the change that causes it, and `PushSenderService` delivers it to each of that person's phones.
- **Site filters.** Stores, stock levels, counts and ledger entries are filtered by the store's site. Planned lines are filtered by their job's site.
- **Settings:** organization settings live in the `TenantSettings` JSON, which an administrator edits with `settings.manage`. Numbering uses `NumberSequence` (0.21.0).
- **Store details:** a part has one `AverageCost` for the whole organization, and a bin is a text field on `StockLevel`.

**Real data** (local copies, 3 Dec):
- MEG has 6 stores, 3 of them holding stock, and 25,515 stock levels, 19,322 of them with stock (MGM-SP 8,525, MEGS-SS 7,279, MEG-SP 3,518). It has never made a transfer. 29 of its parts are serial-tracked.
- A trial ABC on MEG's last 12 months of issues, split 80/15/5 by value, gives 35 A parts, 343 B and 1,294 C. About 17,000 parts in stock were not issued at all, and 2,788 stocked lines have an average cost of zero.
- No 4CSQL customer (EGA, MEG, KandilGlass) used material requests or kits, so there is nothing to import.

## Goals

1. **Kits:** a part made of other parts. It is assembled into stock or broken back into its parts, and planned, reserved, issued and counted as one line.
2. **ABC classes** for each part in each store, worked out from the value issued over the last 12 months.
3. **Cycle counting:** a count interval for each class, and a daily list of parts due for counting in each store. The load stays level, so the store is never flooded.
4. **Pick lists** for a store and a day, or for one work order (a round), with a staging bin. When a job's parts are ready, the job's technicians get a push.
5. **Transfers through transit:** shipped, then received. While in transit, the stock counts in neither store.
6. **Condition codes** for serial units: New, Refurbished and Used, each worth its own share of the part's value.
7. **Part requests from the phone**, for everyone, feeding the pick list.
8. Everything works in English and Arabic.

## Non-goals

- Quantities kept per bin. The staging bin is a place name, and staged stock stays on the store's balance, held for its job.
- Condition codes for parts counted by quantity (Maximo's condition-coded balances for every item). Only serial units carry a condition.
- Serial units travelling through transit. They keep today's instant transfer.
- Kits inside kits. A kit's parts can't be kits, serial parts or shelf-life parts.
- Buying kits. A ready-made kit bought from a supplier (an OEM service kit, say) is an ordinary part. CMX kits are put together in the store.
- A kit import sheet. Kits are set up on the web.
- Receiving shipments on the phone. That is web only for now. Phones already receive purchase orders.
- Reorder points, minimum/maximum tuning and stock forecasting. Those belong to 0.38.0 stock optimisation.
- Cycle counts that post themselves. A person always posts a count.

## Anti-goals (a failure even if it technically works)

- A store's balance no longer matching its ledger entries, or stock in transit showing up in either store's balance.
- The day an administrator switches cycle counting on, a store gets thousands of "due" parts. The same goes for the year after a full stock-take.
- Anything changing for an organization before an administrator switches it on. In particular, values must not move because units changed condition on their own, and nothing must change for an organization that never stages.
- A pick list that sends a store keeper zig-zagging (it must be in bin order), shows parts already issued, or calls staged parts "available" to another job.
- Value lost or created out of nothing when a kit is assembled, broken, shipped or returned.
- A buyer ordering a kit from a supplier while the parts needed to assemble it never show as short.

## Constraints

- Stack: ASP.NET Core 10 minimal APIs, EF Core 10 on SQL Server with tenant and site filters, React 19 + Mantine 8. The phone app is the `/tech/` view inside the Capacitor shell, with an IndexedDB outbox.
- Arabic and English: every label and message comes in both, through `Translator.T` on the server and `web/src/locales/{en,ar}.json`.
- The phone works offline. Part requests and cycle-count lines queue offline. Pushes arrive when the phone is online.
- Nothing changes for an organization until an administrator sets it up. Kits exist only when someone makes one. Cycle counting and unit conditions are settings that start off. Staging changes nothing until someone stages. Shipping is a choice on the transfer form (see 5.2 for its default).
- Owner rules for the build:
  - no merge, push, release or deploy without the owner's word;
  - helpers from `~/Projects/cmx-helpers` with `WT=<worktree>` (never npm or dotnet on the Mac);
  - one SQL-backed test command at a time, and no Docker image builds while a test gate runs;
  - server suites in halves (A–L, M–Z);
  - CI's exact Release build before release;
  - the db-free test classes before any push.

## Approaches

- **A. Build on what CMX already has (owner's pick).**
  - Kits are parts with a list of parts inside them.
  - ABC classes and count dates are kept on each stock level, and cycle counts are ordinary stock counts that come with a list of parts to count.
  - Pick lists are built from planned parts and carry a staging mark; the stock stays in the store, held for the job.
  - Transit is a shipment between the TransferOut and the TransferIn.
  - Conditions apply to serial units only.
  - **Why:** it reuses reservations, counts, serial units and push. MEG's data doesn't call for anything deeper. Each piece is off until it is switched on.
- **B. Copy Maximo closely.**
  - Quantities are kept per bin, with a real staging bin.
  - Every part gets separate stock for each condition.
  - Issues and transfers become usage documents (entered, staged, complete).
  - **Rejected:** it reworks how CMX holds stock, along with reservations, counts and the phone's stock list. That is the riskiest change to stock in a year, at about double the time.
- **C. A, split into two releases.** 0.34.0 would hold kits, ABC with cycle counts, and transit. 0.34.1 would hold pick lists, push, phone requests and condition codes.
  - **Not chosen:** the total work is the same.

**(owner)** Approach A, in one release.

## The design

### 1. Kits

**1.1 What a kit is.**
- A kit is a part with "This is a kit" ticked (`Part.IsKit`) and a list of its parts: `KitComponent`, holding the kit part, the part inside it and the quantity per kit.
- The kit keeps everything a part has: number, name and Arabic name, unit, group, barcode, photo, bins and stock levels in stores. That means it can be planned on a job, put on a PM template, reserved, shown on the shortages list, issued, returned, counted and moved like any part.
- Rules:
  - A kit needs at least one part inside it.
  - A kit's parts can't be kits, serial parts or shelf-life parts.
  - A kit can't itself be serial-tracked or a shelf-life item.
  - A part that is inside some kit can't be switched to serial or shelf-life while it stays inside.
- Editing a kit's list changes what future assemblies use. Kits already assembled keep the cost they were made at.
- Who: making and editing kits needs `inventory.manage`. Assembling and breaking need `inventory.transact`.

**1.2 New ledger types.**
- `KitOut = 7`: stock leaves the store. It covers the parts on assembly and the kits on break.
- `KitIn = 8`: stock arrives. It covers the kits on assembly and the parts on break.
- Both take positive quantities, like every type except Adjustment, and their type sets the direction.
- `KitIn` recalculates the part's average cost the way a receipt does, at the cost given to it.
- Every entry of one assembly or break carries the kit's id in a new `StockTransaction.KitPartId` and shares one reference (`KIT-<kit number>-<date>`), so the kit's page can list its assemblies and breaks.

**1.3 Assemble.** "Assemble" on the kit's part page, in a store: how many kits, and a date.
- One transaction, all or nothing:
  - each part inside goes out (`KitOut`), quantity × kits, at its average cost;
  - the kits come in (`KitIn`) at a unit cost equal to the parts' total cost divided by the number of kits.
- If any part inside is short, nothing posts, and the answer names the short parts.
- When taking the parts would leave other jobs short, the usual "this takes stock reserved for WO-…" question appears. It is the same check transfers use today.

**1.4 Break.** "Break" turns assembled kits back into their parts.
- The kits go out (`KitOut`) at the kit's average cost, and the parts come in (`KitIn`).
- The value returns in full. The parts' unit costs are scaled so that they add up to exactly what went out: each part's share follows its current average cost × quantity. When those parts are all zero-cost, the shares follow the quantities.
- It is refused when the store hasn't got that many kits.

**1.5 Issuing.** A kit is issued from assembled stock, like any part, as one line on the job.

**1.6 Short kits and purchasing.**
- Kits never appear in the purchase proposal. A kit row on "Short for work" can't be turned into a purchase request: its select box is replaced by "Assemble".
- Under a short kit, the shortages list shows what assembling the missing kits needs: each part inside, how many are needed (missing kits × quantity per kit), how many are available after reservations in that store, and how many are short.
- Those short parts can be selected for a purchase request like any short line, marked "for kit K on WO-…".
- This is worked out live, as shortages are. Short kits do not reserve the parts inside them.

**1.7 Reports.** Kits show in stock valuation at their own average cost. `KitOut` and `KitIn` are not "issued to work", so they don't count as usage for ABC (see 2.2). The kit's own issues do.

### 2. ABC classes

**2.1 Kept per stock level.** New columns on `StockLevel`:
- `AbcClass`: A, B, C, or empty when the level isn't classed;
- `AbcValue`: the 12-month usage value it was ranked on;
- `AbcSetAt`;
- `AbcPinned`: the class was set by hand and a recalculation leaves it alone;
- `LastCountedOn`: the date of the last posted count that counted this part in this store;
- `NextCountOn`: when it is next due for counting (see 3.2).

**2.2 Working it out.** For each store:
- **Which levels:** levels of active parts that have stock on hand, or usage in the last 12 months. Serial and shelf-life parts are never classed, since counts refuse them; they show as "counted by units" or "counted by batch". On MEG this is about 19,300 levels, not 25,500.
- **Usage value:** issues out of that store to work or to a location, less returns, over the 12 months up to yesterday, at the cost each move was made at. Kit moves, transfers, shipments and adjustments are not usage.
- **Ranking:** the levels are ranked by usage value, highest first.
  - Cumulative share up to the A share (default 80%) is A.
  - Up to A + B (default 95%) is B.
  - The rest is C.
  - Parts with no usage, or no cost, are C.
- Pinned levels keep their class.
- Levels that drop out of scope (no stock and no usage) lose their class and due date.

**2.3 When it runs.**
- When cycle counting is switched on, straight away.
- On the 1st of each month in the organization's time zone, by the existing nightly loop, for organizations with cycle counting on.
- When someone presses "Recalculate classes" (`inventory.manage`).
- Recalculating writes only the class columns and, for levels whose class changed, `NextCountOn` (see 3.2). It never touches stock.

**2.4 Where it shows.**
- A class column and filter on the parts list (for one store).
- Each store line on the part page shows its class (and "set by hand" when pinned) and its next count date, with a way to set or unpin the class (`inventory.manage`).
- A small summary per store on the "Cycle counts" page (3.3): parts and value per class.

### 3. Cycle counting

**3.1 Settings.** Settings › Inventory (`settings.manage`), new `InventorySettings` in the settings JSON:
- `CycleCounting`: off by default. Switching it on records `CycleCountingSince` (the first time only) and places every level (3.2).
- `AbcShareA` 80 and `AbcShareB` 15. C is the rest.
- Count intervals in days: A 30, B 90, C 365.
- A daily number of lines per store. Empty means "what keeps up" (3.2). The settings page shows each store's keep-up number next to the box.

**3.2 Due dates, kept level.**
- **The stored date.** The due date is stored on the level (`NextCountOn`) and changes only at the moments below. The daily list just reads it.
- **Slots.** Each level has a fixed place in its class's cycle: its phase, a fixed hash of its part and store ids modulo the class interval. Its slot dates are `CycleCountingSince` + phase + k × interval. Spreading levels over phases is what keeps the load level.
- **When `NextCountOn` is set:**
  - **First placing** (switching on, or a level entering scope later): the first slot date on or after today, or, when it has a `LastCountedOn`, the slot nearest to `LastCountedOn` + interval, not before today.
  - **After a cycle count posts** (a count of kind Cycle): the count's date + interval. A part counted on its slot stays on it, so it comes up exactly at its frequency.
  - **After any other count posts** (full count or stock-take): the slot nearest to the count's date + interval, so a full stock-take doesn't make everything due on the same day a year later.
  - **When the class changes:** the slot nearest to `LastCountedOn` + the new interval (or the first slot if never counted), never before today and never later than the current date when the new interval is shorter.
- **Working days.** A due date falling on a day the organization doesn't work (from its working hours) moves to the next working day. The keep-up number for a store is the sum over A, B and C of (levels in the class ÷ interval days), times 7 ÷ working days per week, rounded up.
- **Example:** MEG's MGM-SP store has about 8,500 classed levels, almost all C. With Friday and Saturday off, that comes to about 33 lines a working day.
- **Turning it off** keeps classes and dates. Turning it on again re-places only the levels without a `NextCountOn`.

**3.3 The Cycle counts page.** A new Inventory tab, "Cycle counts" (`inventory.view`; acting needs `inventory.transact`).
- For each store: due today, overdue, and the next 4 weeks of due lines by week (the "calendar"), with the A/B/C split. A small table is enough.
- **"Count today's parts"** for a store opens a normal stock count, kind Cycle, named `<store> cycle <date>`. Its list of parts to count holds the levels due by today: overdue first, then A before B before C, then bin order. The list stops at the daily number.
- The list lives in a new `StockCountItem` table (count, part). The count's lines are added as people count, as today.
- A store can have only one open cycle count at a time. "Count today's parts" on a store that has one opens that one.

**3.4 Counting and posting.**
- People count on the phone as today. On a cycle count, the phone's count page shows the list to count, in bin order, with ticks for what's done.
- Parts not on the list can still be counted and posted.
- Posting works as today: only counted lines adjust.
- Posting any count (full, cycle or stock-take) sets `LastCountedOn` to the posting date for each counted part in that store, and sets `NextCountOn` as in 3.2. Listed parts left uncounted keep their due date and come back the next day.
- The web stock-take now sends every line that has a count entered, not only the ones that differ, so parts confirmed correct are recorded as counted. Lines that match the balance post no adjustment, as today.
- An A-class part counted on its slot 30 days ago is on today's list. This is the card's test.

**3.5 Turning it off** hides the page and stops the monthly recalculation. Classes and dates are kept.

### 4. Pick lists and staging

**4.1 Staging bin.** Each store gets an optional `StagingBin` text, for example "STG". It is shown on pick lists and in the "parts ready" push.

**4.2 What a pick list is.** An Inventory tab, "Pick lists" (`inventory.transact`), for one store and either one day or one work order (a round is one work order covering many assets). It lists the planned parts in that store still to issue on open jobs the person can see:
- **For a day:** the jobs whose planned start is on or before that day, or whose due date is on or before it when they have no planned start, plus open part requests needed by that day or earlier (7.3). Anything from before the day is marked "late".
- **For a work order:** its own planned parts in that store.

**Order:** the default is bin order across the whole list, with the job number on each row, so one walk picks everything. A "by job" view groups the rows. Each row shows:
- the part;
- the bin;
- still to issue and already staged;
- available, and short if the store can't cover it (4.3 sets the order);
- who asked for it, if it came from a request.

Site rule: a store keeper sees the jobs at the sites they can see, as everywhere in CMX. "Available" still takes every job's reservations into account, as the shortages list does today. A keeper of a store that serves several sites needs access to those sites to pick for them.

**4.3 Picking and staging.**
- **Ticking a row** records it picked and staged on the planned line, in new columns `WorkOrderPart.StagedQuantity`, `StagedAt` and `StagedById`. The quantity staged is the still-to-issue quantity unless changed, and never more than the store can give the job.
- **Staging changes no stock.** Staged stock stays on the store's balance and stays reserved for the job.
- **Staged stock comes first.** When stock is shared out to jobs, staged quantities are served before anything else, then the usual order of need. This applies in `Reservations.Shortages` and so in the shortages list, the pick list's "available", "Issue anyway?" and the phone's "Used". So a staged job is never shown short for what it has staged, and nobody else is offered stock that is in the staging bin. With nothing staged, the share-out is exactly as today.
- **"Mark ready"** on a job (or "Mark all staged jobs ready") sets `WorkOrder.PartsReadyAt` and queues a push. It goes to each assigned technician and team member who has the phone app, one message per person, delivered to each of their phones. The text: "Parts for WO-123 are ready at MGM-SP, bin STG". It also shows as a "Parts ready" badge on the job, on the web and the phone. Nobody gets a push for their own Mark ready.
- A job can be marked ready with rows still short. The push then says "Some parts for WO-123 are ready…" and the short rows stay on the list.

**4.4 Hand-over and putting back.**
- **Collecting is issuing**, as today: the store keeper issues on the web, or the technician taps "Used" on the phone.
- **Marks clear on issue.** Issuing to a line lowers its staged quantity by the same amount. When a line's still-to-issue reaches 0, its staged mark clears. When every planned line of the job is issued, `PartsReadyAt` clears.
- **"To put back".** The pick list has a section for staged quantities no longer needed: staged on jobs that are closed or cancelled, or staged above what the line still needs after its plan was cut. Each row says what to take out of the staging bin and the part's normal bin. Ticking it clears the staged mark. No stock moves.

### 5. Transfers through transit

**5.1 The shipment.** New `Shipment` with:
- a number (`TR-` prefix, new number sequence, prefix in settings);
- from store and to store;
- shipped date, shipped by and a note;
- status: In transit, Partly received, Received, Returned or Closed.

It has lines (`ShipmentLine`), each with:
- part and quantity;
- unit cost, copied from its TransferOut;
- batch and expiry (shelf-life parts);
- the id of the TransferOut;
- received, sent back and lost so far, with the reason for any loss.

**5.2 Ship.**
- The transfer form gets a choice: "Arrives now" (today's instant transfer) or "Ship (arrives later)".
- Default: "Ship" when the two stores are at different sites, "Arrives now" when they share a site.
- Several parts can go on one shipment from the new "Transfers" page (5.5).
- Shipping posts a TransferOut for each line, so the stock leaves the sending store at once, at its average cost. No TransferIn is posted yet.
- The usual reserved-stock question applies.
- Serial parts can't be shipped. They keep the instant unit transfer.
- **(owner) Choosing the receiving store across sites:** a site-limited store keeper may choose any active store of the organization as the destination, seeing only its code, name and site. The shipment is then visible to people at either end (5.5).

**5.3 Receive.**
- On the shipment, someone who can see the receiving store (`inventory.transact`) receives all or part of each line, with a date.
- Each receipt posts a TransferIn into the receiving store at the line's unit cost, linked to the TransferOut, with the batch and expiry carried over.
- The receipt reads the TransferOut's cost from the shipment line, not through the ledger's site filter, so a receiver who can't see the sending store can still receive.
- Receiving more than is still in transit is refused.
- Shortages and reservations at the receiving store see the stock only once it is received.

**5.4 Send back and close short.**
- **"Send back"** returns what is still in transit to the sending store, as a TransferIn there at the line's cost. Use it for a cancelled shipment.
- **"Close short"** is for stock lost in transit, and needs a reason. It posts:
  - a TransferIn back to the sending store at the line's cost; then
  - an Adjustment out of it at the same cost, carrying the reason and the shipment number.

  The sending store's balance ends unchanged, and the loss shows in its ledger at the value it left with. The line records the quantity as lost.
- The status follows the quantities.

**5.5 Where it shows.**
- **The Transfers page:** shipments in transit and received, filtered by store and status, with the value in transit.
- **The part page** shows "in transit to <store>: N".
- **Stock valuation** gets an "In transit" line per receiving store.
  - Stock in transit is valued at the part's current average cost, like everything else on the report, so shipping and receiving leave the total exactly unchanged.
  - The organization-wide stock behind a receipt's average-cost calculation includes stock in transit.
- **The purchase proposal** counts stock in transit to a store as if it were on order for that store, so nobody orders what is already on its way.
- **The shortages list** shows "on its way" for a short line when stock of that part is in transit to that store.
- **Site rule:** a shipment is visible to anyone who can see either store.

### 6. Condition codes for serial units

**6.1 Setting.** `TrackUnitCondition` in Settings › Inventory, off by default. The Refurbished and Used rates are percentages of the part's value, defaults 80 and 50. New is always 100.

**6.2 The unit's condition.** A new column, `Asset.Condition` (New, Refurbished or Used). Existing units and new ones start New. With the setting on:
- received from a purchase order: New;
- registered as found: chosen when registering, default New;
- back from repair: Refurbished;
- removed and put back in the store: Used;
- the condition can also be set by hand on the unit (`inventory.manage`). This is recorded as a unit movement with the old and new condition, and posts no stock.

With the setting off, conditions don't change on their own and rates are not applied. Every unit move costs the full average, as today.

**6.3 Value.** With the setting on:
- The part's average cost stays the value of a New unit.
- Every unit move posts at the unit's condition value (average cost × its rate) at the moment of the move. That covers fitting, removing, registering a found unit, sending for repair, transferring and scrapping.
- Moves that change the condition use the new one: a unit removed to the store comes back at the Used value, and one back from repair comes in at the Refurbished value.
- The rise in value from a repair (Used 50% to Refurbished 80%) is intended: a refurbished unit is worth more. The repair's cost stays on the unit's history (`UnitMovement.Cost`), as today.
- Stock valuation and the stores list value a serial part's stock as the sum of its units in the store at their rates, at the current average cost.

**6.4 Where it shows.** The condition appears on the units list, the unit page and the phone's "Fit a unit" picker (for example "SN 4471 · Refurbished"), and is filterable on the units list.

### 7. Part requests from the phone

**7.1 A request is its own record.** New `PartRequest` table holding:
- the job, part and store;
- the quantity;
- who requested it and when;
- the date needed by;
- its status: Open, Cancelled or Done;
- a client id, so a request queued twice counts once.

**Making a request.** On the phone's job page, "Request parts" is open to anyone who can do the job (`workorders.execute`):
- choose a part (search or scan) and a quantity;
- the store defaults to the job's store; when the job already plans that part, its line's store is used and can't be changed;
- optionally a "needed by" date, defaulting to the job's planned start or today.

It queues offline as a new action, `part.request`.

**What the server does.** It adds the requested quantity to the job's planned line for the part, creating the line if there is none, and records the request. Unlike today's ask, a request adds its quantity: 4 planned plus a request for 2 makes 6.

**Shared fix.** `PlanAsync` now raises the job's existing line for the part, whatever its store, instead of adding a second line. This fixes the duplicate-line flaw for "Used" and for requests.

**7.2 People without stock rights.** For them, "Used" on the phone keeps its 0.11.0 behaviour: it raises the plan to at least issued plus asked. It now also records a request for the amount the plan actually went up by, if any.

**7.3 On the pick list.**
- A line with open requests shows "asked by <name>, <quantity>". It also appears on the pick list for its earliest needed-by day, even when the job's planned start is later.
- A request is Done once the line's issued quantity covers the planned quantity as it stood just after the request.
- The phone job shows requests as "Requested", "Ready" (after Mark ready) or "Used".

**7.4 Cancelling.** The requester can cancel an open request while nothing has been issued against it (`part.request.cancel`, queued). Cancelling lowers the planned line by the request's own quantity, never below what has been issued, and marks it Cancelled. Other requests and the planner's own quantity are untouched.

### 8. The phone

- **The jobs feed** (not the stock bundle) gains each planned line's staged, ready and request marks. Staging ticks therefore don't make phones download the stock list again.
- **The `/tech/stock` bundle** gains each part's `IsKit`, each open count's kind and its list of parts to count, and each unit's condition.
- **The job page** gains "Request parts", the "Parts ready" badge and the request states.
- **The count page** shows a cycle count's list.
- **A new push type, "parts ready",** opens the job.

### 9. Settings and permissions summary

- **Settings › Inventory (new section):**
  - cycle counting on or off;
  - the A and B shares;
  - the three intervals;
  - the daily number of lines per store;
  - track unit condition, with the two rates;
  - the shipment number prefix.
- **No new permissions:**
  - kits and classes need `inventory.manage`;
  - assembling, breaking, staging, shipping, receiving and counting need `inventory.transact`;
  - requesting needs `workorders.execute`;
  - settings need `settings.manage`.

## Data and migration

- **One migration (more only if the build needs them):**
  - **Parts:** `Part.IsKit`, and the new `KitComponent` table.
  - **Stock levels:** the six ABC and count columns on `StockLevel`.
  - **Stock counts:** `StockCount.Kind` (Full or Cycle, existing counts Full), and the new `StockCountItem` table.
  - **Stores:** `Store.StagingBin`.
  - **Work orders:** `WorkOrderPart.StagedQuantity`, `StagedAt` and `StagedById`; `WorkOrder.PartsReadyAt`; and the new `PartRequest` table.
  - **Shipments:** the new `Shipment` and `ShipmentLine` tables.
  - **Ledger:** `StockTransaction.KitPartId`, and the ledger types `KitOut = 7` and `KitIn = 8`.
  - **Assets:** `Asset.Condition`, nullable and filled with New for existing units.
- **No backfill of classes.** They are empty until cycle counting is switched on, and the first calculation runs straight away when it is.
- **Fitting in with what exists:**
  - new tables get tenant ids, site filters and audit coverage, as the guard tests require;
  - shipments are visible from either store; part requests follow their job;
  - the organization export and eraser cover the new tables;
  - activity logging follows the existing rules.
- Existing transfers, counts and planned parts are unchanged. With nothing staged, reservations and shortages are unchanged.

## Docs and release

- **New `docs/STORES_AND_KITS.md`** covers kits, ABC and cycle counts, pick lists and staging, shipments, and unit conditions.
- **`docs/TECHNICIAN_APP.md`** covers part requests, parts ready and cycle-count lists; **`docs/SERIAL_PARTS.md`** covers unit conditions.
- **`CHANGELOG.md`, `VERSION` 0.34.0 and the release notes** as usual. `VERSION` is set only by `release.sh`, not by a build task (the lesson from 0.32.0's R44).
- **Help guides:** "Make and assemble a kit", "Set up cycle counting", "Pick and stage parts", "Ship stock to another store".
- **Release:**
  - the migration;
  - no new stack parameters and no new secrets;
  - the settings live in the settings JSON.

## Testing

**Server (xUnit; SQL-backed ones skip without `CMMS_TEST_SQL`):**
- **Kits:**
  - the component rules;
  - `KitOut`/`KitIn` directions and the kit link;
  - assembling moves the right quantities and costs, all or nothing when one part is short;
  - the reserved-stock question;
  - breaking returns the full value with scaled costs, including all-zero-cost parts;
  - a kit is reserved, short, issued and returned as one line;
  - a short kit lists its short inside parts and can't be requested for purchase;
  - kits stay out of the purchase proposal;
  - a kit on a PM template is planned on its generated jobs.
- **ABC (pure rules):**
  - which levels are in scope;
  - ranking and cumulative shares, including ties;
  - zero usage and zero cost give C;
  - pinned levels are kept;
  - returns net off;
  - kit moves, transfers and adjustments don't count;
  - only the store's own issues count;
  - the 12-month window edges.
- **Due dates (pure rules):**
  - phases are fixed;
  - first placing spreads levels so no working day gets more than about twice the average, on a seeded 8,500-level store;
  - after a cycle count, next due is exactly + interval;
  - after a full count of every level, next dues stay spread (the same evenness bar a year on);
  - a class change re-places the level;
  - non-working days roll forward;
  - the keep-up number;
  - the daily list's order and cap;
  - an A part counted on its slot 30 days ago is on today's list (the card's test);
  - posting any kind of count sets both dates;
  - a stock-take line equal to the balance still counts as counted;
  - one open cycle count per store.
- **Pick lists:**
  - which jobs and lines show for a day (late ones included and marked) and for a work order;
  - bin order;
  - staging changes no stock;
  - with nothing staged, shortages are exactly as before;
  - staged quantities are served first in the share-out, in the shortages list and when someone else issues;
  - Mark ready queues one message per technician, in their language, and none for the person who marked;
  - marks clear on issue;
  - "To put back" lists staged stock on closed jobs and on cut plans;
  - requested lines show on their needed-by day.
- **Shipments:**
  - shipping takes the stock out of the sender and puts it in neither store (the card's test);
  - partial receipts;
  - over-receipt refused;
  - send back;
  - close short needs a reason, leaves the sender's balance unchanged and records the loss at the line's cost;
  - batch and expiry carried;
  - total valuation unchanged across ship and receive;
  - the average-cost basis includes stock in transit;
  - the purchase proposal counts in-transit stock as on order;
  - visibility from either end, and receiving without seeing the sending store;
  - serial parts refused.
- **Conditions:**
  - with the setting off, nothing changes;
  - with it on, every transition;
  - every unit move at its condition value, including repair and scrap;
  - valuation per unit;
  - a manual change is recorded and posts no stock.
- **Requests:**
  - a request adds its quantity;
  - the line's store is used when the part is already planned;
  - the duplicate-line fix in `PlanAsync`;
  - cancel lowers only the request's own quantity, never below issued;
  - a request queued twice counts once;
  - offline replay;
  - Done status.
- **Phone:** the jobs feed's new marks and the bundle's new fields; the bundle's version doesn't change when only staging changes.

**Web (Vitest in Docker):**
- the pick list's order, grouping and put-back section;
- the cycle-count due view;
- the transfer form's default (ship between sites);
- the stock-take sends every entered line;
- the phone's request flow and count list, offline and on reconnect.

**Real-data check (count only, on a throwaway copy of MEG, as in 0.31.0):**
- switch cycle counting on;
- report classes per store and the keep-up numbers;
- check that the first two weeks of due lines stay level.

Nothing is posted.

## Done means

1. Stock in transit counts in neither store. A shipment's quantity leaves the sender on shipping, appears in no store's balance while in transit, and enters the receiver only on receipt. Total stock value is unchanged across the trip.
2. An A-class part is offered for counting at its frequency. With cycle counting on, an A part counted on its slot 30 days ago is on today's "Count today's parts" list for its store.
3. A kit can be made, assembled, planned on a job, picked, staged, marked ready (the technician's phone gets the push), issued as one line, and broken back, with stock and value right at every step.
4. A technician requests a part from the phone offline. After syncing, it's on the pick list with their name.
5. With unit conditions on, a refurbished unit fitted to a job charges the job 80% of the part's value.
6. On the MEG copy, switching cycle counting on gives a level daily load, not a flood.

## Designer's calls (for the owner to check)

1. **Kits are parts** with a list of parts inside them. A kit's parts can't be kits, serial parts or shelf-life parts. Kits are issued only from assembled stock.
2. **Kits aren't bought.** A short kit shows the parts needed to assemble it, and those are what get requested for purchase. A ready-made kit from a supplier is an ordinary part.
3. **Kit value** is kept exactly both ways. Breaking scales the parts' costs to the kit's cost.
4. **ABC per store**, on issues less returns over 12 months. Only levels with stock or usage are classed; unused and zero-cost parts are C. Shares are 80/15/5. Classes are recalculated monthly, or on request, and can be pinned by hand.
5. **Intervals** A 30, B 90, C 365 days. Each level has a fixed slot in its cycle, so switching on, and full stock-takes, don't flood the store. The daily number defaults to what keeps up on working days.
6. **Cycle lists leave out serial and shelf-life parts**, as every count does today.
7. **Any posted count resets the clock** for the parts it counted. The web stock-take records unchanged lines as counted too.
8. **Staging is a mark, not a stock move.** Stock stays in the store, held for the job, and staged stock is served first when stock is shared out to jobs. The staging bin is a text on the store, and a "To put back" list covers staged parts no longer needed.
9. **Pick lists** for a day include late jobs and late requests, marked "late". They follow the usual site rules.
10. **Parts ready push** goes to the job's assigned technicians and team members with phones, when the store keeper marks the job ready.
11. **Shipping is the default between stores at different sites**, and instant transfer the default within a site. Serial units keep instant transfer. **(owner)** A site-limited store keeper may ship to any store of the organization.
12. **In-transit stock** is valued at the current average cost, and counts in the average-cost basis. It counts as on order in the purchase proposal and as "on its way" on the shortages list.
13. **Lost in transit** is closed by a return to the sending store followed by an adjustment out, at the shipment's cost, with a reason.
14. **Conditions on serial units only**, behind a setting that starts off. Rates are 100/80/50. The average cost is the New value, and every unit move posts at the unit's condition value. The rise in value from a repair is intended.
15. **Requests are their own records** and add their quantity to the job's plan. Anyone who can do the job can request; the requester can cancel until something is issued.
16. **No new permissions.** The existing inventory, work order and settings permissions cover everything.
17. **Web only:** receiving shipments, assembling kits and the pick list. The phone gets requests, parts ready, cycle-count lists and conditions in the unit picker.
18. **Size:** about two to three working days, more than the card's 1.5.

## Left to the builder

- Endpoint names and DTO shapes, and whether shipments and kits get their own endpoint files.
- How the monthly recalculation hooks into the existing nightly loop, as long as it runs once per organization per month and on demand.
- The hash used for phases, as long as it is fixed (the same part and store always get the same phase) and meets the evenness test.
- How "served first" is threaded into `Reservations.Shortages` and `WouldShort` (for example a staged quantity on `PlanLine`), as long as nothing changes with nothing staged.
- The look of the Pick lists, Cycle counts and Transfers pages in Mantine. It must stay readable right to left, and the pick list must print cleanly from the browser.
- Whether "Assemble" and "Break" sit on the part page, the stock line or both.
- Any change to these calls found during the build goes in the decisions log (`00 Development/CMX 0.34.0 decisions made during the build.md` in Drive `01 CMMS/1000 CMX`).
