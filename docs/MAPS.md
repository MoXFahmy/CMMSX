# Maps and location-based work (0.42.0)

CMX can now show where things are. Assets, places and jobs have a **position** on a map; a planner sees all the open work on one page and can give
the jobs in an area to a person or a crew; a technician sees today's jobs on a map and opens the nearest; and a defect on a pipeline or a road is
placed at its **chainage**, the distance along the line. The office also gets a page that shows every signed-in phone, when it last synced and what
version it runs.

**Nothing changes for an organization that already existed until an administrator switches maps on.** The update adds columns and a switch, and
writes the switch off for every existing organization. With it off, no screen, import file or phone answer is different from 0.41.0.

## Turning maps on

**Settings › Organization › Maps** (permission *Manage organization settings*, `settings.manage`):

| Setting | What it does |
|---|---|
| **Show maps** | Shows the **Map** page, the Position and Linear sections on forms, the Chainage column on work orders, the position columns in import files, and the phone's map. Switched off, none of it shows. |
| **Check-in at jobs** | Lets a technician press **Check in** on a job. Off until you turn it on. See [Check in](#check-in-and-privacy). |
| **Check-in distance (m)** | How near the job counts as there: 50 to 2,000, 200 to start with. |

The card is shown only when the server has a map background (see [The map background](#the-map-background-and-its-options)). Without one, maps are
not available and nothing in this guide shows.

- **Who starts with maps on.** An organization made by **self sign-up** from 0.42.0, and an organization whose administrator loads the **sample
  data** (which also puts positions on the sample assets and adds a sample water main, below). Every other organization starts with maps off: the
  ones that existed before 0.42.0, clients made in the Control Room (including the ones moved from 4CSQL), and organizations made by the
  import tools. An administrator turns it on when ready.
- **Demo Suit** is not changed by the update: switch **Show maps** on in its Settings. Its sample sites already have positions, so their squares show.
- **A Settings page left open from before the update** and saved afterwards turns maps off again, because that page doesn't know the setting. Reload
  the page before saving.
- Turning maps on writes nothing to your data. Positions you already have (for example the ones imported from 4CSQL for locations) start to show; if
  some are wrong, such as 0, 0 or swapped values, they show wrongly until fixed. A position outside the range, or 0, 0, is ignored on the map as if it
  were empty.

## Positions

A **position** is a latitude and a longitude (WGS 84, in degrees, as Google Maps and phones give them). Sites, locations and assets have one; a job can
have a **spot**. **0, 0 is no position** (it is in the sea, and it is what an empty box often becomes): it is refused when typed ("0, 0 is in the sea.
Leave the position empty if you don't know it.") and ignored when read. Give both halves or neither.

On the site, location and asset forms the **Position** section has the two boxes and three ways to fill them:

- **Type** them.
- **Pick on map**: a map opens; click it, or drag the pin, then **Use this position**.
- **Use my position**: the device's own position (the browser asks for permission; on the phone, see [GPS](#gps)).

A saved position remembers how it was set: *typed*, *picked on the map*, *from the phone, ±{n} m* or *imported*, and when. A position taken
from the phone at about 50 m or worse is marked **Rough position**. A position saved before 0.42.0 has no source, and saving the record without
changing the position keeps it as it was.

### Where something shows when it has no position of its own

Every screen uses the same order, and says when the point is not the asset's own ("From {name} (approximate)"):

1. **An asset**: its own position; a linear asset's first line point; its **parent asset's** (up to 10 levels up); its **location's**, taken from the
   nearest place above it that has a position; its **site's**.
2. **A job**: its own **spot**; its **chainage** placed on its asset's line; then as for its asset (a round uses its first asset); its location's; its site's.
3. **A permit** is where its job is.

For someone who can't see a parent asset, the climb through parent assets ends there (the chain goes on with the asset's location); a place above their
branch or a site they can't see is skipped. Their map never shows what they may not see.

## GPS

- **To save a position on an asset or place**, a GPS fix must be good enough: **up to 100 m** is accepted, and over that is refused. In the web app it says
  "Your phone's position is only good to {n} m. Try outside, or pick on the map."; in the phone app "Your position is too rough ({n} m). Try outside.".
  Accuracy is kept in whole metres. **Check in**, **Nearest first** and the walking order accept any fix, rough or approximate: they only measure a distance
  (a check-in keeps the accuracy with it).
- The Android app asks for location permission the first time you use it. If you chose approximate location, saving a position says "Allow precise location
  for CMX in your phone's settings." (the web app adds "or pick on the map"); if the fix fails it says why (permission refused, no signal, timed out).
- **The app needs updating for GPS only.** The new Android app (0.42.0) adds the two location permissions to its manifest. An older app keeps working in
  every other way; where it would use GPS it says "Update the app to use your position.". **Pick on map** is in the web app (asset and place forms), not in
  the phone app.
- CMX never records where a person is. A GPS fix is used once, when a person presses a button: to save a position on an asset or place, to show the nearest
  job, or to check in. The fix for **Nearest first** and the walking order stays on the phone.

## The Map page

The **Map** item in the menu (needs *View assets* or *View work orders*). A panel on one side (the left in English, the right in Arabic) and the map
beside it. The panel has the layer tabs, the **site** choice (it starts at the site you picked in the site switch), the layer's filters, "{n} not on the
map" and a **list of what is in view**. The list and the panel work even if the map background doesn't load.

| Layer | Needs | Shows |
|---|---|---|
| **Assets** | *View assets* | Assets that are not disposed, coloured by **status** (active green, under repair orange, inactive grey, in storage blue) or by **health** (the 0.37.0 bands, from good green to failing red; grey with no score). Spare units in stock are left out, as in the asset counts. |
| **Work** | *View work orders* | Open work (open, in progress, on hold) at its point, with a red ring when it is overdue. Filters: **Today**, **This week**, overdue or all; type; priority; trade; team; person; **Not assigned**. Round assets are drawn with the round's order. |
| **Permits** | *View work orders* | Live permits (requested, approved, issued, suspended) at their job, with when they end. |

Many points are **clustered**: a circle with a count, coloured for the worst member; click it to zoom in. Assets with no position of their own are
counted on the **square** of the nearest place above them that has one (or their site), and the squares carry the count ("{n} assets without a point of
their own"). What can't be placed at all is "{n} not on the map", which opens the list of them. Linear assets are drawn as lines, with their open
defects marked on them.

The page reads only what the person may see: a person limited to some sites or a branch sees only those, and the counts follow. To keep the page quick it
shows at most 30,000 asset points, 5,000 jobs and 2,000 permits at a time; past that it says "Showing the first {n}. Choose a site or a filter to see the
rest." Clicking a point opens a card with the record and a link to it. **Show on map** on an asset, a place or a work order opens the page at that record.

### Giving jobs to a person or a crew from the map

On the **Work** layer (needs *Edit and assign work orders*):

1. **Select area**, then **Rectangle** (drag across the jobs, or click two opposite corners) or **Polygon** (click the corners, double-click or **Finish**; up to
   100 corners). The jobs inside are listed ("{n} jobs in the area"), the ones inherited from an asset or place included.
2. **Give to a person** or **Give to a crew**.

At most **500** jobs: "Select at most 500 jobs. Zoom in or narrow the filter." Giving **adds** the person to each job, or sets the team and adds its members
who work at the job's site; nobody already on a job is removed. Closed and cancelled jobs are skipped, and the answer lists each skip and warning. A crew's members
are checked against the 0.41.0 qualification rules as they are everywhere else: a blocked member is left off and named. Only the people added are told.

### Report a problem from the map

Right-click the map (or press and hold on a touch screen, or use **Report a problem here** and tap the spot). CMX offers the nearest assets (own position
within 100 m, up to 5), the nearest place (within 500 m) and the site; pick one and choose **New request** or **New work order** (each needs its own
permission: *Submit work requests*, *Create work orders*). The form opens with the place filled in and the **spot kept** on the request or the work order,
so it shows on the map. Approving the request gives the work order the same spot and chainage.

## Linear assets and chainage

A **linear asset** is a pipeline, a road, a cable or a fence line: an asset with a **Start (km)** and an **End (km)** in its **Linear asset** section, and
optionally a **line** to draw it on the map.

- **Chainage** is the distance along the line from its start, in kilometres, to the metre (`12.500`). Start 0 to 99,999.999, the end after the start. The
  word always carries the tooltip "Distance along the line from its start, in kilometres."
- **Draw the line** opens the map: click to add points, drag a point to move it, **Undo**; 2 to 1,000 points. Without a line the asset is a single point.
  Clearing the start and end clears the line.
- **Work and requests along it.** On a work order or request for a linear asset, **Chainage From** and **To** say where the job is: one value for a point
  ("At 7.250 km"), both for a stretch ("3.100–3.400 km (300 m)"). To needs From, the end must be after the start, and both must be within the asset's
  start and end; chainage is only for linear assets. The **Chainage** column on the work order list (and in its export) shows it.
- **On the map**, a job at a chainage is placed on the line in proportion: halfway along the stated chainage is halfway along the drawn line, however the
  line was drawn. The chainage is the truth; the drawing only places it.
- **The strip.** A linear asset's page has **Along the line**: the whole length as a bar, with each open job or request drawn at its chainage (a mark for a
  point, a bar for a stretch), and jobs closed in the last 12 months in grey. Click one to open it. It needs *View assets*; jobs need *View work orders*, and a
  request shows only to people who may see it in the requests list.

## The phone

With maps on, **My jobs** has a **List | Map** switch.

- **The map** shows today's jobs (**Today** is the overdue and today groups of the list, so the two always agree), **This week** or **All my jobs**. Jobs
  that can't be placed are named under the map ("Not on the map: …"). Tap a job to open it. Press and hold on the map to report a problem there.
- **Nearest first** takes one GPS fix and sorts the list by distance (under 1 km in metres, rounded to 10, else in kilometres). **Open the nearest** opens it.
  The distance is a straight line, not a road.
- **A job** shows its chainage, **Directions** (hands the destination to the phone's maps app, through a Google Maps link; the destination goes to Google only
  when you tap it) and **Check in**.
- **A round** lists its assets, each with **Directions**, and **Walking order**: from where you stand, the nearest asset first, then the next nearest from
  there, with the distance of each hop and the total. It is only a display; the round's own order never changes.
- **An asset or place page** shows its position and how it was set, and **Set to my position** (needs *Edit assets* or *Manage locations*; if the record already has one it
  asks "Replace the saved position?").
- **The report sheet** (press and hold) offers the nearest assets and place, then **New request** or **New work order**.

### Check in

Off until an administrator turns on **Check-in at jobs**. Pressing **Check in** on a job takes one fix and records **only how far you are from the job**, once:
"Checked in {time} · {n} m from the job". CMX never follows your position and **never stores the position**: the record holds the distance, the accuracy, whether
you were near (within the check-in distance, allowing for the accuracy), what the distance was measured to, and the time. A second press within 5 minutes
adds nothing. A job with no point can't be checked in to: "This job has no position, so a check-in can't show where you were. Ask your planner to add the
asset's position." The work order page lists its check-ins for people who can see it.

### Offline

- **The jobs list works offline, as it always did.** The map's data (your jobs' points, the asset and place positions of your sites, and the lines) is kept on
  the phone and refreshed at every sync.
- **The map program is kept the first time the map opens with a connection**; it isn't part of the release copy, so only people who use the map download it.
  Open the map once online before you rely on it offline. If it has never loaded, the map says "Connect once to load the map. Your jobs list works offline."
- **The background needs a connection.** There are no offline map tiles. Offline, the map shows its plain background after a few seconds, with your jobs on it.
- **Positions and check-ins queue offline** and go at the next sync, like other changes. If someone saved a newer position meanwhile, the phone's one is dropped
  ("A newer position was saved; this one was not used.").

## Importing positions

The **Sites** and **Locations** sheets of the import file have **Latitude** and **Longitude**; the **Assets** sheet has those and **Start (km)**, **End (km)**
and **Line** (the points as `lat,lng; lat,lng`, for example `30.0444,31.2357; 30.0460,31.2500`). The template and **Download current data** have these
columns only while maps are on; a file that has them is read whatever the switch says. A blank cell keeps what is stored; a position that repeats the stored
one is no change, so a downloaded file imports back untouched. A changed position is saved as *imported*. The same rules as the forms apply, and a bad row
is a problem row with its reason.

## Phones and devices

**Settings › Phones and devices** (needs *Manage users and roles*) lists every signed-in phone and browser of the organization: the **person**, the
**device**, the **app version** and **view version**, when it was signed in, **last used** and **last sync**, **waiting to send** (changes still on the
phone), whether it gets notifications and its country. Filter by **App only**, by "Not synced for more than {n} days", or search by person or device.

A phone's last sync is amber at 1 to 3 days, red at 4 days or more, and red when it never synced; "Waiting to send: {n}" is amber while above 0. An app older than 0.42.0 shows "Can't use GPS
(update the app)". **Sign out** ends a device: the phone signs out at its next connection, and what it hasn't sent stays on it until the person signs in
again. The list shows only people the signed-in person may manage. The phone reports its versions and waiting count when it syncs; nothing about where it is.

## Permissions

No new permission, and seat counts don't change. What each part needs:

| Part | Permission |
|---|---|
| Map page, assets layer; positions on assets | *View assets*; *Edit assets* to set one |
| Map page, work and permits layers; a job's check-ins | *View work orders* |
| Positions on sites and locations | *Create, edit and delete sites and locations* |
| Area give | *Edit and assign work orders* |
| Report from the map | *Submit work requests* or *Create work orders*, and *View assets* |
| Check in on the phone | *Start work, log labour, tick tasks, complete work* (`workorders.execute`) |
| Show maps, Check-in settings | *Manage organization settings* |
| Phones and devices | *Manage users and roles* |

## The map background and its options

The background is drawn with **MapLibre** from **OpenFreeMap** (the *liberty* style, OpenStreetMap data): free, no account and no key. The attribution
("OpenFreeMap © OpenMapTiles Data from OpenStreetMap") is always shown on the map, open on the web and folded on the phone after the first move. Viewing a map
sends your device's address and the area you look at to OpenFreeMap's servers, like any map in a browser; no CMX data goes there.

Two options on the server (set in `infra/aws/cmms.yml` as `Maps__StyleUrl` and `Maps__Hosts`; see [DEPLOY_AWS.md](DEPLOY_AWS.md)):

| Option | Meaning |
|---|---|
| `Maps:StyleUrl` | The MapLibre style address, for example `https://tiles.openfreemap.org/styles/liberty`. **Blank means maps are not set up on this server**: the switch is hidden, the menu item and the map answers are off, and the security policy is the one every page had before. |
| `Maps:Hosts` | The `https://` origins (separated by spaces) the pages may load the style, tiles, sprites and fonts from. The content security policy names exactly these (see [SECURITY_AND_BACKUPS.md](SECURITY_AND_BACKUPS.md)). |

Each host must be an `https://` origin with no path and no wildcard, and the style's address must be on one of them. **A value that breaks this stops the
server from starting**, with "Maps:StyleUrl must be served from one of Maps:Hosts." in its log, so a mistake is found at the deploy, not by users. Any MapLibre
style works (MapTiler, a self-hosted one): change the two options. OpenFreeMap is offered as is and may change its terms, so the choice is a setting, not code.

**If the background can't load** (the host is down, blocked by a firewall, or a wrong option): before the style loads, after 8 seconds without it or 3 failed
style or tile requests; after it loaded, after 10 tile errors in a row. The map then switches to a plain background and shows "The map background couldn't
load. Points and the list still work." with **Try again**. Points, the list, selecting an area and giving jobs all keep working, and the cluster counts are
drawn (the plain background's one glyph file is served by CMX and kept on the phone with each release, so they draw offline too).

**Changing `Maps:Hosts`.** The map's worker file (`/tech/maplibre-gl-worker-*`) carries the security policy of the day it was fetched, and is cached by
CloudFront, browsers and the phone's service worker. A changed host list (same release) therefore isn't seen by map workers already cached:

1. After deploying the change, invalidate `/tech/maplibre-gl-worker-*` in CloudFront. The worker is only ever built under `/tech/` (the build refuses one
   under `/assets/`), so that is the one path.
2. Phones keep their copy of the worker until the map cache's name changes: ship a host change with a release that bumps `MAP_CACHE` in
   `web/public/tech-sw.js` (for example `cmx-map-v1` to `cmx-map-v2`, and delete old `cmx-map-*` caches in `activate`, as the comment there says).

**Recovery.** The recovery stack `cmms-dr` (Ireland) holds the backups, not a running app. A [rebuild in Ireland](SECURITY_AND_BACKUPS.md#5-rebuild-in-ireland)
deploys `infra/aws/cmms.yml` again, with the same two options, so maps come back as they were. If the app ever runs without `Maps__StyleUrl` (for example a
hand-made recovery task), maps are simply hidden: positions, lines, chainage and check-ins stay in the database, untouched, and show again once the
options are set.

## What it does not do

- No address search: you can't type an address and have CMX find it.
- No turn-by-turn routes or travel times in CMX: **Directions** hands over to the phone's maps app, and the walking order is a straight-line display.
- No location trail: CMX never records where a person is, only a distance at a check-in the person presses.
- No offline map background (tiles); offline, the plain background shows.
- No polygons or work zones stored on the server; the selected area is only used to pick jobs.
- No shapefile, KML or GeoJSON import, and no Esri or ArcGIS link.
- No new report.

Left for a later 0.42.x release: choosing a map area to keep offline; address search; filling the chainage from the GPS position on the phone; named reference
points along a line (valves, kilometre posts); lateral offsets and splitting a line into segments; saving the walking order as the round's order; check-in
required before starting or completing work, and alerts when a person is far from a job; a small map on the work order page and the planning board; blocking old
app versions and a "please sync" message; floor plans; replacing people when giving jobs from the map; selecting an area on the phone; printing the map. A
Directions link may open in the phone's browser instead of the Google Maps app on some phones; the destination is the same either way.
