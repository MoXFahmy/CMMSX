import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { SupportBanner } from './SupportBanner';

describe('SupportBanner (0.30.1)', () => {
  it('names the people from CWorks who are in', () => {
    const html = renderHtml(<SupportBanner names={['Sam Operator']} />);
    expect(html).toContain('CWorks support (Sam Operator) is working in your organization.');
  });
  it('shows nothing when nobody is in', () => {
    expect(renderHtml(<SupportBanner names={[]} />)).not.toContain('<div');
    expect(renderHtml(<SupportBanner names={undefined} />)).not.toContain('<div');
  });
});
