import { describe, expect, it } from 'vitest';
import { workOrderLookup } from './WorkOrderPicker';

describe('workOrderLookup', () => {
  it('carries the site in the request and in the query key', () => {
    const l = workOrderLookup('pump', 'site-1');
    expect(l.params.siteId).toBe('site-1');
    expect(l.queryKey).toEqual(['wo-lookup', 'pump', 'site-1']);
  });
  it('without a site behaves as before: no site in the request', () => {
    const l = workOrderLookup('', null);
    expect(l.params.siteId).toBeUndefined();
    expect(l.params).toMatchObject({ search: '', status: ['Open', 'InProgress', 'OnHold'], pageSize: 20, sort: 'createdAt', dir: 'desc' });
    expect(workOrderLookup('', undefined).queryKey).toEqual(['wo-lookup', '', null]);
  });
  it('keeps two sites apart in the cache', () => {
    expect(workOrderLookup('a', 'x').queryKey).not.toEqual(workOrderLookup('a', 'y').queryKey);
  });
});
