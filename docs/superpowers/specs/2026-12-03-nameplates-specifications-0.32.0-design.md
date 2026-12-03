# CMX 0.32.0: Nameplates and specifications (design)

Status: APPROVED by the owner 3 Dec 2026 ("Approved, write plan"), after the builder check and the owner's answers to its three open questions. Written 3 Dec 2026 on branch `feature/photo-inspections-0.32.0` (cut from main `54d34dc`, tag `v0.31.0`). On the re-sorted Maximo parity roadmap (artifact version 10) this card is "Photo inspections, nameplates and specifications". The owner trimmed it to nameplates and specifications (see Non-goals). Decisions marked **(owner)** are the owner's. Everything else is the designer's call and open to correction.

## Why

**(owner)** "Technicians fill specs from a photo instead of typing."

An asset's ratings (power, voltage, speed, flow and so on) are printed on its nameplate. Today the only place for them in CMX is a custom field: free text or a bare number, with no unit. Somebody has to type them from the plate. In practice nobody does. On the local copies of the 4CSQL databases:

- EGA: 7 of 1,409 assets have any custom-field data.
- MEG: 70 of 1,675 do, each as one free-text line ("Centrifugal, 27-78 m^3/hr, head: 50.5-70.8 m, 2900 rpm, 20 hp"). Brand is set on 590 assets; maker text on 1,202.
- KandilGlass uses the fields for classification, not ratings.

So ratings can't be searched ("all motors from 15 to 22 kW at 380 V") or compared. Brand and model are only half filled. A technician already stands in front of the plate with a phone that has a camera.

Success: a technician photographs a plate, checks what CMX read, and taps Save. The asset now has its brand, model, serial number and ratings in proper fields with units. An engineer can then find every motor in a power range and compare candidates side by side, without anyone typing a rating.

## What already exists (and is reused)

| Piece | Where | What it does today |
|---|---|---|
| Custom fields | `Core/Assets/Assets.cs` `CustomFieldDefinition`; endpoints `CustomFieldEndpoints` in `Api/Features/SupportEndpoints.cs` (~line 85) | Per organization: key, label, type (Text, Number, Date, Select, Boolean, LongText), options, required, order, category scope (`CategoryIds`, empty = all), list column (`ShowInList`). Keys are unique per organization and entity type. Values sit in `Asset.CustomFields`, a JSON dictionary of strings. There is no unit, range, Arabic label or filter. |
| Custom fields on screens | `web/src/pages/assets/AssetFormPage.tsx`, `AssetDetailPage.tsx` (~line 83), `AssetsPage.tsx` (`cf_` columns ~line 98), print layouts | Shown, edited and listed by category. |
| Brands and models (0.21.0) | `Api/Features/BrandEndpoints.cs` `SetAsync`, `CheckAsync` | An asset links to a brand and model from the lists. Their names are copied into `Asset.Manufacturer` and `Asset.Model`. 0.31.0's code history keys on those texts. |
| Asset fields | `Asset.SerialNumber`, `Notes`, attachments (`Core/Files/Attachment.cs`, `IsPrimaryImage`) | Serial number and photos already exist. |
| Phone photos and queue | `web/src/tech/photos.ts` (`shrink`, 1600 px, JPEG 85 %), `outbox.ts`; server `Api/Features/TechActions.cs` `photo.add` | Photos are shrunk on the phone and queued offline with retries. Today a photo must belong to a work order. |
| Phone places | `/api/tech/places` (`TechEndpoints.cs` ~line 290); `tech/PlacePage.tsx` opened by scan | A scanned asset opens its place page. The bundle has number, name, barcode, site, location and notes, not specifications. |
| AI service (0.15.0) | `Api/Features/Ai/AiService.cs` `RunAsync`, `AnthropicAiClient.cs`, `Core/Ai/Ai.cs` (`AiFeature`, `AiCall`) | Switch per organization (off by default), monthly allowance under a server ceiling (`Ai__MonthlyCeiling`, default 300), a call-log row with tokens and cost for every press, JSON-schema answers. Text only: no images yet. |
| Excel import (0.7.0, 0.26.0) | `Api/Features/Import/SheetImporters.cs` `AssetSheet` | The asset sheet already has a column per custom field. Imports run in the background. |
| Asset list filters | `AssetEndpoints.cs` `AssetFilter`, `ListAsync` | Search, site, location, category, status, criticality, brand, model, group. |
| Activity log (0.25.0) | audit entries in `CmmsDbContext` | Every change to an asset is recorded. |
| Seats | `Api/Features/Seats.cs` `TechnicianPermissions = DefaultSet("Technician","Viewer")` | A user with more than the Technician and Viewer roles' permissions takes an office seat. |

