/**
 * The help capture's pure logic (spec §10, plan D14 and D21–D23, Task 8). No npm imports and no input or output: capture.mjs and
 * record-tiles.mjs do the work, and lib.test.mjs checks everything here (`node --test`, in Docker and in CI's infra job).
 */

/** The app as the capture browser sees it: the `capture` service shares the app container's network (D15). */
export const APP_ORIGIN = 'http://localhost:8080';
/** The instant the stack starts at (Exact values "Clock"); both manifests carry it. */
export const FROZEN_AT = '2026-05-12T07:00:00Z';
/** Exact values "Pictures": total ≤ 60 MB from 0.44.0 (E19; 20 MB at 0.43.0); a warning above 15 MB rewritten; a stop above 40 MB rewritten. */
export const TOTAL_BUDGET_MB = 60;
export const WARN_REWRITTEN_MB = 15;
export const STOP_REWRITTEN_MB = 40;
/** The keep rule: fewer than 0.2 % of the pixels changed (pixelmatch threshold 0.1) keeps the old picture. */
export const KEEP_RATIO = 0.002;
export const PIXEL_THRESHOLD = 0.1;
/** WebP quality 75, effort 6, no metadata, ≤ 150 KB; above, the next quality down, to 50. */
export const WEBP = { qualities: [75, 70, 65, 60, 55, 50], effort: 6, maxBytes: 150 * 1024 };
/** The speed probe's 12 queries (spec §10 "The run" 6, Task 8) and its limit (Exact values "Search": p95 ≤ 80 ms at 4× throttling). */
export const PROBE_QUERIES = ['work order', 'WO', 'loto', 'meter', 'maintenence', 'stock', 'اوامر العمل', 'امر عمل', 'قطع غيار', 'عداد', 'تصريح', 'مخزن'];
export const PROBE_LIMIT_MS = 80;

/** The four capture organizations (D22), each "Demo Suit", each owned by one worker. */
export const ORGS = ['en-1', 'en-2', 'ar-1', 'ar-2'];
export const orgLang = (org) => org.slice(0, 2);

/**
 * The five users of every organization (Exact values "Capture organizations"). `person` is the person record the user is linked to:
 * Ahmed Hassan T001 comes with the sample data; the others are made after it (B12). The requester has no person; the name is ours.
 */
export const USERS = {
  admin: { name: 'Nadia Farouk', role: 'Administrator', person: { code: 'A001', jobTitle: 'Maintenance administrator' } },
  engineer: { name: 'Samir Nabil', role: 'Maintenance Manager', person: { code: 'M001', jobTitle: 'Maintenance engineer' } },
  technician: { name: 'Ahmed Hassan', role: 'Technician', person: { code: 'T001', seeded: true } },
  storekeeper: { name: 'Karim Saleh', role: 'Store keeper', person: { code: 'S001', jobTitle: 'Store keeper', site: 'CAI' } },
  requester: { name: 'Hoda Mansour', role: 'Requester', person: null },
};
/** The custom role's name in each language (a role name is data: the Arabic organizations see it in Arabic). */
export const STORE_KEEPER_ROLE = { en: 'Store keeper', ar: 'أمين المخزن' };

/**
 * A user's sign-in address (carry-over 1, P21): `<name>@demo-suit-<n>.example`, n the organization's place in ORGS (1–4), so a picture
 * shows no worker key; `.example` as the fixture addresses (E30). It must be unique across the four organizations: the server keeps one
 * account per address in all organizations (Program.cs:39 RequireUniqueEmail; AppUser is not tenant-owned, Identity.cs:6), and sign-in
 * looks the address up before it knows the organization.
 */
export function emailFor(user, org) {
  return `${USERS[user].name.toLowerCase().replace(/\s+/g, '.')}@${domainFor(org)}`;
}

/**
 * The organization's own mail domain, `demo-suit-<n>.example` (Task 17): a `fill` writes it as `{domain}`, so a user a guide invites
 * (adm-users' `new.planner@{domain}`) is new in each of the four organizations, as user e-mail is unique across them (see emailFor).
 */
export function domainFor(org) {
  const n = ORGS.indexOf(org) + 1;
  if (n === 0) throw new Error(`${org} is not a capture organization.`);
  return `demo-suit-${n}.example`;
}

/** E13: what the desktop store guides need (Help 2, 0.44.0), on top of what the phone's receive and count routes need. */
const STORE_KEEPER_ADDS = ['inventory.view', 'inventory.manage', 'inventory.transact', 'purchasing.view', 'purchasing.create', 'purchasing.request',
  'purchasing.receive', 'suppliers.manage', 'reports.view', 'dashboard.view', 'locations.view', 'assets.view', 'workorders.view'];

/**
 * The Store keeper role (Task 8): the Technician role without doing or raising work, plus receiving, which the phone's receive route
 * checks (TechActions.cs:406 `po.receive`; TechEndpoints.cs:352 lists open purchase orders only with it). Counting needs
 * `inventory.transact` (TechActions.cs:450, TechEndpoints.cs:348) and the stock screen `workorders.view` (TechEndpoints.cs:365): both stay.
 * Help 2 adds E13's list for the desktop store guides. It never holds editing work, doing it or managing users, even when the organization's
 * Technician role does, so suggestedPath stays `storekeeper`.
 */
export function storeKeeperPermissions(technician) {
  const drop = new Set(['workorders.execute', 'workorders.create', 'workorders.edit', 'requests.create', 'users.manage']);
  return [...new Set([...technician.filter((p) => !drop.has(p)), ...STORE_KEEPER_ADDS])].sort();
}

/**
 * The settings PUT that setUpOrganization makes after the sample data (Exact values "Capture organizations", F17, E42): Africa/Cairo, the
 * organization's language, AI and maps on, and cycle counting on (the Demo Suit leaves it off, and InventoryPage.tsx then hides the Cycle
 * counts tab). The rest stays as read, the way InventorySettings.tsx saves: the whole settings object, read, changed and written back.
 */
export function organizationSettings(current, lang) {
  const s = current.settings;
  return {
    name: current.name,
    settings: {
      ...s, timeZone: 'Africa/Cairo', defaultLanguage: lang, aiEnabled: true, maps: { ...(s.maps ?? {}), on: true },
      inventory: { ...(s.inventory ?? {}), cycleCounting: true },
    },
  };
}

const SEMVER_RE = /^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$/;
/** The guide id rule (Exact values), as web/src/help/format.ts has it. */
export const GUIDE_ID_RE = /^[a-z]+(-[a-z0-9]+){1,5}$/;
const USAGE = 'Usage: scripts/help-shots.sh X.Y.Z [--only id[,id…]]';

