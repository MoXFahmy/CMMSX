# AI assistant (0.15.0)

CMX can use Claude (Anthropic's AI) in six places: turning a technician's notes into the completion report, diagnosing
a fault from the asset's own history, (since 0.32.0) reading an asset's nameplate from photos, (since 0.38.0) explaining a stock level recommendation, and (since 0.39.0) drafting a category's failure modes and reading a maker's manual into proposed work templates. cworks holds one Claude key for the server and pays for it, so every use is counted
and capped.

## Turning it on

Settings › Organization › **AI assistant** (needs *Manage settings*):

- **Use the AI assistant** — off by default. While the server has no key, the section says *AI isn't set up on this
  server* and the switch can't be turned on.
- **Monthly limit** — AI actions a month for this organization. Empty means the server's ceiling (300 unless the server
  says otherwise); a higher number is refused. 0 means no AI.

One AI action is one press of *Fill with AI*, *Fill from notes*, *Diagnose*, *Run again*, *Explain* or (0.39.0) *AI draft* that reaches Claude, a refusal
included (a manual reading has its own allowance, below). A call that fails before Claude answers doesn't count. The month runs in the organization's time zone; when it
is used up, the buttons answer *This month's AI allowance (N) is used up. It renews on …*.

## AI report

**Phone.** On the completion sheet:

- The **microphone** next to *Work done* dictates in the app's language (Arabic or English) with the phone's own speech
  recognition; the audio never leaves the phone. Typing works as before. The microphone shows only in the Android app
  0.15.0 and later.
- **Fill with AI** (needs a connection) sends the notes and fills *Work done*, *Cause details*, the symptom, cause and
  remedy, marked *From AI — check before completing*. Codes come only from the organization's active lists.
- Suggested hours become a ticked **Log N h for me** and each suggested part a ticked **Use N × part** (parts come only from
  the job's planned parts and the asset's spare parts list; a part shows as a plain line when the person may not issue
  stock or there is no store for it). On completion the ticked ones are sent as the usual hours and part changes, so stock
  rules, offline sending and conflicts work as for any other change. Nothing is saved until the technician completes.
- Since 0.31.0 each code it fills shows how sure the AI was (high, medium or low), in the same three looks as the code
  suggestions. See *History and confidence* below.
- Offline, the notes stay on the sheet and *Fill with AI* says it needs a connection. Completing never depends on AI.

**Web.** The completion dialog's **Fill from notes** sends what is typed in *Work done* and fills work done, cause details
and the three codes (a symptom field joins the dialog). Suggested hours and parts are listed for the person to add
themselves.

### History and confidence (0.31.0)

The report no longer reads the notes alone. It also reads the work order's **past work on the asset**, so its codes follow
what this asset, this model or this kind of asset usually has:

- For symptom, cause and remedy, the five codes most often recorded in the nearest history that has enough jobs (the asset,
  then its model, its category, then the organization), with how many jobs each was on. Causes are counted among jobs with the
  symptom the work order already has, remedies among jobs with its cause.
- The codes of the asset's last three finished jobs.
- Only work the person pressing the button may see, as for any list. Never people's names.

It is told to prefer codes that fit both the notes and the history, and to follow the notes, with a lower confidence, when they
disagree.

Each code now comes back with a confidence: *Low*, *Medium* or *High* (none when the code is empty). It shows as a violet mark
on the field it filled, filled for high, outlined for medium and light for low, on the web and on the phone. A code it fills
is only a suggestion until the person completes the work, as before, and codes still come only from the organization's
active lists.

