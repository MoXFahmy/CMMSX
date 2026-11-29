import { describe, expect, it } from 'vitest';
import { assetTone, criticalityTone, priorityTone, requestTone, toneColor, toneMantine, toneOfColor, woTone, type Tone } from './tones';

describe('status tones (ruling P4)', () => {
  it.each([
    ['Open', 'open'], ['InProgress', 'running'], ['OnHold', 'waiting'], ['Completed', 'done'], ['Closed', 'done'], ['Cancelled', 'neutral'],
  ] as const)('work order %s is %s', (s, tone) => expect(woTone(s)).toBe(tone));
  it.each([['Urgent', 'stopped'], ['High', 'warning'], ['Medium', 'neutral'], ['Low', 'neutral']] as const)('priority %s is %s', (p, tone) => expect(priorityTone(p)).toBe(tone));
  it.each([['New', 'open'], ['Approved', 'done'], ['Rejected', 'stopped'], ['Cancelled', 'neutral'], ['Closed', 'neutral']] as const)('request %s is %s', (s, tone) => expect(requestTone(s)).toBe(tone));
  it.each([['Active', 'running'], ['UnderRepair', 'warning'], ['Inactive', 'neutral'], ['InStorage', 'neutral'], ['Disposed', 'neutral']] as const)('asset %s is %s', (s, tone) => expect(assetTone(s)).toBe(tone));
  it.each([['Critical', 'stopped'], ['High', 'warning'], ['Medium', 'neutral'], ['Low', 'neutral']] as const)('criticality %s is %s', (c, tone) => expect(criticalityTone(c)).toBe(tone));

  const all: Tone[] = ['stopped', 'warning', 'caution', 'running', 'done', 'waiting', 'open', 'neutral'];
  it('never uses the action colour for a status', () => {
    for (const t of all) expect(toneColor(t)).toBe(`var(--cmx-${t})`);
    for (const t of all) expect(toneColor(t)).not.toContain('action');
  });
  it('names a Mantine colour for every tone (chart and border consumers)', () => {
    expect(toneMantine('stopped')).toBe('red');
    expect(toneMantine('warning')).toBe('orange');
    expect(toneMantine('running')).toBe('teal');
    expect(toneMantine('done')).toBe('green');
    for (const t of all) expect(toneMantine(t)).not.toBe('blue');
  });
});

describe('toneOfColor', () => {
  it('maps the helpers\' Mantine colour names to tones', () => {
    expect(toneOfColor('red')).toBe('stopped');
    expect(toneOfColor('orange')).toBe('warning');
    expect(toneOfColor('yellow')).toBe('caution');
    expect(toneOfColor('teal')).toBe('running');
    expect(toneOfColor('green')).toBe('done');
    expect(toneOfColor('blue')).toBe('open');
    expect(toneOfColor('gray')).toBe('neutral');
    expect(toneOfColor('dark')).toBe('neutral');
    expect(toneOfColor('red.6')).toBe('stopped');
    expect(toneOfColor(undefined)).toBe('neutral');
  });
});