## Goals

1. **(owner)** "Read nameplate" on an asset: on the phone from the job's asset and from the place page a scan opens, and on the web asset page. A reading takes up to three photos and counts as one AI use.
2. **(owner)** CMX reads the plate and proposes brand, model, serial number and the specification fields of the asset's category, with units. The technician fixes anything wrong and taps Save. Nothing is saved without that tap.
3. **(owner)** The photo stays on the asset as its nameplate photo.
4. **(owner)** Offline, the photo waits on the phone and is read when the phone is back online. The values then wait for the technician to confirm.
5. **(owner)** CMX ships starter specification templates in English and Arabic for eight kinds of equipment. An administrator attaches one to a category and adjusts it. Attaching copies: editing the copy never changes the starter.
6. **(owner)** An "Also on the plate" text box on the asset keeps anything printed that has no field. Readings fill it and people can edit it.
7. Number ratings carry a unit and, if wanted, a usual range. A value outside the range is allowed but marked. Known units are converted to the template's unit (20 hp → 14.9 kW). **(owner)** A rating can hold a pair or a range from the plate ("400/690 V", "380–415 V").
8. The asset list filters by category, then by rating (a range for numbers, a pick for lists). Specification columns can be shown and exported.
9. Up to six assets of one category can be compared side by side, with differences marked.
10. A specification sheet per category can be downloaded, filled in Excel and imported through the existing background import.
11. **(owner)** Nameplate readings have their own monthly allowance. The shared allowance of 300 is untouched.
12. Technicians can record nameplates without becoming office users.

## Non-goals

- **(owner, scope trimmed 3 Dec)** These card items move to a later card, "Photo inspections" (see "Roadmap"):
  - defect photo assessment on checklist steps and requests;
  - offline assessment of inspection photos;
  - finding a part from a photo.