/** `X.Y.Z [--only id[,id…]]` (help-shots.sh passes its arguments on). */
export function parseArgs(argv) {
  const [version, ...rest] = argv;
  if (!version || !SEMVER_RE.test(version)) return { error: `${USAGE}: the first argument must be a version like 0.43.0.` };
  if (rest.length === 0) return { version, only: null };
  if (rest[0] !== '--only' || rest.length !== 2) return { error: `${USAGE}: only --only and one list of guide ids may follow the version.` };
  const ids = rest[1].split(',');
  const bad = ids.find((id) => !GUIDE_ID_RE.test(id));
  if (bad !== undefined) return { error: `${USAGE}: '${bad}' is not a guide id.` };
  return { version, only: [...new Set(ids)] };
}

/** The 32-bit FNV-1a hash of a string's UTF-8 bytes. */
export function fnv1a(s) {
  let h = 0x811c9dc5;
  for (const b of new TextEncoder().encode(s)) {
    h ^= b;
    h = Math.imul(h, 0x01000193) >>> 0;
  }
  return h >>> 0;
}

/** Each guide goes to `<lang>-1` or `<lang>-2` by `fnv1a(id) % 2`, so it lands in the same organization every run (D22); lists in id order. */
export function splitWorkers(ids, lang) {
  const out = { [`${lang}-1`]: [], [`${lang}-2`]: [] };
  for (const id of [...new Set(ids)].sort()) out[`${lang}-${(fnv1a(id) % 2) + 1}`].push(id);
  return out;
}

/** The actions that can change data (D21), as web/src/help/format.ts `MUTATING` has them (a test keeps the two equal). */
export const MUTATING = ['click', 'fill', 'select', 'check', 'sign', 'scan', 'press'];
export const isMutating = (action) => MUTATING.includes(action[0]);
/** A guide changes data when any shot has a mutating action, or when it runs a script (which can do anything). */
export const guideMutates = (guide) => Boolean(guide.capture.script) || guide.capture.shots.some((s) => s.do.some(isMutating));

/**
 * When a wait on an anchor is over, from how many elements with it are visible: `wait` at exactly one, `gone` (Task 15 fix) at none, for a
 * tap whose result removes something (a dialog closed, a row gone) and so has no new anchor to wait for.
 */
export const waitOver = (action, visible) => (action === 'gone' ? visible === 0 : visible === 1);

/**
 * D21: a guide that changes data must have its records to itself. Each claim is a guide, the fixtures (or resolved record ids) it uses,
 * and whether it changes data; the answer is one message per pair of guides sharing a fixture where either changes data, sorted.
 */
export function claimCheck(claims) {
  const users = new Map();
  for (const c of claims) {
    for (const f of new Set(c.fixtures)) {
      if (!users.has(f)) users.set(f, new Map());
      const byGuide = users.get(f);
      byGuide.set(c.guide, (byGuide.get(c.guide) ?? false) || c.mutating);
    }
  }
  const out = [];
  for (const [f, byGuide] of users) {
    const guides = [...byGuide.keys()].sort();
    for (let i = 0; i < guides.length; i++) {
      for (let j = i + 1; j < guides.length; j++) {
        if (byGuide.get(guides[i]) || byGuide.get(guides[j]))
          out.push(`${guides[i]} and ${guides[j]} both use fixture ${f}; a guide that changes data needs its own records.`);
      }
    }
  }
  return out.sort();
}

const TOKEN_RE = /\{([a-zA-Z][a-zA-Z0-9_-]*)\}/g;

/** `{name}` → `values[name]`. An unknown name throws "Unknown fixture {name} in <owner>." (owner: the guide or fixture being filled). */
export function fillPath(template, values, owner = 'the guide') {
  return template.replace(TOKEN_RE, (_, name) => {
    if (!Object.prototype.hasOwnProperty.call(values, name)) throw new Error(`Unknown fixture {${name}} in ${owner}.`);
    return String(values[name]);
  });
}

/** True for `{ en, ar }` with two strings and nothing else (a bilingual value, D21). */
export const isBi = (v) =>
  typeof v === 'object' && v !== null && !Array.isArray(v) && Object.keys(v).sort().join() === 'ar,en' && typeof v.en === 'string' && typeof v.ar === 'string';

const getPath = (obj, path) => path.split('.').reduce((o, k) => (o !== null && typeof o === 'object' ? o[k] : undefined), obj);

/**
 * E41: the text in the guide's language, then each `[[key]]` replaced by the locale's label at that dot path. An unknown key, or one that
 * is not a label (a group of labels), throws "Unknown label a.b.c in <guide>.". `{email}` and other `{name}`s are left alone.
 */
export function resolveText(text, lang, locale, guide) {
  const picked = typeof text === 'string' ? text : text[lang];
  return picked.replace(/\[\[([a-zA-Z0-9_.-]+)\]\]/g, (_, key) => {
    const v = getPath(locale, key);
    if (typeof v !== 'string') throw new Error(`Unknown label ${key} in ${guide}.`);
    return v;
  });
}

/**
 * Anchor boxes in picture pixels (D23): each rect (CSS pixels, from the viewport's corner) clipped to the crop, measured from the crop's
 * top-left corner and scaled by the device pixel ratio. Edges are rounded, so neighbouring boxes never overlap by a rounding. A rect wholly
 * outside the crop throws "Anchor x is outside the picture.".
 */
export function boxesFor(rects, crop, dpr) {
  const out = {};
  for (const [anchor, r] of Object.entries(rects)) {
    const x0 = Math.max(r.x, crop.x);
    const y0 = Math.max(r.y, crop.y);
    const x1 = Math.min(r.x + r.width, crop.x + crop.width);
    const y1 = Math.min(r.y + r.height, crop.y + crop.height);
    if (x1 <= x0 || y1 <= y0) throw new Error(`Anchor ${anchor} is outside the picture.`);
    const left = Math.round((x0 - crop.x) * dpr);
    const top = Math.round((y0 - crop.y) * dpr);
    out[anchor] = [left, top, Math.round((x1 - crop.x) * dpr) - left, Math.round((y1 - crop.y) * dpr) - top];
  }
  return out;
}

/**
 * Picture fix 1 (M3, S13) and carry-over 7: of the fixed and sticky elements around an anchor (`barsAround` in capture.mjs), the bars that
 * stay on the screen, as `{ y, height, side, name }`. A bar is on top (one under a dialog's overlay is not), on the screen, lower than half
 * the screen, and at least half as wide as its box; a sticky one only while stuck to its box's top or bottom edge (`top` or `bottom` its CSS
 * offset, null for auto). The box is the screen, but for a sticky element inside a scroll box it is that box: a modal's sticky header stays
 * at the top of the modal's own scroll box, below the screen's top and, on the desktop, narrower than half the screen.
 * A sticky element covers only what scrolls in its own box, so one whose box does not hold the anchor (`inBox` false) is no bar to it
 * (0.44.0): a data table's header, sticky at the top of the table's own scroll area, never hides a tab above the table (asset-components).
 * `side` is the edge a sticky bar is stuck to ('top' or 'bottom'; null for a fixed bar), which freeBand uses: a table's header stuck to the
 * top of a table that starts in the screen's lower half still covers only what scrolls up under it (0.44.0 fix 1: asset-labels, wo-find).
 * `name` is the candidate's, for the message of a step that is not clear of them (null when it has none).
 * A candidate: `{ position, top, bottom, y, height, width, box: { top, bottom, width }, onTop, inBox, name }`, viewport CSS pixels.
 */
