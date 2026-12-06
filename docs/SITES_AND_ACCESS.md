# Sites and access

From 0.9.0 each person can be limited to some sites, or to some parts of the location tree, and each site can have
settings of its own. Nothing changes until you set something: a person with no sites sees every site, and a site with no
settings of its own uses the organization's.

## Limiting a person

Settings › Users › edit a user:

- **Sites**: the sites they see. Leave empty for every site.
- **Limit to parts of the tree**: places (a building, a floor, a production line…). They see those places and everything
  under them, and only the sites those places are in. New places added under them are included automatically.

The limit holds everywhere: lists, records, pickers, reports, exports, the import and its "current data" file, the
dashboard, the alert bell, e-mails and the technician app. A record outside it answers "not found".

- People limited to parts of the tree don't see records with no location (work at site level, assets not placed), and
  must choose a location when they add or edit assets, requests, work orders and PM schedules (for work orders and
  requests, an asset is enough: they take its location).
- Shared lists stay shared by every site: parts (each person sees the stock of their own sites' stores), suppliers, the
  PM task library, trades, failure codes, categories and custom fields.
- Someone whose own access is limited can only give access inside it, can only change people whose access is inside
  theirs (their details, password and signed-in devices), and can't add new sites.
- A person whose places were all deleted keeps seeing nothing (the user form shows "(deleted place)" until new places
  are given).
- People limited to parts of the tree add places only under places they see, and can't change the site's own record or
  settings (that's for people who see the whole site).
- Decisions that concern the whole organization still count every site: a part's average cost, and whether a shared
  record (part, supplier, PM task, trade, category, person) is in use before it can be deleted.
- Downloads (list exports) follow the site switch too.
- Codes and numbers stay unique across the whole organization. A clash with a record in a site the person can't see is
  refused with "… is used in a site you can't see." (in the import: that row is a problem).
- Changes apply at once: the person doesn't need to sign in again.
- Background work (PM generation, e-mail sending) is never limited.

## Permits and locks (0.40.0)

A permit, its gas tests and signatures, and a work order's lock rows **follow their work order**: a person who can't see the work order (because of a
site or branch limit) can't see them, and they are left out of the permit list, the board, conflicts, the reports and the bell count. Isolation
points belong to a site and are limited like assets. Hazards and permit types are shared by every site. The checks that keep work from starting always
see all of a work order's permits and locks, so a limit can never hide one. Changing a work order's site is refused while it has lock rows or a permit
that isn't closed or cancelled. See [PERMITS_AND_LOCKOUT.md](PERMITS_AND_LOCKOUT.md).

## Positions and inheritance (0.42.0)

Sites, locations and assets can have a **position** (latitude and longitude; 0, 0 counts as none). Where something shows on the map when it has none of its own
follows the same order everywhere: an asset's own position, then its parent asset's, then the nearest place above it that has one, then its site's. A job uses its own
spot, then its chainage placed on its asset's line, then its asset's, its location's and its site's. **People never see a point through something they can't see**: a
parent asset, a place above their branch or a site outside their limit is skipped, so the map and its counts follow the site and branch limits above. Giving jobs from the map
also follows them. Guide: [MAPS.md](MAPS.md).

## Picking a site, location and asset

From 0.29.5, every screen that asks for a site, a location and an asset together treats them as one linked group: work
orders, requests, PM schedules, the asset form, the list filters, the planning board and reports. You can no longer end up
with an asset that isn't at the place you named.

**The three rules**

1. **A site narrows the locations.** Pick a site and the location box lists only that site's places.
2. **A location narrows the assets.** Pick a location and the asset box lists the assets there, including those in the
   places below it (pick a building and you get the assets in its rooms too). Each asset shows its place, for example
   "Building A › Room 3".
3. **An asset fills its location and site.** Pick an asset and CMX fills in where it is, so you see it at once.

**Any order works.** Start from whichever box you know:

- A location fills its site. Before a site is chosen, the location box searches all your sites and shows "Site › Building › Room".
- An asset fills its site and location.
- People who see only one site, or who set the site switch to one site, start with the site already filled in.

**Components.** An asset's components are listed under it, indented. Typing a number or name finds a component directly and
shows its parent ("in …"). A component can be picked like any other asset.

**Long lists.** The asset list shows 30 at a time; press **Show more** for the next 30. With nothing typed and a site or location chosen,
the list follows the tree: a parent, then its components. With neither chosen it is in asset-number order.

**What clears, and why.** CMX never changes a box silently: when it empties one, a short note says so.

| You change | What happens |
|---|---|
| The site | A location or asset that isn't at the new site is cleared, with a note ("… cleared: it isn't at the chosen site"). Ones that are there stay. |
| The location | The asset stays if it is at the new location or below it. Otherwise it is cleared, with a note. |

**From 0.29.6.** In forms the site can be changed but not emptied (filters can still clear it). When no site is chosen, each
asset in the list shows its site ("Site › Building › Room"). A filter opened from a link doesn't judge the asset until CMX
knows where it is, so changing the location first never drops it by mistake.

**List filters** follow the same tree, with three differences:

- Picking an asset sets the site and keeps the chosen location if it holds the asset. It never narrows the location to the
  asset's own place, so the asset's history from before it was moved still lists.
- The asset filter on work orders and PM schedules includes components at every level, not just one level down.
- Requests, PM schedules and the planning board can now be filtered by location (and, for requests and PM schedules, by
  asset) as well as by site. Reports narrow the asset box by the site. A report that uses only an asset keeps no site
  behind the scenes.

**Other boxes**

- **Asset form, parent box:** lists only assets at the same site. Picking a parent fills an empty location.
- **Serial unit "fitted to"** (part's page): site and location boxes let you narrow the asset list.
- **PM rounds:** the rounds editor narrows by the location when the schedule has one.

**The save check.** When you save, CMX checks that the asset is at the location or below it. If not, the asset field says
"The asset isn't at this location or below it." It applies to work orders, requests, PM schedules and the phone's offline
requests (when they sync). A parent asset must be at the same site as its component: "The parent asset must be at the same
site."

- The check runs on **create**, and on an **edit only when the site, location or asset changes**. Changing a title,
  status, notes or labour on an old record still saves, even if it was made before this rule.
- Approving an old request whose asset has since moved still works.
- Background PM generation and the import are not affected.
- Old records are not rewritten.

**Limited people.** Nothing new: the boxes offer only the sites and branches the person may see (see above), and they still
give a location or an asset as before. An asset alone is enough, and it now fills its location for them.

## The site switch and the dashboard

People who see more than one site get a **site switch** in the header: *All sites*, or one site at a time. The choice
is kept in that browser. The technician app always shows every site the person may see.

The dashboard then shows **Work by site**: open work, late work, completed in the last 30 days and requests waiting,
for each site. Each number opens that list, filtered to the site.

## A site's own settings

Locations › edit a site › **This site's own settings** (leave anything empty to use the organization's):

| Setting | What it does |
|---|---|
| Number prefixes (work orders, requests, purchase orders, assets) | A prefix of its own starts its own count, for example A-WO-00001. Numbers already given don't change. Assets added by the Excel import keep the organization's numbering. |
| Default store | Planned and issued parts on the site's work start from this store. |
| Told about new requests | These people get the "new request" e-mail instead of everyone who can manage requests. They must see the whole site. |
| E-mail sender name | E-mails about the site's records come from "<name> via CMX". |
| Working hours | The weekly pattern for people who work only at this site and have no hours of their own. |

Whoever gets an e-mail must be able to see the record's site: people limited to other sites are left out.

## Teams

People › **Teams**: a code, a name, a site (or every site), a colour and the members.

- A work order or PM schedule can be given to a team (work generated from the schedule gets its team). Only active teams
  of the work's site, or of every site, can be chosen.
- The team's members get the usual "assigned to you" e-mail, and see the team's open work on their phones (with
  "Team: …" on the job).
- Work orders: a **Team** filter (More filters) and a Team column, also in the export.
- Planning board: a **Team** filter shows the team's members and the work given to the team or to its members.
- Reports › Labour hours and Maintenance costs can be grouped by team.
- A team with open work or PM schedules can't be deleted; mark it inactive instead. Its site can't change away from
  that work, and people with limited access give their teams a site.
- A PM round keeps its assets in parts of the site the editor can't see; such a round can't be turned into a single-asset
  or location schedule by them.

## Working hours

- Settings › Organization › **Working hours**: the weekly pattern for everyone (before 0.9.0 there was only "hours per
  day"; until you save a pattern, every day counts from 08:00 for that many hours).
- A site's own working hours (above), and a person's own (People › edit › Working hours).
- A person with no hours of their own uses their site's when they work at exactly one site that has its own; otherwise the
  organization's.
- The **planning board** shows each person's load against their hours for that day; a day off counts as 0, so any work
  planned on it shows as over.
- Targets by priority still count every hour; working hours only drive planning.
