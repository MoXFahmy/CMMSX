import type { TFunction } from 'i18next';

// ---- Server sentences the web can show in the reader's language (the bulk answers arrive in English) ----

/** One gate item (spec "Decided in this plan") as the server words it, and the locale key that words it for the reader. */
const ITEMS: [RegExp, string, string[]][] = [
  [/^(.+): no permit requested$/, 'permitNone', ['type']],
  [/^(.+): (\S+) is requested, not issued$/, 'permitRequested', ['type', 'number']],
  [/^(.+): (\S+) is approved, not issued$/, 'permitApproved', ['type', 'number']],
  [/^(.+): (\S+) is suspended$/, 'permitSuspended', ['type', 'number']],
  [/^(.+): (\S+) has expired$/, 'permitExpired', ['type', 'number']],
  [/^(.+): (\S+) was issued after this start$/, 'permitLate', ['type', 'number']],
  [/^(.+): not applied$/, 'lockNotApplied', ['code']],
  [/^(.+): not checked$/, 'lockNotChecked', ['code']],
  [/^(.+): removed$/, 'lockRemoved', ['code']],
];

function heldItem(t: TFunction, item: string): string {
  for (const [pattern, key, names] of ITEMS) {
    const m = pattern.exec(item);
    if (m) return t(`safety.gate.item.${key}`, Object.fromEntries(names.map((n, i) => [n, m[i + 1]])));
  }
  return item;
}

/**
 * The reason a bulk or group answer gives for a row it put On hold, in the reader's language where it is a sentence the web knows: a reopen's hold
 * (with the note it came with in front, and each item), or a permit or lock added to running work. Anything else is shown as sent.
 */
export function heldReason(t: TFunction, reason: string): string {
  const reopened = /^(.*?)\s*Reopened and put on hold: (.*)\.$/s.exec(reason);
  if (reopened) {
    const items = reopened[2].split('; ').map((i) => heldItem(t, i)).join('; ');
    const note = reopened[1] ? `${reopened[1]} ` : '';
    return `${note}${t('safety.gate.reopenedHeldWith', { items })}`;
  }
  if (reason === 'Put on hold: a permit or lock was added while the work was in progress.') return t('safety.gate.addedHeld');
  return reason;
}
