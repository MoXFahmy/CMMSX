# The CMX API (0.26.0)

Other systems can read and change CMX data with an **API key**: an ERP reading work orders and costs or creating purchase orders,
a BI tool reading history, a sensor gateway posting meter readings or raising requests. Every screen in CMX uses the same API, so
anything the app can do, an integration can do, within the access you give it.

The full list of endpoints, with their fields, is at **`/api/docs`** on your CMX address (open it signed in, or call
`/openapi/v1.json` with a key).

## Service accounts and keys

A key never acts as a person. It acts as a **service account**: an account for a system, not a person, with its own roles, sites
and branches, like a user.

1. **Settings › Users › New service account** (Manage users): name it after the system ("SAP integration"), and give it the
   roles and sites the integration needs. The Viewer role reads; give more only if it must change data.
2. **Settings › API keys › New key**: choose the service account, name the key ("Power BI nightly"), tick **Read only** if it
   only reads, and set an expiry date if you want one.
3. **Copy the key now.** It looks like `cmx_` and 40 letters and digits, and it's shown once: CMX keeps only a fingerprint of it
   and can't show it again. Store it where your integration keeps secrets.

The key list shows each key's first characters, who made it, when it was last used, and whether it is active, expired, revoked or
stopped by its account. **Revoke** ends a key at once. Deactivating or deleting a service account stops all its keys.

## Calling the API

Send the key with every request, either way:

```
Authorization: Bearer cmx_…
X-Api-Key: cmx_…
```

Requests and answers are JSON. Dates are ISO 8601 (`2026-11-24T08:30:00Z`); ids are GUIDs.

- **Lists are paged:** `?page=1&pageSize=50` (most lists allow up to 200), answering `{ "items": [...], "total": 312, "page": 1, "pageSize": 50 }`.
- **The key sees what its account may see:** its roles decide what it may read and change, and its sites and branches limit the
  records it sees, exactly as for a person.
- **Changes show who made them:** the activity log and each record's History tab name the service account, with the source
  **API**.

### Names in two languages (0.28.0)

Asset, location and part names, category and code names, request types, cancel reasons, work templates (name, title, safety
notes, steps), PM names, work order titles and steps, and notes to technician can have an Arabic text beside the main one.

- **Answers that show names** (lists, references to other records, reports, labels) give the name in the language of the
  request's `Accept-Language` header: `ar` gives the Arabic text where there is one, anything else the main text.
- **A record's own detail** (`GET /api/assets/{id}`, `/locations/{id}`, `/parts/{id}`, `/pm-tasks/{id}`, `/pm-schedules/{id}`,
  `/work-orders/{id}`) and the Settings lists (`/asset-categories`, `/symptoms`, `/failure-codes`, `/remedies`,
  `/cancel-reasons`, `/request-types`) give both texts as stored, whatever the language: `name` and `nameAr`, `title` and
  `titleAr`, `notesToTechnician` and `notesToTechnicianAr`, `safetyNotes` and `safetyNotesAr`, and `descriptionAr` on steps.
