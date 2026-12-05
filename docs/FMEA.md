# Failure modes and maintenance strategies (0.39.0)

A **failure mode** is one way the assets of a category fail: "bearing seizure" on a pump, "seal leak" on a pump, "overheating" on a motor. CMX now keeps
a list of failure modes **for each asset category** (an FMEA: failure mode and effects analysis), rates each one, links it to the **cause codes** your
technicians already pick on work orders, and attaches the **tasks** that should stop it. A task can become a **work template and its PMs in one step**.
A **PM review** then checks every PM against its own last 12 months and suggests a shorter or longer interval.

**AI only proposes.** It can draft failure modes and read a maker's manual, but it never changes a rating, a link, a work template, a PM or an interval by
itself. A person reviews every row and presses **Add ticked**, **Make template and PMs** or **Apply**. AI answers are in English only; the **translate**
button fills in the Arabic afterwards.

For the endpoints see [API.md](API.md#failure-modes-and-maintenance-strategies-0390). For the AI settings see [AI_ASSISTANT.md](AI_ASSISTANT.md).

## Who can do what

| Permission | What it allows |
| --- | --- |
| *View assets* (`assets.view`) | See the failure modes, the proposals, the history numbers and the report. |
| *Manage failure modes and strategies* (`fmea.manage`) | Add, edit and delete failure modes; ask for an AI draft or a manual reading; dismiss and try again; start **Make template and PMs** (together with *Manage PMs*). |
| *Manage PMs* (`pm.manage`) | Needed besides `fmea.manage` to make templates and PMs from a task and to add the templates of a manual reading. Also lets a person **Apply** a PM review suggestion. |
| *View PMs* (`pm.view`) | Open the **Review** tab on the PM page. |

`fmea.manage` is new. The upgrade gives it to the roles named **Administrator** or **Maintenance Manager**. **A renamed or custom role does not get
it until you add it by hand** in Settings › Roles. People without it can read every failure mode but not change anything.

## The failure modes screen

**Assets › Failure modes** lists the active categories: how many failure modes each has, the highest RPN (with its colour), how many are High, how many have
Severity 9+, and how many tasks have become work templates. Search by name or code; sort by highest RPN (default) or name. Click a category to open its FMEA.

A category's page has three tabs:

- **Failure modes**: the table, highest RPN first. Each row shows the name, S, O, D, the RPN, the *Severity 9+* flag, the cause codes linked, the breakdowns of
  the last 12 months and the tasks (adopted / total). Filter by band, or show inactive modes. Click a row to edit it.
- **Manuals**: the category's PDF manuals, each with **Read with AI**, and the readings made from it.
- **Proposals**: the AI drafts and manual readings, newest first.

### Ratings and the scales

Each failure mode has three ratings, whole numbers from **1 to 10**:

| | **Severity** (how bad when it happens) | **Detection** (by your current controls) |
| --- | --- | --- |
| 10 | Hazardous without warning: safety or the law | Cannot be detected |
| 9 | Hazardous with warning | Very remote chance |
| 8 | Stops production; the asset is out of service | Remote |
| 7 | Production heavily reduced | Very low |
| 6 | Production partly reduced | Low |
| 5 | Asset works with reduced performance | Moderate |
| 4 | Noticeable to most operators | Moderately high |
| 3 | Noticeable to some operators | High |
| 2 | Hardly noticeable | Very high |
| 1 | No effect | Almost certain |

**Occurrence** (how often it happens) has its own scale, set by how many times a year it happens **per asset**:

| Failures per asset per year | Occurrence | Roughly |
| --- | --- | --- |
| 12 or more | 10 | Monthly or more |
| 6 or more | 9 | Every 2 months |
| 3 or more | 8 | Every 4 months |
| 1 or more | 7 | About once a year |
| 0.5 or more | 6 | Every 2 years |
| 0.2 or more | 5 | Every 5 years |
| 0.1 or more | 4 | Every 10 years |
| more than 0 | 3 | Rarer |
| 0 (cause codes linked, at least one asset) | 2 | None in 12 months |

Each failure mode also has its **effect**, its **causes** and its **current controls**, as free text.

### RPN, bands and Severity 9+

**RPN** (risk priority number) = severity × occurrence × detection, from 1 to 1,000. The list is sorted by RPN. The bands are fixed:

| RPN | Band |
| --- | --- |
| 200 or more | **High** |
| 100 to 199 | **Medium** |
| under 100 | **Low** |

A failure mode with **Severity 9 or 10** also shows the **Severity 9+** flag, whatever its band: a hazard is not made small by being rare. Everywhere the
RPN is shown, hovering it explains "Risk priority number = severity × occurrence × detection".

### Linking cause codes, and what history suggests

A failure mode can link up to 20 **cause codes** (the **Causes** list in Settings): the codes that mean "this failure happened". A
catch-all cause such as "Other" can't be linked, because it says nothing about how something failed. A cause code can be linked to modes in several
categories. Deactivating or deleting a cause code keeps its links, shown greyed, so the history stays readable. The Causes list in Settings shows, for each
cause code, the failure modes it is linked to.

From the links, the editor shows a **history line** under Occurrence, for example *"9 breakdowns on 8 assets in 12 months (1.1 per asset a year). History
suggests 7"*, with a **Use 7** button. Nothing changes until you press it.

How the number is worked out:

- **Breakdowns** are work orders on an asset that are not cancelled and are either of type Breakdown or had the asset down, created in the last 12 months
  (the same rule as the reliability report), whose cause code is one of the mode's linked codes, on the category's assets.
- **Counted assets** are the category's assets that are not disposed and are not spare units, as they are now.
- **Failures per asset per year** = breakdowns ÷ counted assets. For example 9 breakdowns on 8 assets is 1.125, so occurrence 7; 1 on 30 is 0.033, so 3;
  0 on 5 is 2; 24 on 2 is 12, so 10.
- With no cause code linked there is no suggestion: *"Link cause codes to see history"*. With cause codes linked but no counted asset in the category:
  *"No counted assets in this category yet."*

These history numbers cover the **whole organization**, because a failure mode belongs to the whole organization. A person limited to some sites sees the
totals, never another site's assets or work orders.

### Tasks and strategies

A failure mode has up to **5 recommended tasks**: what to do about it. Each task has a description (and Arabic), a **strategy**, an interval, a trade,
estimated hours and up to 30 checklist steps (each step asks for a check, a number or a text answer).

| Strategy | Meaning |
| --- | --- |
| Inspect | Look at it |
| Check condition | Measure or monitor its condition |
| Service | Lubricate, adjust, clean |
| Replace | Replace it |
| Test | Test it works |
| Run to failure | Let it fail and then repair; no interval |
| Redesign | Change the design; no interval |

*Run to failure* and *Redesign* have no interval and **never make PMs**; they can still make a work template.

### Limits

50 failure modes per category; 5 tasks per mode; 30 steps per task; 20 cause codes per mode; a name up to 200 characters; effect, causes and controls up to
1,000 characters each; a task description up to 500.

Saving a failure mode saves its cause codes and tasks together. If someone else changed the mode meanwhile, the save answers "This failure mode was changed
by someone else. Reload it." and changes nothing. Deleting a failure mode removes it from the list; the work templates and PMs made from its tasks stay.

## Make template and PMs

On a saved task, **Make template and PMs** turns it into a **work template** and the **PMs** for the assets you tick, in one step. It needs *Manage failure
modes and strategies* and *Manage PMs*.

1. **The work template.** Either a **new** one (you give the code and name; the screen prefills them from the category code and the task) or an **existing**
   one you pick. A new template gets the task's trade, estimated hours and steps, work type Preventive, and a description such as *"Inspect: Check bearing
   noise (failure mode: Bearing seizure)"*. The new template goes through the usual template rules.
2. **The assets.** The dialog lists the category's assets (not disposed, not spare units) **on your sites**, grouped by site, all ticked. Untick any. A
   task with no assets ticked makes only the template.
3. **The PM style.**
   - **One PM per asset**, named "{template} – {asset number}".
   - **One round per site**: one PM per site listing that site's ticked assets, named "{template} – {site}". A site with more than 100 ticked assets gets
     several rounds of up to 100, named "{template} – {site} (1 of 3)".
4. **The interval and dates**: the task's interval unless you change it; the start date is today and the lead time 7 days unless you change them. The PMs
   are fixed-interval PMs on the Scheduled basis, priority Medium, with a work period of 1 day. Each PM gets the next PM number.

It all happens in **one transaction**: if the template or any PM is refused, **nothing** is made, and you are told why. A task with *Run to failure* or
*Redesign* can't make PMs. At most 500 PMs are made in one step. You can only tick assets on your own sites: an asset you can't see, or one not in the
category, refuses the whole step.

The task then remembers its template and shows it. If that template is later deleted, the task shows no template and counts as not adopted, and you can
make a template again. The dialog says "Creates 1 template and 12 PMs" before you press the button, and lists the template and PMs when done.

## AI draft of failure modes

On a category's page, **AI draft** asks Claude to propose failure modes. It needs the organization's AI switched on and some of the monthly allowance
left (a draft is one AI action, counted in the shared allowance). Only one draft per category can be waiting at a time.

- It runs in the background, so you can leave the page; the draft appears under **Proposals** when ready, which can take a few minutes.
- Claude is shown the category's name and description, its specification fields, how many assets it has, the most common makes and models, **the last 3
  years of breakdowns on those assets** (the commonest symptom, cause and remedy combinations with counts and downtime hours), your active cause codes and
  the failure modes the category already has. It is not shown people's names, or photos or files.
- It proposes **at most 12 failure modes**, each with its effect, causes, current controls, the three ratings and a short **reason for the ratings**, the
  cause codes that fit (only codes from your list; unknown ones are dropped) and up to **3 tasks of up to 10 steps**. Ratings are held to 1 to 10.
- A mode with the same name as one the category already has is marked **Already in the FMEA** and left unticked.
- **A person adds every row.** Review the modes, change nothing here (you can edit each one after it is added), tick the ones you want and press **Add
  ticked**. The modes are added with the source "AI draft". **Dismiss the rest** closes the draft. Nothing is added by the AI itself.
- Answers are in English. Use the translate button on a mode or task to fill its Arabic.

## Read a manual with AI

The category's **Manuals** tab keeps the maker's manuals as **PDF files** (up to **20 MB** each; a PDF only, checked by its type and by the file's own
first bytes). A bigger file is refused with "This manual is larger than 20 MB. Upload the maintenance chapter on its own." and another kind of file with
"Only PDF manuals can be added to a category." There is no page picking: if a manual is too big, upload its maintenance chapter on its own.

**Read with AI** sends the PDF to Claude, which proposes **work templates** with checklist steps, each with the **PDF page** it came from. It needs the AI
switched on and some of the **manual readings** left (their own monthly allowance of 20 by default, apart from the shared one). Only one reading of a
manual can be waiting at a time. A manual can be at most 600 pages (the AI's own stop).

- It runs in the background and can take several minutes; the reading appears under **Proposals** (and on the manual) when ready.
- It proposes up to **15 work templates of up to 25 steps**. Each template has its interval, trade, estimated hours, the page it was found on, a short
  quote from that page so you can check it, and a page for each step. It is told to propose only what the manual says.
- **Pages are counted from the file's first page** as 1, not the number printed on the page. A page the AI gives that is not in the document (0, below
  zero, above the page count, missing) is shown as **"page ?"**: CMX never guesses a page. **Open page** opens the PDF at that page in a new tab so you
  can check it at once.
- **A person adds every row.** For each template you tick, set its **code** (prefilled with the next free `{category code}-M{nn}`), its name, and, if you
  like, a **failure mode** to link it to. **Add page numbers to steps** (on by default) ends each step with "(p. N)" for the steps whose page is known.
  Press **Add ticked** to create the work templates (description: "From the manual “{file name}”, pages …"). When a failure mode was chosen, a *Service* task
  with the template's interval is added to it and linked to the template.
- Adding templates needs both *Manage failure modes and strategies* and *Manage PMs*. A person with only the first can dismiss rows.

### When it fails

A failed proposal says why, in plain words, and keeps nothing:

- **"The AI answer was cut off. Try again, or use a shorter part of the manual."** (a manual reading) or **"The AI answer was too long and was cut off."**
  (a draft): the answer ran out of room. This is a failure for every AI feature, and it is **not counted** against the allowance.
- **"The manual is too long to read in one go. Upload the maintenance chapter on its own."**
- **"The AI assistant couldn't help with this manual."** / **"The AI assistant couldn't draft failure modes for this category."** The AI refused, its
  answer had nothing usable, or the category was deleted meanwhile.
- **"The AI assistant couldn't read this manual."** The AI service itself rejected the PDF.
- **"The manual was deleted."** The PDF was removed before the reading ran.
- **"The AI assistant didn't answer. Try again."** after the waits below. Only this one offers **Try again**.
- *AI off, not set up, or the allowance used up*: start a new draft or reading once AI is back. A reading whose organization turned manual readings off
  (the limit set to 0) after it was asked says "Manual readings are off for this organization."

Adding or dismissing rows of a proposal someone else has just handled answers "This proposal was already handled. Reload." When both pressed at the same
moment it answers "This proposal was changed by someone else. Reload." ("This draft was changed by someone else. Reload it." when adding rows of a
draft). Reload and carry on.

CMX tries a call that gets no answer again after 30 seconds, 2 minutes and 8 minutes before it fails. A reading that is still marked "working" after 15
minutes (the server restarted) goes back into the queue; that interrupted try counts. Draft and manual readings run on separate lanes, so a draft never
waits behind a manual.

## The PM review

The **Review** tab on the PM page checks every **active fixed-interval PM** against **its own last 12 months** and suggests what to do. It needs *View
PMs*; a person limited to some sites sees only their sites' PMs. It is worked out when you open it and keeps nothing. Each row shows the PM, its work
template, the assets it covers, the current and suggested interval, the share done on time, the PMs done, the ones that found a problem, the linked
breakdowns and the reasons in plain words. **Open PM** goes to the PM. By default the list shows the PMs that need action; choose **All PMs** to see the
rest.

### What is counted

- **The window** is the last 12 months, but never before the PM's own start. A PM made in CMX also waits for the day it was created, so a PM made from a
  failure mode is not blamed for the failures that led to it. A PM **imported from 4CSQL** is reviewed on its imported history: its window starts at the
  later of 12 months ago and its start date.
- **Visits.** A group PM's work orders of one occurrence are **one visit**, with the worst outcome (missed, then late, then on time). Rounds and
  single-asset PMs have one work order per visit. Compliance and "PMs done" count visits, not work orders.
- **Compliance** = visits on time ÷ (on time + late + missed).
- **A PM that found a problem**: one of its work orders in the window had a step answered "Not OK" or caused follow-up work.
- **Linked breakdowns** are breakdowns in the window on the assets the PM covers whose cause code is linked to a failure mode that the PM's work template
  addresses (the template is on one of that mode's tasks). **If no failure mode is linked to the PM's templates, every breakdown on its assets counts**,
  and the reason says so. A work order made by a PM never counts as a breakdown, even when the asset was down: a planned stop is not a failure.
- **Too new to review**: fewer than 2 visits fell due in the window. The row says "Too new to review: 1 PM due since it started." and appears only with the
  **All** filter.

### The rules (the first that fits wins)

1. **Get the PMs done first**: 2 or more linked breakdowns and on-time share **under 80%**. No interval is suggested: breakdowns go on while PMs are late or
   missed.
2. **Shorten**: 2 or more linked breakdowns and on-time share **80% or more**. Suggests **half** the interval.
3. **Lengthen**: at least **4 PMs done** (visits), on-time share **90% or more**, **no PM that found a problem**, no linked breakdown, **no covered asset
   with Criticality Critical**, and **no linked failure mode with Severity 9 or more**. Suggests **1.5 times** the interval.
4. Otherwise: no change.

### The arithmetic

The interval is turned into days (day 1, week 7, month 30, year 365), multiplied by 0.5 or 1.5 and rounded, then written in the largest unit that divides it
exactly (year 365, month 30, week 7, else days; over 1,000 days with no exact unit, rounded to months). At least 1 day and at most 5 years. Worked examples:

| Now | Shorten | Lengthen |
| --- | --- | --- |
| 1 month | 15 days | 45 days |
| 3 months | 45 days | 135 days |
| 2 weeks | 1 week | 3 weeks |
| 1 year | 183 days | 548 days |
| 1 day | none: "This PM is already daily." | 2 days (1.5 rounds to 2) |
| 4 years | 2 years | 5 years (the most) |

If the suggestion would not really change the interval it becomes "no change" with the reason: a daily PM can't be shortened; a PM at exactly 5 years
reads "This PM is already every 5 years."; longer than that reads "This PM is already every 5 years or longer." and is never lengthened. A PM whose work is
spread over several parts is never offered an interval its parts can't fit: it reads "Its work is spread over {N} parts, so the interval can't be made
shorter."

### Apply

**Apply** (needs *Manage PMs*) asks you to confirm, then changes **only the PM's frequency and unit**. **The next due date stays**; later dates follow the
new interval. Nothing is applied by itself. If the PM was edited since the review was worked out, Apply answers "This PM was changed since the review was
worked out. Reload." and changes nothing.

## The report

**Reports › Reliability › Failure modes (FMEA)** lists the active failure modes (optionally one category), highest RPN first: category, failure mode, S, O,
D, RPN, band, cause codes, breakdowns in 12 months, tasks, work templates and the PMs on those templates. It shows the first 5,000 rows with a summary of
every mode (modes, High, Severity 9 or more). It needs *View assets*, works in Arabic and English, and can be a dashboard widget, a saved report or a
scheduled e-mail like any report. Its breakdown and PM counts are organization-wide numbers.

## What it does not do

- **No FMEA for a single asset.** Failure modes belong to categories; an asset uses its category's.
- **No page picking for manuals.** The whole PDF (up to 20 MB, 600 pages) is read. For a bigger manual, upload the maintenance chapter on its own.
- **No meter, calendar or day-of-month PMs in the PM review**, only fixed-interval PMs.
- **No remembered dismissals.** A review suggestion you disagree with stays on the list; it is worked out afresh each time.
- **No criticality numbers beyond what [asset health](ASSET_HEALTH.md) already does.** The FMEA bands are fixed, not settings.
- **The AI never changes anything by itself.** It writes proposals only. A person adds every failure mode, work template and interval.
- **No phone app changes.**

## Upgrading

Nothing changes for an organization until someone opens the new screens. The upgrade adds the tables for failure modes, their cause-code links, their
tasks and the AI proposals, a new column on the AI call log and the new permission, in the migrations `Fmea0390` and
`FmeaProposalPoll0390` (which only adds an index). The manual-readings limit is an organization setting, so no migration adds it. No existing screen, report or import changes its meaning. A PM is never created or changed except by a person pressing **Make
template and PMs** or **Apply**.

When sample data is loaded, it includes an FMEA for the pump category (the category of the pump PM template's assets, else MECH, else the category with the most assets named like a pump, else the first active category) (five failure modes, with ratings, links and tasks, one task already linked to a template, no
PMs), so the screens have something to show.
