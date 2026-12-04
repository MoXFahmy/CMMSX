import { describe, expect, it } from 'vitest';
import '@/i18n';
import { renderHtml, withoutStyles } from '@/test/render';
import { ShipmentView } from './ShipmentDialogs';
import { TransfersView } from './TransfersTab';
import type { ShipmentDetail } from './transferMode';

const end = (code: string) => ({ id: code, code, name: `Store ${code}`, siteName: 'Cairo' });
const shipment: ShipmentDetail = {
  id: 's1', number: 'SH-1', status: 'PartlyReceived', from: end('A'), to: end('B'), shippedOn: '2026-12-04', valueInTransit: 30, note: null,
  lines: [{ id: 'l1', partId: 'p1', partNumber: 'P-1', partName: 'Bearing', unit: 'pc', quantity: 5, received: 2, sentBack: 0, lost: 0, inTransit: 3, unitCost: 10 }],
  actions: { receive: true, sendBack: false, closeShort: false },
};
const view = (actions: { receive: boolean; sendBack: boolean; closeShort: boolean }) =>
  withoutStyles(renderHtml(<ShipmentView shipment={shipment} currency="USD" actions={actions} onReceive={() => {}} onSendBack={() => {}} onCloseShort={() => {}} />));

describe('Shipment dialogs', () => {
  it('shows only the actions it is given', () => {
    const h = view({ receive: true, sendBack: false, closeShort: false });
    expect(h).toContain('Receive');
    expect(h).not.toContain('Send back</');
    expect(h).not.toContain('Close short');
    expect(view({ receive: false, sendBack: true, closeShort: true })).toContain('Close short');
  });
  it('labels the list value as shipped cost', () => {
    const h = withoutStyles(renderHtml(<TransfersView rows={[{ id: 's1', number: 'SH-1', from: end('A'), to: end('B'), shippedOn: '2026-12-04', status: 'InTransit', lines: 1, valueInTransit: 30 }]} currency="USD" onOpen={() => {}} />));
    expect(h).toContain('Value in transit (at shipped cost)');
    expect(h).toContain('SH-1');
  });
});
