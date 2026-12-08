// Guide tech-nameplate (0.43.0): the camera's file chooser cannot be answered by the capture actions, and the reading itself comes from the
// AI, which the capture never calls. So this script answers the file chooser with fake-camera/nameplate.png and stands in for the server
// for this one press only: the photo upload and the "read" action are answered done (the press id is taken from the action), and the
// phone's list of readings answers one canned Ready reading with that press as its clientId, so the phone matches it as it would a real one.
// It is not an ai/*.json answer on purpose: those answer every context for the whole run (capture.mjs routeContext), and the phone asks for
// its readings on every refresh (useTech.tsx syncNameplates), so a canned reading there would show in other guides' pictures. Every route is
// on this page only and removed at the end; afterGuide then brings the phone back to /tech/ as usual. Nothing is saved: Save is never tapped.
import { join } from 'node:path';

const READING_ID = '0d5a3c2e-7b1f-4e8a-9c64-2f3b8a1d5e70';
const PHOTO_ID = '5b9e2c71-3d4a-4f86-8e1b-7c0a9d6f2e43';

// What a reading of fake-camera/nameplate.png gives (NameplateProposal.cs): no brand on the plate; the model read clearly (New, ticked, a
// new list entry); the serial not clear enough (Check, not ticked), so the review shows the "Check" mark the guide's tip names. The rest
// of the plate goes to "Also on the plate" as printed. Labels are in the reader's language, as the server sends them.
const reading = (lang, assetId, press) => {
  const label = (en, ar) => (lang === 'ar' ? ar : en);
  return {
    id: READING_ID, assetId, status: 'Ready', photoIds: [PHOTO_ID], failure: null, canDiscard: true,
    createdAt: '2026-05-12T07:00:30Z', requestedByName: 'Ahmed Hassan', clientId: press,
    proposal: {
      rows: [
        { field: 'brand', label: label('Brand', 'العلامة التجارية'), current: null, proposed: null, display: null, asPrinted: null,
          state: 'NotOnPlate', ticked: false, converted: false, outOfRange: false, matchedId: null, isNewListEntry: false },
        { field: 'model', label: label('Model', 'الطراز'), current: null, proposed: 'TM-160M4', display: 'TM-160M4', asPrinted: null,
          state: 'New', ticked: true, converted: false, outOfRange: false, matchedId: null, isNewListEntry: true },
        { field: 'serial', label: label('Serial number', 'الرقم التسلسلي'), current: null, proposed: 'M24-0617-3381', display: 'M24-0617-3381', asPrinted: null,
          state: 'Check', ticked: false, converted: false, outOfRange: false, matchedId: null, isNewListEntry: false },
      ],
      alsoOnPlate: [
        '7.5 kW (10 HP), 1460 rpm, 50 Hz',
        '400 V Δ / 690 V Y, 14.6 / 8.4 A',
        'cos φ 0.84, S1, IP55, Ins.Cl F, IE3',
        'IEC 60034, bearings 6309-2Z / 6209-2Z, 2024',
      ].join('\n'),
    },
  };
};

const path = (url) => new URL(url).pathname;

export default async ({ page, shot, fixtures, lang, act, camera }) => {
  let press = null;
  const routes = [
    // The "read" action carries the press id; any other action goes on to the server.
    [(url) => path(url) === '/api/tech/actions', (route) => {
      const body = route.request().postDataJSON();
      if (body?.type !== 'nameplate.read') return route.fallback();
      press = body.payload?.readingClientId ?? null;
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ status: 'done' }) });
    }],
    // Uploads, matched by URL only (a multipart body is not read: Playwright may not hand it over). The nameplate photo is the only upload
    // this guide makes: the outbox is empty when it starts, as afterGuide waits for that after every guide.
    [(url) => path(url) === '/api/tech/files', (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ status: 'done' }) })],
    // The phone's readings: the canned one once the press is known, the server's list before that.
    [(url) => path(url) === '/api/tech/nameplate-readings', (route) => {
      if (press === null || route.request().method() !== 'GET') return route.fallback();
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([reading(lang, fixtures.asset, press)]) });
    }],
    // The reading's photo in the review.
    [(url) => path(url) === `/api/attachments/${PHOTO_ID}/content`, (route) => route.fulfill({ status: 200, contentType: 'image/png', path: join(camera, 'nameplate.png') })],
  ];
  for (const [match, handler] of routes) await page.route(match, handler);
  try {
    await act(['goto', '/tech/place/asset/{asset}']);
    await act(['scroll', 'tech.place.nameplate']);
    await shot('place');

    await act(['click', 'tech.place.nameplate']);
    await act(['wait', 'tech.nameplate.photo']);
    await shot('start');

    // Waited for together with the click: a click that fails leaves no wait behind to end a keep-going run later.
    const [chooser] = await Promise.all([page.waitForEvent('filechooser'), act(['click', 'tech.nameplate.photo'])]);
    await chooser.setFiles(join(camera, 'nameplate.png'));
    // The photo is shrunk on the phone first; Send turns on once its preview is there.
    await page.locator('[data-help="tech.nameplate.send"]:not([disabled])').waitFor({ state: 'visible', timeout: 15_000 });
    await shot('photo');

    await act(['click', 'tech.nameplate.send']);
    // Sent, then asked about every few seconds (POLL_MS) until the list has it: allow a minute, as the page's own hint says.
    await page.locator('[data-help="tech.nameplate.review"]').waitFor({ state: 'visible', timeout: 60_000 });
    await act(['scroll', 'tech.nameplate.review']);
    await shot('review');
  } finally {
    for (const [match, handler] of routes) await page.unroute(match, handler);
  }
};
