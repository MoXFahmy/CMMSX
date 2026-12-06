# Qualifications, crews and tools (0.41.0)

This guide is for the people who set up and use qualifications, crews and tools: managers, planners, store keepers and technicians.
It says what you see and what you do. Endpoints are in [API.md](API.md#qualifications-crews-and-tools-0410).

Three things come together in this release:

- **Qualifications.** The licences, certificates and training your people hold, with the day each one ends. CMX checks them when someone is put on a job.
- **Crews.** A team can have a lead and a crew type, and a manager can add a whole team to a job. The lead can log hours for the whole crew.
- **Tools.** A tool is a part you lend out of the crib by the hour. You check it out, get it back, and the hours are charged to the job.

**Nothing changes until you set it up.** Without qualifications, crew types or tool parts, every screen, list and number is as it was in 0.40.0.

## Who can do what

| You want to | You need |
|---|---|
| See qualifications, people's records and crew types | *View people* (`people.view`) |
| Add or change qualifications, records and crew types | *Manage people* (`people.manage`) |
| See the Tools page and the units' checkouts | *View inventory* (`inventory.view`) |
| Check a tool out, return it, mark it lost, change a return | *Transact inventory* (`inventory.transact`) |
| Plan tools on a work order, add a team's members | *Edit work orders* (`workorders.edit`) |
| Log hours for the crew | *Execute work orders* (`workorders.execute`). On the phone you also need to be the team lead or hold *Log hours for others* (`workorders.logForOthers`) |
| Mark a part as a tool | *Manage inventory* (`inventory.manage`), as for any part |

There are no new permissions in 0.41.0. The Expiring qualifications report needs *View people*. The Tool use report needs *View inventory*.

## Qualifications

### The catalogue

**People › Qualifications** is the list your organization uses. Each qualification has:

- A **code** and a **name**, and the name in Arabic if you want one.
- A **kind**: Licence, Certificate or Training.
- **Valid for (months)**, from 1 to 120. This works out the end date of a new record. Leave it empty when it never ends.
- **Remind before it ends (days)**, from 0 to 180. The default is 30. Use 0 for no early reminder.

The list shows **Used by**: how many templates, permit types and people use each qualification. You can't delete a qualification that is used. The message says
"This qualification is needed by {n} templates and {n} permit types, or held by {n} people. Mark it inactive instead." Mark it inactive and it drops out of every
check and list, and its records stay.

An organization can have up to 300 qualifications.

### A person's records

Open **People**, choose a person and press **Qualifications**. Each record has:

- The qualification, an optional **number**, who **issued** it, and notes.
- **Issued on** and **Expires on**. The expiry is the **last valid day**. A record issued on 1 March for 12 months ends on 28 February. When you pick the
  qualification and the issue date, CMX fills in the expiry from its validity. You can change it if the paper says otherwise.
- **Files**: scans or photos of the licence. They are kept with the record and go when the record goes.

The issue date can be at most a year ahead. The expiry can't be before the issue date and must be within 50 years of it.

**Renewing.** Press **Renew** on a record. It starts a new record. The old one stays as history. A person is
covered on a day when **any** of their records is valid that day, so a renewal made before the old one ends leaves no gap.

A record shows one of these states for the day:

| State | What it means |
|---|---|
| Valid | A record covers the day and its end is not near |
| Ending in N days | A record covers the day, and it ends within the qualification's reminder days |
| Ended on a date | The last record ended before the day |
| Starts on a date | The only records start later |
| None recorded | The person has no record |

### Reminders and the bell

A background check runs every 15 minutes by default (`Reminders:IntervalMinutes`):

- **Early reminder.** When a record is within its reminder days of ending, the person is told by e-mail and by a phone message to their own user: "Your {qualification} ends on {date}."
- **Ended.** The day after it ended, and for up to 7 days after, the person is told: "Your {qualification} ended on {date}." A person who has already renewed is not told.
- Each message goes once for each end date. A renewal starts a new end date.

The bell shows **N qualifications end or have ended within 30 days** to people with *Manage people*. It counts a person's latest record of each qualification
that ends from 30 days ago to 30 days ahead, and only active people and active qualifications. People who have been anonymised are left out. The Expiring
qualifications report also lists active people only.

## What a job needs

A job can need qualifications in two ways:

- **From a permit type.** A permit type (Settings › Permits and safety) has a list of qualifications. A job that needs that permit type needs them. These are **required**: CMX **refuses** to put someone without them on the job.
- **From the job's own list.** A work template and a work order each have a **Qualifications required** list (up to 10). These only **warn**.

When a qualification is in both, the required one wins. Only active qualifications count. There is no override: a person with no valid licence can't be put on a job that needs a permit type with it.

**Which day is checked.** The job's planned start, else its due day, else today. A day that has passed counts as today. Only people **assigned** to the job are checked. Team members who are not assigned are not.

### What happens, by where it is done

| Where someone is put on a job | A required qualification (permit type) | A warning qualification (job's own list) |
|---|---|---|
| A person creates a work order, approves a request by hand, changes a job's people (one job, bulk or a work group) or drops a card on the planning board | Refused | Allowed, with a warning |
| Add the team's members to a job | Left off, and named | Kept, with a warning |
| A PM run or a job made on the phone (a background create) | Left off, and named in a note on the work order | Kept, with a warning in the note |
| Editing a PM schedule | A warning that the person will be left off generated work | A warning |
| A crew type's list, on a team | A warning on the team: members who lack it | A warning on the team |

A refused create makes **nothing**: no work order, no e-mail, no phone message. **A refused create also does not use up a work order number**, whether it is a
new work order or a request approved by hand: the number is given back, so there is no gap in your numbers. A job nobody is assigned to is never checked.

### The messages in full

- Refused: "{person} can't be put on this job. {job needs} needs a valid {qualification}: {state}." The state is "none recorded", "ended on {date}" or "starts on {date}".
- Warning: "{person} has no valid {qualification} for this job: {state}."
- Left off by a background run: "Left off this work: {person}. {job needs} needs a valid {qualification}: {state}."
- Team added: "Added {n} of {m} team members. Left off: {list}."
- Crew type, on a team: "{person} has no valid {qualification}, which this crew type needs: {state}."
- Work order banner: "{person} has no valid {qualification}, which {permit type} needs. The permit can't be issued while they are on the job."
- Schedule edit: "{person} has no valid {qualification} today and will be left off generated work until it is recorded."
- Permit issue: "This permit can't be issued while people on the job lack a qualification it needs: {list}."

The work order's **Qualifications needed** panel lists each need and where it came from (a permit type, the template, or added by hand). People on the job who
lack one show a red chip (**Can't be on this job**) or a yellow one (**Qualification missing**).

## Permits

A permit type that needs qualifications is checked again when its permit is **issued** or **re-issued**:

- The holder and everyone assigned to the job must hold each qualification **on the day of issue and on the day the permit's validity ends**.
- If anyone does not, the issue is refused and the message names every person and qualification. Nobody is named twice for one qualification.
- The holder must be **picked from your people or from a contractor company**. A holder typed as a name only is refused with "Choose the holder from your people or a contractor company."
  The message shows on the holder's person field, both when the permit is requested and when it is issued.
- A **contractor company** is not checked, because CMX does not keep a contractor's qualifications. The permit page says so: "A contractor's qualifications aren't kept in CMX. Check them before you sign."

A permit type with no qualifications is issued as before. The rest of the permit is in [PERMITS_AND_LOCKOUT.md](PERMITS_AND_LOCKOUT.md).

## Crews

### Team lead and crew type

Edit a team (People › Teams). Two new fields:

- **Team lead**: one of the team's active members. The lead may log hours for the whole crew on the phone.
- **Crew type**: the kind of crew, for example an electrical crew.

**People › Crew types** is the list of crew types. A crew type has a code, a name, a name in Arabic and the qualifications its members should hold. It can have up
to 10 qualifications, and an organization can have up to 100 crew types. You can't delete a crew type that a team uses ("This crew type is used by {n} teams. Mark it inactive instead."). Mark it inactive.

A crew type **warns, it never refuses**. In the team editor and in the crew type's own page, members who lack one of its qualifications are listed.

### Adding a team's members to a job

On a work order, press **Add the team's members** and choose a team. CMX puts on the job the team's **active members who work at the job's site**, checks them
as above, and says who was added and who was left off. The planning board does the same when you drop a team on a day.

A **PM schedule** can do it for every work order it makes. Choose a team on the schedule and tick **Add the team's members to each work order**.

### Hours for the whole crew

On a work order, press **Crew hours**. Tick the people, enter the date, the hours and the overtime hours, and press **Log hours**. Each person gets their own
entry at their own rate. You can give one person their own hours or overtime in their row; leave it blank to use the hours above. If a person's own hours
are refused, the message shows on their row. Only people on the job's crew can be ticked. At most 100 people at once.

On the phone, the team lead (or anyone with *Log hours for others*) sees **Whole crew** in the hours sheet.

## Tools

A tool is a **serial-numbered part** that you lend out. The same units are in the Parts and Serial parts pages, and they are not used up.

### Making a part a tool

Edit the part and tick **This part is a tool**. Then set **Hourly charge**, from 0 to 100,000. Leave it empty for no charge. The rules:

- Only a part with serial numbers can be a tool. "Only a part with serial numbers can be a tool."
- A kit or a shelf item can't be a tool.
- A part whose units are fitted to assets can't become a tool.
- A part with tools checked out can't be changed back. "Tools of this part are checked out. Return them first."
- A tool can't be fitted to an asset. Check it out instead.

### Checking a tool out

**Inventory › Tools** lists every tool unit: **In the crib**, **Out**, **Overdue**, **At repair** or **Lost**. Filter by store, state and tool. Press **Check out** on a unit
in the crib. Choose a **person**, a **job** or **both**, and a **due back** time. The job must be at the tool's site and still open.

- With nothing chosen, the tool is due back at **23:59 on the day it went out** (the organization's time). If that time has passed, it is due at the end of the next day.
- You can choose a due back time up to **30 days** ahead. It can't be in the past.
- A tool can be out once at a time. "Already checked out to {person} at {time}."

From a work order, the **Tools** tab has **Check out a tool** for the tools in the crib at the job's site.

### Returning a tool, and the charge

Press **Return**. CMX suggests the **hours used**: the time the tool was out, rounded up to the next quarter hour, and at most 12 hours for each calendar day. You can change the hours:

- In steps of 0.25.
- No more than the time the tool was out.

When the tool is returned from a job, CMX adds a **cost line to the work order**: "Tool: {tool} ({unit})", the hours, and the part's hourly charge as it was when the tool went out.
**Notes** typed on the web when a tool is checked out, returned or marked lost (up to 300 characters) are kept on the checkout and shown in the unit's checkouts. The phone has no notes field.

- A tool returned without a job is not charged. The screen says "Hours are not charged: this tool was not out for a job."
- If the work order is closed, nothing is charged: "Not charged: the work order is closed."
- You can change the hours of a return later with **Change hours**, until the work order closes: "The work order is closed, so this tool charge can't change."
- You can't edit or delete the cost line by hand. "This cost comes from returning a tool. Change the return on the tool instead."

### Lost tools

Press **Mark lost** on a checked-out tool. The unit is scrapped, the hours used so far are charged to the job, and a note says who had it.

**A lost tool that is found is registered as a new unit.** Register it on its part with a serial number that **differs** from the old one, for example the old serial
with "-F" added. Scrapped serial numbers still count, so the old number can't be used again.

### Overdue tools

A check runs every 15 minutes by default. When a tool is past its due time, the holder is told once: "{tool} was due back at {time}. Please return it." They get an e-mail
and a phone message. The bell shows **N tools are overdue** to people who can see inventory.

### Planned tools and shortages

A **work template** and a **work order** can plan tools: a tool, 1 to 10 units, and 0 to 1,000 planned hours for each unit, with the store it would come from.
At most 30 tools. A work order made from a template gets a copy of its tool lines.

On a work order, a store you choose must be **at the job's site**: "Choose a store at the job's site." With no store chosen, CMX picks one: the site's default
store, else the store with the most units of the tool, the job's own site first. A line keeps its store when you change only its quantity, hours or notes.

Planning tools shows the **planned tool cost** in the work order's plan. It does not take any unit out of the crib.

CMX warns when a day is **short**: more units of a tool planned at a store, by all active work orders that day, than the store has units. The message is
"Short of {tool} on {date}: {n} planned, {m} in {store}." The shortage counts **work at every site**, so it is organization-wide, and is **not limited by your site
filter**. The planning board shows a mark on the cards that are short. Checking a tool out does not reduce the supply for this count; the supply is the units the store has, out or not.

## Reports

- **Expiring qualifications** (Reports › People). Each active person's latest record of every active qualification that ends within 30, 60 or 90 days, and, if you choose, those that ended in the last 90 days. Filter by site and trade. Anonymised people are left out.
- **Tool use** (Reports › Inventory). Every checkout that went out in the period, with the tool, unit, store, who had it, the job, the times, the hours, the rate and the charge. The state is Returned, Overdue, Lost or Checked out.

## On the phone

- **My qualifications** shows your own records, with the number, the issue date, "Valid until" and your files. Files open when you have signal.
- **My tools** lists the tools out to you, with the job each is for and when it is due back.
- A job's **Tools** section lists the planned tools and those out now. Check a tool out from the crib or return one. Technicians need *Transact inventory*.
- **Whole crew** in the hours sheet.
- **Check out and return work offline.** The change waits in the queue and is sent when the phone has signal.
- Until the phone has been **online once**, it shows the tool times in the **phone's own time zone**, not the organization's.
- The phone's **due back** picker allows up to **29 days** ahead. The server allows 30.

## Limits

| Item | Limit |
|---|---|
| Qualifications in an organization | 300 |
| Crew types in an organization | 100 |
| Qualifications on a template, work order, permit type or crew type | 10 |
| Qualification validity | 1 to 120 months |
| Early reminder | 0 to 180 days |
| Planned tools on a template or work order | 30 |
| Units of one tool on a job | 1 to 10 |
| Planned hours per tool | 0 to 1,000 |
| A tool's hourly charge | 0 to 100,000 |
| Hours on a return | Steps of 0.25, up to the time out |
| Due back | At most 30 days ahead |
| People in one crew-hours entry | 100 |

## Demo Suit sample data

Loading the sample data now also makes:

- Four qualifications: **Electrical licence** (ELIC, 36 months), **Forklift licence** (FORK, never ends), **Confined space training** (CSE-T, 24 months) and **First aid certificate** (FA, 24 months), in English and Arabic.
- The Electrical licence is set on the **Electrical** permit type and the confined-space training on the **Confined space** permit type.
- Three electricians with an Electrical licence: one **valid** for over a year, one **ending in 10 days** and one that **ended 20 days ago**. The bell shows 2 qualifications.
- An **Electrical crew** type and a team of the three, led by the one whose licence is valid.
- A PM schedule that adds the team's members to its work orders.
- An **Insulation tester** tool at 15 an hour, two units in the sample store. One was lent to a closed job for 2.5 hours (charge 37.50). The other is out on running work and **a day overdue**, so the bell shows 1 tool.

Try it: make a work order for the pump and assign the electrician whose licence ended. The create is refused with the message above. Organizations that already
loaded the sample get nothing more, and neither does an organization that already has a qualification.

## What it does not do

These are left for 0.41.x and later:

- **No override.** A required qualification can't be waived by a manager.
- **No contractor qualifications.** A contractor company's licences are not kept. The permit page tells the issuer to check them.
- **No editing of records on the phone.** The phone shows your own records. People with *Manage people* change them on the web.
- **No reservation of a particular unit.** Planning a tool reserves no unit. The crib chooses the unit at check-out.
- **No notes on the phone's tool actions.** The phone has no notes field; notes are typed on the web.
- **No charge by the minute.** Hours are in quarter hours.
