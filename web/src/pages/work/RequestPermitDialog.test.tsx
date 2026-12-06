import { describe, expect, it } from 'vitest';
import type { PermitTypeRow, WorkOrderDetail } from '@/api/types';
import { renderSeeded } from '@/test/render';
import { RequestPermitForm } from './RequestPermitDialog';

const type = (id: string, code: string, qualificationIds: string[] = []) => ({ id, code, name: code, nameAr: null, qualificationIds }) as unknown as PermitTypeRow;
const types = [type('t-hot', 'HOT'), type('t-elec', 'ELEC', ['q-licence'])];
const w = { id: 'w1', siteId: 's1', status: 'Open', contractors: [] } as unknown as Pick<WorkOrderDetail, 'id' | 'contractors' | 'siteId' | 'status'>;
const render = (permitTypeId: string, wo = w) => renderSeeded(
  <RequestPermitForm w={wo} permitTypeId={permitTypeId} onClose={() => {}} onDone={async () => {}} />,
  [[['permit-types', 'active'], types], [['suppliers', 'lookup', 'contractor'], []], [['employees', 'lookup', 's1'], []]]);
const requestButton = (html: string) => html.match(/<button[^>]*type="submit"[^>]*>/)?.[0] ?? '';

describe('requesting a permit whose type asks for qualifications (B2)', () => {
  it('shows the sentence and disables Request while the holder is only a typed name', () => {
    const html = render('t-elec');
    expect(html).toContain('Choose the holder from your people or a contractor company.');
    expect(requestButton(html)).toContain('disabled');
  });
  it('leaves Request enabled for a type that lists none (HOT)', () => {
    const html = render('t-hot');
    expect(html).not.toContain('Choose the holder from your people or a contractor company.');
    expect(requestButton(html)).not.toContain('disabled');
  });
  it('is enabled when the work order already has a contractor company, which is the proposed holder', () => {
    const html = render('t-elec', { ...w, contractors: [{ supplierId: 'c1', companyName: 'Delta' }] } as unknown as typeof w);
    expect(html).not.toContain('Choose the holder from your people or a contractor company.');
    expect(requestButton(html)).not.toContain('disabled');
  });
});
