import { describe, expect, it } from 'vitest';
import { formatBody, pickerToIso, postState, toPickerValue } from './bulletin';

describe('bulletin text', () => {
  it('keeps line breaks, whatever the line ending', () => {
    expect(formatBody('one\ntwo')).toBe('one<br>two');
    expect(formatBody('one\r\ntwo\rthree')).toBe('one<br>two<br>three');
    expect(formatBody('one\n\ntwo')).toBe('one<br><br>two');
    expect(formatBody('')).toBe('');
  });

  it('escapes anything that could be markup', () => {
    expect(formatBody('<script>alert("x")</script>')).toBe('&lt;script&gt;alert(&quot;x&quot;)&lt;/script&gt;');
    expect(formatBody(`Tom & Jerry's <b>show</b>`)).toBe('Tom &amp; Jerry&#39;s &lt;b&gt;show&lt;/b&gt;');
    expect(formatBody('<img src=x onerror=alert(1)>\nnext')).toBe('&lt;img src=x onerror=alert(1)&gt;<br>next');
    // Already-escaped text is escaped again: the post is plain text, so "&lt;" is what the poster typed.
    expect(formatBody('&lt;')).toBe('&amp;lt;');
  });

  it('does not turn addresses into links', () => {
    const out = formatBody('See https://example.com/a?b=1&c=2 or www.example.com');
    expect(out).not.toContain('<a');
    expect(out).toBe('See https://example.com/a?b=1&amp;c=2 or www.example.com');
  });

  it('tells where a post is in its run', () => {
    const now = new Date('2026-12-04T10:00:00Z');
    expect(postState({ startsAt: '2026-12-04T09:00:00Z', endsAt: null }, now)).toBe('live');
    expect(postState({ startsAt: '2026-12-01T09:00:00Z', endsAt: '2026-12-05T09:00:00Z' }, now)).toBe('live');
    expect(postState({ startsAt: '2026-12-01T09:00:00Z', endsAt: '2026-12-04T10:00:00Z' }, now)).toBe('ended');
    expect(postState({ startsAt: '2026-12-01T09:00:00Z', endsAt: '2026-12-03T09:00:00Z' }, now)).toBe('ended');
    expect(postState({ startsAt: '2026-12-04T10:00:01Z', endsAt: null }, now)).toBe('coming');
  });

  it('turns what a Mantine 8 date picker gives back into an ISO time', () => {
    // The picker's value is a string "YYYY-MM-DD HH:mm:ss" in local time, never a Date.
    expect(pickerToIso('2026-12-10 08:30:00')).toBe(new Date(2026, 11, 10, 8, 30, 0).toISOString());
    expect(pickerToIso(null)).toBeNull();
    expect(pickerToIso('')).toBeNull();
    expect(pickerToIso('2026-12-10T08:30:00.000Z')).toBe('2026-12-10T08:30:00.000Z');
  });

  it('shows a stored ISO time in the picker as its local string, and back again unchanged', () => {
    const stored = '2026-12-10T08:30:00.000Z';
    const shown = toPickerValue(stored);
    expect(shown).toMatch(/^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2}$/);
    expect(pickerToIso(shown)).toBe(stored);
    expect(toPickerValue(null)).toBeNull();
  });
});
