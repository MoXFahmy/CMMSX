import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { PasswordStep, RecoveryCodesStep, passwordProblem } from './SetupPage';

const codes = ['AAAA-1111', 'BBBB-2222', 'CCCC-3333', 'DDDD-4444', 'EEEE-5555', 'FFFF-6666', 'GGGG-7777', 'HHHH-8888', 'JJJJ-9999', 'KKKK-0000'];
const continueButton = (html: string) => html.match(/<button[^>]*>(?:(?!<\/button>)[\s\S])*Continue[\s\S]*?<\/button>/)![0];

describe('console setup page (0.29.4)', () => {
  it('shows the recovery codes, and Continue stays disabled until "I\'ve saved these" is ticked', () => {
    const before = renderHtml(<RecoveryCodesStep codes={codes} saved={false} onSaved={() => {}} onContinue={() => {}} />);
    for (const c of codes) expect(before).toContain(c);
    expect(before).toContain('I&#x27;ve saved these');
    expect(continueButton(before)).toMatch(/disabled/);
    const after = renderHtml(<RecoveryCodesStep codes={codes} saved onSaved={() => {}} onContinue={() => {}} />);
    expect(continueButton(after)).not.toMatch(/disabled/);
  });

  it('offers a Copy button for the codes', () => {
    expect(renderHtml(<RecoveryCodesStep codes={codes} saved={false} onSaved={() => {}} onContinue={() => {}} />)).toContain('Copy');
  });

  it('states the 12 to 128 character rule on the password step', () => {
    const html = renderHtml(<PasswordStep email="a@b.c" fullName="Ana" busy={false} error={null} onSubmit={() => {}} />);
    expect(html).toContain('12');
    expect(html).toContain('128');
    expect(passwordProblem('short')).toMatch(/12/);
    expect(passwordProblem('x'.repeat(129))).toMatch(/128/);
    expect(passwordProblem('x'.repeat(12))).toBeNull();
  });
});
