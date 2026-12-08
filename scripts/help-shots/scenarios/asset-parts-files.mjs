// Guide asset-parts-files (0.44.0): the Files tab's Dropzone opens a file chooser the capture actions cannot answer, so this script puts
// files/pump-datasheet.pdf (a one-page sample datasheet, E11) into the Dropzone's own file input. The upload is real: it goes to the guide's
// own pump (fixture asset-parts-files-asset), which no other guide shows. The parts list is opened for editing and left unsaved; afterGuide
// then takes the page home, which drops the draft.
import { fileURLToPath } from 'node:url';

const DATASHEET = fileURLToPath(new URL('../files/pump-datasheet.pdf', import.meta.url));

export default async ({ page, shot, act }) => {
  await act(['tab', 'parts']);
  await act(['wait', 'asset.parts.edit']);
  await shot('parts');

  await act(['click', 'asset.parts.edit']);
  await act(['wait', 'asset.parts.save']);
  await shot('edit');

  await act(['tab', 'files']);
  await act(['wait', 'files.upload']);
  await shot('files');

  await page.locator('[data-help="files.upload"] input[type=file]').setInputFiles(DATASHEET);
  // A PDF is a document row; with no photos on the asset, that first row carries files.list.
  await act(['wait', 'files.list']);
  await shot('uploaded');
};