- Reading the existing free-text lines (like MEG's 70) into fields. It could be a later one-off tool.
- Specifications on parts. Parts keep their `Specification` text.
- Claude proposing categories, templates or new fields. People decide the fields.
- Readings nobody asked for: no reading of photos already on assets, no batch runs.
- A second field system. The 4CSQL "Additional Info N" fields brought in by the legacy importer stay as they are.
- A different Claude model per feature. Readings use the server's model.

## Anti-goals (a failure even if it technically works)

- **Values saved that nobody checked.** Every proposal shows the photo next to it, and only ticked values are saved.
- **An unsure value that looks sure.** Unsure readings are marked and not ticked. The person must look and tick.
- **Good existing data overwritten quietly.** A value that differs from what the asset already has is shown as "was → plate" and is not ticked.
- **Spending the shared allowance, or anything automatic.** Each reading starts with a person's press and draws only on the readings allowance.
- **A technician turning into an office seat.**
- **Photos sent where people don't expect.** Nameplate photos go to Anthropic only when a person presses Read. The trust page and the AI document say so.
- **A slow asset list.** Specification filters must stay quick at CMX sizes (see "Done means").

## Constraints

- Stack: ASP.NET Core 10, EF Core 10, SQL Server (RDS Express in production), React 19 + Mantine 8. The phone app is the `/tech/` view inside the Capacitor shell, so phones get the change with the deploy.
- Arabic and English: every new label and message has both, through `Translator.T` on the server and `web/src/locales/{en,ar}.json`. Starter templates carry Arabic labels.
- The phone works offline. A reading needs the network, but taking the photos, seeing the result once it has arrived, and saving must work offline.
- AI: Claude through the organization's AI allowance. AI is off by default for each organization, and every call is logged with its cost. Readings need AI switched on.
- Photos: JPEG, PNG or WebP, 10 MB at most each (as `photo.add`).
- Logs carry ids and exception type names only. Never photo contents or plate text.
- Owner rules for the build:
  - no merge, push, release or deploy without the owner's word;
  - helpers from `~/Projects/cmx-helpers` with `WT=<worktree>` (never npm or dotnet on the Mac);
  - one SQL-backed test command at a time, and no Docker image builds while a test gate runs;
  - server suites in halves (A–L, M–Z) with MaxParallelThreads 2–3;
  - CI's exact Release build before release;
  - the db-free test classes before any push.

## Approaches

- **A. Grow custom fields (owner's pick).** Custom fields gain a unit, a range, a Specification mark and an Arabic label. Starter templates live in code and create ordinary custom fields when attached. Values stay in `Asset.CustomFields`. Search reads the JSON directly, with no extra index.
  - **Why:** one field system. Forms, the import sheet, print layouts and list columns already handle custom fields. Reading the JSON directly is fast enough for a few thousand assets per organization.
- **B. A separate specification system** (templates, attributes and a value table per asset, like Maximo's classifications).
  - **Rejected:** a second set of fields beside custom fields, with every screen, import and print path built twice.
- **C. A, plus a search copy.** A table of numeric values kept in step on every save, for indexed search.
  - **Rejected for now:** another table to keep in step. It can be added later if search gets slow.

**(owner)** Approach A.

## The design

### 1. Specification fields

`CustomFieldDefinition` gains:

| Field | Meaning |
|---|---|
| `IsSpecification` | A rating. It shows in the asset's Specifications section, in compare, in readings and in the specification filter. |
| `Unit` | Number fields only, for example `kW`. |
| `Min`, `Max` | Number fields only, optional: the usual range. |
| `LabelAr` | Arabic label (any custom field can use it; starters fill it). |
| `StarterKey` | The starter rating it came from, for example `power_kw`. Empty for fields an administrator made. |

An administrator can tick Specification on any custom field and set its unit and range, in the custom fields settings.

**Values.** Values stay strings in `Asset.CustomFields`. Numbers are stored in invariant form (`14.9`) in the field's unit. A pair or range is stored in a fixed form the builder picks; it must survive negative values (a temperature of −20 °C).

**Units.** A small table in code lists the units CMX knows, by quantity, with conversions:

- power: kW, W, hp, PS;
- apparent power: kVA, MVA;
- voltage: V, kV;
- current: A;
- speed: rpm, 1/min, min⁻¹;
- frequency: Hz;
- flow: m³/h, m³/min, L/s, L/min, US gpm;
- pressure: bar, kPa, MPa, Pa, psi;
- length (head, diameter, width): m, mm, ft, in;
- torque: N·m, kgf·m;
- temperature: °C, °F;
- volume: L, m³.

The template's unit always wins. A plate value in another known unit is converted and rounded to three significant figures (20 hp → 14.9 kW); in a pair or range each value is converted. The plate's own wording is kept in "Also on the plate" ("Power: 20 hp"). A plate unit CMX doesn't know is not converted: the field stays empty and the wording goes to "Also on the plate".

**Pairs and ranges (owner).** Most motor plates print two voltages and two currents (Δ400/Y690 V), and some print a range (380–415 V). A number rating can hold:
- one value: `15` kW;
- a pair, up to three values: shown "400/690 V";
- a range: shown "380–415 V".

The specification filter finds an asset when any of its values falls in the searched range, or when its range overlaps the searched range. So "Voltage 380–415 V" finds a Δ400/Y690 V motor and a 380–415 V motor alike.

**Two frequency columns (owner).** Export motors often print a 50 Hz and a 60 Hz column, each with its own power, speed and current. Ratings are filled from the column of the organization's mains frequency: a new setting, "Mains frequency", 50 or 60 Hz, default 50, in the organization settings. The other column's values go to "Also on the plate" ("60 Hz: 22 kW, 1760 rpm, 26 A"). A plate with one column is read as it is.

**Range marks.** A value outside `Min`–`Max` (any value of a pair, or either end of a range) is saved if the person ticks it, and shown with a mark ("outside the usual 0.37–315 kW") on the asset page, in compare and in the list.

**Where they show.**
- Asset page: a Specifications section with each rating and its unit, the nameplate photo, "Also on the plate", and the Read nameplate button. Other custom fields stay where they are.
- Asset form: specification fields show their unit after the box.
- Lists, print layouts and the work order print: a number with a unit shows as "14.9 kW", a pair as "400/690 V", a range as "380–415 V".
- Sorting a list column by a rating sorts by the first value of a pair or the lower end of a range.

### 2. Specification templates

**(owner)** CMX ships these starters, each in English and Arabic. The owner set the kinds and the motor's ratings. The other ratings are the designer's proposal:

| Starter | Ratings |
|---|---|
| Electric motor **(owner)** | Power (kW), Voltage (V), Current (A), Speed (rpm), Frequency (Hz), IP rating (text), Insulation class (list: A, B, E, F, H), Frame size (text) |
| Centrifugal pump | Flow (m³/h), Head (m), Speed (rpm), Power (kW), Impeller diameter (mm), Suction size (mm), Discharge size (mm), Maximum pressure (bar) |
| Air compressor | Free air delivery (m³/min), Working pressure (bar), Maximum pressure (bar), Power (kW), Voltage (V), Speed (rpm), Type (list: screw, piston, scroll, centrifugal), Receiver volume (L) |
| Fan or blower | Airflow (m³/h), Static pressure (Pa), Speed (rpm), Power (kW), Voltage (V), Impeller diameter (mm) |
| Gearbox | Ratio (number, no unit), Input speed (rpm), Output speed (rpm), Rated torque (N·m), Rated power (kW), Oil type (text), Oil volume (L), Mounting (text) |
| Generator | Rated power (kVA), Rated power (kW), Voltage (V), Current (A), Frequency (Hz), Power factor (number), Speed (rpm), Phases (list: 1, 3), Fuel (list: diesel, gas, petrol) |
| Transformer | Rated power (kVA), Primary voltage (V), Secondary voltage (V), Frequency (Hz), Vector group (text), Impedance (%), Cooling (list: ONAN, ONAF, AN, AF), Oil volume (L) |
| Conveyor | Belt width (mm), Length (m), Speed (m/s), Capacity (t/h), Drive power (kW), Belt type (text) |

**Attaching.** In Settings › Custom fields, an administrator picks "Add specification template", a starter and one or more asset categories. They see the ratings with ticks, untick any they don't want, and attach.

- Each ticked rating becomes an ordinary custom field: `IsSpecification` on, unit and Arabic label filled, no range, the chosen categories in `CategoryIds`.
- The same rating across starters shares one starter key: power in kW is `power_kw` in the motor, pump and compressor. If a field with that starter key already exists (even in another category), attaching adds the category to it instead of making a second field. So "Power 15–22 kW" finds motors and pumps alike, and attaching the motor starter to "LV motors" and "HV motors" gives one set of fields.
- Afterwards the fields are edited like any custom field. The starter itself lives in code and never changes.
- Detaching a category removes it from the fields' `CategoryIds`. Values stay in the assets' data, as they do today when a custom field is removed.

A category with no template still gets brand, model, serial number and "Also on the plate" from a reading.

### 3. Reading a nameplate

**Who.** People with `assets.edit` or the new permission "Record nameplates" (section 6), on assets they can see. The button is hidden when AI is off or readings are set to 0. When the month's readings are used up, it says so and gives the renewal date.

**Where.** On the phone: the job's asset (job page) and the place page a scan opens. On the web: the asset page (upload or drop up to three photos).

**The steps.**

1. **Photos.** Up to three: the whole plate, plus close-ups if the text is small. The camera screen says "Fill the frame with the plate. Avoid glare." The phone shrinks them as other photos (1600 px, JPEG 85 %).
2. **Send.** Online, the photos upload and the screen shows "Reading…" (usually 10–30 seconds). The person can leave the screen. When the result is ready, an in-app notice says "Nameplate for P-101 is ready to check". Offline, the reading waits in the phone's queue ("Will read when you're back online"). It is read when it reaches the server, and the result comes to the phone with its next sync, with the same notice.
3. **Check.** The review screen shows the photos at the top (tap to zoom), then one row each for Brand, Model, Serial number, each specification field of the asset's category, and "Also on the plate". Each row shows the current value, the plate value and a tick:

   | Case | Shown as | Ticked? |
   |---|---|---|
   | Field empty, value read clearly | the value | yes |
   | Field empty, value unsure | the value, marked "Check" | no |
   | Same as the current value | "same" | nothing to save |
   | Different from the current value | "was 15 → plate 18.5" | no |
   | Converted unit | "20 hp → 14.9 kW" | as above |
   | Outside the usual range | marked "outside the usual range" | as above |
   | Not on the plate | "not on the plate" | nothing to save |

   Any value can be edited in place. Editing a value ticks it.
4. **Save.** Only ticked values are written to the asset, with one change, recorded in the activity log:
   - brand and model by the rules of `BrandEndpoints.SetAsync`, so the list links and the `Manufacturer`/`Model` texts stay in step;
   - serial number;
   - specification values;
   - "Also on the plate": the proposal is the current text plus any new lines not already in it, editable before saving;
   - the photos become the asset's nameplate photos (`Attachment.IsNameplate`). The latest saved reading's first photo is the one shown in the Specifications section.
5. **Discard** deletes the reading and its photos.

**Brand and model matching.** The server matches the plate's brand and model against the organization's active brands and that brand's models. It ignores case, spaces and punctuation, and endings like "GmbH", "Ltd", "S.A." or "Co.".

- A match proposes the list entry.
- No match: the row says "New brand: WEG" (and the same for a model), ticked by the usual rules. Saving adds it to the list and links the asset, whoever saves.
- Why everyone: CMX already turns any unlinked maker text into a brand, at every start-up and after every import (0.21.0, `ReferenceLists.ReconcileAsync`). A text-only save would become a list entry at the next restart anyway, and the reconcile can rewrite text that disagrees with a linked brand. Linking at save keeps the asset and the lists in step, so the reconcile has nothing to change. The normalised matching is what keeps duplicates out.

**Failed readings.** "No nameplate found in the photos", "Couldn't read the plate", "The AI assistant didn't answer" or "This month's readings are used up". The person can Retry (another press) or Discard. A reading that never reached Claude doesn't count against the allowance, as today.

**Whose reading.** A reading belongs to the asset, not only to the person who pressed:
- Anyone who may record nameplates on that asset can check and save it. The web asset page shows "A nameplate reading is waiting to be checked" and opens it, so a reading started on the phone can be finished on the web.
- The phone shows the person's own readings.
- Discarding is for the person who pressed, or someone with `assets.edit`.
- Site limits apply as on the asset itself.

**Old readings.** A reading not saved or discarded within 30 days is discarded and its photos removed.

### 4. Behind the scenes

**`NameplateReading`** (one row per press):
- organization, asset;
- status: Queued, Reading, Ready, Failed, Saved, Discarded;
- photos: attachments on the asset, linked to the reading. They are hidden from the asset's attachments until the reading is saved;
- the proposal (JSON): for brand, model, serial number and each field key, the text as printed, the printed unit, the value in the field's unit, and clear or unsure; plus the matched brand and model ids and the "Also on the plate" lines;
- the failure reason, as a message key;
- the AI call id;
- who pressed and when, when it was read, who saved or discarded it and when;
- the phone's client id, so a queued reading sent twice is created once.

**Reading in the background.** A worker picks Queued readings, oldest first. Web and phone take the same path, so a reading never ties up a web request or the phone's queue. The worker:
- runs as the organization and person who pressed, as `OrganizationExportWorker` does;
- calls `AiService.RunAsync` with the new feature `AiFeature.Nameplate`;
- on "no answer", tries again up to three times with a growing wait, then marks the reading Failed;
- on the allowance used up or AI switched off, marks it Failed with that reason.

The endpoint checks the switch and the allowance before it accepts photos, so most refusals come at once.

**Claude's part.** `AiAsk` gains images, and `AnthropicAiClient` sends them as image blocks before the text. The instructions say:
- read only what is printed, and never guess;
- give each value exactly as printed, with its printed unit;
- mark anything not clearly legible as unsure;
- say if no nameplate is visible;
- list printed lines that fit no field.

The answer follows a JSON schema: plate found, brand, model, serial number, a value per field key (text, unit, clear or unsure, and whether it is one value, a pair or a range, with the frequency column it came from when the plate has two), and other lines. The field keys, labels and units of the asset's category go in the prompt.

Claude only transcribes. The server does the unit conversions, ranges, list matching and ticks, with code that tests can pin down. Text on a plate is data: it can only become a proposed value, and nothing lands without a person's tick.

**The phone.**
- The queue gains `nameplate.read` (asset, up to three photos, client id) and `nameplate.save` (reading, ticked values).
- The sync brings the person's Ready and Failed readings, each with everything the review screen needs: proposal, current values and field definitions. So a reading can be checked and saved offline once it has arrived.
- The place page's bundle doesn't grow.

### 5. The readings allowance

**(owner)** Readings have their own allowance:
- **Server ceiling:** `Ai__NameplateCeiling` (stack parameter `AiNameplateCeiling` in `infra/aws/cmms.yml`), default 2,000 readings a month per organization.
- **Organization setting:** "Nameplate readings a month" in Settings › AI (`TenantSettings.AiNameplateLimit`). Empty means the ceiling; 0 means readings are off.
- **Readings need AI switched on.**
- **Two pools.** Nameplate calls count only against the readings allowance. Every other feature counts only against the shared allowance, so the 300 is untouched. `UsedAsync` counts by pool.
- **The usage page** shows readings on their own line ("Nameplate readings: 37 of 2,000 this month") with their cost. The AI call log shows the Nameplate feature.

**Cost.** About 3 US cents for a one-photo reading and about 5 for three photos (an estimate, measured in the benchmark). So the default ceiling caps an organization at roughly 60–100 US dollars a month.

Templates, the specification filter, compare and the import sheet don't use AI. They work with AI off.

### 6. The "Record nameplates" permission

- A new permission, `assets.nameplate` ("Record nameplates").
- It lets a person start readings and save them: brand, model, serial number, specification values, "Also on the plate" and nameplate photos. Nothing else on the asset.
- It is added to the default Technician and Maintenance Manager roles for new organizations (Administrator has every permission already). A migration adds it to existing roles with those two names, as 0.17.0 did for contracts.
- Technician seats are worked out from the default Technician and Viewer roles. Adding it there keeps technicians in technician seats.
- Readings and saves accept `assets.edit` or `assets.nameplate`.

### 7. Search and compare

**The specification filter.** On the asset list, a Specifications filter:
- First a category, then one or more of its ratings.
- A number takes from and to, in the field's unit, and matches pairs and ranges as in section 1. A list takes one or more choices. Text takes "contains".
- Several ratings all have to match.
- Values that aren't numbers are ignored by number filters.
- The filter is saved with saved list views like other filters.
- Specification fields can be shown as columns, with the unit in the header, and are included in the list export.

**Compare.** Select two to six assets of one category in the list, then Compare. A side-by-side table shows:
- brand, model and serial number;
- each specification with its unit;
- "Also on the plate";
- the nameplate photo.

Rows that differ are marked, and "Show differences only" hides the rest. Assets from different categories can't be compared: the button says why. Web only.

### 8. The specification sheet

In the import page, "Specification sheet" asks for a category and downloads an Excel sheet:
- asset number and asset name (for reference);
- brand, model and serial number;
- one column per specification field, with the unit in the header ("Power (kW)");
- "Also on the plate".

The sheet is filled with the category's assets and their current values, so it works as an update sheet.

Uploading it runs through the existing background import as a new sheet kind:
- Rows are matched by asset number. The sheet never creates assets.
- A cell may be a number in the header's unit, or a number with a known unit ("20 hp"), which is converted. A pair ("400/690") or a range ("380-415" or "380–415") is accepted too.
- A list cell must be one of the options.
- Brand and model are matched as in the asset sheet.
- An empty cell leaves the value as it is. A single "-" clears it.
- Out-of-range values are saved and reported as warnings.
- Rows that can't be placed are reported with the reason: unknown asset number, asset in another category, or a bad value.

### 9. Trust and privacy

- Nameplate photos are attachments on the asset and follow the asset's visibility.
- They go to Anthropic only when a person presses Read, within the organization's AI switch and allowance.
- The trust page and `docs/AI_ASSISTANT.md` add a line saying so.

### 10. Roadmap

After approval, update the roadmap artifact:
- 0.32.0 is renamed "Nameplates and specifications", and its ships list is replaced with goals 1–12.
- The moved items (defect photo assessment, offline inspection-photo assessment, finding a part from a photo) become a new card, "Photo inspections". It reuses this release's image support and its own allowance pattern. Its number is the owner's call.

## Docs and release

- **New `docs/NAMEPLATES_AND_SPECIFICATIONS.md`:** templates, units and ranges, readings, the allowance, the permission, the filter, compare and the sheet.
- **`docs/TECHNICIAN_APP.md`:** Read nameplate, offline readings, the review screen.
- **`docs/AI_ASSISTANT.md`:** images, the readings allowance, what is sent.
- **`docs/LISTS_GROUPS_AND_NUMBERING.md`:** brands added from readings.
- **`CHANGELOG.md`, `VERSION` 0.32.0 and the release notes:** as usual.
- **Help guides:** "Read a nameplate" for technicians, "Set up specifications" for administrators.
- **Release:**
  - a migration: the new custom-field columns, `Attachment.IsNameplate` and its reading link, the `NameplateReading` table, a new asset column for "Also on the plate", and the permission added to existing roles;
  - a new stack parameter, `AiNameplateCeiling`, and its environment line. The stack update is the owner's step at deploy.
  - the two organization settings ("Nameplate readings a month", "Mains frequency") live in the settings JSON, so they need no new column.
  - No new secrets.

## Testing

**Server (xUnit; SQL-backed ones skip without `CMMS_TEST_SQL`). Tests never call Claude; a fake `IAiClient` answers.**
- Units: every conversion in the table, rounding, unknown units, conversion of each value in a pair or range.
- Pairs and ranges: storing, display, range marks, and the frequency column chosen by the mains setting (the other column going to "Also on the plate").
- Proposal rules: each row of the tick table.
- Brand and model matching: normalising, no match, a new brand and model added and linked at save, and the start-up reconcile changing nothing afterwards.
- Access to readings: who can see, save and discard a reading, including another person's, across sites.
- Permission:
  - "Record nameplates" can save only its fields;
  - a technician's seat stays a technician seat after the migration;
  - site limits apply.
- Allowance:
  - the two pools count apart;
  - 0 means off;
  - the ceiling holds;
  - two readings at once can't pass the limit.
- Worker:
  - Queued to Ready;
  - no answer, then retries, then Failed;
  - used up gives Failed;
  - a client id sent twice gives one reading.
- Save and discard:
  - save writes one audited change and marks the photos;
  - discard deletes the photos;
  - the 30-day clean-up.
- Templates:
  - attaching copies;
  - unticked ratings are left out;
  - a shared starter key reuses one field across categories;
  - detaching keeps values.
- The filter: number ranges matching single values, pairs and overlapping ranges, with non-numeric values present; lists; text; several ratings; saved views.
- The sheet: download contents, units in cells, warnings, unplaced rows, "-" clears, never creates.
- The AI client builds a request with image blocks and parses the schema answer.

**Web (Vitest in Docker):**
- The review screen's tick rules.
- Unit display.
- The new queue change types, offline and on reconnect.
- The filter's from/to and choices.
- Compare's difference marks.

**Seeded data:** a test organization with 5,000 assets in ten categories, the motor and pump starters attached, and realistic ratings: pairs (Δ/Y voltages and currents), ranges, and some non-numeric junk. It lives in a test fixture, not in production data.

## Done means

**(owner)** The acceptance test is nameplates only: brand and model filled on a set of real plates.

**(owner)** Where and when: Claude is never called in the build or its tests (they use a fake). The local stack has no AI key, so tuning and the acceptance check happen on Demo Suit after 0.32.0 is released. Readings only work where an organization has AI switched on, which today is only Demo Suit. Clients get no readings until the bar below passes: AI stays off for them. Fixes from tuning ship as 0.32.x.

**(owner)** The photos: the owner provides about 20 real nameplate photos of mixed kinds (motors, pumps, compressors, gearboxes, a transformer), taken with a phone, in a folder in Drive `01 CMMS/1000 CMX/00 Development`. They are never put in the repository.

The bar (designer's proposal):
1. Brand and model are right, with no edits, on at least 18 of the 20 (90 %).
2. On the same set, no wrong value is marked clear. Wrong readings may happen, but only as "Check".
3. The cost per reading is recorded from the call log.

The plan ends with a short tuning pass for that check: read each photo on Demo Suit, record brand and model right or wrong, unsure marks and cost per reading in a results table in Drive, then adjust the instructions if needed.

In addition:
- Offline end to end on a phone: photos taken in flight mode, read on reconnect, checked and saved offline, saved on the next sync.
- The specification filter answers in under a second on the seeded 5,000 assets with two ratings, pairs and ranges included.
- The specification sheet round trip: download, edit, upload, values land, bad rows reported.
- On a copy of EGA and MEG after the migration, the technician seat count is unchanged.

## Designer's calls (for the owner to check)

1. **Field changes:** `IsSpecification`, `Unit`, `Min`, `Max`, `LabelAr` and `StarterKey` on custom fields.
2. **Starter ratings** for the seven kinds beyond the motor (section 2).
3. **Shared starter keys:** the same rating across starters and categories is one field.
4. **Units:** the template unit wins, converted values have three significant figures, and unknown units aren't converted.
5. **Pairs and ranges (owner):** up to three values in a pair. Search matches any value, or any overlap of a range. The mains-frequency setting defaults to 50 Hz.
6. **Tick rules:** unsure values and values that differ from the current ones are shown but not ticked.
7. **Brands:** a reading's new brand or model is added to the lists and linked at save, whoever saves, because the start-up reconcile would add it anyway (reviewer's finding).
8. **Discard deletes the photos.** Readings untouched for 30 days are discarded.
9. **One background path** for web and phone readings, with up to three retries.
10. **Claude only transcribes.** The server converts, checks ranges and matches lists.
11. **Permission:** `assets.nameplate` in the Technician and Maintenance Manager roles, including existing roles of those names.
12. **Allowance default:** 2,000 readings a month per organization. Cost estimated at 3–5 US cents per reading.
13. **In-app notice** when a reading is ready, not a push notification.
14. **Compare:** one category, up to six assets, web only.
15. **The specification sheet** updates assets and never creates them. "-" clears a value.
16. **The acceptance bar:** brand and model right on 18 of 20 real plates, and no wrong value marked clear.
17. **Whose reading:** anyone who may record nameplates on the asset can check and save a waiting reading, on the web too. Only the presser or an `assets.edit` user can discard it.

## Left to the builder

- Endpoint names and DTO shapes; whether readings live in a new `NameplateEndpoints.cs`.
- How the queue carries up to three photos for one reading: one change with several files, or photo changes followed by a read change.
- The SQL for the specification filter (a mapped `JSON_VALUE`/`TRY_CAST` function or raw SQL), as long as it handles pairs and ranges and meets the one-second bar. If reading the JSON directly can't meet the bar, stop and ask the owner before adding a search copy (approach C).
- Whether the readings lock shares the AI allowance lock or has its own.
- The exact instructions and schema text, and the effort level, first set on the fake answers and then settled in the tuning pass on Demo Suit.
- How the review screen looks in Mantine, keeping "Check" and "was → plate" clearly different and readable right to left.
- The Arabic labels of the starters, checked by the owner before release.
- Any change to these calls found during the build goes in the decisions log (`00 Development/CMX 0.32.0 decisions made during the build.md` in Drive `01 CMMS/1000 CMX`).
