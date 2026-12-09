// Guide tech-photos (0.43.0): the gallery's file chooser cannot be answered by the capture actions, so this script does it with
// fake-camera/pump.jpg, a plain generated picture. Its steps follow the guide's shots: "card" shows the photos card; "added" is taken
// offline, so the picture always shows the photo waiting to send (online, it may already have gone). afterGuide brings the phone back
// online and waits for the photo to send.
import { join } from 'node:path';

const PHOTOS = '[data-help="tech.job.photos"]';

export default async ({ page, shot, act, camera }) => {
  await act(['goto', '/tech/jobs/{job}']);
  await act(['scroll', 'tech.job.photos']);
  await shot('card');

  await act(['offline', true]);
  // Waited for together with the click: a click that fails leaves no wait behind to end a keep-going run later.
  const [chooser] = await Promise.all([page.waitForEvent('filechooser'), act(['click', 'tech.job.pick-photo'])]);
  await chooser.setFiles(join(camera, 'pump.jpg'));
  // The chip that counts the photos waiting to send: the one status chip in the photos card.
  await page.locator(`${PHOTOS} [data-tone]`).first().waitFor({ state: 'visible', timeout: 15_000 });
  await act(['scroll', 'tech.job.photos']);
  await shot('added');
};