**Cost.** None of this changes how the allowance is used. It is still one press of *Fill with AI* or *Fill from notes*, counted
as before. The suggestion chips and the code check (see [FAILURE_ANALYSIS.md](FAILURE_ANALYSIS.md#suggestions-0310)) are worked
out by CMX itself, never by Claude, so nothing automatic spends the AI allowance: not completing work, not the code check, and
not the past 12 months check.

## Nameplate readings (0.32.0)

**Read nameplate** on an asset sends 1 to 3 photos of its plate to Claude, which transcribes what is printed: brand, model, serial
number, the values of the asset's specification fields, and other printed lines. CMX then does the unit conversions, range
marks, list matching and ticks itself. A person checks each value and taps Save. Nothing is saved without that tap. The guides
are in [NAMEPLATES_AND_SPECIFICATIONS.md](NAMEPLATES_AND_SPECIFICATIONS.md).

- **Images.** This is the first AI feature that sends images: the photos go to Claude as image blocks before the text. The other
  features still send no photos. Photos are JPEG, PNG or WebP, up to 3 per reading. The phone and the web both shrink each photo
  to 1600 px, JPEG 85 %, before it is sent (a few hundred KB), well under Claude's 5 MB image limit. The server takes up to 10 MB
  a photo from other callers.
- **Its own allowance.** Readings count against **Nameplate readings a month** (Settings › Organization › AI assistant), apart
  from the shared **Monthly limit**. Empty uses the server's ceiling `Ai__NameplateCeiling` (2,000 a month by default), a
  number sets your own limit, and 0 turns readings off. Readings never use the shared allowance, and *Fill with AI*, *Diagnose*
  and the other features never use the readings allowance. Readings also need **Use the AI assistant** switched on.
- **One reading is one press** that reaches Claude (up to 3 photos), a refusal included. A reading that never reached Claude
  doesn't count. A reading that gets no answer is tried again after 30 seconds, 2 minutes and 8 minutes, then fails with "The AI
  assistant didn't answer". A request Claude's API refuses outright (an answer in the 4xx range other than 408 and 429, such as a
  photo over its size limit) fails at once with "These photos couldn't be sent to the AI assistant. Take new photos and read the
  nameplate again.": the same photos would be refused again. It doesn't count either. The other AI features answer such a refusal
  as before ("didn't answer").
- **Started by a person only.** There are no automatic or batch readings, and photos already on assets are never read.
- **Usage.** Settings › AI usage shows a line "Nameplate readings: 37 of 2,000 this month" with its cost. The usage chart and the
  call log still show every AI call, readings included, under the feature **Nameplate readings**. The shared headline counts only
  the shared allowance.
- **Readings are off by default.** With the AI switch off, or the limit at 0, the **Read nameplate** button isn't shown. A
  reading already made can still be checked and saved with AI off.

## Stock level explanations (0.38.0)

**Explain** on a stock level recommendation (Inventory › Stock levels › Recommendations, in a row's page) asks Claude for at most three short
sentences on why the recommended levels are what they are. The guide is [STOCK_OPTIMISATION.md](STOCK_OPTIMISATION.md).

- **AI only explains.** The numbers are plain arithmetic worked out by CMX; the AI never sets or changes one. It is told to use only the
  numbers it is given and not to advise anything beyond the recommendation.
- **Who can ask.** Anyone with *View inventory* (*inventory.view*), when **Use the AI assistant** is on for the organization. Work-order
  permissions are not needed, so storekeepers can use it. With the switch off the button isn't shown, and the call answers 409 "The AI assistant is
  off for this organization."
- **One AI action.** It counts against the shared **Monthly limit** (not the readings allowance), and the over-limit message is the usual one.
  A level with no recommended numbers (kinds *New* and *Not enough history*) has nothing to explain and is refused without calling Claude.
- **Kept, per language.** The answer is stored on the recommendation and shown again, without calling Claude, until a recalculation changes the
  level's numbers, kind or service level. It is kept for one language at a time: asking in the other language makes a new answer.
- **What is sent.** This level's numbers (use a month, lead time and where it came from, class and service level, stock on hand, the current and
  recommended levels, the values and the stock-outs) and the "why" lines. Never people's names, e-mail addresses or phone numbers, and no photos or
  files. The call is logged under the feature **Stock levels**, with the part.

## Failure mode drafts and manual readings (0.39.0)

Two new uses, both on a category's failure modes page (Assets › Failure modes). The guide is [FMEA.md](FMEA.md).

- **AI draft** proposes up to 12 failure modes for a category, each with its ratings and the reason for them, the cause codes that fit and up to 3 tasks.
- **Read with AI** reads a PDF manual attached to the category and proposes up to 15 work templates with their steps and the **PDF page** each came from.

**AI only proposes.** Both write proposal rows only. Nothing becomes a failure mode, a rating, a link, a work template, a PM or an interval until a
person ticks the row and presses *Add ticked* (the AI never changes anything by itself). **The answers are in English only**; the translate button
(*Arabic drafts*) fills in the Arabic of a name or a step afterwards.

- **Two allowances.** A draft counts as one AI action against the shared **Monthly limit**, with the usual over-limit message; the button is disabled with
  the reason when the allowance is used up. A manual reading counts against a pool of its own, the **Manual readings a month** (Settings › Organization ›
  AI assistant): empty uses the server's ceiling `Ai__ManualCeiling` (20 a month by default), a number sets your own limit (never above the ceiling),
  and 0 turns readings off ("Manual readings are off for this organization."). Readings never use the shared allowance and drafts never use the readings
  allowance. Both need **Use the AI assistant** switched on. A reading that is queued but not yet answered counts for 15 minutes.
- **Long asks.** Both are too long for the normal 45 seconds, so they run in the background: the answer is **streamed** (up to 32,000 tokens), the whole
  call may take up to **600 seconds, for a draft as for a manual reading**, and the AI library's own retry is **off**. CMX tries again itself
  after 30 seconds, 2 minutes and 8 minutes, then fails the proposal with "The AI assistant didn't answer. Try again." and a **Try again** button (offered
  only for this failure). A reading that is still "working" after 15 minutes (the server restarted) goes back in the queue; the interrupted try counts.
  Every other AI feature keeps its 45 seconds, one retry and the usual call.
- **Cut-off answers.** When the AI stops because its answer ran out of room, CMX treats it as a **failure, for every AI feature**: the call is logged as
  failed with its tokens, **does not count** against the allowance, and the message is "The AI answer was too long and was cut off." (a manual
  reading says "The AI answer was cut off. Try again, or use a shorter part of the manual."). A cut-off nameplate reading fails at once as unreadable,
  with no retries.
- **Nothing usable.** An answer with nothing usable fails with "The AI assistant couldn't draft failure modes for this category." or "The AI assistant
  couldn't help with this manual."; one badly typed field in an otherwise good answer drops only that field. A category deleted before its draft or
  reading runs fails the same way, without retries.
- **The manual.** PDF only (by its type and its first bytes), up to **20 MB** and **600 pages**; a bigger manual is refused when it is uploaded, and a
  longer one fails with "The manual is too long to read in one go. Upload the maintenance chapter on its own." Pages are counted from the file's first page;
  a page outside the document is shown as "page ?" and never guessed. The whole PDF is sent: there is no page picking.
- **What is sent.** For a draft: the category's name and description, its specification field names and units, its number of assets, the commonest
  makes and models, the last 3 years of breakdowns on those assets as symptom/cause/remedy combinations with counts and downtime hours, your active
  cause codes (code and name) and the names of the modes the category already has. For a reading: the PDF, the category's name and the names of its
  existing templates. Never people's names, e-mail addresses or phone numbers, and no photos. A manual is sent only when a person presses **Read with
  AI**. The trust page says so.
- **Usage.** Settings › AI usage shows a line "Manual readings: 3 of 20 this month" with its cost; the usage chart and the call log show every call under
  **FMEA draft** and **Manual reading**. Each call also records its category as a plain id (not shown on the page): deleting a category never touches the log.
- **Retry and queue.** Drafts and readings run on separate lanes, one proposal each at a time per server. After "AI off", "used up" or "not set up",
  start a new draft or reading once AI is back.

## Safety plan suggestions (0.40.0)

**Suggest with AI** appears on an asset's **Safety** tab, a work template's **Safety** section and a work order's **Safety** tab (the guide is
[PERMITS_AND_LOCKOUT.md](PERMITS_AND_LOCKOUT.md)). It proposes up to 10 hazards, 10 isolation points and 3 permit types, each with a short reason (a
template gets hazards and permit types only: a template has no site, so no points).

- **AI only proposes.** Every row comes **unticked** and nothing is stored. A person ticks the rows and presses **Add ticked**, which saves
  them through the normal plan. A new isolation point becomes a point marked "AI suggested" with the next free code on the site (IP-001, IP-002...);
  rename it in Settings › Permits and safety. Pressing **Add ticked** again after a failure reuses the points already made. A competent person has to
  approve every row.
- Hazards and permit types are chosen only from your own lists (by code), so unknown ones are dropped. Points are either chosen from the site's
  existing points or described as new ones (where, energy, lock, how to check), each new place once. Run **Add the standard list** first so there is
  something to choose from.
- **Who:** the permission of the plan it is for: *Set up permit types, hazards, isolation points and safety plans* for an asset or template,
  *Edit work orders* for a work order. New points are proposed only to people who may also *Set up permit types...*, since adding one needs it. It
  counts as one AI action against the shared monthly limit, with the usual messages when AI is off or used up.
  The answers are in English; the translate button fills Arabic.
- **What is sent:** the asset's name, category, make, model, location path and specification values; the template's or work order's title, description
  and steps; your hazard and permit type lists (codes and English names); and up to 50 isolation points near the asset. Never people's names, e-mail
  addresses or phone numbers, and no photos or files. The call is logged under the feature **Safety plan**.

## AI diagnosis

**Diagnose** shows on a work order (needs *Execute work orders*) and in a request's panel (needs *Manage requests*) when the
record has an asset.

- The server picks the history: completed work orders on the asset first, then on assets of the same category (same
  manufacturer and model first), newest first, at most 40 — only work the person may see (site access applies). With fewer
  than three, CMX says the history is too thin without asking Claude (nothing is counted).
- Claude answers once: what is known, what was seen, the probable cause with a confidence (low, medium, high), and up to
  five actions ranked by relevance, each with why, parts (only parts used in that history) with quantities, estimated hours
  and the work orders it relied on. Work orders it cites are kept only if they were sent, and link to the work order.
- Each diagnosis is kept with who ran it and when; **Earlier diagnoses** lists older ones (a work order made from a request
  also lists the request's). **Run again** makes a new one. Everyone can give a thumbs up or down (one each, changeable);
  the counts show. These votes stay in CMX.
- **Add to planned parts** (work orders, needs *Edit work orders*) copies an action's parts onto the work order's planned
  parts with the usual rules; parts already planned are skipped.

## Usage

Settings › **AI usage** (needs *Manage settings*): this month's actions against the limit and the renewal date; the last 12
months (actions, and estimated cost in the tooltip); this month by feature and by person; and the call log — when, who,
feature, record, model, tokens, estimated cost in US dollars and result (answered, refused, failed, over the limit) — with
filters and export to Excel or CSV. The estimate uses the server's price table (Claude Opus 5.5: $4 / $20 per million input
/ output tokens, cache reads $0.20, cache writes $5).

## What is sent

Nothing is sent unless someone presses an AI button with the switch on. What is sent: the work's texts (title,
description, notes), codes, part names and numbers, quantities, hours, and the asset's category, manufacturer and model.
Never people's names, e-mail addresses or phone numbers, and no photos or files. For the report, the asset's past work
is added: the codes most used on it and on like assets, and the codes of its last three jobs.

