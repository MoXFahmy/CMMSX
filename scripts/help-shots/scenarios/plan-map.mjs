// Guide plan-map (0.46.0): drawing an area is a drag on the map canvas, which the capture actions cannot make (E9: no drags, except this
// one scripted rectangle). The runner has already gone to capture.start, the map focused at zoom 16 on the guide's second job
// (plan-map-wo-2) at the Cairo site, with the Work layer on. The three jobs (plan-map-wo-1..3) sit within about 75 m of the second,
// about 1.5 km from the site's own point, so a rectangle of 300 x 200 px around the centre takes in the three and no sample job. The
// jobs are then given to Tarek Samir (plan-map-person, a Cairo technician, so the panel's person list, of the site's people, holds him):
// a real change, which is why the guide's fixtures are all its own (plan-map-*).
// The Rectangle tool's label (locales/en.json and ar.json, map.rectangle), so the button is found by its name, not by its place.
const RECTANGLE = { en: 'Rectangle', ar: 'مستطيل' };

export default async ({ page, shot, act, lang }) => {
  // The Work layer, its list of what is in view, and the area tools (shown to people who may edit work).
  await act(['wait', 'map.list']);
  await act(['wait', 'map.select-area']);
  await shot('work');

  // Rectangle, then a drag across the middle of the map. While the tool is on, the map does not pan and a drag of more than 6 px
  // finishes the area (MapPage.tsx); the steps make the drag a real one, with moves in between.
  const rectangle = RECTANGLE[lang];
  if (!rectangle) throw new Error(`plan-map: no Rectangle label for language ${lang}.`);
  await page.locator('[data-help="map.select-area"]').getByRole('button', { name: rectangle, exact: true }).click();
  const canvas = await page.locator('[data-help="map.canvas"]').boundingBox();
  if (!canvas) throw new Error('plan-map: the map canvas has no box.');
  const cx = canvas.x + canvas.width / 2;
  const cy = canvas.y + canvas.height / 2;
  await page.mouse.move(cx - 150, cy - 100);
  await page.mouse.down();
  await page.mouse.move(cx + 150, cy + 100, { steps: 12 });
  await page.mouse.up();

  // The panel of the jobs inside, all ticked.
  await act(['wait', 'map.area']);
  await act(['wait', 'map.give-person']);
  await shot('area');

  // Give them to the person; the panel then says how many were given (GiveSummary, role="status").
  await act(['select', 'map.give-who', '{person}']);
  await act(['click', 'map.give-person']);
  await page.locator('[data-help="map.area"] [role="status"]').waitFor({ state: 'visible', timeout: 15_000 });
  await shot('given');
};