- **Saving:** send the same fields. Leaving an Arabic field out keeps what is there; an empty string clears it.
- **AI drafts:** `POST /api/translations/draft` with `{ "list": "assets" }` drafts the next batch of missing Arabic texts (when the
  AI assistant is on; it counts against the month's AI allowance); `POST /api/translations/save` with
  `{ "list", "field", "items": [{ "id", "ar" }] }` saves them, skipping any text that has an Arabic text by then.

### What a key can't do

Whatever its roles, a key can't:
- sign in or out, or change passwords;
- create, change or deactivate users, service accounts or roles (it may read the users and roles lists if its roles allow);
- make or revoke keys;
- change security settings or anonymise anyone;
- use the technician app's sync.

These answer 403 "API keys can't do this.". A read-only key answers 403 "This key is read-only." to anything but reading.

### Limits and errors

| Answer | Meaning |
| --- | --- |
| 400 | The request is wrong; `errors` lists each field's problem. When a location and an asset are both sent (POST and PUT work orders, POST work requests, PM schedules), `assetId` answers "The asset isn't at this location or below it." if the asset sits elsewhere. |
| 401 "The API key isn't valid." | The key is missing, wrong, revoked or expired, or its account or organization is inactive. |
| 403 | The account's roles don't allow it, or keys can't do it. |
| 404 | No such record, or outside the account's sites. |
| 429 "Too many requests with this key." | More than 120 requests in a minute with one key. Wait the seconds in the `Retry-After` header. |

## Imports by key

Imports run in the background (see Settings › Import). `POST /api/import/check` or `POST /api/import/run` with the workbook as
`file` (multipart) answers 202 with `{ "id": … }`. Then `GET /api/import/jobs/{id}` until `status` is `Done` or `Failed`; `result`
holds the counts and problems, `GET /api/import/jobs/{id}/problems` the problem rows. Up to 20,000 rows in one file,
25 MB. Their changes show the source **Import**.

**Position columns (0.42.0).** The Sites and Locations sheets have `latitude` and `longitude`; the Assets sheet has those and `startChainageKm`,
`endChainageKm` and `line` (the points as `lat,lng; lat,lng`, 6 decimals, for example `30.044400,31.235700; 30.046000,31.250000`). The template
(`GET /api/import/template`) and the download of current data (`GET /api/import/current`) carry these columns only while maps are on for the
organization; a file that has them is read whatever the switch says. A blank cell keeps what is stored, and a pair that repeats the stored one (to 5
decimals) is no change, so a downloaded file imports back untouched. A changed location or asset pair is saved with the source `Import`. The same
rules as the forms apply (ranges, both halves, 0, 0, chainage, 2 to 1,000 line points); a row that breaks one is a problem row.

## Power BI and other BI tools (0.36.0)

A read-only **feed** gives flat tables as JSON or CSV for Power BI, Excel Power Query and similar tools. It is the same API, read with a key, so
everything above applies: the key acts as its service account, a key limited to some sites sees only those sites, a read-only key may use it,
and the 120-requests-a-minute limit counts. A key whose account lacks `reports.view` gets 403. Each dataset also needs its own view permission
(the *Needs* column); a dataset the account may not read answers 403 and is left out of the list.

`GET /api/feed` lists the datasets the account may read, each with its `key`, its ordered `columns`, whether it takes `modifiedSince`, and its `path`.
`GET /api/feed/{dataset}` answers the rows.

| Dataset | Needs | `modifiedSince` | One row is |
| --- | --- | --- | --- |
| `work-orders` | `workorders.view` | yes | a work order |
| `work-order-labour` | `workorders.view` | yes | a labour entry on a work order |
| `work-order-parts` | `workorders.view` | yes | a planned part on a work order |
| `assets` | `assets.view` | yes | an asset |
| `pm-schedules` | `pm.view` | yes | a PM schedule |
| `stock-levels` | `inventory.view` | no | a part in a store |
| `stock-transactions` | `inventory.view` | yes (when the move was made) | a stock move |
| `purchase-orders` | `purchasing.view` | yes | a purchase order |
| `kpis-monthly` | the KPI's own report permission | no | one KPI for one month |

Columns, in order (the names are the same in JSON and CSV):

- `work-orders`: `id, number, title, type, priority, status, siteId, site, locationId, location, assetId, assetNumber, asset, tradeId, trade, teamId, team, pmScheduleId, failureCode, requestedBy, assetWasDown, estimatedHours, downtimeHours, plannedStart, dueAt, startedAt, completedAt, closedAt, createdAt, updatedAt`
- `work-order-labour`: `id, workOrderId, workOrderNumber, siteId, site, employeeId, employee, workDate, hours, overtimeHours, rate, overtimeRate, notes, createdAt, updatedAt`
- `work-order-parts`: `id, workOrderId, workOrderNumber, siteId, site, partId, partNumber, part, unit, storeId, store, quantity, stagedQuantity, notes, createdAt, updatedAt`
- `assets`: `id, assetNumber, name, status, criticality, siteId, site, locationId, location, categoryId, category, parentAssetId, manufacturer, model, serialNumber, commissionedOn, disposedOn, purchasePrice, currentValue, warrantyType, warrantyExpiresOn, costCentreId, createdAt, updatedAt`
- `pm-schedules`: `id, code, name, active, siteId, site, assetId, assetNumber, asset, tradeId, trade, priority, type, basis, frequency, unit, workPeriodDays, leadDays, startDate, nextDueDate, lastDueDate, lastGeneratedAt, generationCount, createdAt, updatedAt`
- `stock-levels`: `id, partId, partNumber, part, unit, storeId, store, siteId, site, bin, minLevel, reorderLevel, maxLevel, quantityOnHand, reserved, available, averageCost, value`
- `stock-transactions`: `id, type, partId, partNumber, part, storeId, store, siteId, site, quantity, unitCost, date, workOrderId, purchaseOrderId, supplierId, costCentreId, reference, batchNumber, expiryDate, createdBy, createdAt`
- `purchase-orders`: `id, number, status, siteId, site, supplierId, supplier, orderDate, expectedDate, currency, exchangeRate, lineCount, subtotal, tax, shippingCost, total, totalInBase, createdAt, updatedAt`
- `kpis-monthly`: `month, key, name, unit, value`: the last 24 months, oldest first, for each of the ten KPIs the account may see (the same figures as KPI trends).

**The shape is fixed.** Names are in English and the same for every language. Dates and times are ISO 8601 in UTC with a `Z`
(`2026-12-04T09:30:15.123Z`, to the millisecond); a date without a time is `2026-12-04`. Ids are GUIDs, money and quantities are plain numbers,
an empty value is `null` in JSON and an empty cell in CSV. **Columns may be added in a later version but never renamed or removed**, so a
report built on the feed keeps working: select the columns you use by name, not by position.

### Paging and changes

| Query | Meaning |
| --- | --- |
| `format` | `json` (default) or `csv`. |
| `limit` | Rows per page, 1 to 5000 (5000 when left out). |
| `after` | The `next` value of the previous page. Leave it out for the first page. |
| `modifiedSince` | Only rows created or changed at or after this ISO 8601 time: `2026-12-01`, `2026-12-01T00:00`, `2026-12-01T00:00:00Z` or with an offset such as `+02:00` (a time with no offset is UTC); other date shapes such as `01/12/2026` answer 400. Only the datasets marked *yes* above take it; for the others it answers 400 "This dataset has no change time.". |

JSON answers `{ "rows": [ … ], "next": "…" }`; `next` is `null` on the last page. CSV answers a header line, then one line per row
(RFC 4180, UTF-8, quotes doubled), and puts the cursor in the `X-Next-Cursor` response header; the header is missing on the last page. A page
is read in a steady order, so walking `next` until it is empty reads each row once in that order. A row written while you walk can commit after
the walk has passed its place, so the walk may miss it: **pick late writes up with `modifiedSince`**. For a refresh that reads only what is new,
keep a watermark, the newest of `updatedAt` and `createdAt` you have read (a table where no row was ever edited has no `updatedAt` at all), and
read again from that watermark minus an overlap, for example 10 minutes. De-duplicate by `id`, since the overlap returns some rows twice.
For `stock-transactions` the time is the time the move was made; `stock-levels` has no change time, so read it whole each time. A row that is
deleted does not appear in the feed; reload a table from the start now and then if you need to drop deleted rows.

The CSV holds the data as stored. Open it through Power Query (or the Data tab, *From Text/CSV*), not by double-clicking it in Excel: Excel treats
a cell that starts with `=`, `+`, `-` or `@` as a formula.

A bad `format`, `limit`, `after` or `modifiedSince` answers 400 with a message in the caller's language; an unknown dataset answers 404.

### Power BI: the Web connector

In Power BI Desktop choose *Get data › Web › Advanced*. Put the URL in the first box, and add the header **Authorization** with the value
`Bearer <your key>` (the key is shown once when it is made; use a key from a service account with the roles you want the report to see, and
tick *Read only*). Do not put a key in a URL or share a report file with a key saved in it.

To read every page, make a blank query in *Advanced Editor* and use this (replace the address and the key; keep the key in a parameter, not in the
text of a shared file):

```
let
    Base = "https://cmx.example.com/api/feed/work-orders",
    Key = "<your key>",
    Page = (after as nullable text) =>
        let
            Query = [limit = "5000"] & (if after = null then [] else [after = after]),
            Source = Json.Document(Web.Contents(Base, [
                Headers = [Authorization = "Bearer " & Key],
                Query = Query
            ]))
        in
            Source,
    Pages = List.Generate(
        () => Page(null),
        each _ <> null,
        each if [next] = null then null else Page([next]),
        each [rows]
    ),
    Rows = List.Combine(Pages),
    Table = Table.FromRecords(Rows)
in
    Table
```

For a refresh that reads only what changed, add `modifiedSince` to `Query` (for the datasets that take it), set it to the newest of `updatedAt` and `createdAt` you
have read minus 10 minutes, and de-duplicate by `id`. CSV works the same way with `Csv.Document(Web.Contents(…, [Query = [format = "csv"]]))`, but JSON is easier to page, because the
cursor is in the body. In the Power BI service, set the data source credentials to *Anonymous* (the key travels in the header you gave) and keep the
refresh to a few times a day: each page counts toward the key's 120 requests a minute, and an answer of 429 means wait the `Retry-After` seconds.

## Asset health (0.37.0)

Reads need `assets.view`, writes `assets.edit`, settings and recalculating `settings.manage`; keys follow the asset endpoints' rules, and a key
limited to some sites sees only those sites. Money (`c1`, `c0`, replacement cost) is returned only to an account with `workorders.view`. The guide is
[ASSET_HEALTH.md](ASSET_HEALTH.md).

| Endpoint | What it does |
| --- | --- |
| `GET /api/assets/{id}/health` | One asset's trace: health and band, likelihood, consequence, risk, the eight contributors (facts, score, weight, points lost), the assessment, effective age, expected life, end of life, MRR, `asOf` and the 365-day `trend`. |
| `PUT /api/assets/{id}/criticality` | `{ safety, production, cost, environment, likelihood }`, each empty or 1 to 5 ("Choose a rating from 1 to 5."). Sets the derived level; all empty clears the assessment. |
| `POST /api/assets/criticality/bulk` | The same ratings for `ids` (1 to 500); answers `{ updated }`. |
| `POST /api/assets/bulk` | The Assets list's bulk change (`ids` up to 500, with `status`, `criticality` or `categoryId`). A `criticality` sent here leaves assessed assets at their derived level; answers `{ updated, keptAssessed }`, `keptAssessed` being how many kept it. |
| `PUT /api/assets/{id}/health-inputs` | `{ replacementCost, ageAdjustYears }` (cost 0 or more, years -50 to 50). These saves, the ratings and the bulk changes refresh their assets' scores, waiting up to 15 seconds for a running calculation; then the save answers and the next run catches up. |
| `POST /api/assets/{id}/health/refresh` | Calculates just this asset. 409 "A recalculation is already running." when another calculation is still going after 30 seconds. |
| `GET /api/assets/{id}/links`, `POST /api/assets/{id}/links`, `DELETE /api/asset-links/{id}` | Links (`kind`: `Feeds`, `Drives`, `BacksUp`; `toAssetId`; `note` up to 200). The GET also gives `stops`. At most 50 links per asset. |
| `GET /api/asset-health/map` | The 25 consequence and likelihood cells with counts, the count per risk band and `notScored` (`siteId`, `categoryId`). |
| `GET /api/asset-health/list`, `GET /api/asset-health/list.xlsx` | The ranked list (`siteId`, `categoryId`, `criticality`, `band` = `low`, `medium`, `high` or `veryHigh`, `consequence`, `likelihood`, `search`, `page`, `pageSize` up to 100) and its Excel file (up to 5,000 rows; `X-Export-Truncated: true` when cut). |
| `GET /api/asset-health/trend` | Per day, assets per risk band and the average health (`days` 7 to 365, `siteId`). |
| `GET /api/asset-health/quality` | The five queue counts and, with `queue` = `no-install-date`, `no-expected-life`, `not-assessed`, `missing-specifications` or `below-what-stops`, its assets (`page`). |
| `GET /api/settings/health`, `PUT /api/settings/health` | `{ weights (8, 0 to 10), matrix (25 levels), mrrFlagPercent (1 to 500) }`. The PUT re-levels assessed assets and recalculates; it answers `{ relevelled, recalculated }`, with `recalculated` empty when a run was already going or the recalculation failed (the save stands). |
| `POST /api/asset-health/recalculate` | Recalculates the whole organization; answers `{ assets, scored, seconds }`, or 409 while another run is going. |

The reports `asset-risk` and `maintenance-replacement` run through the usual reports endpoints.

## Stock-level optimisation (0.38.0)

Reads need `inventory.view`. Proposing, withdrawing and recalculating need `inventory.manage`; approving and rejecting need `inventory.approveLevels`;
the settings need `settings.manage`. Keys follow the inventory endpoints' rules, and a key limited to some sites sees only the stores on those sites
(the facts behind each number are organization-wide). The guide is [STOCK_OPTIMISATION.md](STOCK_OPTIMISATION.md).

**`StockFilter`** is the one filter behind the list, its totals, its Excel file and a proposal: `siteId`, `storeId`, `class` (`Low`, `Medium`, `High`,
`Critical`), `kind`, `criticalSpare`, `search`, `changesOnly` (default false) and `sort` (`excess` (default), `stockouts` or `part`; anything else answers
400 "Choose a sort from the list."). **`kind`** is `Regular`, `Sporadic`, `CriticalInsurance`, `New`, `NotEnoughHistory`, `SlowMoving`, `Obsolete` or `NoUse`.

| Endpoint | What it does |
| --- | --- |
| `GET /api/stock-optimisation` | The list: `StockFilter` as query parameters, `page`, `pageSize` (up to 100). Answers `{ total, totals, rows }`. `totals` covers the whole filter: `valueBefore`, `valueAfter`, `stockoutsBefore`, `stockoutsAfter`, `excess`, `toChange` and `byKind` (every kind, 0 included). A row has the ids and names of the part, store and site, `kind`, `class`, `serviceLevel`, `monthlyUse`, `leadTimeDays`, `leadTimeSource` (`Actual`, `Catalogue`, `Part`, `Default`), `leadTimeSamples`, `current` and `recommended` (each `{ min, reorder, max, reorderQuantity }`; `recommended` is `null` for `New` and `NotEnoughHistory`), the values and stock-outs before and after, `excessValue`, `onHand`, `lastUseOn`, `isCriticalSpare` and `isCovered`. |
| `GET /api/stock-optimisation/{stockLevelId}` | One level's trace: the row, `months` (the counted months' use), `leadSamples` (the newest 24 delivery times, in days) and `why`. 404 when there is none. |
| `GET /api/stock-optimisation/slow` | The slow list, by value at risk (highest first): `page`, `pageSize` (up to 100). Answers `{ total, value, rows }`: `total` and `value` (to 2 places) count every line of the list, `rows` is the page, each `{ id, stockLevelId, partId, partNumber, partName, storeId, storeName, siteId, siteName, kind, onHand, value, lastUseOn, usedIn }`, `usedIn` being the other stores where the part had use. |
| `GET /api/stock-optimisation/critical-spares` | A row per critical spare per site where it must be held (`siteId` filters): the part, the site, `stores` (each with `onHand`), `onHand`, `requiredMinimum`, `status` (`Ok`, `BelowMinimum` or `NoneHeld`), `classRule`, `protectedAssets` (up to 5), `protectedAssetCount`, `leadTimeDays` and `leadTimeSource`. Serial-tracked parts are included. |
| `GET /api/stock-optimisation.xlsx` | The list as Excel: the same `StockFilter` parameters, up to 5,000 rows, with `X-Export-Truncated: true` when cut. |
| `POST /api/stock-optimisation/recalculate` | Recalculates the whole organization; answers `{ levels, withNumbers, byKind, seconds }`, or 409 "Stock levels are being calculated. Try again in a minute." while another run is going. Writes recommendations only, never levels. |
| `POST /api/stock-optimisation/{stockLevelId}/explain` | The AI explanation of one level: `{ text, cached }`. 400 for a level with no numbers (`New`, `NotEnoughHistory`); 409 "The AI assistant is off for this organization." when AI is off (a text saved earlier is not served either); 404 when the level has no recommendation; 422 when the AI refuses; 502 when it gives no answer; counts one action against the month's allowance, unless `cached`. The text is kept per language until the numbers change. Needs `inventory.view` and the organization's AI switch. |
| `GET /api/stock-level-changes` | The changes (`status` = `Proposed`, `Applied`, `Rejected` or `Withdrawn`; `page`), newest first: `{ total, rows }`. A change shows when any of its lines is in the reader's stores; `lineCount` counts every line. Needs `inventory.view` or `inventory.approveLevels`. |
| `GET /api/stock-level-changes/{id}` | One change and a page of 100 of the lines the reader sees (`page`): each line holds the level, the part and store, `old` and `new` (each `{ min, reorder, max, reorderQuantity }`), `result` and the value and stock-outs before and after. |
| `POST /api/stock-level-changes` | Proposes a change: `{ recommendationIds, filter, note }`, with the ids **or** a `StockFilter` (the "all in this view" case), never both ("Send recommendation ids or a filter, not both."), and a note up to 500. Up to 5,000 lines. Lines already at the recommended levels are dropped, and `New` and `NotEnoughHistory` rows can't be proposed ("None of the chosen levels has a recommended change."). A level already in a waiting change answers 409 "Already in change SLC-000012." Answers 201 with the change. With approval switched off it applies at once. |
| `POST /api/stock-level-changes/{id}/approve` | Applies the change in one transaction. 400 "You can't approve your own change." for the proposer; 403 "Some levels in this change are at sites you can't see." when the approver sees fewer lines than it holds; 400 when it isn't waiting or holds more than 5,000 lines. |
| `POST /api/stock-level-changes/{id}/reject` | `{ reason }` (required, up to 500). Same rules as approving; the proposer is told to withdraw instead. |
| `POST /api/stock-level-changes/{id}/withdraw` | The proposer withdraws their waiting change. |
| `GET /api/settings/stock`, `PUT /api/settings/stock` | `{ serviceLevels, historyMonths (6 to 36), defaultLeadTimeDays (1 to 365), orderCoverDays (7 to 365), orderingCost (empty or 0 or more), holdingRatePercent (1 to 100), slowMovingDays (30 to 730, at most historyMonths × 30), obsoleteDays (more than slowMovingDays, up to 1825), criticalSpareMinimum (1 to 100), unlinkedClass, needsApproval }`. The PUT needs **all four** service levels (`Low`, `Medium`, `High`, `Critical`), each one of 90, 95, 97.5, 98, 99 or 99.5, and every other field except `orderingCost`, which may be left empty. It does not recalculate. |
| `settings.maps` (in `GET /api/settings` and `PUT /api/settings`) | `{ on, checkIn, checkInRadiusM }` (0.42.0). `on` shows the map, positions and linear assets; it counts only when the server also has a map style (`/api/auth/me` `maps.styleUrl`). Turning `on` from off answers 400 "Maps aren't set up on this server." when the server has no style; turning it off is always allowed, and an organization already on can still save. `checkIn` lets a technician check in at a job; `checkInRadiusM` is 50 to 2,000 (400 "Check-in distance must be between 50 and 2,000 m."). Organizations made by self sign-up start with `on` true and `checkIn` false; every other way an organization is made starts with `on` false. A body without `maps` saves it as off. |

