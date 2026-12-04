# Asset health, criticality and risk (0.37.0)

0.37.0 gives every asset a **health score from 0 to 100**, a **criticality assessment**, and a **risk** worked out from the two. The score is
plain arithmetic: each asset's records (age, PM, breakdowns, readings, open work, downtime, cost and checklist answers) give eight
**contributors**, and the asset's page shows every one of them with its facts, its score, its weight and the points it took off. There is no
AI in it, and nothing is hidden: if a score looks wrong, the facts that made it are on the same page.

**The guides**

- [Assess an asset](#assess-an-asset)
- [Read an asset's health](#read-an-assets-health)
- [Find the assets that need attention](#find-the-assets-that-need-attention)
- [Link assets and see what stops](#link-assets-and-see-what-stops)
- [Set up health for your organization](#set-up-health-for-your-organization)

**The details**

- [What is on and off](#what-is-on-and-off)
- [The scales](#the-scales)
- [How the score works](#how-the-score-works)
- [Expected life, effective age and end of life](#expected-life-effective-age-and-end-of-life)
- [Risk and the heat map](#risk-and-the-heat-map)
- [Maintenance to replacement ratio](#maintenance-to-replacement-ratio)
- [The daily calculation](#the-daily-calculation)
- [Data-quality queues](#data-quality-queues)
- [Reports](#reports)
- [Who sees what](#who-sees-what)

## What is on and off

**Nothing changes for an organization until someone opens it, except a nightly calculation.** Health is calculated for every active
organization from the first night, so the first time someone opens the **Health** tab or the **Asset health** page there is already
something to read. Until someone assesses an asset, its level is whatever it was before. No existing screen, import, filter or report changes
its meaning.

- An asset that has not been **assessed** keeps the level (Low, Medium, High, Critical) someone set by hand.
- An asset that **has been assessed** gets its level from the criticality matrix. Its form shows the level read-only, with "Set by the
  criticality assessment". A level sent by an import, a bulk edit or the form is ignored for it; clearing the assessment brings the hand-set
  level back.
- Nothing is e-mailed, and the phone app is unchanged.

## Assess an asset

Open the asset, then the **Health** tab (after **Costs**). Under **Criticality assessment**:

1. Rate the **consequence of failure** on the four axes that apply, each from 1 to 5: **Safety**, **Production**, **Cost** and
   **Environment**. Each has its own help text. Leave an axis empty when it does not apply.
2. Rate the **likelihood of failure** from 1 (rare) to 5 (almost certain).
3. **Save.** The asset's level is set from the matrix and recorded in the history log like any other change.

An asset is **assessed** when it has a likelihood and at least one consequence. **Clear** removes the ratings and keeps the level as a hand-set
level.

To rate many assets at once, tick them on the **Assets** list and choose **Assess criticality** (1 to 500 assets; only the ones you can see are
changed).

Under **Health inputs** on the same tab you can enter:

- **Replacement cost**, what replacing the asset would cost (used by the [maintenance to replacement ratio](#maintenance-to-replacement-ratio)).
  Leave it empty to use the purchase price. **0 means "no ratio"**, not "free".
- **Age adjustment**, years to add or take off the asset's age (−50 to 50): for example −3 after an overhaul, +2 for harsh duty.

These saves take effect at once for that asset. Two people saving at once do not conflict: the last save wins.

## Read an asset's health

The **Health** tab shows, from the top:

- the **health score** (large) with its band, the day it was calculated ("as of"), and the asset's **risk** cell and band;
- the **contributors table**, most points lost first. Each row has the facts in words, the score, the weight, the points lost and a bar.
  A contributor with no data shows "No data" and is left out of the score;
- a **12-month health line**;
- the **criticality assessment**, **health inputs**, **relationships** and **what stops if this fails** (see the guides above and below).

The points lost by the contributors add up to 100 minus the health, within half a point (rounding). That is the test of a trustworthy score:
add them up.

Breakdowns and open work always have a score (no breakdowns and no open work count as 100), so **an asset with no records at all scores
100 (Good)** until its commissioning (install) date, expected life, PM, readings, downtime, cost or checklist answers give it more to go on.
The Health tab says which inputs are missing (no commissioning date, no expected life), with a link to the matching
[data-quality queue](#data-quality-queues). "Not enough data" appears only when every contributor with data is weighted 0. An asset added since the last calculation shows "Not calculated yet" with
**Calculate now**, which scores just that asset.

## Find the assets that need attention

**Asset health** (menu **Assets › Asset health**, needs *assets.view*) has four tabs:

- **Heat map**: a 5 × 5 grid, consequence across and likelihood up, coloured by risk band, with the number of assets in each cell and in each
  band. Click a cell to open the ranked list for it. Assets with no health score are counted separately as **not scored**; they are not on the map.
- **Ranked list**: filters (site, category, level, risk band, consequence, likelihood, search), 25 per page (up to 100), **Excel** (up to 5,000
  rows; a cut file is marked as every list's export is). The order is risk, highest first; then health, lowest first; then asset number.
  Assets with no score come last. The **band** filter
  is the **risk** band (Low, Medium, High, Very high), the one the heat map counts.
- **Trend**: the number of assets in each risk band over 7 to 365 days (90 by default), with the average health.
- **Data quality**: five queues of assets whose records leave health weak (see [below](#data-quality-queues)).

The heat map's counts equal the list's, per cell and per band, because both read the same stored rows.

## Link assets and see what stops

On the **Health** tab, **Relationships** records how assets depend on each other:

| Link | Meaning |
| --- | --- |
| **A feeds B** | B stops when A fails. |
| **A drives B** | B stops when A fails. |
| **A backs up B** | A takes over when B fails. |

Add a link with the asset picker, a kind and an optional note (200 characters). CMX refuses a link to the asset itself ("An asset cannot be
linked to itself."), a repeat ("These assets are already linked that way.") and more than **50 links** on one asset. Links to deleted assets
are ignored, both in what stops and in the 50-link count.

**What stops if this fails** follows the feeds and drives links, one step after another, and lists every asset that would stop with its
consequence. If the asset has a **backup** that is not Disposed, nothing stops and the tab says "Backed up by …". The walk goes up to 10 steps and
200 assets.

A person limited to some sites sees a link only when **both** assets are on their sites, so a backup on another site is invisible to them. Their
view of what stops can therefore list an asset that is in fact backed up elsewhere.

Links do not change any score or level. CMX shows and suggests; it never raises a criticality on its own.

## Set up health for your organization

**Settings › Asset health** (needs *settings.manage*):

- **Weights**: 0 to 10 for each of the eight contributors, with one line on what each measures. A weight of 0 turns a contributor off. Giving all
  of them 0 is refused ("Give at least one contributor a weight.").
- **Criticality matrix**: 25 cells (consequence 1 to 5 across, likelihood 1 to 5 up), each set to Low, Medium, High or Critical. **Reset to
  default** restores the [default matrix](#the-scales).
- **Maintenance to replacement flag**: the percentage at which an asset is flagged, 1 to 500 (default 30).
- **Recalculate now**: calculates every asset of the organization and shows how many were scored and how long it took.

**Saving** re-levels every assessed asset from the matrix (each change is in the history log, in the name of the person who saved) and then
recalculates the whole organization. If a recalculation is already running, the save stands and the recalculation is left to that run
(the response has `recalculated` empty); **Recalculate now** answers "A recalculation is already running." in the same case. If the
recalculation fails, the save and the new levels stand too, `recalculated` is empty and the failure is logged; the nightly run catches up.

Also set **Expected life (years)** on each asset category, on the category form: 0.5 to 100. An asset's own expected life, when it has
one, wins over its category's.

## The scales

**Consequence of failure (1 to 5):** 1 Negligible, 2 Minor, 3 Moderate, 4 Major, 5 Severe. An asset's **consequence** is the highest of its rated
axes: the worst credible consequence. For an asset that is **not assessed** it comes from its level: Low 2, Medium 3, High 4, Critical 5.

**Likelihood of failure, rated (1 to 5):** 1 Rare (less than once in 10 years), 2 Unlikely (once in 5 to 10 years), 3 Possible (once in 1 to 5
years), 4 Likely (about once a year), 5 Almost certain (several times a year). It sets the level of an assessed asset. Risk uses the likelihood
**from health** instead (below), so the two never count the same thing twice.

**The default criticality matrix.** A cell's level comes from p = consequence × likelihood:

| p | Level |
| --- | --- |
| up to 4 | Low |
| 5 to 9 | Medium |
| 10 to 14 | High |
| 15 and over | Critical |

An organization can set any of the 25 cells to any level. An assessed asset's level is always the matrix cell for its consequence and rated
likelihood.

**Health bands, and the likelihood health gives:**

| Health | Band | Likelihood |
| --- | --- | --- |
| 80 to 100 | Good | 1 |
| 60 to 79 | Fair | 2 |
| 40 to 59 | Poor | 3 |
| 20 to 39 | Very poor | 4 |
| 0 to 19 | Failing | 5 |

## How the score works

**Which assets are scored:** every asset except **Disposed** ones and **spare units** (parts held as serial units). Deleted assets are not scored.

**Window.** Unless stated, a contributor looks at the **365 days** up to the organization's own today (its day, in its own time zone, not UTC's).

**The eight contributors.** Each gives a score `s` from 0 to 100 (100 is good). "No data" leaves the contributor out of the score. In the table, `r` is a ratio, `n`, `a` and `b` are counts of breakdowns, `A` is availability in percent, and `c1` and `c0` are costs, each defined in its own row.

| Contributor | Facts | Score `s` | No data when |
| --- | --- | --- | --- |
| **Age** (`age`) | effective age and expected life; r = age ÷ life | r up to 0.5: 100. Over 0.5 up to 1: 100 − 120 × (r − 0.5). Over 1 up to 1.5: 40 − 80 × (r − 1). Over 1.5: 0 | no commissioning date, or no expected life |
| **PM** (`pm`) | PM work orders due in the window that were done on time, done late or missed; PM work orders overdue now | base = 100 × on time ÷ counted (100 when none counted). s = base − 20 × overdue now, between 0 and 100 | none counted and none overdue |
| **Breakdowns** (`breakdowns`) | n = breakdowns in the 365 days; a = in the last 182 days; b = in the 182 before | s = 100 − 15 × n, less 10 more when a is more than b; between 0 and 100 | never (no breakdowns scores 100) |
| **Readings** (`readings`) | the latest reading of each measurement point in the window: alarms, alerts | s = 100 − 40 × alarms − 20 × alerts; between 0 and 100 | no reading in the window |
| **Open work** (`backlog`) | open corrective and breakdown work orders (Open, In progress, On hold); old = created more than 30 days ago | s = 100 − 15 × open − 10 × old; between 0 and 100 | never |
| **Downtime** (`downtime`) | planned hours and down hours, measured as the Asset reliability report measures them; A = 100 × (planned − down) ÷ planned | s = 100 − 10 × (100 − A); between 0 and 100 | no planned hours |
| **Maintenance cost** (`cost`) | c1 = maintenance cost (labour, parts, other, contractor) in the last 365 days; c0 = in the 365 before; r = c1 ÷ c0 | s = 100 − 50 × (r − 1); between 0 and 100 (no growth scores 100) | c0 is 0 |
| **Checklist answers** (`steps`) | Ok and Not OK answers on the asset's checklist steps, on work orders completed in the window | share = Not OK ÷ (Ok + Not OK); s = 100 − 200 × share; between 0 and 100 | no answers |

**Breakdowns** are counted exactly as the Asset reliability report counts them: stops that began in the window, plus the older breakdowns
recorded in the asset's downtime history. A work order counts for an asset when it is the work order's asset or the asset is on its round (for
PM, breakdowns and open work); costs count only on a work order's own asset, as the asset's Costs tab does.

**Default weights:** age 3, PM 2, breakdowns 3, readings 2, open work 1, downtime 2, cost 1, checklist answers 1. Each weight is a whole number
from 0 to 10.

**Health** = the weighted average of the scores (each score times its weight, added up, divided by the weights added up), rounded, over the contributors that have data and a weight above 0. With none, health is empty and the
page says "Not enough data".

**Points lost** by a contributor = its weight ÷ the weights added up × (100 − its score), to one decimal. They add up to 100 − health. The contributors
with the most points lost are the ones that pulled the score down, and the page lists them first.

*Example.* Weights 3, 2, 3, 2, 1, 2, 1, 1 with scores age 60, PM 100, breakdowns 55, no readings, open work 85, downtime 90, cost 100 and no
checklist data: the weights with data add up to 3 + 2 + 3 + 1 + 2 + 1 = 12, the weighted sum is 180 + 200 + 165 + 85 + 180 + 100 = 910, and
health is 910 ÷ 12 = 75.8, shown as **76** (Fair).

## Expected life, effective age and end of life

- **Expected life** is the asset's own, if it has one, otherwise its category's.
- **Effective age** (years, one decimal) = the years from the commissioning date to the organization's today, plus the age adjustment, never below 0.
- **Expected end of life** = today + (expected life − effective age). It can be in the past: an asset past its life.

Each is empty when the commissioning date or the expected life is missing. **An expected life of 0 or less counts as missing** (since 0.38.0):
it gives no expected end of life, where before it gave a date in the past. The *No expected life* queue already counted
such assets as missing (since 0.37.0), so only the date changed.

## Risk and the heat map

**Risk** = **consequence** × the **likelihood from health** (1 to 25). It is empty for an asset with no health score; that asset is counted as
"not scored" and is not placed on the map.

| Risk | Band |
| --- | --- |
| up to 4 | Low |
| 5 to 9 | Medium |
| 10 to 14 | High |
| 15 and over | Very high |

So a failing asset (likelihood 5) with a consequence of 2 is already High risk, and with 3 or more Very high, while a good asset
(likelihood 1) is at most Medium even when its consequence is 5.

## Maintenance to replacement ratio

**MRR** = the maintenance cost of the last 365 days ÷ the replacement cost × 100.

- The replacement cost is the asset's **replacement cost**; if there is none, its **purchase price**. Both show which one was used: the Health tab
  says "Purchase price used" under the percentage, and the **Maintenance to replacement ratio** report has a **Source** column.
  A replacement cost of **0** means no ratio: it does not fall back to the purchase price. Clear the field to use the purchase price.
- The stored ratio is capped at 99,999.9 so one wrong price cannot upset a calculation.
- An asset is **flagged** when its MRR reaches the organization's threshold (30 by default): the cost of keeping it going is getting close to the
  cost of replacing it.

## The daily calculation

The **"Calculating asset health"** job runs once a night, with CMX's other daily jobs, after midnight UTC. Each organization is judged by its own
local day. For each active organization it calculates every scored asset, unless that day already has a complete stored result. A single asset's
refresh never cancels the day's full run. If another calculation of the organization is going, the nightly run waits up to 60 seconds for it; if it
is still busy, that organization is skipped and the next night catches up. A failure in one organization is logged and the others go on.

It replaces each asset's **current** row and adds one **stored day** per asset. The stored days are the asset's history: the trend and the
12-month line read them. History is kept **1,100 days**. Calculating twice on one day gives the same rows. Disposed, deleted and spare-unit assets leave the current rows on the next
full calculation; their stored days stay (and stay hidden while the asset is deleted).

Between runs, these refresh the assets they touch **at once**: saving an assessment, a bulk assessment from the Assets list, saving health inputs,
**Calculate now**, and a bulk edit on the Assets list that changes the level of assets that are not assessed. Saving the health settings recalculates
the whole organization. A refresh after a save never fails the save: if a full recalculation is still busy after 15 seconds, the saved change
stands and the next run catches up. **Calculate now** waits up to 30 seconds, then says a recalculation is already running. A changed
expected life on a category, edits in the asset form and imports wait for the nightly run.

## Data-quality queues

**Asset health › Data quality** lists the assets whose records leave health weak. Each queue links to the assets.

| Queue | Holds |
| --- | --- |
| No commissioning date | assets with no commissioning date |
| No expected life | assets with no expected life, on the asset or its category (an expected life of 0 or less counts as none) |
| Not assessed | assets that have not been assessed |
| Missing specifications | assets with specification fields (those of their category, and those that belong to no category, which apply to every category) where at least one value is empty |
| Below what stops | assets with no backup whose consequence is lower than the highest consequence of what stops with them |

The queues skip Disposed assets and spare units. The Health tab links "no commissioning date" and "no expected life" to their queues. They are computed
when you open them, so they are always current.

## Reports

Two reports in the **Assets** group, both usable as dashboard widgets, saved reports and scheduled e-mails:

- **Asset risk ranking** (*assets.view*): assets ranked as the list is, with health, consequence and the contributor that took off the most
  points. The table shows at most 5,000 rows, says "the first 5,000" when it cut, and its summary (assets scored, Very high, High, average health)
  counts every scored asset.
- **Maintenance to replacement ratio** (*workorders.view*): each asset's maintenance cost in the last 12 months against its replacement cost, the
  highest ratio first, with the cost's source and the flag. The table shows at most 5,000 rows, says "the first 5,000" when it cut, and its
  summary (assets with a ratio, flagged) counts every asset with a ratio.

## Who sees what

There are **no new permissions**.

- Seeing health, the page, the lists, the queues and links needs *assets.view*; assessing, health inputs, links and **Calculate now** need
  *assets.edit*; settings and **Recalculate now** need *settings.manage*.
- **Money** (maintenance cost, replacement cost) is shown only to people with *workorders.view*, as on the asset's Costs tab. Others see the scores,
  the cost ratio and the MRR percentage.
- Everything respects a person's **sites**: a site-limited person sees only their sites in the map, the list, the Excel file, the trend, the queues,
  both reports and the links.
- API keys follow the asset endpoints' rules; the endpoints are listed in [API.md](API.md#asset-health-0370).
