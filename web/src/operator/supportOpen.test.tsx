import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { OpenClientBody, Visits, canOpen, visitEnd } from './ClientPage';
import type { ClientVisit } from './clients';

const visit = (i: number, over: Partial<ClientVisit> = {}): ClientVisit => ({
  operatorName: `Op ${i}`, startedAt: `2026-12-01T${String(10 + (i % 10)).padStart(2, '0')}:00:00Z`, endedAt: '2026-12-01T12:00:00Z', endedHow: 'Left', reason: null, ...over,
});

describe('canOpen', () => {
  it('is false only for a suspended or due-for-deletion client', () => {
    expect(canOpen('Suspended')).toBe(false);
    expect(canOpen('DueForDeletion')).toBe(false);
    for (const s of ['Active', 'EndingSoon', 'ReadOnly']) expect(canOpen(s)).toBe(true);
  });
});

describe('Open client dialog', () => {
  it('names the client and the operator, tells about the e-mail and the browser, and limits the reason to 200', () => {
    const html = renderHtml(<OpenClientBody clientName="MEG Engineering" operatorName="Owner Person" reason="" onReason={() => {}} />);
    expect(html).toContain('Open MEG Engineering as CWorks support');
    expect(html).toContain('CWorks (Owner Person)');
    expect(html).toContain('once a day');
    expect(html).toContain('This browser is signed out of any CMX organization it&#x27;s signed in to.');
    expect(html).toContain('Reason (optional, shown to the client)');
    expect(html).toContain('maxLength="200"');
  });
});

describe('Visits', () => {
  it('shows the first 20 of 25, newest first, with how each ended', () => {
    const rows = Array.from({ length: 25 }, (_, i) => visit(i));
    const html = renderHtml(<Visits visits={rows} />);
    expect(html.match(/<tr/g)!.length).toBe(21); // header + 20
    expect(html).toContain('Op 19');
    expect(html).not.toContain('Op 20<');
  });
  it('words every end reason and an open visit', () => {
    expect(visitEnd('Left')).toBe('Left');
    expect(visitEnd('ConsoleSignedOut')).toBe('Signed out of the console');
    expect(visitEnd('ConsoleSessionEnded')).toBe('Console session ended');
    expect(visitEnd('OperatorChanged')).toBe('Operator reset or deactivated');
    expect(visitEnd('OpenedAnother')).toBe('Opened another client');
    expect(visitEnd('Network')).toBe("Outside CWorks' networks");
    expect(visitEnd('ClientUnavailable')).toBe('Client suspended or deleted');
    expect(visitEnd(null)).toBe('Still inside');
  });
  it('shows the reason and an empty note', () => {
    expect(renderHtml(<Visits visits={[visit(1, { reason: 'Training session' })]} />)).toContain('Training session');
    expect(renderHtml(<Visits visits={[]} />)).toContain('No visits yet.');
  });
});
