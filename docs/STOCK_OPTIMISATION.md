# Stock-level optimisation (0.38.0)

0.38.0 tells a storekeeper whether each **store level** is too high (cash sitting on the shelf) or too low (a breakdown waits for a part), and
recommends the four numbers that fix it: **minimum**, **re-order level**, **maximum** and **re-order quantity**. The recommendations are plain
arithmetic on what CMX already records: every issue and return in the stock ledger, purchase orders and their receipts, planned lead times, and the
criticality of the assets a part serves. There is no AI in the numbers. The AI only explains a recommendation in words, on request.

Every number can be traced. A recommendation's page shows how much the part is used, how long the supplier takes, which service level applies and
why, and what the new levels would do to the stock value and to the chance of running out.

**The guides**

- [Read the recommendations](#read-the-recommendations)
- [Apply recommendations with approval](#apply-recommendations-with-approval)
- [Deal with slow and obsolete stock](#deal-with-slow-and-obsolete-stock)
- [Check your critical spares](#check-your-critical-spares)
- [Set up stock optimisation](#set-up-stock-optimisation)

**The details**

- [What is on and off](#what-is-on-and-off)
- [The words](#the-words)
- [How the numbers are worked out](#how-the-numbers-are-worked-out)
- [The kinds of recommendation](#the-kinds-of-recommendation)
- [Critical spares](#critical-spares)
- [Before and after](#before-and-after)
- [The daily calculation](#the-daily-calculation)
- [What it does not do](#what-it-does-not-do)
- [Reports and Excel](#reports-and-excel)
- [Who sees what](#who-sees-what)

## What is on and off

**CMX never changes a store level by itself.** Every night it works out recommendations for every active organization, so the first time someone
opens **Inventory › Stock levels** there is already something to read. The levels change only when a person proposes a **stock level change** and
someone else approves it (or, if the organization has switched approval off, when the proposer applies it).

- The **re-order proposal** (Inventory › Proposal) is unchanged. It keeps its rules; it just starts from better levels once a change is applied.
- A part that is not recommended anything (see [the kinds](#the-kinds-of-recommendation)) keeps the levels it has.
- Nothing is e-mailed, and the phone app is unchanged.

## Read the recommendations

Open **Inventory › Stock levels › Recommendations**. There is one row for every part in every active store, except kits and serial-tracked parts
(see [what it does not do](#what-it-does-not-do)).

- **Filters:** site, store, class (the part's criticality), kind, critical spares only, a search, and **changes only** (rows whose recommended
  levels differ from the current ones). Sort by excess value, by the biggest drop in stock-outs, or by part.
- **Four cards** above the list, for everything the filter holds (not just the page): **stock value** now and recommended, **stock-outs a year**
  now and recommended, **excess** (stock above the recommended maximum, in money), and **how many levels would change**.
- **Click a row** to open its page: the monthly use bars, the delivery times, the current and recommended levels side by side, and the **why**
  lines in plain words, for example *Used 14 a month over 12 months. Lead time 21 days, from 5 deliveries. Service level 97.5%, because it is a spare
  for PUMP-01 (High).*
- **Explain** (when the organization's AI is on) asks the AI assistant for a short explanation of the levels. It can only explain; it never
  sets or changes a number. The answer is kept until the numbers change, and it is kept per language, so asking again costs nothing. It counts as one
  AI action against the month's allowance. If the AI switch is off, it answers "The AI assistant is off for this organization."

## Apply recommendations with approval

1. On **Recommendations**, tick rows and choose **Propose selected**, or choose **Propose all in view** to take every row the filter holds that
   would change (up to 5,000). You need *Manage inventory*.
2. CMX makes a **stock level change**, numbered `SLC-000001` and up, holding for each level the four numbers it has now and the four recommended.
   Rows with nothing to change are left out, and so are rows with no numbers (kinds *New* and *Not enough history*).
3. Someone with **Approve stock level changes** (*inventory.approveLevels*) opens the change under **Inventory › Stock levels › Changes** (or
   **My approvals**) and chooses **Approve** or **Reject** (a reason is required).
4. Approving writes the new levels in one go. Each level changes only if it still holds the four numbers it had when the change was proposed. **A level
   that someone edited in between is skipped, not overwritten**, and so is a level that has been removed since. Each line of the change shows what
   happened: *Applied*, *Skipped (changed)* or *Skipped (gone)*. The history of each level names the approver.

The rules:

- **Nobody approves or rejects their own change.** The proposer can **withdraw** it instead (needs *Manage inventory*).
- **A level can be in only one waiting change at a time.** Proposing a level that is already waiting is refused, with the number of the change
  that holds it.
- **An approver must be able to see every line.** If part of a change is in stores on sites the approver does not have, approving or rejecting
  it answers "Some levels in this change are at sites you can't see." Someone who sees all its sites must decide it.
- **A change holds up to 5,000 levels.** A larger selection is refused; narrow the list first.
- **Approval can be switched off** (Settings › Stock optimisation › *Changes need approval*). Then proposing applies the change at once, and the
  proposer is recorded as the one who decided. Use this for a one-person team.
- **Who gets the permission:** *Approve stock level changes* is given to the **Administrator** and **Maintenance Manager** roles, in new
  organizations and, by the migration, in existing ones. A renamed or custom role does not get it until you add it by hand in Settings › Roles.

## Deal with slow and obsolete stock

**Inventory › Stock levels › Slow and obsolete** lists stock that is not moving, with its value:

- **Slow moving:** stock on hand, not used for at least the *slow-moving days* (180 by default) and less than the *obsolete days* (730 by default).
- **Obsolete:** stock on hand, not used for at least the obsolete days.
- A part that is still used can also appear, if it has stock on hand and its last use was at least the slow-moving days ago.
- A level with nothing on hand is not listed, because there is no value at risk. Its recommendation (kind *No use*) still stops re-ordering.

Each line shows the **value at risk** (on hand × the part's cost), the last use, and **the stores where the part is used**. The list shows 100 lines
a page, highest value first; the count and the value at risk above it are for the whole list. For each line you can:

- **Propose its recommendation.** For slow, obsolete and no-use stock that means **stop re-ordering**: all four levels become 0, and the re-order
  proposal skips a level with a re-order quantity of 0. It goes through the same approval as any change.
- **Move** the stock to a store that uses it (the usual transfer, filled in for you; needs *inventory.transact*).
- **Write off** the stock (the usual adjustment, filled in for you; needs *inventory.transact*).

Critical spares held on the sites they protect are never on this list; their stock is insurance. See the next guide.

## Check your critical spares

**Inventory › Stock levels › Critical spares** has a row for every critical spare on every site where it must be held, with its status:

- **OK:** the site holds at least the required minimum.
- **Below minimum:** the site holds some, but less than the required minimum.
- **None held:** the site has no store level for the part, or every level holds 0.

Each row shows the stores on that site and what each holds, the total on hand (for serial-tracked parts, the units in stock), the required minimum,
**why** the part is critical (it is flagged, or it is a spare of protected assets, which are named, up to 5 and then a count), and its lead time. The
required minimum is the larger of the *critical spare minimum* setting and the sum of the minimums recommended for that site.

## Set up stock optimisation

**Settings › Stock optimisation** (needs *Manage settings*):

- **Service level for each class** (Low, Medium, High, Critical): the share of re-order cycles that should end without running out. Each is one of
  90, 95, 97.5, 98, 99 or 99.5 %. Defaults: Critical 99, High 97.5, Medium 95, Low 90.
- **Months of history** (default 12, from 6 to 36).
- **Default lead time** in days (30; 1 to 365), used when there is no better one.
- **Order cover** in days (90; 7 to 365): how many days of use one order should cover.
- **Cost of placing an order** and **holding cost a year** (20 %; 1 to 100). Leave the ordering cost empty to order by cover days; set it to
  order by the economic quantity (see [the numbers](#how-the-numbers-are-worked-out)).
- **Slow-moving days** (180; 30 to 730, and at most the months of history × 30) and **obsolete days** (730; more than the slow-moving days, up
  to 1,825).
- **Critical spare minimum** (1; 1 to 100).
- **Class of parts not linked to any asset** (Medium).
- **Changes need approval** (on).
- **Recalculate now.**

Saving does **not** recalculate. The new values apply at the next nightly calculation, or when someone presses **Recalculate now** (needs
*Manage inventory*). All four service levels must be sent when saving, each one of the six choices.

## The words

| Word | Meaning |
| --- | --- |
| **Level** | one part in one store, with its four numbers |
| **Minimum** | the stock the store should not fall below: the safety stock |
| **Re-order level** | the stock at which to order again |
| **Maximum** | the most the store should hold: re-order level + re-order quantity |
| **Re-order quantity** | how much to order each time |
| **Class** | the part's criticality: Low, Medium, High or Critical. It sets the service level |
| **Service level** | the share of re-order cycles that should not run out of stock |
| **Use** | what leaves the store: issues, transfers out and kit assembly, less returns |
| **Lead time** | the days from ordering to the first delivery |

## How the numbers are worked out

**Use.** For each level, CMX takes the whole calendar months before the current month (12 by default, in the organization's own dates). Use is
what left the store: issues, transfers out and kit assembly, minus returns. A store that feeds other stores by transfer, or a part used up in
kits, therefore has use. Receipts, adjustments, transfers in and kit assembly in are not use.

- Months before the level's **first stock movement** are not counted, so a part added last month is not judged against a year it did not have.
- **d** is the daily use: the use in the counted months divided by their days. **How much the use varies** is worked out from the monthly totals (their standard deviation, divided by the square root of 30.4375, the average days in a month).
- A level whose use fell in fewer than 3 of the counted months has **irregular use**. With fewer than 3 counted months at all, there is **not enough history**.

**Lead time.** For each purchase-order line received in the **last 24 months**, the days from the order date to the first receipt, kept if from 0
to 365. With at least 3 such deliveries, the lead time **L** is their average, and **how much they vary** is kept too ("Actual, 5 deliveries"). Every
delivery in the 24 months counts; the part's page shows the newest 24. Otherwise L comes from the first of these that is set: the preferred
supplier's catalogue lead time, the part's own lead time, or the organization's default lead time, and the variation is 0. Lead times are per part for the
whole organization, because suppliers deliver by part.

**The service level.** The class sets it (99 for Critical, and so on), and each choice has a fixed factor **z**:

| Service level (%) | z |
| --- | --- |
| 90 | 1.2816 |
| 95 | 1.6449 |
| 97.5 | 1.9600 |
| 98 | 2.0537 |
| 99 | 2.3263 |
| 99.5 | 2.5758 |

**The class.** A **critical spare** (see [below](#critical-spares)) always uses the **Critical** class and its service level. Any other part
takes the highest criticality of the active assets that list it as a spare. A part linked to no asset uses the *class of unlinked parts* setting.

**The levels** (for a part with enough use):

| Quantity | Formula |
| --- | --- |
| Daily use and its variation | d = daily use; σd = how much the daily use varies |
| Lead time and its variation | L = lead time in days; σL = how much it varies |
| Lead-time variation | σLT = √(L × σd² + d² × σL²) |
| Safety stock | SS = z × σLT |
| Re-order point | ROP = d × L + SS |
| Order quantity Q, by cover | Q = d × order cover days |
| Order quantity Q, by economic quantity | Q = √(2 × D × S ÷ (H × c)), where D = d × 365, S = cost of placing an order, H = holding cost ÷ 100 and c = the unit cost |
| Minimum | SS, rounded up to a whole unit |
| Re-order level | ROP, rounded up |
| Re-order quantity | Q, at least 1, rounded up, and then up to the preferred supplier's pack size and minimum packs |
| Maximum | re-order level + re-order quantity |

The unit cost is the part's average cost, or else its last purchase price, or else its standard price. The economic quantity is used only when the
cost of placing an order is set and the unit cost is above 0.

## The kinds of recommendation

Every level has exactly one kind, decided in this order:

| Kind | When | Recommended levels |
| --- | --- | --- |
| **Critical spare (insurance)** | a covered level of a critical spare that has no use, or fewer than 3 months of history, or has never moved | minimum n, re-order level n − 1, re-order quantity 1, maximum n (n is the critical spare minimum) |
| **New** | the level has never moved; or it has never been used and its first movement is less than the slow-moving days ago | none (too soon) |
| **Not enough history** | there is use, but fewer than 3 whole months of history (months since the level's first movement) | none |
| **Irregular use** | there is use, at least 3 months of history, and use in fewer than 3 of those months | the formulas above; a covered critical spare is never below the insurance floor |
| **Regular** | there is use, at least 3 months of history, and use in at least 3 of those months | the same formulas and floor |
| **Slow moving** | no use in the history, stock on hand, last used at least the slow-moving days and less than the obsolete days ago | stop re-ordering: all four 0 |
| **Obsolete** | no use, stock on hand, last used at least the obsolete days ago | stop re-ordering |
| **No use** | no use, nothing on hand, last used at least the slow-moving days ago | stop re-ordering |
| **New** (the fallback) | a level that matches none of the rows above, for example one used only this month | none (too soon) |

Stock that was bought recently and has not been used yet is **New**: it is left alone rather than recommended down to zero. The rows are checked in
the order shown, and the first that fits wins.

## Critical spares

A part is a **critical spare** when it is flagged as critical, or when it is on the spare-parts list of an asset whose level is **Critical** or
whose risk band is **Very high** (see [ASSET_HEALTH.md](ASSET_HEALTH.md)).

- **Where it must be held.** On the sites of the protected assets that list it. A part that is critical only by its flag (no protected asset lists it) must be
  held on **every site where it has a level**. The 4CSQL import sets the flag but fills no spare-parts lists, so this is the common case after an import.
- **Insurance levels** (minimum n, re-order level n − 1, re-order quantity 1, maximum n) apply only on those covered sites, so one is ordered as soon as
  the stock falls below n. On other sites a critical spare follows the normal rules, still with the Critical service level.
- **On its covered sites it is never recommended to zero**, and never on the slow list. On other sites it follows the normal rules, so a critical spare with no use there can be recommended to stop re-ordering.

## Before and after

For each level the page compares **now** with **recommended**:

- **Average stock value:** (the safety stock + half the order quantity) × the unit cost. A level that is not re-ordered counts its stock on hand.
- **Expected stock-outs a year:** orders a year × the chance a cycle runs out. The chance a cycle runs out comes from the standard normal curve, using the safety stock and the lead-time variation from the table above. A
  part that has use but is not re-ordered counts as running out as often as its stock on hand lasts, at most 12 a year.
- **Excess:** the value of the stock above the recommended maximum.

The totals on the cards add these up over the filter. Stock value is shown to people with *View inventory*, as elsewhere in Inventory.

## The daily calculation

CMX calculates every active organization each night (with the other daily jobs), skipping an organization already calculated that day.
**Recalculate now** does the same for the organization at once; if a calculation is already running it answers "Stock levels are being calculated. Try
again in a minute." The calculation only writes recommendations. It never writes a store level.

## What it does not do

- **It does not change the re-order proposal's rules.** It only recommends better numbers.
- **It does not forecast.** Use is a flat average with its variation: no trend and no season.
- **It looks at each store on its own.** A store fed by transfer still uses the supplier's lead time; moving stock between stores is not optimised.
- **It does not choose suppliers.**
- **Kits and serial-tracked parts are left out** of the recommendations, the slow list and the value totals. Kits are assembled, not bought.
  Serial-tracked parts are valued unit by unit and a repaired unit cancels its issue, so the arithmetic does not fit. Serial-tracked critical spares are
  still in the critical-spares check, with the units in stock.
- **AI never sets a number.** It only explains one that was worked out.
- **It does not edit a level someone changed.** Approving skips such a line.

## Reports and Excel

- **Stock level recommendations** (*inventory.view*): one row per level, with the current and recommended four numbers, the values and the kind. It
  filters by **site** only; the store and kind filters are on the Recommendations screen and its Excel file.
- **Critical spares** (*inventory.view*): one row per critical spare per site, filtered by site.
- **Excel:** the **Excel** button on the Recommendations screen downloads the list with the screen's filters.

Each report and the Excel file hold at most **5,000 rows**. The reports say "the first 5,000" when they cut and their summaries count every row; the Excel file
marks a cut with the `X-Export-Truncated` header. Both reports
work as dashboard widgets, saved reports and scheduled e-mails.

## Who sees what

| To do this | You need |
| --- | --- |
| See recommendations, the slow list, critical spares, changes, Excel, the reports and **Explain** | *View inventory* (*inventory.view*) |
| Propose or withdraw a change, and **Recalculate now** | *Manage inventory* (*inventory.manage*) |
| Approve or reject a change | *Approve stock level changes* (*inventory.approveLevels*) |
| Move or write off from the slow list | *inventory.transact*, as today |
| Stock optimisation settings | *Manage settings* (*settings.manage*) |

- **Sites.** A person limited to some sites sees only the stores on their sites, in the list, the cards, the slow list, critical spares, Excel, both
  reports and the changes. **The facts behind each number are organization-wide**: the delivery times, the stores where a part is used, and the assets
  a spare protects, and the sites where it must be held, are worked out over the whole organization, so a limited reader sees the same facts as anyone else for the rows they can see.
- **Changes.** A change is visible when any of its lines is in the person's stores; they see only those lines. Deciding it needs all of them.
- The endpoints are in [API.md](API.md#stock-level-optimisation-0380).
