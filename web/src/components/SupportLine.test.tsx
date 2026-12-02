import { describe, expect, it, vi } from 'vitest';
import { renderHtml } from '@/test/render';
import { SupportLine } from './SupportLine';
import { leaveVisit } from './SupportStrip';

const support = { visitId: 'v1', clientId: 'c1', clientName: 'Acme Plant', operatorName: 'Sam Operator' };

describe('SupportLine (0.30.2)', () => {
  it('shows the operator strip and Leave when the operator is in, not the client banner', () => {
    const html = renderHtml(<SupportLine support={support} names={['Lee Two']} />);
    expect(html).toContain("You&#x27;re in Acme Plant as CWorks support (Sam Operator)");
    expect(html).toContain('Leave');
    expect(html).not.toContain('is working in your organization');
  });
  it('shows the client banner otherwise', () => {
    const html = renderHtml(<SupportLine support={null} names={['Lee Two']} />);
    expect(html).toContain('CWorks support (Lee Two) is working in your organization.');
    expect(html).not.toContain('Leave');
  });
});

describe('leaveVisit', () => {
  it('goes to the client the server names', async () => {
    const assign = vi.fn();
    await leaveVisit(support, { post: (async () => ({ clientId: 'c2' })) as never, assign });
    expect(assign).toHaveBeenCalledWith('/operator/clients/c2');
  });
  it('falls back to the visit\'s client when the server names none', async () => {
    const assign = vi.fn();
    await leaveVisit(support, { post: (async () => ({ clientId: '' })) as never, assign });
    expect(assign).toHaveBeenCalledWith('/operator/clients/c1');
  });
});