export function stayingBars(candidates, vh) {
  const near = (a, b) => Math.abs(a - b) <= 1;
  const out = [];
  for (const c of candidates) {
    if (!c.onTop || c.height <= 0 || c.height >= vh / 2 || c.y + c.height <= 0 || c.y >= vh || c.width < c.box.width / 2) continue;
    let side = null;
    if (c.position === 'sticky') {
      if (c.inBox === false) continue;
      if (c.top !== null && near(c.y, c.box.top + c.top)) side = 'top';
      else if (c.bottom !== null && near(c.box.bottom - (c.y + c.height), c.bottom)) side = 'bottom';
      else continue;
    }
    out.push({ y: c.y, height: c.height, side, name: c.name ?? null });
  }
  return out;
}

/**
 * Carry-over 7: a modal dialog (Mantine 8's Modal content is role="dialog" with aria-modal), and what shows one is open or closing: it or a
 * modal's or drawer's overlay. A Popover's dropdown (a menu, a date picker, a combobox list) is role="dialog" without aria-modal, so it is
 * never taken for a dialog that is closing.
 */
export const MODAL_DIALOG = '[role="dialog"][aria-modal="true"]';
export const OPEN_DIALOGS = `${MODAL_DIALOG}, .mantine-Modal-overlay, .mantine-Drawer-overlay`;

/**
 * Looks with `check` every `every` ms until it is true, at most `tries` waits, with a last look at the end: `{ done, ms }`, so a caller can
 * say what really happened (carry-over 7: dialogsGone said "waited 2000 ms" both when the dialog went and when it never did). `sleep` is
 * passed in, so the test needs no clock.
 */
export async function until(check, { tries, every, sleep }) {
  for (let i = 0; ; i++) {
    if (await check()) return { done: true, ms: i * every };
    if (i === tries) return { done: false, ms: i * every };
    await sleep(every);
  }
}

/** The line dialogsGone's outcome prints before a scroll: nothing when no dialog was closing. */
export function dialogWaitLine(label, { done, ms }) {
  if (!done) return `${label}: a dialog was still open after ${ms} ms; scrolling anyway.`;
  return ms > 0 ? `${label}: waited ${ms} ms for a closing dialog to go before scrolling.` : null;
}

/**
 * Waits until `read` gives the same mark on `looks` looks in a row after the first, `every` ms apart, at most `tries` looks: `{ still, ms }`.
 * layoutStill uses it (three looks 100 ms apart, at most 5 s) and says when the page never stood still (carry-over 7).
 */
export async function untilSteady(read, { tries, every, sleep, looks = 2 }) {
  let last = await read();
  let same = 0;
  let i = 0;
  for (; i < tries && same < looks; i++) {
    await sleep(every);
    const now = await read();
    same = now === last ? same + 1 : 0;
    last = now;
  }
  return { still: same >= looks, ms: i * every };
}

/**
 * Picture fix 1 (M3, S13, S15): the bars that stay on the screen while the page scrolls under them, such as the phone's header, its
 * Pause / Finish bar and its tabs. `bars` are their rects (viewport CSS pixels, y and height); a sticky one (`side`, from stayingBars)
 * closes the free band from the edge it is stuck to, any other from the top when its middle is in the screen's upper half, else from the
 * bottom. The band is the part of the screen a control can be seen in.
 */
export function freeBand(bars, vh) {
  let top = 0;
  let bottom = vh;
  for (const b of bars) {
    if (fromTop(b, vh)) top = Math.max(top, b.y + b.height);
    else bottom = Math.min(bottom, b.y);
  }
  return { top, bottom };
}

/** Whether a bar closes the free band from the top (freeBand). */
function fromTop(bar, vh) {
  return bar.side ? bar.side === 'top' : bar.y + bar.height / 2 < vh / 2;
}

/** The part of `rect` in the band (its y and height cut to it, x and width kept), or null when all of it is under the bars. */
export function clearOfBars(rect, band) {
  const y0 = Math.max(rect.y, band.top);
  const y1 = Math.min(rect.y + rect.height, band.bottom);
  return y1 > y0 ? { ...rect, y: y0, height: y1 - y0 } : null;
}

/**
 * The failure of a step whose anchor is not clear of the bars (stepRect; `label` is "<guide> step <n>"). It starts as it always did and
 * goes on with why (0.44.0 fix 1), so a run's report says what to fix: the bar the anchor is under, by name (barsAround), with where both
 * are; or, when no bar is to blame, that the anchor is below or above the screen (a `scroll` to it is missing). Viewport CSS pixels.
 */
export function notClearMessage(label, anchor, rect, bars, vh) {
  const at = (y, height) => `y ${Math.round(y)} to ${Math.round(y + height)}`;
  const head = `${label}: anchor ${anchor} is under a bar that stays on the screen; scroll to it first.`;
  if (rect.y >= vh) return `${head} No bar covers it: it is below the screen (${at(rect.y, rect.height)}; the screen ends at ${Math.round(vh)}).`;
  if (rect.y + rect.height <= 0) return `${head} No bar covers it: it is above the screen (${at(rect.y, rect.height)}).`;
  const band = freeBand(bars, vh);
  const top = rect.y + rect.height <= band.top;
  const edge = bars.filter((b) => fromTop(b, vh) === top && (top ? b.y + b.height === band.top : b.y === band.bottom));
  const under = edge.map((b) => `${b.name ?? 'a bar'} (${at(b.y, b.height)})`).join(' and ') || 'the bars';
  return `${head} It is at ${at(rect.y, rect.height)}, under ${under}; the free band is ${at(band.top, band.bottom - band.top)}.`;
}

/**
 * The `tab` action's choice (0.44.0 fix 1): 'tab' when one visible Mantine tab has the value, else 'segment' when one segmented control's
 * choice has it, else null, to look again. A tab list drawn once the page's data is in, or a dialog's control while the dialog opens, is
 * not there yet when the action before it returns (health-read, pm-calendars: "there is no tab").
 */
export function tabChoice(tabs, segments) {
  if (tabs === 1) return 'tab';
  if (segments === 1) return 'segment';
  return null;
}

