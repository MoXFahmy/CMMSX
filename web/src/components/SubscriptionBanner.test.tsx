import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { SubscriptionBanner } from './SubscriptionBanner';

const setup = { state: 'Active', endsOn: null, readOnlyUntil: null, setup: true };
const readOnly = { state: 'ReadOnly', endsOn: '2027-03-01', readOnlyUntil: '2027-03-15', setup: true };

describe('SubscriptionBanner in a CWorks support visit (0.30.1)', () => {
  it('leaves the setup notice out for CWorks support and keeps it for the organization\'s people', () => {
    expect(renderHtml(<SubscriptionBanner subscription={setup} inVisit />)).not.toContain('4CSQL');
    expect(renderHtml(<SubscriptionBanner subscription={setup} />)).toContain('CWorks is moving your data from 4CSQL.');
  });
  it('keeps the read-only notice in a visit', () => {
    expect(renderHtml(<SubscriptionBanner subscription={readOnly} inVisit />)).toContain('Your CMX subscription ended on');
  });
});