**`status` of a change** is `Proposed`, `Applied`, `Rejected` or `Withdrawn`. **`result` of a line** is `Pending`, `Applied`, `SkippedChanged` (the level was
edited after the proposal, so it was left alone) or `SkippedGone` (the level was removed).

**`why`** is a list of `{ key, values }` that a screen words in English or Arabic. The keys are `demand`, `sporadic`, `leadActual`, `leadPlanned`, `serviceLevel`,
`floor`, `eoq`, `cover`, `pack`, `insurance`, `stop` and `tooSoon`; `values` holds the numbers each one fills in, as text.

**`GET /api/approvals/mine`** also answers `stockLevelChanges`: the waiting changes (`id`, `number`, `proposedByName`, `proposedAt`, `lineCount`) for a person with
`inventory.approveLevels`, leaving out their own and any that holds a line in a store they can't see.

The reports `stock-recommendations` (filter: `siteId`) and `critical-spares` (filter: `siteId`) run through the usual reports endpoints, and need `inventory.view`.

## Failure modes and maintenance strategies (0.39.0)

Reads need `assets.view`. Saving, deleting, asking for an AI draft or a manual reading, dismissing and trying again need `fmea.manage`. Making a template
and PMs from a task, and adding the templates of a manual reading, need `fmea.manage` **and** `pm.manage`. The PM review needs `pm.view`, and Apply
`pm.manage`. Keys follow the asset endpoints' rules. Failure modes are organization-wide (no site filter): their history numbers (`breakdowns`,
`history`, the report) count every site, as numbers only. Adopting and the PM review follow the account's site filter. The guide is [FMEA.md](FMEA.md).

Enum values travel as text. **`band`** is `Low`, `Medium` or `High` (RPN under 100, 100 to 199, 200 and over). **`strategy`** is `Inspect`, `ConditionCheck`,
`Service`, `Replace`, `Test`, `RunToFailure` or `Redesign` (the last two have no interval). **`unit`** is `Day`, `Week`, `Month` or `Year`. **`source`** of a
mode is `Manual` or `AiDraft`.

