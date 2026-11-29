import { describe, expect, it } from 'vitest';
import { pressed, renderHtml } from '@/test/render';
import '@/i18n';
import { AnswerButtons } from './AnswerButtons';

describe('answer buttons', () => {
  it('stay small on the web page and show the chosen answer pressed', () => {
    const html = renderHtml(<AnswerButtons value="NotOk" onChange={() => {}} />);
    expect(html).toMatch(/data-size="xs"/);
    expect(html).not.toMatch(/data-size="lg"/);
    expect(pressed(html)).toBe('Not OK');
  });

  it('grow to phone size only when asked', () => {
    const html = renderHtml(<AnswerButtons value="Ok" large onChange={() => {}} />);
    expect(html).toMatch(/data-size="lg"/);
    expect(pressed(html)).toBe('OK');
  });
});
