import { describe, expect, it } from 'vitest';
import i18n from '@/i18n';
import { ApiError } from '@/api/client';
import { renderHtml } from '@/test/render';
import { DevicesNote, refusal } from './DevicesModal';

const outside = new ApiError(400, 'You can only change people whose access is inside yours.', {}, { status: 400, title: 'You can only change people whose access is inside yours.' });

describe('Devices_dialog_shows_the_refusal', () => {
  it("shows the server's refusal instead of saying there are no devices", () => {
    const html = renderHtml(<DevicesNote error={outside} empty />);
    expect(html).toContain('You can only change people whose access is inside yours.');
    expect(html).toContain('role="alert"');
    expect(html).not.toContain('No devices.');
  });

  it('says "No devices." only for a list that loaded and is empty, and nothing for one that has devices', () => {
    expect(renderHtml(<DevicesNote error={null} empty />)).toContain('No devices.');
    expect(renderHtml(<DevicesNote error={null} empty={false} />)).not.toContain('No devices.');
  });

  it('reads the title the server wrote (in the reader\'s language), not the fixed 403 text', () => {
    const arabic = 'يمكنك تعديل الأشخاص الذين يقع وصولهم ضمن وصولك فقط.';
    const forbidden = new ApiError(403, 'You do not have permission to do this.', {}, { status: 403, title: arabic });
    expect(refusal(forbidden, i18n.t)).toBe(arabic);
  });

  it('falls back to a translated "could not load" for an answer without a title, and says nothing without an error', () => {
    expect(refusal(new ApiError(500, 'Request failed (500)', {}, {}), i18n.t)).toBe("Couldn't load the devices. Try again.");
    expect(refusal(new Error('boom'), i18n.t)).toBe("Couldn't load the devices. Try again.");
    expect(refusal(null, i18n.t)).toBeNull();
  });
});
