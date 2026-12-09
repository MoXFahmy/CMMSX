// Guide fmea-ai (0.46.0): "AI draft" asks the AI for a draft FMEA, which the capture never calls. So this script stands in for the server for
// this one draft: the draft request is answered with a fixed proposal id, the category's proposals then list it as Ready, and the proposal
// answers with two canned failure modes. It is not an ai/*.json answer on purpose (pre-flight P15): those answer every context for the whole
// run (capture.mjs routeContext), and every FMEA page asks for its proposals (FmeaPage.tsx useProposals), so a canned proposal there would
// show in other guides' pictures. The draft request is routed too, so nothing reaches the server and no AI allowance is used. Every route is
// on this page only and removed at the end. Nothing is added: "Add ticked" is never pressed, so the category's modes stay as they were.
//
// The modes are in English in both languages: the server writes AI drafts in English (FmeaDraft.cs), whatever the reader's language.

const DRAFT_ID = '7c2e9a41-5d3b-4f86-a1e0-2b9d6f4c8e57';
const ITEM_IDS = ['c3f1a8d2-6b4e-4a7c-9e15-0d2b7f6a3c91', 'e8a4d6b0-2f9c-4e31-b7a5-6c1d3e9f0b24'];

/** One proposed mode (FmeaModeDraft), as the server stores it after its checks. */
const mode = (id, sequence, payload) => ({ id, sequence, kind: 'Mode', state: 'Open', createdId: null, payload });

const detail = (categoryId) => ({
  id: DRAFT_ID, kind: 'Draft', status: 'Ready', assetCategoryId: categoryId, categoryCode: 'HELP-AIR', attachmentId: null, fileName: null,
  pageCount: null, error: null,
  items: [
    mode(ITEM_IDS[0], 1, {
      name: 'Air leak at the discharge valve', effect: 'Pressure drops and the compressor runs longer to keep up.',
      causes: 'Worn valve seat; loose fittings; a cracked gasket.', controls: 'Weekly walk-round listening for leaks.',
      severity: 6, occurrence: 6, detection: 4, ratingReason: 'Common on older units; easy to hear once the plant is quiet.',
      failureCodeIds: [], alreadyInFmea: false,
      tasks: [{ description: 'Check the discharge valve and fittings for leaks', strategy: 'Inspect', frequency: 1, unit: 'Month', estimatedHours: 0.5, steps: [] }],
    }),
    mode(ITEM_IDS[1], 2, {
      name: 'Motor overheating', effect: 'The motor trips on its thermal guard and the air supply stops.',
      causes: 'Blocked cooling fins; high room temperature; too many starts an hour.', controls: 'Thermal trip on the motor.',
      severity: 7, occurrence: 4, detection: 3, ratingReason: 'Stops the air supply, but the thermal trip catches it early.',
      failureCodeIds: [], alreadyInFmea: false,
      tasks: [{ description: 'Clean the motor cooling fins and check the fan', strategy: 'Inspect', frequency: 3, unit: 'Month', estimatedHours: 1, steps: [] }],
    }),
  ],
});

/** The draft's line in the category's proposals (FmeaProposalRow): Ready at once, so the picture needs no wait. */
const row = {
  id: DRAFT_ID, kind: 'Draft', status: 'Ready', attachmentId: null, fileName: null, requestedByName: 'Samir Nabil', createdAt: '2026-05-12T07:00:30Z',
  error: null, canRetry: false, open: 2, added: 0, dismissed: 0,
};

const path = (url) => new URL(url).pathname;

export default async ({ page, shot, fixtures, act }) => {
  let pressed = false;
  const routes = [
    // "AI draft": a new draft, queued (the server answers 202 with its id).
    [(url) => path(url) === '/api/failure-modes/draft', (route) => {
      if (route.request().method() !== 'POST') return route.fallback();
      pressed = true;
      return route.fulfill({ status: 202, contentType: 'application/json', body: JSON.stringify({ id: DRAFT_ID }) });
    }],
    // The category's proposals: the draft once it was asked for; before that, and for any other list, the server's own answer.
    [(url) => path(url) === '/api/failure-modes/proposals', (route) => {
      const params = new URL(route.request().url()).searchParams;
      if (!pressed || params.get('attachmentId') || params.get('categoryId') !== fixtures.category) return route.fallback();
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify([row]) });
    }],
    // The draft the review opens.
    [(url) => path(url) === `/api/failure-modes/proposals/${DRAFT_ID}`, (route) =>
      route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(detail(fixtures.category)) })],
  ];
  for (const [match, handler] of routes) await page.route(match, handler);
  try {
    await act(['wait', 'fmea.page.ai-draft']);
    await shot('page');

    // The page moves to the Proposals tab itself after the press.
    await act(['click', 'fmea.page.ai-draft']);
    await act(['wait', 'fmea.proposals.review']);
    await shot('proposals');

    await act(['click', 'fmea.proposals.review']);
    await act(['wait', 'fmea.draft.first']);
    await shot('review');

    // Down to "Add ticked", which is never pressed.
    await act(['scroll', 'fmea.draft.add-ticked']);
    await shot('add');
  } finally {
    for (const [match, handler] of routes) await page.unroute(match, handler);
  }
};
