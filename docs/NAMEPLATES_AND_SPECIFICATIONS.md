# Nameplates and specifications (0.32.0)

An asset's ratings (power, voltage, speed, flow and so on) are printed on its nameplate. CMX now keeps them as proper
**specification fields** with units, so engineers can search and compare assets by rating. A technician can photograph the plate
and let the AI assistant propose the values. The technician checks them and taps Save.

This page has two step-by-step guides, then the details:

- [Read a nameplate (for technicians)](#read-a-nameplate-for-technicians)
- [Set up specifications (for administrators)](#set-up-specifications-for-administrators)
- [Finding and comparing assets by rating](#finding-and-comparing-assets-by-rating)
- [Specification sheet in Excel](#specification-sheet-in-excel)
- [How readings and ratings behave](#how-readings-and-ratings-behave)
- [Readings allowance and settings](#readings-allowance-and-settings)
- [What is sent to Anthropic](#what-is-sent-to-anthropic)

## What is on and off

- **Specification fields, the starter templates, the filter, compare and the specification sheet** work for everyone. They don't
  use AI.
- **Reading a nameplate** is **off by default**. It works only for an organization that has switched the AI assistant on and has a
  *nameplate readings a month* limit above 0 (see [Readings allowance and settings](#readings-allowance-and-settings)). Without
  both, the **Read nameplate** button is not shown.
- **Nothing runs on its own.** A reading starts only when a person presses the button, and nothing is saved to the asset until a
  person taps Save.

## Who may do what

| You can | You need |
|---|---|
| Read a nameplate, check it and save it | *Edit assets* or *Record nameplates* |
| Discard a reading | The person who pressed it, or *Edit assets* |
| Set up templates, specification fields and the readings limit | *Manage settings* |
| Filter and compare assets | *View assets* |
| Download and upload the specification sheet | *Manage settings* (as for every import sheet) |

**Record nameplates** is a new permission in the *Assets* group. It lets a person start readings and save them: brand, model,
serial number, specification values, "Also on the plate" and the nameplate photos. It allows nothing else on the asset. New
organizations give it to the Technician and Maintenance Manager roles. On upgrade, existing roles with those two names get it. A
technician who has it stays on a **technician seat**, because it is part of the Technician role's own permissions. Site limits
apply as on the asset itself: you can only read plates of assets you can see.

The permission's name stays in English in Arabic screens, like every other permission name.

## Read a nameplate (for technicians)

You need a phone (or the web) and an asset whose plate you can see. The organization must have the AI assistant on, and readings
available.

### On the phone

1. Open the job's asset, or scan the asset's QR label so its place page opens. Tap **Read nameplate**.
2. Take 1 to 3 photos with **Take photo**, or pick photos already on the phone. Fill the frame with the plate and avoid glare. Use
   one photo of the whole plate, and close-ups if the text is small. The phone shrinks each photo to 1600 px.
3. Tap **Read the photos**. The screen shows **Reading…**. This can take up to a minute, and you can leave the screen. When it is
   ready you get a notice, "Nameplate for P-101 is ready to check".
4. Open it (the notice, or **Nameplates to check** on *My jobs*). Check each row against the photo, then tap **Save ticked
   values**.

**No signal?** Take the photos anyway. They wait on the phone ("Will read when you're back online") and are read when the phone
reaches the server. The result then comes to the phone with its next refresh, and you can check and save it offline. The save
waits on the phone like any other change and is sent when there is a signal.

The phone's copy of its changes is on the **Sync** page. A save the server refuses (for example, a bad value) shows there as
"Not accepted" with the reason. Try it again or discard it.

**If a reading failed.** The reading shows why, with **Try again**, **Discard** and **Take new photos**. Try again counts as
another press and belongs to you. Discard deletes the reading and its photos.

### On the web

Open the asset. In **Specifications**, press **Read nameplate**. Drop or choose 1 to 3 photos (JPEG, PNG or WebP, up to 10 MB each)
and press **Read the photos**. Like the phone, the web shrinks each photo to 1600 px before sending it. You can close the window. A
notice appears when the reading is ready.

A reading belongs to the asset, not only to the person who pressed. Someone who started it on the phone can finish it on the
web, and the reverse. If a reading is waiting, the asset page says **A nameplate reading is waiting to be checked** with **Check
now**. If it failed, it says **A nameplate reading couldn't be read** with **Open**. If the AI assistant is switched off after
the reading was made, the waiting reading can still be checked and saved. Starting a new one and **Try again** need AI on.

### The review screen

The photos are at the top (tap to zoom). Below, one row each for **Brand**, **Model**, **Serial number**, each specification of
the asset's category, and **Also on the plate**. Each row has a tick. Only ticked rows are saved.

| What the row says | What it means | Ticked? |
|---|---|---|
| The value | The field was empty and the plate was clear | Yes |
| The value, marked **Check** | Not clear on the photo. Compare with the plate | No |
| **was 15 → plate 18.5** | The asset has a different value now | No |
| **20 hp → 14.9 kW** | The plate's unit was converted to the field's unit | As in the rows above |
| **outside the usual range** | The value is outside the field's Min and Max | As in the rows above |
| **Now 14.9, same as the plate** | Nothing to save | No tick needed |
| **Not on the plate** | The plate didn't show it | No tick needed |
| **New brand: WEG**, **New model: …** | Not in your lists yet. Saving adds it and links the asset | By the rules above |

Rules worth knowing:

- **Editing a value ticks it.** You can correct any value in place.
- **A number without its unit is never ticked.** If the plate shows "20" and the field is in kW, CMX can't tell hp from kW, so
  the number is shown as **Check** and left for you.
- **A plate with 50 Hz and 60 Hz columns.** Values come from the column of your organization's mains frequency. A value from the
  other column is never used, even when it is the only one found. It goes to **Also on the plate**.
- **A model is ticked only when its brand will be right after saving.** That is when the brand is the same, or new and ticked, or
  the plate shows no brand and the model belongs to the asset's own brand.
- **Dates and yes/no fields are never filled from a plate.** What the plate says about them goes to **Also on the plate**.
- **A unit CMX doesn't know isn't converted.** The field stays empty and the plate's wording goes to **Also on the plate**.
- **Also on the plate** has its own tick and starts ticked. The proposal is the asset's current text plus any new lines from the
  plate, so saving only adds lines. Untick it to leave the asset's text exactly as it is. Editing the text ticks it.
- **Changed since the reading.** A reading can wait up to 30 days. If someone has changed a value on the asset since the plate was
  read, saving that value is refused with "Changed since the reading: now …", and nothing is saved. Untick that row and save
  the rest. **Also on the plate** works the same way when a line was added to the asset's text after the reading.
- **A serial number** can't be cleared on a serialised part, and can't be one that another unit of the same part already uses. This
  is the same rule as on the asset form.

Saving writes one change to the asset, recorded in the activity log. The photos stay on the asset as its **nameplate photos**. The
first photo of the latest saved reading is the one shown in **Specifications**.

**Discard** deletes the reading and its photos. Nothing is saved to the asset.

A reading nobody saves or discards in **30 days** is discarded, and its photos are removed.

## Set up specifications (for administrators)

### 1. Switch readings on (only if you want them)

You can skip this part and still use templates, filter, compare and the sheet.

1. Settings › Organization › **AI assistant**: tick **Use the AI assistant**. The section says *AI isn't set up on this server*
   until cworks has set up the connection.
2. In the same section, **Nameplate readings a month**: empty uses the server's ceiling (2,000 a month), a number sets your own
   limit, **0** turns readings off. This allowance is separate from the shared **Monthly limit** of AI actions. Readings never use
   the shared one, and the other AI features never use readings.
3. Settings › Organization, **Mains frequency**: **50 Hz** or **60 Hz** (50 unless you change it). It decides which column is
   used when a plate lists both.
4. Give people *Record nameplates* where you want technicians to read plates (Settings › Roles). It is already in the Technician
   and Maintenance Manager roles.

### 2. Attach a specification template to a category

Settings › **Custom fields** › **Add specification template**.

1. Choose a **Template**, one of the eight below.
2. Pick one or more **Asset categories** (at least one).
3. Under **Ratings to include**, untick any rating you don't want.
4. Press **Attach**. CMX says how many fields were created and how many already existed ("Template attached: 6 new, 2 reused").

The eight starters, each in English and Arabic:

| Starter | Ratings |
|---|---|
| Electric motor | Power (kW), Voltage (V), Current (A), Speed (rpm), Frequency (Hz), IP rating, Insulation class (A, B, E, F, H), Frame size |
| Centrifugal pump | Flow (m³/h), Head (m), Speed (rpm), Power (kW), Impeller diameter (mm), Suction size (mm), Discharge size (mm), Maximum pressure (bar) |
| Air compressor | Free air delivery (m³/min), Working pressure (bar), Maximum pressure (bar), Power (kW), Voltage (V), Speed (rpm), Type (screw, piston, scroll, centrifugal), Receiver volume (L) |
| Fan or blower | Airflow (m³/h), Static pressure (Pa), Speed (rpm), Power (kW), Voltage (V), Impeller diameter (mm) |
| Gearbox | Ratio, Input speed (rpm), Output speed (rpm), Rated torque (N·m), Rated power (kW), Oil type, Oil volume (L), Mounting |
| Generator | Rated power (kVA), Rated power (kW), Voltage (V), Current (A), Frequency (Hz), Power factor, Speed (rpm), Phases (1, 3), Fuel (diesel, gas, petrol) |
| Transformer | Rated power (kVA), Primary voltage (V), Secondary voltage (V), Frequency (Hz), Vector group, Impedance (%), Cooling (ONAN, ONAF, AN, AF), Oil volume (L) |
| Conveyor | Belt width (mm), Length (m), Speed (m/s), Capacity (t/h), Drive power (kW), Belt type |

What attaching does:

- **It copies.** Each ticked rating becomes an ordinary custom field with its unit and Arabic label, for the categories you
  chose. Editing the field later never changes the starter, and the starter never changes your fields.
- **The same rating is one field.** Power in kW is the same field in the motor, pump and compressor starters. If it already
  exists, attaching **adds your categories to it** and doesn't make a second one. So "Power 15–22 kW" finds motors and pumps
  alike. It never overwrites a label, unit or list you have edited. If a field with the same key already exists and isn't from
  a starter, the new field gets "_2", "_3" and so on.
- **Detaching** a category (edit the field and remove the category) leaves the values in the assets' data, as when any custom
  field is removed.

A category with no template still gets **brand, model, serial number and Also on the plate** from a reading.

### 3. Adjust or add specification fields

In Settings › **Custom fields**, edit a field:

- **Specification** tick: marks the field as a rating. It then shows in the asset's **Specifications**, in readings, in the filter,
  in compare and in the specification sheet. You can tick it on any field you made.
- **Unit** (number fields): for example kW or bar. A known unit is saved in its standard form ("KW" becomes "kW"). Otherwise
  CMX keeps what you typed.
- **Min** and **Max** (number fields, optional): the usual range. A value outside it is allowed but marked "outside the usual
  0.37–315 kW" on the asset page, in compare and in the list.
- **Arabic label**: shown in Arabic screens (any custom field can have one).
- **Show as column in asset list**: puts the rating in the asset list's columns, with its unit in the header.

The asset form shows each specification's unit after the box, and **Also on the plate** as a text box people can edit.

### 4. Brands and models from readings

The brand and model on a plate are matched with your lists (Settings › Brands and models). See
[LISTS_GROUPS_AND_NUMBERING.md](LISTS_GROUPS_AND_NUMBERING.md#brands-added-from-nameplate-readings-0320).

### 5. Check it

Attach the motor template to one category, open an asset in it, and fill a rating by hand (for example 15 kW). Open the asset
list, pick the category and use **Ratings** (below). If you have readings on, read one plate and check the review screen.

## Finding and comparing assets by rating

### The filter

On the asset list, choose a **Category** first. Then **Ratings** opens (it is disabled until a category is chosen, and says so):

1. **Add a rating** and pick one of the category's specification fields.
2. A number takes **From** and **To**, in the field's unit. A list takes one or more choices. Text takes **Contains**.
3. Add up to 4 ratings. All of them must match.

Numbers can match single values, pairs and ranges. A value is found when **any of its values falls in your range**, or when its
**range overlaps** yours. So "Voltage 380–415 V" finds an asset printed "400/690 V" and one printed "380–415 V". A value that isn't a
number is ignored by number filters. The filter is saved with saved list views like any other filter, and the list's export
follows it.

- A filter on a field that isn't a specification field (a deleted field, or an ordinary custom field) matches **no assets**. It is
  never quietly dropped.
- A filter value CMX can't read (nonsense, or a *From* bigger than *To*) is refused with a message, in the list and in the export.
  It is not ignored.

**Sorting** by a specification sorts by the first value of a pair or the lower end of a range. Empty values and values that aren't
numbers go last, in either direction. Ties go by asset number.

### Compare

Select **2 to 6 assets of one category** in the list and press **Compare**. The page shows brand, model, serial number, every
specification with its unit, **Also on the plate** and the nameplate photo, side by side. Rows that differ are marked, and **Show
differences only** hides the rest. The button says why when it can't compare: fewer than 2 selected, more than 6, or assets of
different categories. Compare is on the web only.

## Specification sheet in Excel

Settings › **Import** › **Specification sheet**: choose a category and press **Download specification sheet**. The workbook has:

- asset number and asset name (for reference only);
- brand, model and serial number;
- one column per specification field, with the unit in the header ("Power (kW)");
- **Also on the plate**.

It is filled with the category's assets and their current values, so it works as an update sheet. Upload it with the other
import sheets (it runs as a background import). The rules:

- Rows are matched by **asset number**. The sheet never creates assets.
- A number cell is in the header's unit. You can also write a known unit ("20 hp"), and it is converted. A pair ("400/690") and
  a range ("380-415" or "380–415") are accepted.
- A list cell must be one of the options.
- Brand and model are matched exactly as in the asset sheet, and brands and models are added to the lists the same way.
- An **empty cell leaves the value as it is**. A single **-** clears it.
- A value outside the field's usual range **is saved**, and the import's notes list it: the asset number, the field, the value and
  the usual range. The row still counts as changed.
- A value for a field that doesn't apply to the asset's category is refused with "… doesn't apply to this asset's category."
  Fields that apply to every category are saved.
- Rows that can't be placed are reported with the reason: unknown asset number or a bad value.

## How readings and ratings behave

**Ratings.** A number rating holds one value, a **pair** (up to three values, "400/690 V") or a **range** ("380–415 V"). You type
them as `15`, `400/690` or `380-415`. In the asset list, print layouts and the work order print they show as "14.9 kW",
"400/690 V" and "380–415 V".

**Units CMX knows**, by quantity:

- power: kW, W, MW, hp, PS; apparent power: kVA, MVA;
- voltage: V, kV; current: A; frequency: Hz; speed: rpm (also 1/min, r/min);
- flow: m³/h, m³/min, L/s, L/min, gpm; pressure: bar, kPa, MPa, Pa, psi;
- length: m, mm, ft, in; torque: N·m, kgf·m; temperature: °C, °F; volume: L, m³.

The field's unit always wins. A plate value in another known unit is converted and rounded to **three significant figures** (20 hp
becomes 14.9 kW). In a pair or range, each value is converted. A plate value too large to convert is treated as an unknown unit.
The plate's own wording stays in **Also on the plate**.

**Two frequency columns.** Export motors often print a 50 Hz and a 60 Hz column. Ratings come from the column of the
**Mains frequency** setting. The other column goes to **Also on the plate** ("60 Hz: 22 kW, 1760 rpm, 26 A"). A plate with one
column is read as it is.

**Brand and model matching.** CMX matches the plate's brand against your **active** brands, and its model against that brand's
models. It ignores case, spaces, punctuation and endings like "GmbH", "Ltd", "S.A." and "Co.".

- A match proposes the list entry.
- No match: the row says **New brand: WEG** (and the same for a model). Saving adds it to the list and links the asset, whoever
  saves.
- A brand that matches one you switched off is linked to that existing entry. It isn't duplicated and it isn't switched back on.
- A model saved without a brand goes under the asset's brand. If the asset has only maker text, that text becomes a list brand
  first. With no brand at all, saving is refused with "Choose a brand for this model."
- A brand chosen from the list must be one of your organization's.

**Photos.** At most 3 per reading, JPEG, PNG or WebP (checked from the file itself, not its name). The phone and the web both
shrink each photo to 1600 px, JPEG 85 %, before sending it, so it stays well under Claude's 5 MB image limit. The server takes up
to 10 MB a photo (from an API key, for example). They are attachments on the asset and follow the asset's visibility. Until a
reading is saved they are hidden from the asset's attachments.

**When Claude doesn't answer.** CMX waits 30 seconds, 2 minutes, then 8 minutes, trying again after each wait. If there is still no
answer, the reading fails with "The AI assistant didn't answer". A reading stuck in **Reading** for 10 minutes goes back to the
queue. A reading that never reached Claude doesn't count against the allowance.

**When Claude's API refuses the photos.** If the API refuses the request itself (for example, a photo over its size limit sent
from an API key), trying again would get the same answer. The reading fails at once with "These photos couldn't be sent to the AI
assistant. Take new photos and read the nameplate again." It doesn't count against the allowance. Discard it and read the plate
with new photos.

**Sending twice.** If the phone sends the same reading twice, CMX makes one. If the reading was already saved or discarded, the
phone is told so.

**Anonymising a person who left** includes the name of whoever pressed **Read nameplate**.

**The activity log** records each save as one change to the asset: the values that actually landed. What Claude read from the plate
is not copied into the log.

## Readings allowance and settings

- **One reading** is one press of **Read nameplate** (up to 3 photos) that reaches Claude, a refusal included.
- **Pools.** Readings count only against the readings allowance. Every other AI feature counts only against the shared allowance
  (300 unless the server says otherwise). Neither touches the other.
- **Ceiling and limit.** The server's `Ai__NameplateCeiling` (default 2,000 a month per organization; stack parameter
  `AiNameplateCeiling`) is the most any organization may use. The organization's **Nameplate readings a month** can be lower.
  Empty means the ceiling, and 0 means off. The month runs in the organization's time zone.
- **When used up**, the button says "This month's nameplate readings are used up. They renew on …".
- **The phone and the allowance.** The phone can send photos even when readings are off or used up, because the allowance can
  change before it reconnects. The check comes when the reading is sent to be read, and refuses it with the usual message. Photos
  that are never read are cleared by the 30-day clean-up.
- **Settings › AI usage** shows readings on their own line ("Nameplate readings: 37 of 2,000 this month") with their cost. The
  usage chart and the call log still count every AI call, readings included, under the feature **Nameplate readings**.

| Setting | Default | What it does |
|---|---|---|
| `Ai__NameplateCeiling` | 2,000 | The most nameplate readings a month any organization may use. |
| Nameplate readings a month (Settings › Organization › AI assistant) | empty | The organization's own limit. Empty = ceiling, 0 = off. |
| Mains frequency (Settings › Organization) | 50 Hz | Which column of a two-column plate fills the ratings. |

The stack parameter is set at deploy. See [AI_ASSISTANT.md](AI_ASSISTANT.md#server-settings) for the other server settings.

## What is sent to Anthropic

Nameplate photos go to Anthropic **only when a person presses Read**, and only for an organization that has switched the AI
assistant on. With the readings, CMX sends the 1 to 3 photos and the keys, names and units of the asset's category's
specification fields (to say what to look for). It sends no people's names, e-mail addresses or phone numbers. Nothing is sent in the background, for
photos already on assets, or when someone only opens an asset. Anthropic's terms for the API are in
[AI_ASSISTANT.md](AI_ASSISTANT.md#what-is-sent).

Claude only transcribes what is printed. CMX itself does the unit conversion, the range marks, the list matching and the ticks.
Text printed on a plate is only ever a proposed value: it can't change anything without a person's tick.

Only a saved reading's photos stay: they become the asset's nameplate photos. Discarding a reading deletes its photos, and a
reading nobody saves or discards in 30 days is discarded the same way. What was read stays with the reading in the organization's
own database. Logs carry ids only, never photos or plate text.

## Not in this version

- Reading the free text people typed into custom fields in the past into specification fields.
- Specifications on parts (a part keeps its **Specification** text).
- Defect photo assessment, assessment of inspection photos, and finding a part from a photo. These are planned as a later
  "Photo inspections" release.
- Notifications on the phone when a reading is ready. The notice shows inside the app.
- Compare on the phone.
