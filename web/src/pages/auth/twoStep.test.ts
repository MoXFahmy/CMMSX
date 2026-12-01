import { describe, expect, it } from 'vitest';
import { ApiError } from '@/api/client';
import { codesFile, codesFileName, isPhone, looksLikeRecoveryCode, methodsOf, normaliseCode, otpauthHref, passkeysOffered, proofOf, titleOf, usableMethods } from './twoStep';

describe('codes (0.30.0)', () => {
  it('normaliseCode keeps the digits, at most six', () => {
    expect(normaliseCode(' 123 456 ')).toBe('123456');
    expect(normaliseCode('12-34-56-78')).toBe('123456');
    expect(normaliseCode('abc')).toBe('');
    expect(normaliseCode('١٢٣٤٥٦')).toBe(''); // only ASCII digits: the server reads those
  });

  it('looksLikeRecoveryCode tells a recovery code from an authenticator code', () => {
    expect(looksLikeRecoveryCode('abcd-2345')).toBe(true);
    expect(looksLikeRecoveryCode('ABCD 2345')).toBe(true);
    expect(looksLikeRecoveryCode('abcd2345')).toBe(true);
    expect(looksLikeRecoveryCode('123456')).toBe(false);
    expect(looksLikeRecoveryCode('123 456')).toBe(false);
    expect(looksLikeRecoveryCode('')).toBe(false);
    expect(looksLikeRecoveryCode('abcd-23')).toBe(false);
  });

  it('proofOf sends what was typed in the field the server reads', () => {
    expect(proofOf('')).toEqual({});
    expect(proofOf('   ')).toEqual({});
    expect(proofOf(' 123 456 ')).toEqual({ code: '123456' });
    expect(proofOf('abcd-2345')).toEqual({ recoveryCode: 'abcd-2345' });
    // /recovery-codes and /off read only `code`, which takes either kind.
    expect(proofOf('abcd-2345', 'codeOnly')).toEqual({ code: 'abcd-2345' });
    expect(proofOf('123456', 'codeOnly')).toEqual({ code: '123456' });
  });
});

describe('methodsOf', () => {
  it('keeps the known methods in the server\'s order, once each', () => {
    expect(methodsOf({ code: 'two-step', methods: ['authenticator', 'recovery', 'passkey'] })).toEqual(['authenticator', 'recovery', 'passkey']);
    expect(methodsOf({ methods: ['passkey', 'sms', 'passkey', 'authenticator'] })).toEqual(['passkey', 'authenticator']);
  });
  it('is empty for anything else', () => {
    expect(methodsOf(null)).toEqual([]);
    expect(methodsOf({})).toEqual([]);
    expect(methodsOf({ methods: 'authenticator' })).toEqual([]);
  });
});

describe('passkeysOffered', () => {
  const chrome = 'Mozilla/5.0 (Macintosh) AppleWebKit/537.36 Chrome/120 Safari/537.36';
  it('is true on the public host with a browser that has WebAuthn', () => {
    expect(passkeysOffered(chrome, 'cmx.cworks.com.eg', 'cmx.cworks.com.eg', true)).toBe(true);
    expect(passkeysOffered(chrome, 'CMX.cworks.com.eg', 'cmx.cworks.com.eg', true)).toBe(true);
    expect(passkeysOffered(chrome, 'cmx.cworks.com.eg', null, true)).toBe(true); // no public address set: the server uses the request's own
  });
  it('is false in the Android app', () => {
    expect(passkeysOffered('Mozilla/5.0 (Linux; Android 15) 4CCMMS-Android/0.30.0', 'cmx.cworks.com.eg', 'cmx.cworks.com.eg', true)).toBe(false);
  });
  it('is false on the CloudFront address and any host other than the public one', () => {
    expect(passkeysOffered(chrome, 'dxvjhwlc6echh.cloudfront.net', 'cmx.cworks.com.eg', true)).toBe(false);
    expect(passkeysOffered(chrome, 'dxvjhwlc6echh.cloudfront.net', null, true)).toBe(false);
    expect(passkeysOffered(chrome, 'other.example.com', 'cmx.cworks.com.eg', true)).toBe(false);
  });
  it('uses the host the server names, with the port left out', () => {
    expect(passkeysOffered(chrome, 'cmx.cworks.com.eg:443', 'cmx.cworks.com.eg', true)).toBe(true);
    expect(passkeysOffered(chrome, 'cmx2.cworks.com.eg', 'cmx.cworks.com.eg', true)).toBe(false);
  });
  it('is false when the browser has no WebAuthn', () => {
    expect(passkeysOffered(chrome, 'cmx.cworks.com.eg', 'cmx.cworks.com.eg', false)).toBe(false);
  });
});

