import { describe, expect, it } from 'vitest';
import { defaultMode, receiveBody, shipmentActions } from './transferMode';

describe('defaultMode', () => {
  it('defaultMode ships between sites', () => {
    expect(defaultMode('cairo', 'alex', false)).toBe('ship');
  });
  it('defaultMode is now within a site', () => {
    expect(defaultMode('cairo', 'cairo', false)).toBe('now');
  });
  it('defaultMode is now for serial parts', () => {
    expect(defaultMode('cairo', 'alex', true)).toBe('now');
  });
});

describe('shipment dialogs', () => {
  it('receive sends only lines with a quantity, in transit by default', () => {
    const lines = [{ id: 'a', inTransit: 5 }, { id: 'b', inTransit: 2 }, { id: 'c', inTransit: 0 }];
    expect(receiveBody(lines, { b: 1 }, '2026-12-04')).toEqual({ date: '2026-12-04', lines: [{ lineId: 'a', quantity: 5 }, { lineId: 'b', quantity: 1 }] });
  });
  it('actions need inventory.transact and the server flag', () => {
    const flags = { receive: true, sendBack: false, closeShort: true };
    expect(shipmentActions(flags, true)).toEqual({ receive: true, sendBack: false, closeShort: true });
    expect(shipmentActions(flags, false)).toEqual({ receive: false, sendBack: false, closeShort: false });
  });
});
