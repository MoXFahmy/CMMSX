import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

/**
 * 0.42.0 (§6): the Android app may ask for the phone's position once, when the technician presses a button: precise and approximate
 * location, GPS not required to install, and never in the background.
 */
const manifest = readFileSync(fileURLToPath(new URL('../../../mobile/android/app/src/main/AndroidManifest.xml', import.meta.url)), 'utf8');

describe('the Android manifest', () => {
  it('asks for precise and approximate location', () => {
    expect(manifest).toContain('<uses-permission android:name="android.permission.ACCESS_COARSE_LOCATION" />');
    expect(manifest).toContain('<uses-permission android:name="android.permission.ACCESS_FINE_LOCATION" />');
  });

  it('installs on a phone without GPS', () => {
    expect(manifest).toContain('<uses-feature android:name="android.hardware.location.gps" android:required="false" />');
  });

  it('never asks for the position in the background', () => {
    expect(manifest).not.toContain('ACCESS_BACKGROUND_LOCATION');
  });
});
