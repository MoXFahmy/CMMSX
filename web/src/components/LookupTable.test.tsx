import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, renderSeeded, withoutStyles } from '@/test/render';
import { LookupTable, lookupBody, supportsCatchAll } from './LookupTable';

describe('catch-all codes (0.31.0)', () => {
  it('only symptoms, causes and remedies can be catch-all', () => {
    for (const p of ['/symptoms', '/failure-codes', '/remedies']) expect(supportsCatchAll(p)).toBe(true);
    for (const p of ['/cancel-reasons', '/availability-types', '/contract-types']) expect(supportsCatchAll(p)).toBe(false);
  });

  it('those lists get a Catch-all column, the others do not', () => {
    const table = (path: string) => withoutStyles(renderHtml(<LookupTable path={path} title="T" newLabel="New" editable={false} />));
    expect(table('/failure-codes')).toContain('Catch-all');
    expect(table('/cancel-reasons')).not.toContain('Catch-all');
  });

  it('sends isCatchAll only for the lists that support it', () => {
    const v = { code: 'C', name: 'N', nameAr: '', color: '#fff', isActive: true, kind: 'Away', isCatchAll: false };
    expect(lookupBody(v, { kinds: true, bilingual: false, catchAll: supportsCatchAll('/availability-types') })).not.toHaveProperty('isCatchAll');
    expect(lookupBody(v, { kinds: false, bilingual: true, catchAll: supportsCatchAll('/cancel-reasons') })).not.toHaveProperty('isCatchAll');
    expect(lookupBody({ ...v, isCatchAll: true }, { kinds: false, bilingual: true, catchAll: true })).toMatchObject({ isCatchAll: true, nameAr: '' });
  });
});

describe('LookupTable extra line (0.39.0)', () => {
  const rows = [{ id: 'a', code: 'BRG', name: 'Bearing wear', isActive: true }, { id: 'b', code: 'LEAK', name: 'Seal leak', isActive: true }];
  const show = (extra?: (r: { id: string }) => string | null) => renderSeeded(
    <LookupTable path="/failure-codes" title="Causes" newLabel="New cause" editable={false} extra={extra} />, [[['failure-codes'], rows]]);
  it('shows the extra line under the name of each row', () => {
    const html = show((r) => (r.id === 'a' ? 'Pumps: Bearing seizure · Fans: Bearing noise' : null));
    expect(html).toContain('Bearing wear');
    expect(html).toContain('Pumps: Bearing seizure · Fans: Bearing noise');
  });
  it('shows nothing extra when the list has no extra', () => {
    const html = show();
    expect(html).toContain('Bearing wear');
    expect(html).not.toContain('Pumps:');
  });
});
