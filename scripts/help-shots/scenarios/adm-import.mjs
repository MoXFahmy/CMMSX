// Guide adm-import (0.46.0): the import page's file box opens a file chooser the capture actions cannot answer. So this script puts
// files/adm-import-assets.csv (three fictional pumps, IMP-01 to IMP-03, in the Cairo plant's Power Room CAI-UB-PWR, E11) into the box's own
// file input. It is sent as Assets.csv: a CSV file's name is its sheet's name (SpreadsheetReader.cs, ImportSheets.Find). Then it presses
// "Check file". The check is a real job, which the import worker runs inside a transaction it rolls back (ImportRun.cs), so nothing is
// saved; the job stays in this organization's import history. Import is never pressed.
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const SHEET = fileURLToPath(new URL('../files/adm-import-assets.csv', import.meta.url));

export default async ({ page, shot, act }) => {
  await act(['wait', 'settings.import.kind']);
  await shot('kind');

  // The file box (a Mantine FileInput) and "Check file" sit in one group (ImportSettings.tsx). The box's hidden file input is rendered by
  // Mantine's FileButton next to the box's wrapper (before it, fmea-manual.mjs found), so it is looked for anywhere in that group.
  const group = page.locator('[data-help="settings.import.file"]')
    .locator('xpath=ancestor::div[contains(concat(" ", normalize-space(@class), " "), " mantine-Group-root ")][1]');
  await group.locator('input[type="file"]').setInputFiles({ name: 'Assets.csv', mimeType: 'text/csv', buffer: readFileSync(SHEET) });
  await act(['wait', 'settings.import.file']);
  await shot('file');

  // "Check file" is the group's own button; the file box's button sits inside its input wrapper, one level down. The check is queued and
  // the worker polls every 2 s (Import:PollMilliseconds), so the preview may take longer than an anchor wait: allow it a minute first.
  await group.locator('xpath=./button').click();
  await page.locator('[data-help="settings.import.check"]').waitFor({ state: 'visible', timeout: 60_000 });
  await act(['wait', 'settings.import.check']);
  await act(['scroll', 'settings.import.run']);
  await shot('checked');
};
