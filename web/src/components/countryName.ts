/**
 * A country's name in the reader's language from its two-letter code (0.30.0: the country a device signed in from). The browser knows the
 * names (Intl.DisplayNames); a code it doesn't know, or a browser without it, shows the code itself.
 */
export function countryName(code: string | null | undefined, language: string): string | null {
  if (!code) return null;
  try { return new Intl.DisplayNames([language], { type: 'region' }).of(code.toUpperCase()) ?? code; } catch { return code; }
}
