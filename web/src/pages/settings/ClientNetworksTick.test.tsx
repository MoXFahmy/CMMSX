import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { ClientNetworksTick } from './NetworksRule';

describe('the allowed-networks confirmation in a CWorks support visit (0.30.1)', () => {
  it('shows the tick only when a support visit is passed', () => {
    const html = renderHtml(<ClientNetworksTick inVisit checked={false} onChange={() => undefined} />);
    expect(html).toContain('office networks.');
    expect(html).toContain('type="checkbox"');
    expect(renderHtml(<ClientNetworksTick inVisit={false} checked={false} onChange={() => undefined} />)).not.toContain('<input');
  });
});
