# Roadmap

Built in the order the business depends on it. Each module ships with API, UI, permissions, tests and its part of the 4CSQL importer.

| # | Module | 4CSQL source | Highlights |
|---|---|---|---|
| ✅ 1 | Platform | employees_accessibility, keyvalue, relable, tblFeatures | Organizations, users, roles/permissions, audit, files, terminology |
| ✅ 2 | Locations | site, department, location, Area/DetailedArea | Unlimited-depth tree, moves, notes to technician |
| ✅ 3 | Assets | assets, assetcategories, sibling, assetstransfer | Components, custom fields, warranty, transfers, photos, export |
| ✅ 4 | People & trades | employees, worktrade, EmployeeWorkTrades, Course/EmployeeTrainings | Technicians vs. users, trades, labour rates, skills/certifications |
| ✅ 5 | Work requests | worequest, workrequeststatus | Triage, approve → work order, duplicate/warranty check. Next: public request portal (QR code per asset/location), email notifications |
| ✅ 6 | Work orders | workorders, workorderlabor, direct, issue, WOStatusAudit, jobtask, failurecause | Status workflow, labour, other costs, tasks, failure codes, completion details, activity. Parts issued from stores (with Inventory). Next: print/PDF, customer rating |
| ✅ 7 | Preventive maintenance | pmschedule, pmmeters, pmchecklist, readings, pmgenerate | All 5 legacy time-based types + incremental/threshold meters (whichever-first), multiple PM, checklists, preview/generate, auto-generation with lead time, forecast. PM materials (0.3.0) and the planning board (0.5.0) done. Next: "meter reading after PM" on closing |
| ✅ 8 | Inventory | stockcode, stockcode_levels, substore, receive/issue/return/adjustment, stock_alternative | Multi-store stock with bins and min / re-order / max, alternates, shelf-life batches, receive/issue/return/adjust/transfer, stock take, moving average cost, parts on work orders. Next: reservations for planned work, PM materials, barcode labels, cost centres |
| ✅ 9 | Purchasing | purchase_req_master/details, suppliers, currency_rate, payment_term, ship_via | Draft → approval (per-user limits) → PO → partial/complete receipt, multi-currency, re-order proposal → draft POs per supplier, service lines charged to work orders, printable PO. Next: emailing POs to suppliers, invoice matching, multi-level approval |
| ✅ 10 | Reports & KPIs | reportdb (82 reports) | 14 reports: backlog, throughput, PM compliance, labour, MTBF/MTTR/availability, failure Pareto, costs by asset/site/category/type/trade/month, asset register, stock valuation, re-order, consumption, dormant stock, supplier spend & on-time delivery, open POs. Next: scheduled e-mailing, dashboards per role, the remaining legacy reports by demand |
| 11 | Mobile & offline | — | Installable technician app, offline WOs, barcode/QR scan, photos, signatures |
| 12 | Integrations | SPOC, Dynamics GP | REST API keys & webhooks, alarm → work order, ERP export |
| ✅ 13 | Languages | ObjectCaptions (12 languages) | Arabic with right-to-left screens (0.6.0): per-person language with an organization default, Arabic server messages, reports and e-mails. Next: other languages from the existing caption tables |
| ✅ 14 | Permits and lock-out | | Hazard library, isolation points, safety plans on templates and assets, permits to work with gas tests and signatures, lock-out on the phone, one start gate, permit board, AI suggestions (0.40.0, see [PERMITS_AND_LOCKOUT.md](PERMITS_AND_LOCKOUT.md)) |
| ✅ 15 | Qualifications, crews and tools | Course/EmployeeTrainings | Licences, certificates and training with expiry and reminders, checked when people are put on work and on permits, team leads and crew types, adding a team to a job, crew hours, tools lent from the crib by the hour with charges and overdue alerts, planned tools with shortage warnings (0.41.0, see [QUALIFICATIONS_CREWS_AND_TOOLS.md](QUALIFICATIONS_CREWS_AND_TOOLS.md)) |
| ✅ 16 | Maps and location-based work | | Positions on sites, locations and assets with inheritance, a map page with assets, work and permits layers, giving the jobs in an area to a person or crew, reporting a problem from the map, linear assets with chainage and a strip along the line, the phone's map, nearest job, walking order, directions and check-in, positions in import files, and a phones and devices page (0.42.0, see [MAPS.md](MAPS.md)) |
| ✅ 17 | 4CSQL shadow sync | the live 4CSQL database (every table the importer reads) | A client keeps working in 4CSQL while CMX copies its live database every night over a private network with a read-only login, mirrors changes and deletions with a removal guard, compares counts per kind, and stays look-only (phone included) until switch day; a practice copy that sends nothing; Final sync and Go live end it (0.45.0, see [SHADOW_SYNC.md](SHADOW_SYNC.md)) |

Workflows are checked against the *4CSQL User's Guide* (251 pages) so that existing customers find the same concepts:
work request → generate work order, notes to technician (asset + location), warranty/contract alert, assignment to employees
or contractors, labour with overtime, direct issues with PO reference, closing with actual dates, cause / action / prevention,
failure code and downtime, re-opening, and full status-change tracking.
