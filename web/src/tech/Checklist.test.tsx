import { describe, expect, it } from 'vitest';
import { pressed, renderHtml } from '@/test/render';
import { Checklist } from './Checklist';
import type { TechJob, TechStep } from './types';

const step = (s: Partial<TechStep>): TechStep => ({ id: 's1', sequence: 1, description: 'Oil pressure', isDone: false, type: 'Check', ...s });
const render = (x: TechStep) => renderHtml(
  <Checklist job={{ id: 'w1', tasks: [x], roundAssets: [], files: [], asset: { id: 'a1' } } as unknown as TechJob} meters={[]} stepPhotos={{}}
    onChange={() => {}} onPhoto={() => {}} />);

describe('phone checklist', () => {
  it('keeps the free-text reading on every type of step', () => {
    for (const type of ['Check', 'Number', 'Meter', 'Text'] as const) {
      const html = render(step({ type, reading: '3.2 bar', meterId: 'm1' }));
      expect(html, type).toMatch(/<input[^>]*placeholder="Reading"[^>]*value="3.2 bar"|<input[^>]*value="3.2 bar"[^>]*placeholder="Reading"/);
    }
  });

  it('shows the chosen answer as a button that can be tapped again', () => {
    expect(pressed(render(step({ answer: 'Ok', isDone: true })))).toBe("OK");
  });
});

describe('phone checklist, Control Room (0.29.3)', () => {
  const withPoint = (x: TechStep) => renderHtml(
    <Checklist job={{ id: 'w1', tasks: [x], roundAssets: [], files: [], asset: { id: 'a1' } } as unknown as TechJob}
      bundle={{ points: [{ id: 'p1', unit: 'V', decimals: 1, alertLow: 24, alertHigh: 27.6 }] } as never} meters={[]} stepPhotos={{}} onChange={() => {}} onPhoto={() => {}} />);

  it('shows the normal range under a reading when the step has limits', () => {
    const text = (h: string) => h.replace(/<[^>]+>/g, '');
    expect(text(withPoint(step({ type: 'Number', measurementPointId: 'p1' })))).toContain('Normal 24.0–27.6 V');
    expect(withPoint(step({ type: 'Number', measurementPointId: 'p1' }))).toMatch(/dir="ltr" class="cmx-code">24.0–27.6 V/);
    expect(text(render(step({ type: 'Number' })))).not.toContain('Normal ');
  });

  it('numbers the steps and counts the done ones', () => {
    const html = render(step({ answer: 'Ok', isDone: true }));
    expect(html).toContain('1 of 1 done');
    expect(html).toMatch(/class="tech-step-num"[^>]*data-done="true"/);
  });

  it('uses large answer buttons on the phone (48 px or more)', () => {
    expect(render(step({}))).toMatch(/<button[^>]*data-size="lg"[^>]*aria-pressed/);
  });
});