The one exception is **Read nameplate** (0.32.0). It sends the 1 to 3 nameplate photos the person chose, with the keys, names and
units of the asset's specification fields. It sends them only when a person presses Read. No other photo, file or asset record
is sent, and the trust page says so.

**Read with AI** (0.39.0) is the second exception: it sends the one PDF manual the person chose, with the category's name and the names of its
existing templates, and only when a person presses it. The AI draft sends facts about a category (its fields, makes and models, breakdown counts and
cause codes), never a person's details.

Anthropic's terms for the API (privacy.claude.com, read 23 Nov 2026): inputs and outputs aren't used to train models and
are deleted within 30 days, except when flagged for a usage-policy breach or required by law.

## Server settings

| Setting | Default | What it does |
| --- | --- | --- |
| `Ai__ApiKey` | — | The Claude API key. Without it AI is off everywhere. |
| `Ai__MonthlyCeiling` | 300 | The most AI actions a month any organization may use. Lowering it applies at once. |
| `Ai__NameplateCeiling` | 2000 | The most nameplate readings a month any organization may use (0.32.0). A pool of its own, apart from the one above. |
| `Ai__ManualCeiling` | 20 | The most manual readings a month any organization may use (0.39.0). A pool of its own. There is no stack parameter for it: the default stands unless the server's settings say otherwise. |
| `Ai__Model` | `claude-opus-5-5` | The Claude model for all the features. |
| `Ai__InputPrice`, `Ai__OutputPrice`, `Ai__CacheReadPrice`, `Ai__CacheWritePrice` | 4, 20, 0.2, 5 | US dollars per million tokens, for the usage estimate. |
| `Ai__TimeoutSeconds` | 45 | How long one call may take. Keep it under CloudFront's 60-second origin limit. Not used by the two long asks of 0.39.0 (600 seconds each), which run in the background. |

Calls retry once at most on a network or server error (the two long asks of 0.39.0 are not retried by the library: CMX retries them itself); a refusal is re-served by Anthropic's default fallback model on
the same call.

### Setting up the key on AWS

The key lives in AWS Secrets Manager, like the push-notification key. You create the secret yourself; nobody types the key
anywhere else.

1. In the AWS console, region **eu-west-2**: Secrets Manager › *Store a new secret* › *Other type of secret* ›
   **Plaintext**, and paste your Claude API key as the whole value. Name it, for example, `cmms/anthropic-key`.
2. Copy the secret's ARN.
3. In the GitHub repository: Settings › Secrets and variables › Actions › **Variables** › add `CMMS_ANTHROPIC_SECRET_ARN`
   with that ARN.
4. Deploy again (push to main or run the deploy workflow). The stack gives the app read access to that secret only and
   hands it the key as `Ai__ApiKey`.
5. In CMX, Settings › Organization › AI assistant now offers the switch. Try one *Fill from notes* and check Settings › AI
   usage shows the call.

To change the ceiling, update the stack's `AiMonthlyCeiling` parameter (default 300). The readings ceiling is the stack's
`AiNameplateCeiling` parameter (default 2000); updating the stack is a deploy step.
