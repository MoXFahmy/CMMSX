# CMX 0.29.6: picker fixes (design)

**Approved by the owner on 30 Nov 2026 ("ok").** This is a small change that closes the three items left open by 0.29.5 (see Drive "CMX 0.29.5 decisions made during the build.md"). Each fix is a new version, so these ship as **0.29.6**, and the client data import becomes **0.29.7**.

## Why

0.29.5 made site, location and asset one linked group. Three small rough edges remained. The owner wants them closed before the import work starts.

## The three fixes

1. **Forms: the chosen site can't be un-picked.**
   - Today the Mantine site box in form mode lets a person click the chosen site again, which empties it. The rules then clear the location and asset with no note.
   - Fix: in **form** mode the site box can be changed but not emptied, so `clearable` and `allowDeselect` are both off.
   - Filter mode is unchanged: its site box can be cleared.
2. **The asset's site is shown when the box isn't narrowed to a site.**
   - When the asset box has no site (no site chosen yet, or a picker that never narrows by site), each option's second line includes the site name.
   - With a location: "Cairo Production Plant › Main Building › Warehouse". With no location: "Cairo Production Plant".
   - A search hit with a parent: "in AST-00027 · Cairo Production Plant › Main Building › Warehouse".
   - When the box is narrowed to a site, the line stays as in 0.29.5: "Main Building › Warehouse" (or "in AST-00027 · Main Building › Warehouse").
   - The lookup already returns `siteName`, so there is no server change.
3. **Filters don't judge an asset before its place is known.**
   - Today, on a freshly opened link with an asset filter, the hook guesses the asset's place from the link until `/assets/{id}` answers. A location picked in that window can clear the asset with an untrue note.
   - Fix: in **filter** mode, while nothing knows the asset's place, the hook passes no asset to the rules. `placeChange` keeps an asset it cannot judge, so there is no clear and no note.
   - Once the asset's details arrive, it is judged normally.
   - **Form** mode keeps 0.29.5's rule R5 (place captured once). There the server check refuses a mismatch with a message.

## Approaches considered

- **Fix 1:**
  - Chosen: stop deselecting in forms.
  - Rejected: a note on deselect. An empty required site box is a dead end, and preventing it is simpler.
- **Fix 2:**
  - Chosen: show the site whenever the box isn't narrowed to a site.
  - Rejected: always showing the site. That adds noise when the site is already chosen.
  - Rejected: showing it only for search hits. Browsing without a site has the same ambiguity.
- **Fix 3:**
  - Chosen: don't judge an asset whose place is unknown (filters only).
  - Rejected: disabling the location box until the asset loads. It feels broken on a slow connection.
  - Rejected: waiting for the asset before showing the filters. That makes the whole row flicker.

## Not in scope

- No server change.
- No change to forms other than the site box.
- No change to the rules in `placeChange` themselves.

## Left to the builder

The names and placement of the small pure helpers, as long as each rule has its own test (the web tests have no DOM).
