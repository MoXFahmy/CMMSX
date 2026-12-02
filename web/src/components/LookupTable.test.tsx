import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { LookupTable, supportsCatchAll } from './LookupTable';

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
});