/**
 * Where a click on a `select` anchor lands (Task 17 fix round 1): 'self' when the anchor, or something inside it, is the topmost element
 * at its centre; 'field' when its own Mantine field box (`.mantine-Input-input`) takes that point instead; 'off' when its centre is off
 * the screen; 'other' for anything else, such as a dialog still closing over it. A MultiSelect that is not searchable (Settings ›
 * Users › Roles) makes its input readonly and lets the box take the click that opens it, so Playwright's click on the input waits for
 * a point it never gets. Runs in the page (`loc.evaluate(lib.pointerTarget)`), so it uses only its argument.
 */
export function pointerTarget(el) {
  const r = el.getBoundingClientRect();
  const hit = el.ownerDocument.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2);
  if (!hit) return 'off';
  if (hit === el || el.contains(hit)) return 'self';
  const field = el.closest('.mantine-Input-input');
  return field && field !== el && field.contains(hit) ? 'field' : 'other';
}

/** The `tab` action's failure after waiting `ms`: none to choose, or more than one (tabChoice). */
export function noTabMessage(value, tabs, segments, ms) {
  const waited = `after ${ms / 1000} s`;
  if (tabs > 1) return `there are ${tabs} tabs ${value} on the screen ${waited}; there should be one`;
  if (segments > 1) return `there are ${segments} segmented choices ${value} ${waited}; there should be one`;
  return `there is no tab ${value} ${waited}`;
}

/**
 * How far the page scrolls down (negative: up) for `rect` to sit in the band with `margin` to spare: 0 when it does. A rect taller than
 * the band keeps its top edge in view: it is scrolled until its top is just below the top bars, never further.
 */
export function scrollIntoBand(rect, band, margin = 8) {
  const top = band.top + margin;
  const bottom = band.bottom - margin;
  if (rect.y < top) return rect.y - top;
  if (rect.y + rect.height > bottom) return Math.min(rect.y + rect.height - bottom, rect.y - top);
  return 0;
}

/**
 * The first half of the keep rule (D23): 'add' with no old picture, 'keep' when the raw sha256 (of the capture's RGBA, before WebP) is
 * equal, 'measure' when the size is the same and the pixels need comparing, 'rewrite' when the size changed.
 */
export function keepPlan(old, next) {
  if (!old) return 'add';
  if (old.raw === next.raw) return 'keep';
  return old.w === next.w && old.h === next.h ? 'measure' : 'rewrite';
}

/**
 * The keep rule (Exact values): keepPlan, then a measured picture keeps when fewer than 0.2 % of its pixels changed. `changedRatio` compares
 * like with like: the committed WebP decoded against the new capture encoded with the same WEBP ladder and decoded (encoder ringing is
 * then the same on both sides). It is null when it was not measured.
 */
export function keepDecision(old, next, changedRatio) {
  const p = keepPlan(old, next);
  if (p !== 'measure') return p;
  return changedRatio !== null && changedRatio < KEEP_RATIO ? 'keep' : 'rewrite';
}

export function budgetCheck({ rewrittenMB, totalMB, allowChurn }) {
  return { warn: rewrittenMB > WARN_REWRITTEN_MB, stop: rewrittenMB > STOP_REWRITTEN_MB && !allowChurn, over: totalMB > TOTAL_BUDGET_MB };
}

/** HELP_SHOTS_KEEP_GOING=1 (0.44.0): the line said when a guide fails and the run goes on; its message's first line (all of it at the end). */
export const keepGoingLine = (org, guide, message) => `${org}: ${guide} failed; going on. ${String(message).split('\n')[0]}`;

/**
 * HELP_SHOTS_KEEP_GOING=1 (0.44.0): every guide that failed, `{ org, guide, message }` in run order, as one text: grouped by organization
 * in the order they ran, a block per guide with its full message indented under it, so one run lists every faulty guide.
 */
export function keepGoingReport(failures) {
  const byOrg = new Map();
  for (const f of failures) byOrg.set(f.org, [...(byOrg.get(f.org) ?? []), f]);
  const lines = [`${failures.length} guide(s) failed in this keep-going run:`];
  for (const [org, list] of byOrg) {
    lines.push('', `${org} (${list.length}):`);
    for (const f of list) lines.push(`  ${f.guide}:`, ...String(f.message).split('\n').map((l) => `    ${l}`));
  }
  return lines.join('\n');
}

/**
 * D14: what the capture browser does with a request. The app's own requests go through, except the phone's background download of help
 * pictures (a fetch of /assets/help/, risk 1: it fills the picture cache and the Sync row's count differently from run to run); a picture
 * shown on a page is an image request and loads. The recorded map hosts are answered from tiles/. Everything else is aborted.
 */
export function requestRule(url, mapHosts, resourceType) {
  let u;
  try {
    u = new URL(url);
  } catch {
    return 'abort';
  }
  if (u.origin === APP_ORIGIN) return (resourceType === 'fetch' || resourceType === 'xhr') && u.pathname.startsWith('/assets/help/') ? 'abort' : 'app';
  return mapHosts.includes(u.origin) ? 'tile' : 'abort';
}

/** Every occurrence of every secret (and its URL-encoded form) replaced; every message the runner prints passes through this. */
export function redact(text, secrets) {
  let out = String(text);
  const forms = secrets.filter((s) => typeof s === 'string' && s.length > 0).flatMap((s) => [s, encodeURIComponent(s)]);
  for (const f of [...new Set(forms)].sort((a, b) => b.length - a.length)) out = out.split(f).join('[redacted]');
  return out;
}

/**
 * A run's password goes only into a password field (`input type=password`, which shows dots), so it can never be seen in a committed
 * picture. `text` is a `fill` action's text (a string or `{ en, ar }`); `fieldType` is the field's input type, or its tag name in lower case
 * for a textarea. The problem as a message, or null.
 */
export function passwordFillProblem(text, fieldType) {
  const parts = typeof text === 'string' ? [text] : isBi(text) ? [text.en, text.ar] : [];
  const wants = parts.some((p) => [...p.matchAll(TOKEN_RE)].some((m) => m[1] === 'password'));
  return wants && fieldType !== 'password' ? `{password} goes only into a password field; this field is ${fieldType}.` : null;
}

/** The failure for the page errors (uncaught exceptions in the app) seen during `label`, or null when there were none. */
export function pageErrorMessage(label, errors) {
  if (errors.length === 0) return null;
  return `${label}: the page failed: ${errors[0]}${errors.length > 1 ? ` (and ${errors.length - 1} more)` : ''}`;
}

/**
 * Whether a Mailpit search summary (`To: [{ Name, Address }]`) is addressed to `email`: one of its To addresses equals it, case aside.
 * Mailpit's `to:` search also finds addresses that merely contain the one asked for, so the runner takes only messages that pass this
 * (0.43.0): another organization's e-mail is never used.
 */
export function addressedTo(message, email) {
  const want = String(email ?? '').trim().toLowerCase();
  const to = Array.isArray(message?.To) ? message.To : [];
  return want.length > 0 && to.some((t) => typeof t?.Address === 'string' && t.Address.trim().toLowerCase() === want);
}