describe('recovery codes file', () => {
  const codes = ['ABCD-2345', 'EFGH-6789', 'JKMN-2345', 'PQRS-6789', 'TVWX-2345', 'YZAB-6789', 'CDEF-2345', 'GHJK-6789', 'MNPQ-2345', 'RSTV-6789'];
  const now = new Date(Date.UTC(2026, 11, 3, 9, 30));
  it('has one code per line, the organization and the date', () => {
    const text = codesFile(codes, 'Acme Plant', { now });
    const lines = text.split(/\r?\n/);
    expect(lines.filter((l) => /^[A-Z0-9]{4}-[A-Z0-9]{4}$/.test(l))).toEqual(codes);
    expect(text).toContain('Acme Plant');
    expect(text).toContain('2026-12-03');
  });
  it('takes its heading and note in the reader\'s language', () => {
    const text = codesFile(codes, 'Acme', { now, title: 'رموز الاسترداد', note: 'كل رمز يعمل مرة واحدة' });
    expect(text).toContain('رموز الاسترداد');
    expect(text).toContain('كل رمز يعمل مرة واحدة');
  });
  it('names the file by date', () => {
    expect(codesFileName(now)).toBe('cmx-recovery-codes-2026-12-03.txt');
  });
});

describe('phone helpers', () => {
  it('isPhone recognises phones and the Android app', () => {
    expect(isPhone('Mozilla/5.0 (iPhone; CPU iPhone OS 17_0 like Mac OS X) Mobile/15E148')).toBe(true);
    expect(isPhone('Mozilla/5.0 (Linux; Android 15) 4CCMMS-Android/0.30.0')).toBe(true);
    expect(isPhone('Mozilla/5.0 (Macintosh; Intel Mac OS X) Chrome/120')).toBe(false);
  });
  it('otpauthHref only returns an authenticator address', () => {
    expect(otpauthHref('otpauth://totp/CMX:a%40b?secret=ABC&issuer=CMX')).toBe('otpauth://totp/CMX:a%40b?secret=ABC&issuer=CMX');
    expect(otpauthHref('javascript:alert(1)')).toBeNull();
    expect(otpauthHref('')).toBeNull();
    expect(otpauthHref(undefined)).toBeNull();
  });
});

describe('titleOf', () => {
  it('shows the server\'s title (already in the reader\'s language), not a fixed message', () => {
    expect(titleOf({ message: 'You do not have permission to do this.', body: { title: 'Sign in on the web with your passkey.' } })).toBe('Sign in on the web with your passkey.');
    expect(titleOf(new Error('The passkey wasn\'t used.'))).toBe('The passkey wasn\'t used.'); // made here, already translated
    expect(titleOf('x')).toBe('Something went wrong. Try again.');
  });

  it('never shows English the reader didn\'t choose: browser errors and the client\'s fixed texts are translated (E1)', async () => {
    const { default: i18n } = await import('@/i18n');
    try {
      await i18n.changeLanguage('ar');
      const ar = (key: string) => i18n.t(key);
      expect(titleOf(new DOMException('The operation either timed out or was not allowed.', 'SecurityError'))).toBe(ar('auth.somethingWrong'));
      expect(titleOf(new TypeError('Failed to fetch'))).toBe(ar('auth.somethingWrong'));
      expect(titleOf(new ApiError(0, 'No connection. Check your signal and try again.'))).toBe(ar('auth.noConnection'));
      expect(titleOf(new ApiError(403, 'You do not have permission to do this.'))).toBe(ar('auth.somethingWrong'));
      expect(ar('auth.somethingWrong')).not.toMatch(/[A-Za-z]/);
    } finally { await i18n.changeLanguage('en'); }
  });
});

describe('usableMethods', () => {
  it('drops the passkey where passkeys are not offered, leaving nothing for a passkey-only person', () => {
    expect(usableMethods(['passkey'], false)).toEqual([]);
    expect(usableMethods(['authenticator', 'recovery', 'passkey'], false)).toEqual(['authenticator', 'recovery']);
    expect(usableMethods(['passkey', 'recovery'], true)).toEqual(['passkey', 'recovery']);
  });
});
