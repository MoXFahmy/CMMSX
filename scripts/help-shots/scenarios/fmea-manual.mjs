// Guide fmea-manual (0.44.0): "Upload manual" opens a file chooser the capture actions cannot answer, and the reading itself comes from the
// AI, which the capture never calls. So this script puts files/pump-manual.pdf (a one-page sample manual, E11) into the upload button's own
// file input, and stands in for the server for this one reading. The upload is real: it goes to the guide's own category (fixture
// fmea-manual-category), which no other guide shows. "Read with AI" is answered with a fixed reading id, the category's proposals and the
// manual's readings then list that reading as Ready, and the reading answers with two canned work templates taken from the sample manual.
// It is not an ai/*.json answer on purpose (pre-flight P15): those answer every context for the whole run (capture.mjs routeContext), and
// every FMEA page asks for its proposals (FmeaPage.tsx, ManualsTab.tsx), so a canned reading there would show in other guides' pictures.
// The read request is routed too, so nothing reaches the server and no AI allowance is used. Every route is on this page only and removed
// at the end. Nothing is added: "Add ticked" is never pressed, so no work template is made.
//
// The templates are in English in both languages: the server writes manual readings in English (ManualReading.cs), whatever the reader's
// language.
import { fileURLToPath } from 'node:url';

const MANUAL = fileURLToPath(new URL('../files/pump-manual.pdf', import.meta.url));
const READING_ID = '5a9d2c7e-1f4b-4e63-8b0a-9c3e6d2f7a15';
const ITEM_IDS = ['b7e3f0a9-4c2d-4b58-a6e1-3f9c0d7b2e46', 'd2c8a5f1-7e3b-4d90-b4c6-1a8e5f3d9c72'];
const FILE_NAME = 'pump-manual.pdf';

/** One proposed work template (ManualTemplateDraft), as the server stores it after its checks; every line is on the manual's only page. */
const template = (id, sequence, payload) => ({ id, sequence, kind: 'Template', state: 'Open', createdId: null, payload });

const detail = (categoryId, manualId) => ({
  id: READING_ID, kind: 'Manual', status: 'Ready', assetCategoryId: categoryId, categoryCode: 'HELP-CIRC', attachmentId: manualId, fileName: FILE_NAME,
  pageCount: 1, error: null,
  items: [
    template(ITEM_IDS[0], 1, {
      name: 'CP-40 monthly checks', frequency: 1, unit: 'Month', trade: null, estimatedHours: 0.5, page: 1,
      quote: 'Check the mechanical seal for leaks.',
      steps: [
        { text: 'Check the mechanical seal for leaks', type: 'Check', unit: null, page: 1 },
        { text: 'Read the bearing temperature (below 80 °C)', type: 'Number', unit: '°C', page: 1 },
      ],
    }),
    template(ITEM_IDS[1], 2, {
      name: 'CP-40 bearing greasing', frequency: 3, unit: 'Month', trade: null, estimatedHours: 1, page: 1,
      quote: 'Grease both bearings with 10 g of grease each.',
      steps: [
        { text: 'Grease both bearings with 10 g of grease each', type: 'Check', unit: null, page: 1 },
        { text: 'Check the coupling for wear', type: 'Check', unit: null, page: 1 },
      ],
    }),
  ],
});

/** The reading's line under the manual and in the category's proposals (FmeaProposalRow): Ready at once, so the picture needs no long wait. */
const row = (manualId) => ({
  id: READING_ID, kind: 'Manual', status: 'Ready', attachmentId: manualId, fileName: FILE_NAME, requestedByName: 'Samir Nabil',
  createdAt: '2026-05-12T07:00:30Z', error: null, canRetry: false, open: 2, added: 0, dismissed: 0,
});

const path = (url) => new URL(url).pathname;
const READ = /^\/api\/failure-modes\/manuals\/([0-9a-f-]{36})\/read$/;

export default async ({ page, shot, fixtures, act }) => {
  let manualId = null;
  const routes = [
    // "Read with AI" on the uploaded manual: a new reading, queued (the server answers 202 with its id).
    [(url) => READ.test(path(url)), (route) => {
      if (route.request().method() !== 'POST') return route.fallback();
      manualId = path(route.request().url()).match(READ)[1];
      return route.fulfill({ status: 202, contentType: 'application/json', body: JSON.stringify({ id: READING_ID }) });
    }],
    // The category's proposals and the manual's readings: the reading once it was asked for; before that, and for any other list, the
    // server's own answer.
    [(url) => path(url) === '/api/failure-modes/proposals', (route) => {
      const params = new URL(route.request().url()).searchParams;
      const attachmentId = params.get('attachmentId');
      if (!manualId) return route.fallback();
      if (attachmentId ? attachmentId !== manualId : params.get('categoryId') !== fixtures.category) return route.fallback();
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([row(manualId)]) });
    }],
    // The reading the review opens.
    [(url) => path(url) === `/api/failure-modes/proposals/${READING_ID}`, (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(detail(fixtures.category, manualId)) })],
  ];
  for (const [match, handler] of routes) await page.route(match, handler);
  try {
    await act(['tab', 'manuals']);
    await act(['wait', 'fmea.manuals.upload']);
    await shot('tab');

    // Mantine's FileButton puts its hidden file input just before the button (a sibling, first in its fragment), so it is looked for
    // there; "~" only looks at siblings after the button and never found it (0.44.0 fix 1).
    await page.locator('[data-help="fmea.manuals.upload"]').locator('xpath=preceding-sibling::input[@type="file"][1]').setInputFiles(MANUAL);
    await act(['wait', 'fmea.manuals.first']);
    await shot('uploaded');

    // "Read with AI" on the manual's card (the button with the sparkles icon; its label differs by language).
    await page.locator('[data-help="fmea.manuals.first"] button:has(.tabler-icon-sparkles)').click();
    await act(['wait', 'fmea.proposals.review']);
    await shot('read');

    await act(['click', 'fmea.proposals.review']);
    // Down to "Add ticked", which is never pressed.
    await act(['scroll', 'fmea.manual.add']);
    await shot('review');

    await act(['press', 'Escape']);
    await act(['gone', 'fmea.manual.add']);
    await act(['tab', 'proposals']);
    await act(['wait', 'fmea.proposals.review']);
    await shot('proposals');
  } finally {
    for (const [match, handler] of routes) await page.unroute(match, handler);
  }
};