/** The map style compose.yml's Maps__StyleUrl names; record-tiles.mjs records it, and a capture without it stops (map guides need it). */
export const MAP_STYLE_URL = 'https://tiles.openfreemap.org/styles/liberty';
/** The recorded style under tiles/ (help-shots.sh checks this path before it builds anything). */
export const mapStyleFile = () => tilePath(MAP_STYLE_URL);
export const MAP_FILES_MISSING = 'Map files are missing: run scripts/help-shots/record-tiles.mjs first (see its header).';

/**
 * A raw YUV4MPEG2 video for Chromium's fake camera (`--use-file-for-fake-video-capture`): `frames` copies of one RGBA picture, 4:2:0,
 * BT.601 studio range. Alpha is laid over white. Width and height must be even.
 */
export function rgbaToY4m(rgba, w, h, frames) {
  if (w % 2 || h % 2) throw new Error('The fake camera picture needs an even width and height.');
  const px = (i) => {
    const a = rgba[i + 3] / 255;
    return [0, 1, 2].map((k) => (rgba[i + k] * a + 255 * (1 - a)) / 255);
  };
  const y = Buffer.alloc(w * h);
  const u = Buffer.alloc((w / 2) * (h / 2));
  const v = Buffer.alloc((w / 2) * (h / 2));
  for (let row = 0; row < h; row++) {
    for (let col = 0; col < w; col++) {
      const [r, g, b] = px((row * w + col) * 4);
      y[row * w + col] = Math.round(16 + 65.481 * r + 128.553 * g + 24.966 * b);
    }
  }
  for (let row = 0; row < h; row += 2) {
    for (let col = 0; col < w; col += 2) {
      let r = 0, g = 0, b = 0;
      for (const [dr, dc] of [[0, 0], [0, 1], [1, 0], [1, 1]]) {
        const [pr, pg, pb] = px(((row + dr) * w + col + dc) * 4);
        r += pr / 4; g += pg / 4; b += pb / 4;
      }
      const at = (row / 2) * (w / 2) + col / 2;
      u[at] = Math.round(128 - 37.797 * r - 74.203 * g + 112 * b);
      v[at] = Math.round(128 + 112 * r - 93.786 * g - 18.214 * b);
    }
  }
  const frame = Buffer.concat([Buffer.from('FRAME\n', 'latin1'), y, u, v]);
  return Buffer.concat([Buffer.from(`YUV4MPEG2 W${w} H${h} F30:1 C420\n`, 'latin1'), ...Array.from({ length: frames }, () => frame)]);
}

/**
 * A QR code (qrcode's `create(...).modules`: `size` and row-major `data`, 1 = dark) drawn black on white in a w × h RGBA picture: whole
 * pixels per module, as large as fits with the 4-module quiet zone on every side, centred.
 */
export function qrFrame(modules, w, h) {
  const scale = Math.max(1, Math.floor(Math.min(w, h) / (modules.size + 8)));
  const side = modules.size * scale;
  const ox = Math.floor((w - side) / 2);
  const oy = Math.floor((h - side) / 2);
  const out = new Uint8Array(w * h * 4).fill(255);
  for (let my = 0; my < modules.size; my++) {
    for (let mx = 0; mx < modules.size; mx++) {
      if (!modules.data[my * modules.size + mx]) continue;
      for (let dy = 0; dy < scale; dy++) {
        for (let dx = 0; dx < scale; dx++) {
          const i = ((oy + my * scale + dy) * w + ox + mx * scale + dx) * 4;
          out[i] = 0; out[i + 1] = 0; out[i + 2] = 0;
        }
      }
    }
  }
  return out;
}

/** The nearest-rank percentile (NaN for no values). */
export function percentile(values, p) {
  if (values.length === 0) return NaN;
  const sorted = [...values].sort((a, b) => a - b);
  return sorted[Math.min(sorted.length, Math.max(1, Math.ceil((p / 100) * sorted.length))) - 1];
}

// ---- fixtures (D21, D48; Task 8 "fixtures.json format")

/**
 * The fixture names a fixture refers to with `{name}`: in its lookup or create path, its body, its `where` values (plain or bilingual) and
 * each `then` step's post or put path, body and form. `{id}` in a `then` step is the record just made (or looked up), not a fixture.
 */
export function fixtureRefs(spec) {
  const out = new Set();
  const walk = (v) => {
    if (typeof v === 'string') for (const m of v.matchAll(TOKEN_RE)) out.add(m[1]);
    else if (Array.isArray(v)) v.forEach(walk);
    else if (v && typeof v === 'object') Object.values(v).forEach(walk);
  };
  walk([spec.lookup, spec.create, spec.body, spec.where]);
  for (const t of spec.then ?? []) {
    for (const m of `${t.post ?? ''} ${t.put ?? ''} ${JSON.stringify(t.body ?? {})} ${JSON.stringify(t.form ?? {})}`.matchAll(TOKEN_RE)) {
      if (m[1] !== 'id') out.add(m[1]);
    }
  }
  return out;
}

/** The order to resolve `needed` in: fixtures.json's order, with what a fixture refers to before it. Unknown names and circles throw. */
export function fixtureOrder(fixtures, needed) {
  for (const n of needed) if (!Object.prototype.hasOwnProperty.call(fixtures, n)) throw new Error(`Unknown fixture ${n}.`);
  const order = [];
  const state = new Map();
  const visit = (name, path) => {
    if (state.get(name) === 'done') return;
    if (state.get(name) === 'busy') throw new Error(`Fixtures ${[...path, name].join(', ')} refer to each other in a circle.`);
    state.set(name, 'busy');
    for (const dep of fixtureRefs(fixtures[name])) {
      if (!Object.prototype.hasOwnProperty.call(fixtures, dep)) throw new Error(`Unknown fixture {${dep}} in ${name}.`);
      visit(dep, [...path, name]);
    }
    state.set(name, 'done');
    order.push(name);
  };
  for (const name of Object.keys(fixtures)) if (needed.has(name)) visit(name, []);
  return order;
}

/** The list in an API answer: the answer itself, its `items` (a page), or the dot path `in` (e.g. "jobs" of /api/tech/bundle). */
export function listOf(answer, inPath) {
  const list = inPath ? getPath(answer, inPath) : Array.isArray(answer) ? answer : answer?.items;
  if (!Array.isArray(list)) throw new Error(`The answer is not a list${inPath ? ` at ${inPath}` : ''}.`);
  return list;
}

const COMPARE = { gt: (a, b) => a > b, gte: (a, b) => a >= b, lt: (a, b) => a < b, lte: (a, b) => a <= b, ne: (a, b) => a !== b };
const matches = (record, where = {}) => Object.entries(where).every(([path, want]) => {
  const have = getPath(record, path);
  if (want !== null && typeof want === 'object') return Object.entries(want).every(([op, b]) => COMPARE[op]?.(have, b) ?? false);
  return have === want;
});

