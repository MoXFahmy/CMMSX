import { describe, expect, it } from 'vitest';
import { renderHtml } from '@/test/render';
import { TrustFrame } from './TrustPage';

describe('the public trust pages frame (0.43.0)', () => {
  it('marks its version line so the help pictures hide it (picture fix 2)', () => {
    expect(renderHtml(<TrustFrame>body</TrustFrame>)).toMatch(/<p[^>]*data-help-mask[^>]*>Version /);
  });
});
