import { describe, expect, it, vi } from 'vitest';
import '@/i18n';
import { renderHtml } from '@/test/render';
import { TwoStepForm } from './TwoStepForm';

const noop = () => {};

describe('the second step of signing in (0.30.0)', () => {
  it('asks for the authenticator code, with a way to use a recovery code', () => {
    const html = renderHtml(<TwoStepForm methods={['authenticator', 'recovery']} busy={false} onSubmit={noop} onBack={noop} />);
    expect(html).toContain('Authenticator code');
    expect(html).toContain('Use a recovery code');
    expect(html).toContain('autoComplete="one-time-code"'); // the phone offers the code from its authenticator app
    expect(html).toContain('Back to sign in');
  });

  it('asks only for a recovery code when that is all there is, and no switch', () => {
    const html = renderHtml(<TwoStepForm methods={['recovery']} busy={false} onSubmit={noop} onBack={noop} />);
    expect(html).toContain('Recovery code');
    expect(html).not.toContain('Use the authenticator code');
    expect(html).not.toContain('Use a recovery code');
  });

  it('shows the server\'s own words for a wrong code, and its note about the clock', () => {
    const html = renderHtml(<TwoStepForm methods={['authenticator']} busy={false} error="That code didn't work." hint="Check that your phone's clock is right." onSubmit={vi.fn()} onBack={noop} />);
    expect(html).toContain('role="alert"');
    expect(html).toContain('That code didn&#x27;t work.');
    expect(html).toContain('Check that your phone&#x27;s clock is right.');
  });

  it('shows no code box when the only method is a passkey (the button is the way in)', () => {
    const html = renderHtml(<TwoStepForm methods={['passkey']} busy={false} passkey={<button type="button">Use a passkey instead</button>} onSubmit={noop} onBack={noop} />);
    expect(html).not.toContain('Authenticator code');
    expect(html).toContain('Use a passkey instead');
  });
});
