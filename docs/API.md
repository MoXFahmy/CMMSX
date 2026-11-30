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
