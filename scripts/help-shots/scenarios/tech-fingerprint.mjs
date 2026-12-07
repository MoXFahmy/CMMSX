// Guide tech-fingerprint (0.43.0, picture fix 1 S4): "Unlock with fingerprint or face" shows only inside the Android app, on a phone that
// can (web/src/tech/native.ts asks window.Capacitor's NativeBiometric plugin). This page gets that bridge, as the camera and GPS are faked:
// a sensor that is there and is never asked, because no step turns the switch on. Set on this page only, then the Sync page is opened
// again inside the app so the switch reads it; the next guide's goto loads a fresh page without it.
export default async ({ page, shot, act }) => {
  await page.evaluate(() => {
    const plugin = { isAvailable: async () => ({ isAvailable: true }), verifyIdentity: async () => { throw new Error('not asked in the capture'); } };
    Object.defineProperty(window, 'Capacitor', { value: { Plugins: { NativeBiometric: plugin } }, configurable: true });
  });
  await act(['click', 'tech.nav.jobs']);
  await act(['wait', 'tech.jobs.search']);
  await act(['click', 'tech.shell.sync']);
  await act(['wait', 'tech.sync.fingerprint']);
  await act(['wait', 'tech.sync.refresh']);
  await shot('sync');
};
