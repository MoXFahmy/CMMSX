# Failure codes and maintenance analysis (0.14.0, code quality 0.31.0)

## Symptom, cause and remedy

Three lists in Settings: **Symptoms** (what people saw), **Causes** (what was wrong — the failure codes of earlier
versions, with all their history) and **Remedies** (what was done). Each has a code, a name and *Active*. A code that a
request or work order uses can't be deleted; mark it inactive instead. Inactive codes aren't offered any more, but a
record keeps the one it already has.

Where they are recorded:

- **Symptom**: on a new request (web, phone), copied to its work order when the request is approved (also when a request
  type approves it automatically); on a work order's form and on the phone's *New work order*.
- **Cause and remedy**: when completing a work order (web, a work group's report, the phone).
- All three show on the work order page, the phone job and the printed job card, as columns and filters on the work
  order list (*Not recorded* finds work without one) and in its export. The symptom also shows on the request.

Which codes are required to complete work is set under *Required codes*, below (it replaced the old *Require a cause on
breakdown work* switch in 0.31.0).

**Smart ordering.** Once a symptom is chosen, the causes most often recorded with it (on work completed in the last two
years, on the sites you can see) come first under *Most used together*; once a cause is chosen, its most used remedies do.
Everything else follows by code. The phone does the same offline. A code picked on the phone while offline is accepted
even if someone made it inactive in the meantime.

## Suggestions (0.31.0)

When someone completes work, on the web or on the phone, each of **Symptom**, **Cause** and **Remedy** shows up to three
suggested codes under the field, after *Suggested*.

- **Where they come from.** From the codes recorded on finished work, in this order: the same asset, assets of the same
  category with the same maker and model, assets of the same category, and then the whole organization. CMX uses the first
  of these with at least 3 past jobs that have the code in question, and looks at the last three years. Only work you may
  see is counted (your sites and branches apply, as on any list). No Claude is involved, so suggestions cost nothing and
  work offline on the phone.
- **They follow your choices.** Causes are counted among past jobs with the symptom you picked, and remedies among past
  jobs with the cause you picked. Change the symptom and the cause suggestions change at once.
- **Confidence.** Each suggestion is *High*, *Medium* or *Low*. *High* means the code was on 60 % or more of at least 3 jobs
  on this asset or this model. *Medium* means at least 30 % of the jobs, or a high share on the category or the whole
  organization. Anything else is *Low*. A high suggestion is a filled chip, a medium one an outlined chip, and a low one
  plain grey text, so a weak guess never looks like a strong one.
- **Reason.** Point at a chip (on the phone, press it) to read why, for example "4 of the last 6 jobs on this asset", "7 of 12
  jobs on this model" or "5 of 9 jobs on this kind of asset".
- **Nothing is filled in for you.** A suggestion only fills the field when you tap it. Tap it again, or pick another code,
  to change your mind.
- **Inactive codes** are never suggested.

**Last time on this asset.** Above the codes, a short strip lists the asset's last three finished jobs: number, date and the
symptom, cause and remedy recorded. On the web each line opens that work order. Only jobs you may see are listed.

## Required codes (0.31.0)

Settings › Organization, in the work section: **Required codes**. Tick **Symptom**, **Cause** and **Remedy** for the codes
that must be set before work can be completed, then choose **For these kinds of work** (any work types). Tick **Also when the
asset was down** to require them on any work the asset was stopped for, whatever its type.

- An organization that never saved this group keeps its old *Require a cause on breakdown work* rule: Cause, for Breakdown
  work. Nothing changes until you save new choices.
- A new organization requires nothing.
- The web and the phone give the same message for each missing code ("Choose a cause for breakdown work.", "Choose a symptom
  for this work." and so on). The phone checks before it sends, and the server checks again.

## The code check (0.31.0)

The code check looks at each completion once, when the work is completed, and flags the ones whose codes look doubtful so a
supervisor can have a second look. **It never blocks anything**: work is always completed and closed. The only thing that can
stop a completion is a code the organization itself requires (see above).

**Which work is checked.** Breakdown and Corrective work, and any work where the asset was down. Preventive and inspection
work is not checked unless the asset was down, because the failure reports read the other kinds.

**Why a job is flagged.** Each flag has one or more of these reasons (a job can have several):

| Label on screen | When it is flagged |
|---|---|
| **A breakdown without a cause, or a symptom without a remedy** | Breakdown work, or work where the asset was down, completed with no cause, or with a symptom but no remedy. |
| **This combination has never been recorded on this kind of asset** | The cause has never been recorded with that symptom (or the remedy with that cause) in the history of the asset, its model or its category, where that history has at least 10 jobs with both codes. With less history this never fires. |
| **A strong suggestion was passed over** | The top suggestion for a kind was *High*, and the code chosen was none of the (up to three) suggestions shown for it. Picking the second or third suggestion is not flagged. |
| **A catch-all code was used** | A chosen code is ticked **Catch-all** in its list. |
| **Codes without notes** | A code is set but the completion notes are empty. |

**Catch-all codes.** In Settings › Symptoms, Causes and Remedies, tick **Catch-all** on a code like "Other" or "Unknown", which
tells a supervisor nothing. It is a tick, not a match on the name, because names differ between clients and languages. Work
completed with such a code is flagged.

**Same verdict for everyone.** The history the check reads is all finished work at the work order's own site, whoever
completed it, so a job is flagged the same on the web and on the phone, and whatever the person's own access.

**The switch.** Settings › Organization › **Code check** › **Flag doubtful codes for supervisors**. It is on for every
organization, for new completions only: turning it on or leaving it on does nothing to past work. Switched off, nothing new is
flagged, the list filter and the report figures show nothing, and the past check can't be started. Suggestions and required
codes don't depend on the switch.

**Recompleting.** If flagged work is reopened and completed again, the flag is worked out again. Work a supervisor already
confirmed or corrected keeps that decision as long as its codes are unchanged; if the codes change, it is checked again.

## Codes to check (for supervisors)

People with *Close work orders* review codes. Others see the flags but not the buttons.

**Finding the list.** Open **Work orders**. The **Code check** filter has three values: **Flagged** (still to check),
**Reviewed** (confirmed or corrected by a supervisor) and **Flagged or reviewed**. The list also has a **Code check**
column, shown by itself while the list is filtered on it: the status with the reasons as short tags (*Missing code*, *Unusual
pair*, *Passed over*, *Catch-all*, *No notes*), and for reviewed work the outcome, *Confirmed* or *Corrected*, with "Was
flagged: …" for the old reasons. It is in the export too. The same list opens from:

- the work order's **Codes to check** panel, by **All codes to check**;
- the *Flagged, still to check* figure on the Failure analysis and the Failure tree.

**Keeping the list at hand.** The list has no view of its own: you save it as one, like any list.

1. Open the list with **Code check** set to **Flagged** (use a link above, or set the filter).
2. Open **Views** and choose **Save as a new view…**. Name it, for example "Codes to check".
3. With that view open, choose **Show on home page** in the same menu. The view now shows as a counter under **My counters** at the top of your
   home page, with how many jobs are flagged right now; it opens the list. (How counters and views work is in
   [HOME_PAGES_AND_ROLES.md](HOME_PAGES_AND_ROLES.md#counters).)

Nothing is added to anyone's home page for them.

**On one work order.** A completed or closed work order that is still flagged shows a **Codes to check** panel:

- why it was flagged, one line per reason;
- the codes as recorded, and under each the other suggestions (read-only);
- the **Last time on** strip;
- **Codes are right** keeps the codes as they are and settles the flag (status *Confirmed*);
- **Correct the codes** opens the three code fields with their suggestions. Save, and the flag is settled as *Corrected*.

The suggestions and the strip in the panel are worked out for you, from work you may see, so a figure never counts work you
can't open.

**Correcting without reopening.** Any completed or closed work order, flagged or not, has **Correct codes** in its menu for
people with *Close work orders*. It changes only the symptom, cause and remedy. The status, dates, costs and notes stay as they
were, and the work isn't reopened. A correction on work that was never flagged is recorded as *Corrected by a supervisor* and
counts under *Checked by a supervisor* in the reports.

**Many at once.** On the list filtered to **Flagged**, select rows and press **Codes are right** to confirm them together. Rows
that aren't flagged any more are skipped and listed in the result.

**What the activity log records.** Every correction is an ordinary change to the work order in Settings › Activity log: who
changed which code, and when. Confirming the codes ("Codes are right", one job or many) is recorded too, as a change to the work
order's code check: who confirmed and when.

## The past 12 months

A client's history is full of codes entered before any of this. An administrator can run the same check over the last 12
months of completed work. **Nothing runs on its own**, not on deploy and not later.

It needs *Manage settings* and the code check switched on and saved. In Settings › Organization › **Code check**, under
**The past 12 months**:

1. **Check the last 12 months** counts. It writes nothing. When it is done it says, for example, "312 jobs would be flagged",
   with a line per reason. A job can have several reasons, so the lines can add up to more than the total.
2. **Flag these jobs** appears only after a count has finished. It runs the check again and flags the jobs. Because it
   works from the data as it is then, its total can differ slightly from the count.

The page shows the latest run, who asked for it and when, and refreshes while it runs. Only one run can go at a time for an
organization, and both buttons are off while one is running or while the check is off. Both runs are recorded in the activity log.

What it covers, and what a re-run does:

- It covers Breakdown, Corrective and asset-down work completed in the last 12 months. Each job is judged against the history
  as it stands now, without the job itself, not as it was on the day.
- Jobs flagged by the past check and not yet looked at are refreshed on every run. So after you tick more **Catch-all**
  codes, or import more history, run it again.
- Jobs a supervisor already confirmed or corrected, and jobs flagged at completion, are never touched.

## Failure analysis and the Failure tree: how far to trust them

Both reports show the codes as recorded: flagged work is never hidden. Next to them:

- **Failure analysis** shows **Coded** (the share of breakdowns that have a cause), then **Flagged, still to check** and
  **Checked by a supervisor**, and a **Flagged** column on each bar of the chart's table.
- **Failure tree** shows the existing **With a symptom**, **With a cause** and **With a remedy** shares, then **Flagged, still
  to check** and **Checked by a supervisor**.

*Flagged, still to check* and *Checked by a supervisor* each count exactly the work their link opens: work completed in the
period, at the chosen site and asset group (and, on the tree, work in the tree). Click one to open it as a list.

The **Flagged** column on a bar counts only that bar's breakdowns, so the total of the column can differ from *Flagged, still
to check*, which counts all checked work completed in the period. A help line under the Failure analysis says so. If the code
check is switched off, none of these figures show.

## Reports

- **Failure tree** (Reliability): work completed in the period that has a symptom, a cause or a remedy, plus breakdowns
  without any code — symptom, then its causes, then each cause's remedies, with work orders, labour hours, downtime and
  cost at each level. Each line opens the work order list showing exactly those work orders.
- **Responsiveness** (Work): each request and work order whose response or completion deadline falls in the period, with
  the target, when it was answered or completed, the time taken and *Met*, *Missed* or *Pending*. Group by priority or
  trade for averages and the share met.
- **PM annual plan** (Work): one row per PM, a column per month of the chosen year. Past months show what happened (done
  on time, late, missed, cancelled; a visit due before today that was never made counts as missed); this month and later
  ones show what is still planned. A group's work orders for one visit count once. Meter-based PMs and PMs counted from
  the last completion show only their next visit, since later ones can't be known yet.
- **Asset work history** (Assets): every work order raised on one asset in the period (with its components if asked),
  with its codes, labour hours, cost and downtime.
- **PM compliance** can be grouped by asset category, and **Maintenance costs** shows labour hours and can be grouped by
  technician (their labour only).

## Asset costs by year

An asset category can have a **downtime cost per hour**; an asset without its own uses its category's. The asset's
**Costs** tab shows, per year (the last five years and this one, plus older years with costs): labour, parts, other
costs, downtime hours (the asset's stops measured over its running time), downtime cost and the total, with a chart.
*With its components* adds the assets below it. The Reliability report uses the same cost per hour.

## Logo and PDF

Settings › Organization › **Logo**: PNG, JPEG or WebP up to 1 MB. It appears on printed reports and job cards.

Every report has **Print or save as PDF**: a landscape page with the logo, the report's period and filters, who printed
it and when, the totals, the chart and the whole table (headings repeat on each page). Choose *Save as PDF* in the print
dialog to keep a file.

## Import

The import has **Symptoms**, **Causes** and **Remedies** sheets (code, name, active; added and updated by code), and the
**Categories** sheet has *Downtime cost per hour*.