| Endpoint | What it does |
| --- | --- |
| `GET /api/failure-modes/categories` | The active categories as `FmeaCategoryRow`: `id`, `code`, `name`, `modes`, `highestRpn`, `highestBand`, `high` (modes at 200 or more), `severe` (Severity 9 or more), `tasksAdopted`, `tasks`. `search`; `sort` = `name` (default: highest RPN first). |
| `GET /api/failure-modes` | A category's modes, highest RPN first (`categoryId` required; `band` = `high`, `medium` or `low`; `inactive=true` includes inactive modes). Answers `{ categoryId, categoryCode, categoryName, rows }`; a row is `FailureModeRow`: `id`, `sequence`, `name`, `nameAr`, `severity`, `occurrence`, `detection`, `rpn`, `band`, `severe`, `codes` (how many cause codes are linked), `breakdowns` (last 12 months), `tasksAdopted`, `tasks`, `isActive`. |
| `GET /api/failure-modes/history` | The history line for cause codes being picked: `categoryId`, `codeIds` (comma-separated). Answers `{ breakdowns, countedAssets, perAssetYear, suggestedOccurrence }`; the last two are empty with no code or no counted asset. |
| `GET /api/failure-modes/{id}` | One mode (`FailureModeDetail`): the ratings, `rpn`, `band`, `severe`, `source`, `codes` (`id`, `code`, `name`, `isActive`; an inactive or deleted one stays listed), `tasks` (`id`, `sequence`, `description`, `descriptionAr`, `strategy`, `frequency`, `unit`, `tradeId`, `estimatedHours`, `steps` of `{ description, descriptionAr, type, unit }`, `template` = `{ id, code, name }` or empty), `history` and `rowVersion`. |
| `POST /api/failure-modes` | Makes a mode: `{ assetCategoryId, name, nameAr, effect, causes, controls, severity, occurrence, detection (1 to 10), isActive, failureCodeIds, tasks }`. Answers 201 `{ id }`. Limits: 50 modes per category, 20 cause codes, 5 tasks, 30 steps a task, name 200, effect, causes and controls 1,000, task description 500; a catch-all or inactive cause code can't be linked; a run-to-failure or redesign task has no interval. |
| `PUT /api/failure-modes/{id}` | Saves a mode. The cause codes and tasks sent **replace** what the mode had; a task sent with its `id` keeps its row and its template, a task not sent back is removed. The category does not change. `rowVersion` from the read: an old one answers 409 "This failure mode was changed by someone else. Reload it." and changes nothing. Answers `{ id }`. |
| `DELETE /api/failure-modes/{id}` | Deletes a mode (soft). The work templates and PMs made from its tasks stay. 204. |
| `GET /api/failure-modes/{id}/tasks/{taskId}/adopt-assets` | The assets the adopt dialog offers: the category's counted assets (not disposed, not spare units) on the account's sites, grouped as `[{ siteId, siteName, assets: [{ id, assetNumber, name }] }]`. Needs `fmea.manage`. |
| `POST /api/failure-modes/{id}/tasks/{taskId}/adopt` | "Make template and PMs", in one transaction: `{ existingTemplateId` **or** `code` and `name` for a new template, `assetIds`, `style` (`PerAsset` (default) or `RoundPerSite`), `frequency`, `unit`, `startDate`, `leadDays }`. The interval defaults to the task's, the start date to the organization's today, the lead time to 7 days. PMs are fixed-interval, Scheduled basis, priority Medium. No `assetIds` makes the template only. Answers `{ template: { id, code }, schedules: [{ id, code }] }`. Refused with nothing made: a deleted template, a task with no interval (when assets are ticked), a run-to-failure or redesign task with assets, an asset that is not a counted asset of the category or not on the account's sites, more than 500 PMs, any template or PM the usual rules refuse. A round holds up to 100 assets. Needs `fmea.manage` and `pm.manage`. |
| `GET /api/failure-codes/linked-modes` | For the Causes list: `[{ failureCodeId, modes: ["Pumps: Bearing seizure", …] }]`, active modes only. Needs `workorders.view`. |
| `POST /api/failure-modes/draft` | Asks for an AI draft of a category's modes: `{ categoryId }`. 202 `{ id }` (the proposal). 404 for an unknown category; 409 "An AI draft for this category is already being made." while one is open; 409 when the AI is off or not set up; 429 when this month's AI allowance is used up. |
| `POST /api/failure-modes/manuals/{attachmentId}/read` | Asks for an AI reading of a category's PDF manual (an attachment of the category). 202 `{ id }`. 404 when it is not a PDF of a category; 409 "This manual is already being read."; 409 "AI isn't set up on this server." when it has no key, 409 "Manual readings are off for this organization." (AI off or the limit 0); 429 when this month's manual readings are used up. |
| `GET /api/failure-modes/proposals` | The proposals, newest first: `categoryId` and/or `attachmentId` (one of them is required). Each is `{ id, kind, status, attachmentId, fileName, requestedByName, createdAt, error, canRetry, open, added, dismissed }`. |
| `GET /api/failure-modes/proposals/{id}` | One proposal with its items: `{ id, kind, status, assetCategoryId, categoryCode, attachmentId, fileName, pageCount, error, items }`; an item is `{ id, sequence, kind, state, payload, createdId }`. `payload` is the checked mode with its tasks, or the template with its steps and pages (a page outside the file is left empty and shown as "page ?"). |
| `POST /api/failure-modes/proposals/{id}/add-modes` | "Add ticked" of a draft: `{ itemIds }`. Makes the ticked open items failure modes (source `AiDraft`) with their links and tasks, through the same rules as a save. 200 `{ created }`. 409 when the proposal is not Ready (already handled). |
| `POST /api/failure-modes/proposals/{id}/add-templates` | "Add ticked" of a manual reading: `{ rows: [{ itemId, code, name, failureModeId, pageNumbers }] }`. Makes the ticked open items work templates (with " (p. N)" on steps whose page is known when `pageNumbers` is true) and, with a `failureModeId`, a *Service* task on that mode linked to the template. 200 `{ created }`. 409 "This proposal was already handled. Reload." when it is not Ready; 409 "This proposal was changed by someone else. Reload." when a dismiss crossed it. Needs `fmea.manage` and `pm.manage`. |
| `POST /api/failure-modes/proposals/{id}/dismiss` | `{ itemIds }`. Dismisses the ticked open items; the proposal is `Closed` when none is open. Answers `{ dismissed, status }`. 400 "Tick at least one row to dismiss."; 409 "This proposal was changed by someone else. Reload." when another add or dismiss crossed it. |
| `POST /api/failure-modes/proposals/{id}/retry` | Puts a **Failed** proposal back in the queue. 409 "Only a failed proposal can be tried again." for one still queued, working or ready, and 409 "This proposal was already handled. Reload." for a closed one; 409 when an equal one is open or the AI can't take it now (as asking). Answers `{ id }`. |
| `GET /api/pm-review` | The PM review: `siteId`, `suggestion` = `getDone`, `shorten`, `lengthen` or `all` (default: the three that ask for action; anything else answers 400 "Choose a suggestion from the list."), `page`, `pageSize` (up to 100). Answers `{ counts, total, rows }`; `counts` is `{ getDone, shorten, lengthen, none, tooNew }` over all the PMs the account sees, `total` counts the rows the filter keeps. A row has `scheduleId`, `code`, `name`, `siteName`, `templateName`, `assetsCovered`, `frequency`, `unit`, `suggestedFrequency`, `suggestedUnit` (for Shorten and Lengthen only), `suggestion` (`None`, `GetDone`, `Shorten`, `Lengthen` or `TooNew`), `compliance` (0 to 1, empty when no PM fell due), `completedVisits`, `findings`, `linkedBreakdowns`, `reasons` (sentences in the account's language) and `rowVersion`. |
| `POST /api/pm-review/{scheduleId}/apply` | Changes the PM's interval only: `{ frequency (1 to 1000), unit, rowVersion }`. The next due date stays. 400 for a PM that is not fixed-interval, or an interval its even spread can't fit; 409 "This PM was changed since the review was worked out. Reload." when `rowVersion` is old. Answers `{ id }`. Needs `pm.manage`. |

**`status` of a proposal** is `Queued` (waiting for the worker), `Reading` (with the AI), `Ready` (has rows to check), `Failed` (see `error`) or `Closed`
(every row added or dismissed). **`kind`** is `Draft` or `Manual`. **`state` of an item** is `Open`, `Added` or `Dismissed`, and the item's **`kind`**
is `Mode` or `Template`. **`error`** is a sentence in the account's language, such as "The AI answer was cut off. Try again, or use a shorter part of the
manual." (a draft's cut-off says "The AI answer was too long and was cut off."), "Manual readings are off for this organization.", "The manual is too long to read in one go. Upload the maintenance chapter on its own.", "The AI assistant couldn't help with this manual." or
"The AI assistant didn't answer. Try again."; **`canRetry`** is true only for the last one.

**Manuals.** A category's manuals are its attachments (`entityType` = `AssetCategory`, through the usual attachments endpoints): viewing needs
`assets.view`, adding and removing `fmea.manage`. Only PDFs are accepted: a larger file than 20 MB answers "This manual is larger than 20 MB. Upload the
maintenance chapter on its own.", and a file that is not a PDF (by its type and its first bytes) "Only PDF manuals can be added to a category."

**Report.** `fmea` (Reliability; filter: `categoryId`) runs through the usual reports endpoints and needs `assets.view`.

**AI usage.** `GET /api/ai/usage` and the AI settings also answer the manual readings pool (`manuals`: `limit`, `ceiling`, `used`, `cost`). The setting is
`aiManualLimit` (empty = the server's ceiling, 0 = off). See [AI_ASSISTANT.md](AI_ASSISTANT.md#failure-mode-drafts-and-manual-readings-0390).

## Permits and safety (0.40.0)

Guide: [PERMITS_AND_LOCKOUT.md](PERMITS_AND_LOCKOUT.md). The new permissions are `permits.manage` (set up types, hazards, points and plans),
`permits.approve` and `permits.issue`. Requesting a permit, lock-out and sign-off use `workorders.execute`; reading permits, the board and the
reports uses `workorders.view`; adding plan items to a work order uses `workorders.edit`. **An API key can read permits, request them and cancel one
before it is issued, but never approves, issues, suspends or closes a permit, records a gas test, or puts on, checks, takes off or signs off a lock**
("A permit is signed by a person." / "A lock is put on by a person."). A permit, a hazard, a permit type or an isolation point changed by someone else
answers 409 "... was changed by someone else. Reload to see the change." when the sent `rowVersion` is stale.

**Library** (organization-wide hazards and permit types; isolation points belong to a site)

| Call | What it does |
|---|---|
| `POST /api/safety/standard-list` | Adds the standard hazards and the five permit types (hot work, confined space, electrical, work at height, excavation) that are not there yet. Answers `{ hazardsAdded, permitTypesAdded }`. `permits.manage`. |
| `GET /api/hazards?active=` | The hazard library. `workorders.view`. |
| `POST /api/hazards`, `PUT /api/hazards/{id}`, `DELETE /api/hazards/{id}` | Add, change or delete a hazard: `{ code, name, nameAr, precautions, precautionsAr, isActive, rowVersion }`, one precaution per line. `permits.manage`. |
| `GET /api/permit-types?active=` | The permit types with their gas readings, questions and extra signatures. `workorders.view`. |
| `POST /api/permit-types`, `PUT /api/permit-types/{id}`, `DELETE /api/permit-types/{id}` | `{ code, name, nameAr, gasTestRequired, gasReadings[], maxValidityHours (1 to 168), needsApproval, questions[], extraSignatures[], isActive, rowVersion }`. Deleting a type that a work order not yet completed, closed or cancelled requires, or that has a live permit, answers 409 "This permit type is used by open work. Make it inactive instead.". `permits.manage`. |
| `GET /api/isolation-points?siteId=&assetId=&active=` | The isolation points. `workorders.view`. |
| `POST /api/isolation-points`, `PUT /api/isolation-points/{id}`, `DELETE /api/isolation-points/{id}` | `{ siteId, assetId, locationId, code, where, whereAr, energyType, lockType, verifyMethod, verifyNotes, verifyNotesAr, isActive, rowVersion }`. The code is unique on the site. A point with a lock applied and not yet signed off can't be deleted, made inactive or moved to another site (409 "This isolation point has a lock on it. Remove the lock first."). `permits.manage`. |

**Safety plans** (a plan is a list of hazards, isolation points and permit types; a work order holds its own copy)

| Call | What it does |
|---|---|
| `GET /api/pm-tasks/{id}/safety` | A work template's plan (hazards and permit types). `pm.view`. |
| `POST /api/pm-tasks/{id}/safety-items`, `DELETE /api/pm-tasks/{id}/safety-items/{itemId}` | Add (`{ items: [{ hazardId or permitTypeId, fromAi }] }`) or remove plan rows. `permits.manage`. |
| `GET /api/assets/{id}/safety` | An asset's plan; a point on another site than the asset is marked. `assets.view`. |
| `POST /api/assets/{id}/safety-items`, `DELETE /api/assets/{id}/safety-items/{itemId}` | As for a template, with `isolationPointId` too. `permits.manage`. |
| `GET /api/work-orders/{id}/safety` | The work order's hazards, required permits with their permits, isolations with lock states, and the **gate**: `gate.reasons` lists why it can't start yet and `gate.completeReasons` why it can't be completed yet (each empty when it can). `workorders.view`. |
| `POST /api/work-orders/{id}/safety-items` | Add hazards, permit types or isolation points to the work order. On running work, a permit type or point puts it on hold until they are in place (`held: true`). Refused on closed or cancelled work. `workorders.edit`. |
| `POST /api/work-orders/{id}/safety/from-plan` | Adds what the template's and the asset's plans have and the work order doesn't. Answers how many points were left out because they are on another site, and `held: true` when it put running work on hold. Refused on closed or cancelled work. `workorders.edit`. |
| `DELETE /api/work-orders/{id}/permit-requirements/{reqId}` | Removes a required permit type. Refused with 409 "This permit type has a live permit on this work order. Close or cancel the permit first." while a requested, approved, issued or suspended permit of the type is on it. `permits.manage`. |
| `DELETE /api/work-orders/{id}/isolations/{rowId}` | Removes an isolation row (refused once its lock has ever been applied: "This lock was used on this work order, so it stays on its record."). `permits.manage`. |

**Permits** (all under `/api`)

| Call | What it does |
|---|---|
| `GET /api/permits?status=&typeId=&siteId=&from=&to=&waiting=&page=` | The permits. `status` is a status name or `live`; `waiting=me` lists the ones the bell counts for you. `workorders.view`. |
| `GET /api/permits/{id}` | One permit: type, work order, place, holder, history, gas tests, signatures (without the pictures), `rowVersion`, and which moves you may make. `workorders.view`. |
| `POST /api/work-orders/{id}/permits` | Requests a permit: `{ permitTypeId, description, holderEmployeeId, holderCompanyId, holderName, holderPhone }`. If the work order didn't require the type, it does from now on. On running work, the request puts it on hold until the permit is issued (`held: true`). One live permit per type per work order. Not on closed or cancelled work. A blank `holderPhone` takes the employee's phone. `workorders.execute`. |
| `POST /api/permits/{id}/approve` | `{ rowVersion }`. Not the person who requested it. Not on closed or cancelled work. `permits.approve`. |
| `POST /api/permits/{id}/issue` | Issues or re-issues (multipart: answers, valid until, signatures, and optionally a gas test). Not the holder. Needs every answer Yes or Not applicable, a recent passing gas test when the type asks, and the signatures; **any gas test sent must pass**, and its `takenAt` follows the bounds of `gas-tests` (a test with no readings is ignored). Not on closed or cancelled work. `permits.issue`. |
| `POST /api/permits/{id}/suspend` | `{ reason, rowVersion }`. The issuer side, or the holder's own user. Running work goes on hold, "Waiting for a permit". |
| `POST /api/permits/{id}/close` | Multipart: the holder's hand-back (the name defaults to the holder) and the issuer's signature, a note. Not the holder's own user ("You can't close a permit you hold."). `permits.issue`. |
| `POST /api/permits/{id}/cancel` | `{ reason, rowVersion }`, while Requested or Approved. The requester, `permits.approve` or `permits.issue`. |
| `POST /api/permits/{id}/gas-tests` | `{ instrument, takenAt, readings: [{ name, value }] }`. `takenAt` (default now) can't be before the permit was requested or more than 2 minutes ahead (400 "The test can't be before the permit was requested." / "The test can't be in the future."); at most 6 readings besides the type's own. A reading outside its limits on an Issued permit suspends it at once, whatever its `takenAt`. Not on closed or cancelled work. Not with an API key. `permits.issue`. |
| `GET /api/permits/board?siteId=` | The live permits by site and area, with time left, lock counts and conflicts (two live permits relying on one isolation point). `workorders.view`. |

**Lock-out** (the same actions the phone queues; `workorders.execute`; not with an API key: "A lock is put on by a person.")

| Call | What it does |
|---|---|
| `POST /api/work-orders/{id}/isolations/{rowId}/apply` | `{ lockNumber }`. Only while the work order is Open, In progress or On hold. A lock already on (also one put on at the same moment by someone else) answers "Already locked by {name} with lock {n} at {time}." |
| `POST /api/work-orders/{id}/isolations/{rowId}/verify` | Records that the isolation was checked. Not before the lock went on, and not after it came off ("This lock is already off."). |
| `POST /api/work-orders/{id}/isolations/{rowId}/remove` | Records that the lock came off, checked or not. Recorded whatever the work order's status. |
| `POST /api/work-orders/{id}/isolations/sign-off` | Multipart with a drawn signature: stamps every removed, unsigned row of the work order. The picture is kept on the work order as "Locks removed — signed by {name}" with `safetyRecord: "lock-sign-off"`. |

**AI and reports.** `POST /api/safety/suggest { assetId, pmTaskId, workOrderId }` (exactly one id) proposes hazards, permit types and isolation points
for a person to tick (it changes nothing; any signed-in person with the permission of the plan it is for). A template gets hazards and permit types only;
`newPoints` (points the library doesn't have yet, once each) is empty for a person without `permits.manage`, who couldn't add them. The **Permit register** and **Lock-out log** are in
`/api/reports` under *Safety*, with the usual `from`, `to` and `siteId`. The alert bell answer has a new field, `permitsWaitingForMe` (null without
`permits.approve` or `permits.issue`).

**Changes to existing work-order calls (0.40.0).** An organization with no permit types, plans or lock rows sees none of these.
- `GET /api/work-orders/{id}` has `safety { gate { reasons, completeReasons }, openItems, siteLocked }`.
- `POST /api/work-orders` answers `skippedIsolationPoints`: the plan's points left out because they are on another site.
- A status change into In progress is refused with the start sentences ("This work can't start until its permit is issued: ..." and "... until its
  locks are on and checked: ..."), and into Completed with the completion sentences. A reopen of completed or closed work that fails only on permits
  or locks is not refused: it answers On hold, "Waiting for a permit".
- Bulk status changes answer `{ updated, skipped, held }` and group status changes `{ changed, refused, held }`; every refusal reason is in the
  reader's language.
- Changing the site is refused while the work order has lock rows or a live permit ("Remove its isolation points and close or cancel its permits
  before moving this work order to another site."); cancel is refused while a lock is on or a permit is issued or suspended ("Remove the locks and close
  the permit first."), and delete once a lock was ever applied or a permit issued ("This work order has safety records. Cancel it instead.").
- `safety-items`, `safety/from-plan` and `POST .../permits` answer `held: true` when they put running work on hold.
- Attachments and the phone bundle's `files` carry `safetyRecord` (`"lock-sign-off"`, `"permit-signature"` or null); a file with one can't be
  deleted ("This signature is part of a safety record and can't be deleted.").

## Qualifications, crews and tools (0.41.0)

The guide is [QUALIFICATIONS_CREWS_AND_TOOLS.md](QUALIFICATIONS_CREWS_AND_TOOLS.md). Every route here is under `/api`. Reading needs `people.view`
(qualifications, records, crew types) or `inventory.view` (tools); changing needs `people.manage` or `inventory.transact`, as the tables say. Changes use
`rowVersion` as everywhere: a stale one is refused with 409. No new permissions were added.

**Qualifications (the catalogue)**

| Call | What it does |
|---|---|
| `GET /api/qualifications?active=` | The list, by code: `{ id, code, name, nameAr, kind, validityMonths, remindDays, isActive, rowVersion, usedBy { templates, permitTypes, people } }`. `kind` is `Licence`, `Certificate` or `Training`. `people.view`. |
| `POST /api/qualifications` | `{ code, name, nameAr, kind, validityMonths, remindDays = 30, isActive = true }`. `validityMonths` is 1 to 120 or empty; `remindDays` is 0 to 180. At most 300 ("An organization can have at most 300 qualifications."). `people.manage`. |
| `PUT /api/qualifications/{id}` | The same body plus `rowVersion`. `people.manage`. |
| `DELETE /api/qualifications/{id}` | Refused with 409 while a template, a permit type or a person uses it ("This qualification is needed by {n} templates and {n} permit types, or held by {n} people. Mark it inactive instead."). `people.manage`. |

**A person's records**

| Call | What it does |
|---|---|
| `GET /api/employees/{id}/qualifications` | The person's records, newest first within each qualification: `{ id, employeeId, qualificationId, qualificationCode, qualificationName, kind, number, issuedOn, expiresOn, issuedBy, notes, state { status, on, daysLeft }, fileCount, rowVersion }`. `status` is `Valid`, `Ending`, `Ended`, `NotStarted` or `None`. `people.view`. |
| `POST /api/employees/{id}/qualifications` | `{ qualificationId, number, issuedOn, expiresOn, issuedBy, notes }`. Without `expiresOn` the end is worked out from the qualification's validity. `expiresOn` is the last valid day. `people.manage`. |
| `PUT /api/employee-qualifications/{id}` | The same body plus `rowVersion`. `people.manage`. |
| `DELETE /api/employee-qualifications/{id}` | Removes the record and its files. `people.manage`. |

Checks on a record: "The issue date can be at most a year ahead.", "The expiry can't be before the issue date.", "The expiry must be within 50 years of the issue date."
A record's files are attachments with `entityType` = `EmployeeQualification` and the record's id, through the usual attachments endpoints.

**Crew types**

| Call | What it does |
|---|---|
| `GET /api/crew-types?active=` | `{ id, code, name, nameAr, qualificationIds, qualifications: [{ id, name }], isActive, teams, missing, rowVersion }`. `teams` is the number of teams of this type. `missing` lists the active members of its teams who lack one of its qualifications today. `people.view`. |
| `POST /api/crew-types`, `PUT /api/crew-types/{id}` | `{ code, name, nameAr, qualificationIds, isActive }` (and `rowVersion`). At most 10 qualifications ("At most 10 qualifications.") and 100 crew types. `people.manage`. |
| `DELETE /api/crew-types/{id}` | 409 while a team uses it ("This crew type is used by {n} teams. Mark it inactive instead."). `people.manage`. |

**Teams and schedules.** `POST /api/teams` and `PUT /api/teams/{id}` take `leadEmployeeId` and `crewTypeId` and answer them (with `leadName`). Send
`managesCrew: true` for the two to be saved; a page that doesn't send it leaves them as they are, and a lead who is no longer a member is cleared. The lead must be an
active member ("The lead must be a member of the team."). The crew type must be active ("Choose an active crew type."). `POST` and `PUT /api/pm-schedules`
take `addTeamMembers` (needs a `teamId`: "Choose a team to add its members.") and answer it. The answers of `POST`/`PUT /api/teams` have `warnings: [text]`
(the lead or members who lack a qualification of the crew type; never a refusal), and the `warnings` of `POST`/`PUT /api/pm-schedules` now also say who
would be left off the work it makes for a missing qualification. Work templates (`/api/pm-tasks`) and work orders take
`qualificationIds`, up to 10, an empty list meaning none. Permit types take `qualificationIds` too. Parts take `isTool` and `toolRate` (0 to 100,000).

**The check.** `POST /api/qualifications/check` takes `{ workOrderId, pmTaskId, assetId, siteId, qualificationIds, employeeIds, day }` and answers what
that choice would give, without saving anything: `{ day, people: [{ employeeId, level, messages }] }`. `level` is `"block"`, `"warn"` or null. With
`workOrderId` the job's own needs are used; without it, the plan of new work (the template, the asset and `qualificationIds`). `day` is the job day, never before
today. At most 100 people per call. The screens use it before you press Save. `workorders.view`. An unknown work order, site or asset is 404.

**Putting people on work.**

| Call | What it does |
|---|---|
| `POST /api/work-orders` and `PUT /api/work-orders/{id}` | A person who sets `assigneeIds` is checked. If a permit type the job needs blocks anyone, the call is **refused with 400**, nothing is saved, and **no work order number is used**. The answer to a create has `qualificationWarnings: [text]`. |
| `POST /api/work-orders/{id}/team-members` | `{ teamId, day }`: adds the team's active members who work at the job's site, then checks them. Answers `{ added, eligible, leftOff: [text], warnings: [text], message }`. `workorders.edit`. Not on closed work. |
| `POST /api/work-orders/{id}/labor/crew` | Hours for several people at once: `{ workDate, hours, overtimeHours, rows: [{ employeeId, hours, overtimeHours }], notes }`; a row's missing figure is the entry's own. Up to 100 rows ("Choose at most 100 people."), all from the job's crew ("Choose people from this job's crew."). Every row is checked before anything is saved: a refusal of a row that sent its own hours is keyed `rows[i].hours` (`i` in the order sent), a refusal of the shared hours is keyed `hours`, once. `workorders.execute`. |
| `POST /api/work-requests/{id}/approve` | A request approved by hand is checked like a create: a block is **refused with 400**, no work order is made and **no work order number is used**. The answer gains `qualificationWarnings: [text]`. Approval in the background never refuses: the blocked are left off, with a note. |
| `POST /api/work-orders/bulk` | Adding technicians checks each job: a job where someone is blocked is listed in `skipped` with the reason, and the answer gains `warnings: [{ id, number, reason }]`, the jobs updated with someone who lacks a qualification that only warns. |
| `POST /api/work-groups/{id}/assign` | Each job is checked: the answer gains `skipped: [{ number, reason }]` (a job a person was refused on) and `warnings: [{ number, reason }]`, besides `assigned` and `message`. |
| `POST /api/planning/move` and `POST /api/planning/take` | Moving a card to another person or day, or taking a job, is checked on the job day first: a block is **refused with 400** and nothing changes; a warning joins the answer's `warning`. |
| `PUT /api/work-orders/{id}/qualifications` | The qualifications the work needs besides its permit types' (the work order's own list): `{ qualificationIds, rowVersion }`. The list is saved as sent (an empty list means none). At most 10 ("At most 10 qualifications."), but the limit and the "unknown qualification" check apply **only to ids the edit adds**, so a longer saved list, or one with a since-deleted id, can always be cut down. It never refuses on people: the answer `{ id, qualificationIds, rowVersion, qualificationWarnings: [text] }` warns about people **already on the job** who lack a qualification just added, on the job day; what was there before is not checked again, and a qualification a required permit type also needs stays a required need. A stale `rowVersion` is 409. Not on closed or cancelled work. `workorders.edit`. |
| `POST /api/planning/team` | The planning board's team drop: `{ workOrderId, teamId, day }`. The same as `team-members`, after checking the people already on the work for the new `day` (a block refuses first, with nothing changed). Answers `{ added, eligible, leftOff, warnings, message, warning }`. `workorders.edit`. |

PM generation, the phone and other background creates never refuse: the blocked are left off, and a note on the work order's history says who and why.

**Permits.** `POST /api/work-orders/{id}/permits` takes `holderEmployeeId` or `holderCompanyId` (as before, plus `holderName` and `holderPhone`). Issuing or re-issuing a permit of a
type that has qualifications is refused unless the holder is one of the two and the holder and everyone assigned hold each qualification on the issue day and on
the day the validity ends ("This permit can't be issued while people on the job lack a qualification it needs: ..."). A permit's answer has
`needsQualifications` and `contractorNote`. On a type with qualifications, a holder typed as a name only is refused with 400 and the field error
`holderEmployeeId` ("Choose the holder from your people or a contractor company."), when the permit is requested and when it is issued.

**Tools**

| Call | What it does |
|---|---|
| `GET /api/tools?storeId=&state=&partId=` | One row per tool unit, in the crib, out, overdue, at repair or lost: `{ unitId, partId, partNumber, partName, unitNumber, serialNumber, storeId, storeCode, storeName, state, holder, employeeId, workOrderId, workOrderNumber, outAt, dueBackAt, lostAt, checkoutId }`. `state` is `inCrib`, `out`, `overdue`, `atRepair` or `lost`. `inventory.view`. |
| `GET /api/tools/units/{unitId}/checkouts` | A unit's checkouts, newest first, with `hours`, `rate`, `charge`, `state`, `notes` and `rowVersion`. `inventory.view`. |
| `POST /api/tools/{unitId}/checkout` | `{ employeeId, workOrderId, dueBackAt, notes }`: a person, a job or both ("Check the tool out to a person, a job or both."). The job must be open and at the tool's site. Without `dueBackAt` it is due at 23:59 on the day it went out (the organization's time zone), or the next day when that has passed. At most 30 days ahead, not in the past. `notes`, up to 300 characters, are kept on the checkout. Answers `{ id, outAt, dueBackAt, rowVersion }`. `inventory.transact`. |
| `POST /api/tools/checkouts/{id}/return` | `{ hours, notes, rowVersion }`. Without `hours` it is the time out in quarter hours, at most 12 a day. Hours are in steps of 0.25 and not more than the time out. Writes the work order's cost line "Tool: {tool} ({unit})" (quantity = hours, unit cost = the rate at check-out), unless the work order is closed or there is no job. Answers `{ id, hours, charge, note, rowVersion }`. `notes` are added to the checkout's notes (300 characters in all). `inventory.transact`. |
| `POST /api/tools/checkouts/{id}/lost` | The same body. Scraps the unit and charges the hours so far. `inventory.transact`. |
| `PUT /api/tools/checkouts/{id}` | `{ hours, rowVersion }`: changes the hours of a return, and its cost line, until the work order closes. `inventory.transact`. |

Cost lines from a return carry `toolCheckoutId` and can't be edited or deleted through the cost calls ("This cost comes from returning a tool. Change the return on the tool instead."). A lost tool that is found is registered as a **new** unit with a serial number that differs from the old one.

**The bell and the phone.** `GET /api/alerts` has `qualificationsEnding` (`people.manage`: records ending within 30 days ahead or 30 days back, active people and active qualifications only) and `toolsOverdue` (`inventory.view`). The phone bundle has
`myQualifications` (the record that matters today for each of my active qualifications, with my state, and both `name` and `nameAr` so the phone picks and sorts
in its own language), `myTools` (tools out to me) and, on each job, `tools.out`, `crewLeadId` (only when the job's team is active and its lead is still a member),
and a `logCrew` flag in the person's rights; `tools` among the rights is *Transact inventory*. The phone sends no notes on tool actions.

**Messages.** The sentences of the check are in [QUALIFICATIONS_CREWS_AND_TOOLS.md](QUALIFICATIONS_CREWS_AND_TOOLS.md#the-messages-in-full), all in the reader's language.

## Planned tools and the board (0.41.0)

A planned tool line is a tool part (a serial part marked as a tool), 1 to 10 units and 0 to 1,000 planned hours per unit; at most 30 lines on a template
or a work order ("At most 30 tools.", "A tool's quantity is 1 to 10 units.", "Planned hours are 0 to 1,000.", "This part isn't a tool."). Planning reserves
no unit. Its **planned cost** is hours × quantity × the part's hourly rate.

| Call | What it does |
|---|---|
| `POST /api/pm-tasks`, `PUT /api/pm-tasks/{id}` | Take `tools: [{ partId, quantity, plannedHours }]`, one line per part; left out on a change = kept. `GET /api/pm-tasks/{id}` answers `tools` (with `rate` and `plannedCost`) and `toolsCost`. `pm.manage`. |
| `POST /api/work-orders/{id}/tools` | Adds a line: `{ partId, storeId, quantity, plannedHours, notes }`. A `storeId` must be an active store you can see at the job's site (400 on `storeId`: "Choose a store at the job's site."); no `storeId` = a default store: the site's default store, else the store with the most units of the tool, the job's site first. Answers `{ id }`. `workorders.edit` and `inventory.view`. |
| `PUT /api/work-orders/{id}/tools/{lineId}` | Changes a line (same body; no `storeId` keeps the line's store). A changed `storeId` is checked as on a new line; the line's own store is accepted as it is. |
| `DELETE /api/work-orders/{id}/tools/{lineId}` | Removes a line. |

The three work-order calls are refused on work that is no longer open ("This work order is no longer open, so its plan can't change. Reopen it first."),
as planned parts are. A work order made from a template, by PM generation (a round adds its assets' own templates' lines, summed per part; a group's
split keeps the units and shares the hours) or by Duplicate (`copyPlanFromId`) gets the lines.

**Changes to existing calls (0.41.0).** Without planned tools, qualifications or teams every figure and card is as before.
- `GET /api/work-orders/{id}` has `tools { planned, out, returned }`, or `tools: null` while the organization has no tool part and the job has no tool
  planned, out or returned (the screens then show no Tools tab):
  - `planned` lines: `{ id, partId, partNumber, partName, storeId, storeCode, quantity, plannedHours, rate, plannedCost, shortage, notes }`. `shortage` is
    "Short of {0} on {1}: {2} planned, {3} in {4}." on the job day, in the reader's language, or null; never a refusal. The store's demand counts every
    active work order planning that tool from it that day, at any site; its supply is the tool's units in that store, checked out or not.
  - `out`: the tools checked out to the job now, `{ workOrderId, checkoutId, unitId, unitNumber, partName, employeeName, outAt, dueBackAt }`.
  - `returned`: the tools back from the job, `{ checkoutId, unitId, unitNumber, partName, employeeName, outAt, returnedAt, lostAt, hours, rate, charge,
    rowVersion }`; `rowVersion` is for changing the return (`PUT /api/tools/checkouts/{id}`).
  - The work order's `planned` gains `toolHours` and `toolCost`, and `planned.totalCost` includes the tool cost.
- `GET /api/work-orders/{id}` has `qualifications { needed, gaps, banner, ownIds }`. `ownIds` is the work order's own qualification list exactly as stored, inactive ids and ids a required permit type also needs included. `needed` is the merged view and can show an own id under another source or not at all, so a client that changes the own list (`PUT /api/work-orders/{id}/qualifications`, which replaces it with the ids sent) must start from `ownIds`, never from `needed`.
- `GET /api/auth/me` has `toolParts`: true once any part is a tool (the Inventory page shows its Tools button only then).
- `GET /api/auth/me` has `maps` (0.42.0): `{ styleUrl }`, the map background this server uses, or null when maps are not set up on it. Maps are on for an organization when `maps` has a style **and** `tenant.settings.maps.on` is true. The answers under `/api/map` and `/api/tech/map` are compressed (Brotli, or gzip); nothing else is.
- `GET /api/parts/lookup` takes `tool=true` (0.41.0): only tool parts (`isTool`), whether or not they have units yet. Without it every active part is listed.
- `GET /api/qualifications` and `GET /api/crew-types`, their single answers and their save answers return `name` (as stored, English) and `nameAr` for editing, whatever the reader's language; a crew type's nested `qualifications[].name` is in the reader's language.
- `GET /api/planning/board` takes `qualificationId` (only the people holding it on every shown day; an inactive or deleted qualification matches no one) and answers `teams: [{ id, name, leadEmployeeId,
  memberIds }]` (active teams with members among the people shown). Each card gains `qualificationMark` (`"block"` or `"warn"`), `qualificationText`
  and `toolText`, null when nothing is wrong.
- The phone bundle's jobs have `tools.planned: [{ partId, partName, quantity, plannedHours, storeId }]`.
- `GET /api/reports/{key}` takes `tradeId` and `showEnded`; a saved report's `choices` carry them too (`showEnded` absent means yes). Two reports are new:
  - `expiring-qualifications` (category People, `people.view`; params `days` = 30, 60 or 90 (other values count as 60), `showEnded` (default yes), `siteId`
    (people whose sites include it; no sites = every site) and `tradeId`): each active person's latest record of every active qualification that ends within
    the window or, with `showEnded`, ended in the last 90 days. Columns: `person`, `code`, `trades`, `qualification`, `kind`, `number`, `issued`, `ends`,
    `daysLeft` (negative once ended), `state`, `hasFile`.
  - `tool-use` (category Inventory, `inventory.view`; params `range`, `siteId`): the checkouts that went out in the period, on the reader's sites. Columns:
    `tool`, `unit`, `store`, `heldBy`, `workOrder`, `out`, `dueBack`, `back`, `hours`, `rate`, `charge`, `state` (Returned, Overdue, Lost or Checked out).
    `hours` is the checkout's own time used; `rate` and `charge` come from its cost line, so a return on closed work, which isn't charged, shows its hours but no rate or charge.

## Positions and linear assets (0.42.0)

Sites, locations and assets can carry a position: WGS 84 decimal degrees, latitude -90 to 90, longitude -180 to 180. **0, 0 is no position.** The API
accepts positions, chainage and lines whether or not maps are on for the organization. All of it is additive: a body without the new fields changes
nothing, and a value is checked only when it changes, so a record with an old out-of-range or 0, 0 value still saves.

| Call | What changes |
|---|---|
| `POST /api/sites`, `PUT /api/sites/{id}` | `latitude` and `longitude` as before, with the same range checks. A changed pair is also refused with one half only ("Enter both latitude and longitude, or neither.") or at 0, 0 ("0, 0 is in the sea. Leave the position empty if you don't know it."). |
| `POST /api/locations`, `PUT /api/locations/{id}` | Take `positionSource` (`Typed`, `Map`, `Gps` or `Import`), `positionAccuracyM` and `managesPosition`. `latitude` and `longitude` are assigned as before (send the stored pair back to keep it); a changed pair is checked (ranges, both halves, 0, 0). With `managesPosition: true` the source comes from the body: a source sent is kept; with none sent, a changed pair is `Typed`, and an unchanged pair keeps all three stored values (source, accuracy and time), so a position saved before 0.42.0, which has no source, round-trips without being relabelled or dated. The accuracy is kept only for `Gps`, in whole metres (over 100 m is refused on `positionAccuracyM`: "Your phone's position is only good to {0} m. Try outside, or pick on the map."), and `positionSetAt` moves when the pair or the source changes. A cleared pair clears all three. Without the flag, a changed pair is recorded as `Typed` with no accuracy, a cleared one has none of the three, and an unchanged one keeps them. |
| `GET /api/locations/{id}` | Adds `positionSource`, `positionAccuracyM`, `positionSetAt` and `position`. |
| `POST /api/assets`, `PUT /api/assets/{id}` | Take `latitude`, `longitude`, `positionSource` and `positionAccuracyM` (whole metres) with `managesPosition: true` (the source, accuracy and time follow exactly the rule of the location row above, including an unchanged pair keeping what is stored), and `startChainageKm`, `endChainageKm` and `linePoints` with `managesLinear: true`. Without a flag that part stays as it is. Chainage is in km, 0 to 99,999.999, kept to 3 decimals: both ends or neither ("Enter both the start and the end, or neither."), the end after the start ("The end must be after the start."); an asset with both is linear. `linePoints` is `[[lat, lng], …]`, 2 to 1,000 points ("A line needs 2 to 1,000 points.", "Each line point needs a valid latitude and longitude."), kept with 6 decimals and only while both ends are set: clearing the ends clears the line, and a body that manages the linear part sends the line every time (left out = no line). |
| `GET /api/assets/{id}` | Adds `latitude`, `longitude`, `positionSource`, `positionAccuracyM`, `positionSetAt`, `startChainageKm`, `endChainageKm`, `linePoints` (an array of `[lat, lng]` pairs, or null) and `position`. |
| `POST /api/work-orders`, `PUT /api/work-orders/{id}` | Take `latitude`, `longitude` (the spot tapped on the map), `chainageFromKm` and `chainageToKm` (where along a linear asset the work is) with `managesSpot: true`. Without the flag that part stays as it is, and a new job has none. Chainage is in km, kept to 3 decimals: To needs From ("Enter From when you enter To."), the end after the start ("The end must be after the start."), only on a linear asset ("Chainage is only for linear assets.") and within its ends ("Chainage must be between {start} and {end} km.", e.g. 0.000 and 12.500). The spot is checked as a position (ranges, both halves, 0, 0) when it changed; chainage when it or the job's asset changed, so a job with an old value outside the asset's ends still saves. |
| `GET /api/work-orders/{id}`, `GET /api/work-requests/{id}` | Add `latitude`, `longitude`, `chainageFromKm` and `chainageToKm`. |
| `GET /api/work-orders`, `GET /api/work-orders/export` | Each item adds `chainage`: `"7.250"`, `"3.100–3.400"` or null. The export has a `chainage` column; it is among the default columns (no `c`) only while maps are on for the organization. |
| `POST /api/work-requests` | Takes the same four with `managesSpot: true`, under the same rules. Approving the request, by hand or through an auto-approving request type, copies the four to its work order. |
| Checklist follow-ups | A follow-up work order or request raised from a job's checklist copies the job's spot and chainage when it is on the job's asset; one on another asset has none. |
| `POST /api/tech/actions` | The `workorder.create` and `request.create` payloads take `latitude`, `longitude`, `chainageFromKm` and `chainageToKm` (no flag: sending any of them sets all four), under the same rules; a refused value rejects the change with its message. Without them the answers are as before. |
| `GET /api/assets/{id}/defects` | `assets.view`. The defects strip of a linear asset: `{ startKm, endKm, items }`, each item `[kind, id, number, title, fromKm, toKm, status, closed]` with `kind` `workOrder` or `request` and `status` the status name, ordered by `fromKm`. Work (with `workorders.view`) that is Open, InProgress or OnHold, or Completed or Closed in the last 12 months (`closed: true`, shown grey), never Cancelled. Requests only while New, and only those the caller's requests list shows (their own, or all with `requests.view` or `requests.manage`). Only items with a chainage. A non-linear asset answers null ends and no items; an asset the caller can't see is 404. |

**`position`** is where the record shows on the map, or null: `{ lat, lng, src, from }`, the point rounded to 5 decimals. `src` says where the point
came from: 1 a job's own spot, 2 a job's chainage on its line, 3 the asset's own position (or a linear asset's first line point), 4 its parent asset's
(up to 10 levels up), 5 a location's (its own location or the nearest place above it with a position), 6 its site's. `from` names what an inherited
point came from (the parent asset's number, the location's or the site's name); it is null for an asset's own point. The chain reads only what the
caller can see: the climb through parent assets ends at a parent asset they can't see (the chain goes on with the asset's location), and a place
above their branch or a site they can't see is skipped.

## Map answers (0.42.0)

What the map page reads. While maps are off for the organization, or the server has no map style, each answers 404 "Maps are off.". Every answer
keeps to the caller's sites and branches: what they can't see is neither a point, nor counted on a square, nor counted in `notOnMap`. Points are
arrays (tuples) to keep answers small, coordinates are rounded to 5 decimals, answers carry an `ETag` (send it back in `If-None-Match` for a 304)
and are compressed (Brotli or gzip, as the caller accepts). An answer over its cap holds the first rows by number and says `truncated: true`.

| Call | Answer |
|---|---|
| `GET /api/map/assets?siteId=&colour=status\|health` | `assets.view`. `{ points, places, lines, notOnMap, truncated }` for the assets that are not Disposed (spare units in stock are left out, as in the site and location counts), optionally of one site. `points`: `[id, number, lat, lng, status, band]` for assets with a position of their own or (linear) a first line point, by number, at most 30,000; `status` is the status name, `band` the health band (`good`, `fair`, `poor`, `veryPoor`, `failing`) with `colour=health` and a score, else null. Every other asset is counted once in `places`, `[kind, id, name, lat, lng, count]` with `kind` `location` or `site`: on the nearest location up its location's path with a position (its own first), else on its site when the site has one; sites first, then by name, at most 10,000. The rest are counted in `notOnMap`, so points, square counts and `notOnMap` add up to the caller's assets. `lines`: `[id, number, startKm, endKm, points, defects]` for linear assets with a valid line, by number, at most 2,000 lines and 200,000 line points; `points` is the line as stored; `defects` is `[workOrderId, number, fromKm, toKm]` for open work (Open, InProgress, OnHold) with a chainage on that asset, by `fromKm`, and empty without `workorders.view`. |
| `GET /api/map/work?siteId=&due=overdue\|today\|week\|all&type=&priority=&tradeId=&teamId=&employeeId=&unassigned=true` | `workorders.view`. `{ points, rounds, notOnMap, truncated }` for open work (Open, InProgress, OnHold). `due` counts against the organization's today: `overdue` due before today, `today` due today, `week` due today through 7 days from today, `all` (the default) everything. `type` and `priority` take comma lists of names; `employeeId` is among the assignees; `unassigned=true` has none. `points`: `[id, number, lat, lng, status, priority, dueDate, overdue, assigned, src]` by number, at most 5,000; `dueDate` is `yyyy-MM-dd` or null; `overdue` is due before today; `assigned` has an assignee; `src` as in `position` above (the job's spot, its chainage on its asset's line, its asset's chain or for a round its first round asset's, its location's, its site's). Jobs without a point are counted in `notOnMap`. `rounds`: `[workOrderId, assetId, sequence, lat, lng]` for each asset of a round in the answer that has a point, by sequence. |
| `GET /api/map/permits?siteId=` | `workorders.view`. `{ points, notOnMap, truncated }` for live permits (Requested, Approved, Issued, Suspended) the caller can see (as their work orders). `points`: `[permitId, number, workOrderId, lat, lng, status, validTo, src]` at their work order's point, by number, at most 2,000; permits whose work order has no point are counted in `notOnMap`. |
| `GET /api/map/near?lat=&lng=` | `assets.view`. What a report from the map suggests for a tapped point: `{ assets, location, site }`. `assets`: up to 5 `{ id, number, name, distanceM }` with a position of their own within 100 m, nearest first (not Disposed). `location`: the nearest `{ id, name, distanceM }` with a position of its own within 500 m, or null. `site`: the nearest of the caller's sites with a position, else their only site, else null, as `{ id, name }`. A point without both halves, out of range or at 0, 0 is a 400 with the position text. |
| `GET /api/tech/map` | `workorders.view`. The phone's map, beside the bundle, places and stock (which don't change): `{ styleUrl, checkIn: { on, radiusM }, can: { assetPosition, locationPosition, checkIn }, jobs, roundAssets, assets, locations, sites, lines, checkIns }`. A person not linked to an employee gets the bundle's 404. `can` is what the person may do from the map (`assets.edit`, `locations.manage`, `workorders.execute`). `jobs`: `[workOrderId, lat, lng, src, fromKm, toKm, linear]` for every job of the bundle, in its order, with null `lat`, `lng` and `src` when the job has no point (`src` as in `position`). `roundAssets`: `[workOrderId, assetId, lat, lng, src]` for each visible asset of a round, by sequence. With `assets.view`, else empty: `assets` `[assetId, lat, lng, linear]` (own positions, not Disposed, no spare units in stock, by number, at most 30,000), `locations` `[locationId, lat, lng]` and `sites` `[siteId, lat, lng]` with a position of their own, and `lines` `[assetId, startKm, endKm, points]` (capped as on the map page), all of the employee's sites (every site when the employee has none). `checkIns`: `[workOrderId, at, distanceM, near]`, the person's latest check-in on each job. Versioned and compressed like the map answers. |
| `GET /api/work-orders/{id}/check-ins` | `workorders.view`. A job's check-ins, newest first: `[{ id, at, employeeName, distanceM, accuracyM, near, pointSource }]`; `distanceM` and `accuracyM` are whole metres; `pointSource` is what the distance was measured to (`Spot`, `Chainage`, `Asset`, `ParentAsset`, `Location`, `Site`). A check-in never holds a position. A job the caller can't see is 404. Answers whether or not maps are on. |

**The phone's map changes.** `POST /api/tech/actions` takes two more kinds, queued offline and answered once like the others:

- `position.set`, payload `{ kind, id, latitude, longitude, accuracyM }`: the phone's GPS position for an asset (`kind` `asset`, needs `assets.edit`) or
  a location (`location`, needs `locations.manage`); any other kind, or a record the person can't see, is rejected "Not found.". The accuracy is
  required, in whole metres (0 to 100; clients round a fraction up; over 100 is rejected with the GPS text) and the point is checked as a position (ranges, both halves, 0, 0). The record gets the
  point, source `Gps`, the accuracy and `positionSetAt` = the action's `at`; when a newer position was already saved the answer is `done` with "A newer
  position was saved; this one was not used." and nothing changes. Accepted whether or not maps are on.
- `checkin.add`, with `workOrderId` and payload `{ latitude, longitude, accuracyM }` (`accuracyM` in whole metres, rounded up by the client; needs `workorders.execute`): rejected "Check-in is off for your
  organization." while check-in or maps are off when it arrives, at 0, 0 or out of range, and on a job without a point. Only the distance to the job's
  point is kept (rounded to the metre, with the accuracy, whether it was near: within the organization's check-in distance plus the accuracy, and
  which point it was measured to), never the position. A second check-in by the same person on the same job within 5 minutes either side is answered
  `done` and adds nothing.

**Giving jobs to a crew (area give).** `POST /api/work-orders/bulk` takes `addTeamId`, a fourth choice beside `status`, `priority` and
`addAssigneeIds` (exactly one per call: "Choose one change to make."), under `workorders.edit`; `ids` are 1 to 500 as before. Each job, in number
order: closed or cancelled work is skipped ("Reopen it first."), a missing id is "Not found.", and a team that isn't active or belongs to another site is
skipped ("Choose an active team of this site."). Otherwise the job gets the team, and its active members who work at the job's site and aren't on it
yet join, checked as `POST /api/work-orders/{id}/team-members` checks them. People already on a job stay; nothing is replaced. A job where every member
who would join is blocked keeps its team and is skipped with the 0.41.0 sentence ("Added 0 of 2 team members. Left off: …"). A job updated with someone
left off has a `warnings` entry with that sentence ("Added 1 of 2 team members. Left off: …"), one given a team none of whose members works at its site
has "No team member works at this site.", and each warning about a member who was added is an entry of its own. Only the people added are told (e-mail
and phone). The answer is the usual `{ updated, skipped, held, warnings }`.

## Devices and sync health (0.42.0)

The phone says what it runs and what waits on it each time it syncs; the session keeps it for the devices list.

- **Headers.** `GET /api/tech/bundle` and `POST /api/tech/actions` take `X-App-Version` (the web view's version, `0.42.0` form) and `X-Pending` (changes
  waiting to be sent, a whole number 0 to 9,999). The phone sends `X-App-Version` on every call; only these two read it.
  The app's own version is read from its user agent (`… 4CCMMS-Android/0.42.0`). A value that isn't
  of that form is ignored and the stored one stays; the headers are optional and an older app without them changes nothing.
- **What is kept**, on the caller's own session: `LastSyncAt`, `AppVersion`, `ViewVersion` and `PendingActions`. It is written at most once every 5
  minutes, or at once when a version or the waiting count changed. A request without a session (an API key) keeps nothing, and a failure to note it
  never fails the call.

| Call | What it answers |
|---|---|
| `GET /api/devices?appOnly=&notSyncedDays=&search=&page=&pageSize=` | `users.manage`. `{ items, total, page, pageSize }` of live sessions (not signed out, not past their expiry), by person (name), then newest use first, the support account left out. A caller limited to sites or places sees only people whose access is inside theirs, and `total` counts only those. `appOnly=true`: phone-app sessions only. `notSyncedDays=n`: never synced, or not for `n` days. `search`: the person's name or e-mail, or the device name. `pageSize` defaults to 50 and is at most 200. Each item: `{ id, userId, personName, email, deviceName, appVersion, viewVersion, createdAt, lastSeenAt, lastSyncAt, pendingActions, push, country }`; `push` says the device can be sent push notifications. |
| `POST /api/users/{userId}/devices/{id}/sign-out` | As before; the phone's next call is answered 401 with `X-Session-Revoked: 1` and the phone signs out. |

## Examples

Open work orders:

```bash
curl -H "Authorization: Bearer $CMX_KEY" "https://cmx.example.com/api/work-orders?status=Open&pageSize=100"
```

A meter reading (a sensor gateway):

```bash
curl -X POST -H "Authorization: Bearer $CMX_KEY" -H "Content-Type: application/json" \
  -d '{"value": 12450, "readAt": "2026-11-24T06:00:00Z", "note": "From the BMS"}' \
  "https://cmx.example.com/api/meters/{meterId}/readings"
```

A work request (an alarm raises it):

```bash
curl -X POST -H "Authorization: Bearer $CMX_KEY" -H "Content-Type: application/json" \
  -d '{"title": "Chiller 2 high pressure alarm", "siteId": "{siteId}", "locationId": "{locationId}", "priority": "High", "type": "Corrective"}' \
  "https://cmx.example.com/api/work-requests"
```
