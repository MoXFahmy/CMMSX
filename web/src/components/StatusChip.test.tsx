import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { StatusChip } from './StatusChip';
import { CodeText } from './CodeText';
import { WoStatusBadge, PriorityBadge } from './WorkBadges';
import { StoppedBadge } from './AccessWindowsEditor';

describe('StatusChip', () => {
  it('shows the word, the tone and an icon', () => {
    const html = renderHtml(<StatusChip tone="running" label="In progress" />);
    expect(html).toContain('In progress');
    expect(html).toContain('data-tone="running"');
    expect(html).toContain('<svg');
    expect(html).toContain('aria-hidden');
  });
  it('a custom colour keeps the word and the tone icon', () => {
    const html = renderHtml(<StatusChip tone="warning" label="Rush" customColor="grape" />);
    expect(html).toContain('Rush');
    expect(html).toContain('<svg');
    expect(html).not.toContain('data-tone="warning"');
  });
  it('the existing badges render through it', () => {
    expect(renderHtml(<WoStatusBadge status="InProgress" />)).toContain('data-tone="running"');
    expect(renderHtml(<PriorityBadge value="Urgent" />)).toContain('data-tone="stopped"');
    expect(renderHtml(<StoppedBadge show />)).toContain('data-tone="stopped"');
  });
});

describe('CodeText', () => {
  it('is an LTR monospaced span', () => {
    const html = renderHtml(<CodeText>WO-000123</CodeText>);
    expect(html).toContain('dir="ltr"');
    expect(html).toContain('cmx-code');
    expect(html).toContain('WO-000123');
  });
});