/**
 * A lookup's record: the list in the API's own order (or sorted ascending by `sort`), filtered by `where` (field equality, or
 * `{ gt | gte | lt | lte | ne: value }`), then `pick`: "first" or a 1-based index (D48).
 */
export function pickRecord(list, { where, pick = 'first', sort } = {}, owner) {
  let rows = list.filter((r) => matches(r, where));
  if (sort) rows = [...rows].sort((a, b) => String(getPath(a, sort)).localeCompare(String(getPath(b, sort)), 'en', { numeric: true }));
  const n = pick === 'first' ? 1 : pick;
  if (!Number.isInteger(n) || n < 1) throw new Error(`Fixture ${owner}: pick is "first" or a number from 1.`);
  if (rows.length === 0) throw new Error(`Fixture ${owner}: no record matches.`);
  if (n > rows.length) throw new Error(`Fixture ${owner}: record ${n} asked for, ${rows.length} found.`);
  return rows[n - 1];
}

/**
 * The fixture's value from its record: `field` (default "id"), or `{ en, ar }` naming a field per organization language, where an empty
 * Arabic field falls back to the English one, as the app shows `NameAr` (E41).
 */
export function fieldValue(record, field = 'id', lang, owner) {
  const path = typeof field === 'string' ? field : field[lang];
  let v = getPath(record, path);
  if (typeof field !== 'string' && lang === 'ar' && (v === null || v === undefined || v === '')) v = getPath(record, field.en);
  if (v === null || v === undefined || typeof v === 'object') throw new Error(`Fixture ${owner}: the record has no ${typeof field === 'string' ? field : `${field.en}/${field.ar}`}.`);
  return String(v);
}

/** A fixture body or path for one organization: bilingual values by language, `{name}` filled in every string, the rest as it is. */
export function fillValue(value, lang, values, owner) {
  if (typeof value === 'string') return fillPath(value, values, owner);
  if (isBi(value)) return fillPath(value[lang], values, owner);
  if (Array.isArray(value)) return value.map((v) => fillValue(v, lang, values, owner));
  if (value !== null && typeof value === 'object') return Object.fromEntries(Object.entries(value).map(([k, v]) => [k, fillValue(v, lang, values, owner)]));
  return value;
}

/**
 * A lookup fixture's value from the API's answer (D48): `where` is filled first (bilingual values by language, `{name}` from the fixtures
 * already resolved, as strings), then the record is picked and its field read.
 */
export function lookupValue(answer, spec, lang, values, owner) {
  const where = spec.where === undefined ? undefined : fillValue(spec.where, lang, values, owner);
  const record = pickRecord(listOf(answer, spec.in), { where, pick: spec.pick, sort: spec.sort }, owner);
  return fieldValue(record, spec.field, lang, owner);
}

/**
 * The files a `then` step's form may send, by name (Task 15): `signature` is a 1×1 PNG, the picture a signature pad would send (the server
 * stores a signature as given and checks only that it is there).
 */
