// Guide asset-specs (0.46.0): the nameplate dialog's Dropzone opens a file chooser the capture actions cannot answer, and the reading itself
// comes from the AI, which the capture never calls. So this script puts fake-camera/nameplate.png into the Dropzone's file input and stands
// in for the server for this one reading: the photo upload is answered with a fixed reading id, and that reading answers Ready with canned
// values. It is not an ai/*.json answer on purpose (pre-flight P15): those answer every context for the whole run (capture.mjs
// routeContext), and the asset page asks for its readings whenever it shows (AssetSpecs.tsx), so a canned reading there would show in other
// guides' pictures. Every route is on this page only and removed at the end. Nothing is saved: "Save ticked values" is never pressed, so the
// asset's specifications stay empty and afterGuide takes the page home as usual.
import { join } from 'node:path';

const READING_ID = '3e8b1f62-9a4c-4d17-b5e0-6c2a7d9f4b18';
const PHOTO_ID = 'a41d7c90-2e5b-4f3a-8d61-0b9e3c5f7a24';

// What a reading of fake-camera/nameplate.png gives for the guide's motor (NameplateProposal.cs): no brand on the plate; the model read
// clearly (New, ticked, a new list entry); the serial not clear enough (Check, not ticked); and the two specifications of the guide's own
// category (fixture asset-specs-category), power and speed, read with their units (New, ticked). The rest of the plate goes to "Also on
// the plate" as printed. Labels are in the reader's language, as the server sends them.
const reading = (lang, assetId) => {
  const label = (en, ar) => (lang === 'ar' ? ar : en);
  const row = (field, en, ar, value, display, state, ticked, isNewListEntry = false) => ({
    field, label: label(en, ar), current: null, proposed: value, display, asPrinted: null,
    state, ticked, converted: false, outOfRange: false, matchedId: null, isNewListEntry,
  });
  return {
    id: READING_ID, assetId, status: 'Ready', photoIds: [PHOTO_ID], failure: null, canDiscard: true,
    createdAt: '2026-05-12T07:00:30Z', requestedByName: 'Samir Nabil', clientId: null,
    proposal: {
      rows: [
        row('brand', 'Brand', 'العلامة التجارية', null, null, 'NotOnPlate', false),
        row('model', 'Model', 'الطراز', 'TM-160M4', 'TM-160M4', 'New', true, true),
        row('serial', 'Serial number', 'الرقم التسلسلي', 'M24-0617-3381', 'M24-0617-3381', 'Check', false),
        row('help_motor_power', 'Power', 'القدرة', '7.5', '7.5 kW', 'New', true),
        row('help_motor_speed', 'Speed', 'السرعة', '1460', '1460 rpm', 'New', true),
      ],
      alsoOnPlate: [
        '400 V Δ / 690 V Y, 14.6 / 8.4 A, 50 Hz',
        'cos φ 0.84, S1, IP55, Ins.Cl F, IE3',
        'IEC 60034, bearings 6309-2Z / 6209-2Z, 2024',
      ].join('\n'),
    },
  };
};

const path = (url) => new URL(url).pathname;

export default async ({ page, shot, fixtures, lang, act, camera }) => {
  const routes = [
    // The photo upload (multipart, matched by URL and method only): a new reading, queued.
    [(url) => path(url) === `/api/assets/${fixtures.asset}/nameplate-readings`, (route) => {
      if (route.request().method() !== 'POST') return route.fallback();
      return route.fulfill({ status: 201, contentType: 'application/json', body: JSON.stringify({ id: READING_ID }) });
    }],
    // The reading the dialog then asks about: Ready at once.
    [(url) => path(url) === `/api/nameplate-readings/${READING_ID}`, (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(reading(lang, fixtures.asset)) })],
    // The reading's photo in the review.
    [(url) => path(url) === `/api/attachments/${PHOTO_ID}/content`, (route) => route.fulfill({ status: 200, contentType: 'image/png', path: join(camera, 'nameplate.png') })],
  ];
  for (const [match, handler] of routes) await page.route(match, handler);
  try {
    // The Overview tab (the default): the Specifications card, below the place card.
    await act(['scroll', 'asset.specs.fields']);
    await act(['wait', 'asset.specs.read']);
    await shot('specs');

    await act(['click', 'asset.specs.read']);
    await act(['wait', 'asset.nameplate.drop']);
    await shot('dialog');

    // The Dropzone's own file input: the photo is shrunk in the page first, then "Read the photos" turns on.
    await page.locator('[data-help="asset.nameplate.drop"] input[type=file]').setInputFiles(join(camera, 'nameplate.png'));
    await page.locator('[data-help="asset.nameplate.send"]:not([disabled])').waitFor({ state: 'visible', timeout: 15_000 });
    await shot('photo');

    await act(['click', 'asset.nameplate.send']);
    // Uploaded, then asked about every few seconds until it is Ready: allow a minute, as the dialog's own hint says.
    await page.locator('[data-help="asset.nameplate.review"]').waitFor({ state: 'visible', timeout: 60_000 });
    await shot('result');
  } finally {
    for (const [match, handler] of routes) await page.unroute(match, handler);
  }
};