export const FORM_FILES = {
  signature: { name: 'signature.png', mimeType: 'image/png', base64: 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==' },
};

/**
 * A `then` step's multipart form (Task 15, the permit issue): each field filled like a body. `{ "file": name }` is one of FORM_FILES; any other
 * value that is not a string (a list, an object, a number) is sent as its JSON text.
 */
function formFields(form, lang, values, owner) {
  return Object.fromEntries(Object.entries(form).map(([k, raw]) => {
    if (raw !== null && typeof raw === 'object' && !Array.isArray(raw) && 'file' in raw) {
      if (Object.keys(raw).length !== 1 || !Object.prototype.hasOwnProperty.call(FORM_FILES, raw.file)) {
        throw new Error(`Fixture ${owner}: form field ${k} names no known file (${Object.keys(FORM_FILES).join(', ')}).`);
      }
      return [k, { file: raw.file }];
    }
    const v = fillValue(raw, lang, values, owner);
    return [k, typeof v === 'string' ? v : JSON.stringify(v)];
  }));
}

/**
 * A fixture's `then` steps for the record `id` (a create's new record, or a lookup's value): `{ method, path, body }` or, for a step with a
 * multipart `form`, `{ method, path, form }`; paths, bodies and forms filled (`{id}` and fixtures).
 */
export function thenCalls(spec, lang, values, id, owner) {
  return (spec.then ?? []).map((t) => {
    if (Boolean(t.post) === Boolean(t.put)) throw new Error(`Fixture ${owner}: each "then" needs "post" or "put", not both.`);
    if (t.body !== undefined && t.form !== undefined) throw new Error(`Fixture ${owner}: a "then" step sends a body or a form, not both.`);
    const v = { ...values, id };
    const call = { method: t.post ? 'POST' : 'PUT', path: fillValue(t.post ?? t.put, lang, v, owner) };
    return t.form !== undefined ? { ...call, form: formFields(t.form, lang, v, owner) } : { ...call, body: fillValue(t.body ?? {}, lang, v, owner) };
  });
}

/** A filled form as Playwright's `multipart` option: strings as they are, each `{ file }` as its name, type and bytes. */
export function multipartOf(form) {
  return Object.fromEntries(Object.entries(form).map(([k, v]) => {
    if (typeof v === 'string') return [k, v];
    const f = FORM_FILES[v.file];
    return [k, { name: f.name, mimeType: f.mimeType, buffer: Buffer.from(f.base64, 'base64') }];
  }));
}

/**
 * Task 8 "fixtures.json format": the shared lookups are for read-only guides only. A guide that changes data names only fixtures of its
 * own, `<guide-id>-<thing>`; its fixtures may still refer to shared ones (`{site-cai}` in a body). One message per wrong name, sorted.
 */
export function ownFixtureProblems(guides) {
  const out = [];
  for (const g of guides) {
    if (!g.mutating) continue;
    for (const f of new Set(g.fixtures)) {
      if (!f.startsWith(`${g.guide}-`)) out.push(`${g.guide} changes data, so it uses fixtures of its own (${g.guide}-…), not ${f}.`);
    }
  }
  return out.sort();
}

// ---- shots

/** The crop of a shot: its own, or the full phone screen, or the desktop's main area (Exact values "Pictures"). */
export const cropName = (shot, device) => shot.crop ?? (device === 'phone' ? 'page' : 'main');

/** A rect grown by `pad` CSS pixels on every side (the `region:` crop: the anchor's card plus 24 px, D37). */
export const padRect = (r, pad) => ({ x: r.x - pad, y: r.y - pad, width: r.width + 2 * pad, height: r.height + 2 * pad });

/** A crop rounded out to whole CSS pixels and cut to the viewport, so the picture's size is the same every run. */
export function roundCrop(r, viewport) {
  const x0 = Math.max(0, Math.floor(r.x));
  const y0 = Math.max(0, Math.floor(r.y));
  const x1 = Math.min(viewport.width, Math.ceil(r.x + r.width));
  const y1 = Math.min(viewport.height, Math.ceil(r.y + r.height));
  if (x1 <= x0 || y1 <= y0) throw new Error('The crop is outside the screen.');
  return { x: x0, y: y0, width: x1 - x0, height: y1 - y0 };
}

/** The anchors a shot's picture must show: each step (1-based) that names this shot and an anchor. */
export const stepAnchors = (guide, shotId) =>
  guide.steps.flatMap((s, i) => (s.shot === shotId && s.anchor ? [{ step: i + 1, anchor: s.anchor }] : []));

export const shotKey = (guideId, shotId) => `${guideId}/${shotId}`;
/** D23: `<device>/<guideId>/<shotId>.webp`, under `web/src/help/shots/<lang>/`. */
export const shotFile = (device, guideId, shotId) => `${device}/${guideId}/${shotId}.webp`;

/** A manifest as written: two-space JSON with the shots in key order and a final newline, so a run that changes nothing changes no byte. */
export function manifestText(m) {
  const shots = Object.fromEntries(Object.keys(m.shots).sort().map((k) => [k, m.shots[k]]));
  return `${JSON.stringify({ version: m.version, frozenAt: m.frozenAt, shots }, null, 2)}\n`;
}

/** The manifest keys a run removes: a full run (scope null) every key it did not make; `--only` only those of its guides (D34). */
export function staleKeys(oldShots, made, scope) {
  return Object.keys(oldShots).filter((k) => !made.has(k) && (scope === null || scope.includes(k.split('/')[0]))).sort();
}

/**
 * One language's end of the run (D23, D34), touching nothing: from the old manifest's shots, the run's results (key → { entry, decision,
 * bytes, replaces }), `only` (null for a full run) and the .webp files on disk (path under shots/<lang>/ → bytes), the new manifest's shots,
 * the files to delete (sorted) and the counts and bytes. A full run deletes every file on disk the new manifest does not name; `--only`
 * deletes only its guides' stale pictures and the files its pictures moved from. A file still named by a shot is never deleted.
 */
export function planLanguage({ old, results, only, onDisk }) {
  const stale = staleKeys(old, new Set(results.keys()), only);
  const shots = only ? Object.fromEntries(Object.entries(old).filter(([k]) => !stale.includes(k))) : {};
  const out = { shots, remove: [], kept: 0, rewritten: 0, added: 0, writtenBytes: 0, totalBytes: 0 };
  for (const [k, r] of results) {
    shots[k] = r.entry;
    if (r.decision === 'keep') out.kept += 1;
    else {
      out[r.decision === 'add' ? 'added' : 'rewritten'] += 1;
      out.writtenBytes += r.bytes;
    }
  }
  const used = new Set(Object.values(shots).map((e) => e.file));
  const candidates = new Set([...stale.map((k) => old[k].file), ...[...results.values()].map((r) => r.replaces).filter(Boolean)]);
  if (!only) for (const f of Object.keys(onDisk)) candidates.add(f);
  out.remove = [...candidates].filter((f) => !used.has(f) && Object.prototype.hasOwnProperty.call(onDisk, f)).sort();
  for (const [k, e] of Object.entries(shots)) out.totalBytes += results.get(k)?.bytes ?? onDisk[e.file] ?? 0;
  return out;
}

/** A signature drawn on a pad (the `sign` action): the same stroke every run, inside the pad's middle. */
export function signaturePath(box) {
  const pts = [[0.12, 0.62], [0.2, 0.35], [0.27, 0.7], [0.36, 0.3], [0.44, 0.66], [0.52, 0.42], [0.6, 0.6], [0.7, 0.36], [0.8, 0.58], [0.88, 0.45]];
  return pts.map(([fx, fy]) => ({ x: box.x + fx * box.width, y: box.y + fy * box.height }));
}

// ---- maps (spec §10 "Determinism" 4)

/**
 * Where record-tiles.mjs keeps a map file and capture.mjs looks for it: `<host>/<path>` under tiles/, the query dropped. A name without an
 * extension (a style, a TileJSON) gets `.body`, so `planet` and `planet/…/1.pbf` can both exist. Only http and https addresses.
 */
export function tilePath(url) {
  let u;
  try {
    u = new URL(url);
  } catch {
    return null;
  }
  if (u.protocol !== 'https:' && u.protocol !== 'http:') return null;
  let path = u.pathname.replace(/^\/+/, '');
  if (path === '' || path.endsWith('/')) path += 'index';
  const segments = path.split('/');
  if (segments.some((s) => s === '' || s === '.' || s === '..')) return null;
  if (!segments.at(-1).includes('.')) path += '.body';
  return `${u.host}/${path}`;
}

const TYPES = { pbf: 'application/x-protobuf', mvt: 'application/vnd.mapbox-vector-tile', png: 'image/png', jpg: 'image/jpeg', jpeg: 'image/jpeg', webp: 'image/webp', json: 'application/json' };
/** The content type a recorded map file is served with: by its extension; a `.body` file starting with `{` is JSON. */
export function contentTypeFor(path, firstByte) {
  const ext = path.slice(path.lastIndexOf('.') + 1).toLowerCase();
  if (ext === 'body') return firstByte === 0x7b ? 'application/json' : 'application/octet-stream';
  return TYPES[ext] ?? 'application/octet-stream';
}

/** Web Mercator tile coordinates (fractional) of a point at zoom z. */
export function lonLatToTile(lon, lat, z) {
  const n = 2 ** z;
  const rad = (lat * Math.PI) / 180;
  return [((lon + 180) / 360) * n, ((1 - Math.log(Math.tan(rad) + 1 / Math.cos(rad)) / Math.PI) / 2) * n];
}

/**
 * The tiles of zoom `tileZoom` a w × h CSS-pixel map at `zoom` centred on lon, lat shows (512-pixel tiles, as MapLibre draws vector
 * sources), plus `margin` tiles each side, inside the world.
 */
export function tileRange({ lon, lat, zoom, w, h }, tileZoom, margin = 1, tileSize = 512) {
  const [cx, cy] = lonLatToTile(lon, lat, tileZoom);
  const scale = 2 ** (zoom - tileZoom) * tileSize;
  const max = 2 ** tileZoom - 1;
  const clamp = (v) => Math.min(max, Math.max(0, v));
  return {
    z: tileZoom,
    x0: clamp(Math.floor(cx - w / scale / 2) - margin), x1: clamp(Math.floor(cx + w / scale / 2) + margin),
    y0: clamp(Math.floor(cy - h / scale / 2) - margin), y1: clamp(Math.floor(cy + h / scale / 2) + margin),
  };
}

/** The zoom at which a box fits a w × h map with `padding` pixels each side (512-pixel tiles), as MapLibre's fitBounds works it out. */
export function fitZoom({ west, south, east, north }, w, h, padding = 0) {
  const [x0, y0] = lonLatToTile(west, north, 0);
  const [x1, y1] = lonLatToTile(east, south, 0);
  return Math.log2(Math.min((w - 2 * padding) / ((x1 - x0) * 512), (h - 2 * padding) / ((y1 - y0) * 512)));
}

// ---- the capture page

/**
 * Injected into every capture page (spec §10 "Determinism" 3, D43): no transitions, animations or caret, no scrollbars, no notifications,
 * and the version label (and anything else marked `data-help-mask`) hidden.
 */
export const CAPTURE_CSS = [
  '*, *::before, *::after { transition: none !important; animation: none !important; caret-color: transparent !important; scroll-behavior: auto !important; }',
  '* { scrollbar-width: none !important; }',
  '::-webkit-scrollbar { display: none !important; width: 0 !important; height: 0 !important; }',
  '.mantine-Notifications-root { display: none !important; }',
  '[data-help-mask] { visibility: hidden !important; }',
].join('\n');

/**
 * The init script of every capture context: the CSS above, and risk 1's guard. The phone writes `cmx.help.offline.<lang>` (the Sync row's
 * "Help pictures on this phone: X of Y") after every sync; X and Y depend on the pictures of the build under capture, so the run before
 * a release and the run after it would show different counts. The guard drops that one write, so the row always reads "No help pictures on
 * this phone yet." (together with requestRule, which refuses the download itself). E27: print pages call `window.print()` on load; the
 * capture never opens the browser's print window, so print does nothing here, and page code can neither put it back nor redefine it.
 */
export function captureInitSource() {
  return `(() => {
  try {
    if (typeof window !== 'undefined') Object.defineProperty(window, 'print', { value: () => {}, writable: false, configurable: false });
  } catch { /* already fixed in this frame */ }
  try {
    const set = Storage.prototype.setItem;
    Storage.prototype.setItem = function (key, value) {
      if (String(key).startsWith('cmx.help.offline.')) return;
      return set.call(this, key, value);
    };
  } catch { /* no Storage here */ }
  if (typeof document === 'undefined') return;
  const css = ${JSON.stringify(CAPTURE_CSS)};
  const add = () => {
    if (document.querySelector('style[data-help-capture]')) return;
    const style = document.createElement('style');
    style.setAttribute('data-help-capture', '');
    style.textContent = css;
    (document.head || document.documentElement).appendChild(style);
  };
  if (document.documentElement) add();
  document.addEventListener('DOMContentLoaded', add);
})();`;
}

/**
 * The init script that gives a new browser the guide's language before anyone signs in (M2). The sign-in page speaks the language last
 * used on the device (`cmx.language`, web/src/language.ts); a capture browser is new, so without this the Arabic guide's sign-in page
 * would be English. Only when the device has none yet, so a language a step switches to stays.
 */
export function languageInitSource(lang) {
  if (lang !== 'en' && lang !== 'ar') throw new Error(`languageInitSource: unknown language ${lang}`);
  return `(() => {
  try {
    if (localStorage.getItem('cmx.language') === null) localStorage.setItem('cmx.language', ${JSON.stringify(lang)});
  } catch { /* no storage here */ }
})();`;
}

/** Where the camera tracker keeps its count across the documents of one tab (cameraTrackerSource). */
export const CAMERA_KEY = 'cmx.capture.camera';

/**
 * The init script that lets the `scan` action know when the camera has read its code: it counts the camera streams the page opened
 * (`__cmxCamera.opened`), how many are still running (`live`), and the address the last one opened at (`at`). The scan page stops the
 * camera when it reads a code, so "opened, and none live" (or another address than the camera's) means the code was read.
 * The count and the address outlive a full page load in the same tab (sessionStorage, CAMERA_KEY), and `live` starts at 0 in each document,
 * as a page's camera stops when it is left (0.44.0 fix 1, tech-scan): a code that sends the phone to the full app loads a new document,
 * which used to start the count again at 0, so the wait could never end, though the code had been read.
 */
export function cameraTrackerSource() {
  return `(() => {
  const md = typeof navigator !== 'undefined' ? navigator.mediaDevices : undefined;
  if (!md || typeof md.getUserMedia !== 'function') return;
  const key = ${JSON.stringify(CAMERA_KEY)};
  let store = null;
  try { store = typeof sessionStorage !== 'undefined' ? sessionStorage : null; } catch { /* no storage here */ }
  let kept = {};
  try { kept = JSON.parse((store && store.getItem(key)) || '{}') || {}; } catch { kept = {}; }
  const state = { opened: Number(kept.opened) || 0, live: 0, at: typeof kept.at === 'string' ? kept.at : null };
  Object.defineProperty(globalThis, '__cmxCamera', { value: state });
  const open = md.getUserMedia.bind(md);
  md.getUserMedia = async (constraints) => {
    const stream = await open(constraints);
    const tracks = stream.getTracks();
    let left = tracks.length;
    state.opened += 1;
    state.at = typeof location !== 'undefined' ? location.href : null;
    try { if (store) store.setItem(key, JSON.stringify({ opened: state.opened, at: state.at })); } catch { /* best effort */ }
    state.live += left > 0 ? 1 : 0;
    for (const track of tracks) {
      const stop = track.stop.bind(track);
      let stopped = false;
      track.stop = () => {
        stop();
        if (stopped) return;
        stopped = true;
        left -= 1;
        if (left === 0) state.live -= 1;
      };
    }
    return stream;
  };
})();`;
}

/**
 * Whether the page has read the code the camera shows (the `scan` action, from `__cmxCamera` and the page's address): a camera opened, and
 * none running now or the page gone from where it opened. Self-contained, as capture.mjs runs its source in the page.
 */
export function cameraRead(camera, href) {
  return !!camera && camera.opened > 0 && (camera.live === 0 || href !== camera.at);
}

/**
 * After `scan` (0.44.0 fix 1, tech-scan): null when the phone stayed in its own view (/tech), else why the guide cannot go on. The scan
 * page opens the full app when the record is not in the phone's copy (scan.ts placeTarget), which the guide's next step never shows.
 */
export function scanLanding(path) {
  if (path === '/tech' || path.startsWith('/tech/')) return null;
  return `the phone read the code but opened the full app at ${path}, not its own page: the record was not in the phone's copy (its places) when the code was read`;
}

/** The `scan` action's failure when the page did not read the code in `ms` (0.44.0 fix 1): what the camera and the page showed then. */
export function scanTimeoutMessage(ms, seen) {
  const camera = seen.camera ? `the camera opened ${seen.camera.opened} time(s), ${seen.camera.live} still running` : 'no camera tracker on the page';
  const alert = seen.alert ? `; the page says "${seen.alert}"` : '';
  return `the page did not read the code in ${ms / 1000} s (${camera}; at ${seen.path}${alert})`;
}
