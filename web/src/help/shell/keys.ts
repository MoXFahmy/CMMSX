/** What the key rule needs of an event's target: an element, or null. A fake in tests. */
export type KeyTarget = { tagName?: string; isContentEditable?: boolean; getAttribute?(n: string): string | null; closest?(s: string): unknown } | null;

/** Elements whose keys belong to the person typing (the signature pad is a canvas). */
const FIELDS = new Set(['INPUT', 'TEXTAREA', 'SELECT', 'CANVAS']);
const TYPING_ROLES = new Set(['combobox', 'textbox']);
/** A typing ancestor of the target (Mantine's comboboxes and rich text sit inside one). */
const TYPING_ANCESTOR = '[role=combobox],[role=textbox],[contenteditable]';

/** A key press as the help key rule reads it: the character typed (`key`), never the key's place on the keyboard (`code`). */
export type HelpKey = { key: string; ctrlKey?: boolean; metaKey?: boolean; altKey?: boolean; target: KeyTarget };

/**
 * D26 (Review Focus 3): true when a key press opens help. `?`, the Arabic `؟` (Shift+/ on an Arabic keyboard) or F1, read from the character
 * typed, so `?` works on any layout and Shift on the key where the US slash sits does not (it types `_` on a German keyboard; carry-over 6);
 * never with Ctrl, Meta or Alt held, and never while the person is typing in a field, an editable text, a combobox or on the signature pad.
 */
export function shouldOpenHelp(e: HelpKey): boolean {
  if (e.ctrlKey || e.metaKey || e.altKey) return false;
  if (!(e.key === '?' || e.key === '؟' || e.key === 'F1')) return false;
  return !isTyping(e.target);
}

/**
 * The window's key handler (Task 5, controller ruling 5): a key that opens help (shouldOpenHelp) is the help's alone, so the browser's own
 * use of it is cancelled for every such key, not only F1 (the browser's help): `?` and `؟` too, which would otherwise also start a
 * page's find-as-you-type or reach a key handler further on. Other keys are left alone.
 */
export function onHelpKey(e: HelpKey & { preventDefault(): void }, open: () => void): void {
  if (!shouldOpenHelp(e)) return;
  e.preventDefault();
  open();
}

/**
 * True while the person is typing in `t`: a field, an editable text, a combobox or the signature pad. The help key leaves those alone, and
 * so does the drawer's Esc (shouldCloseHelp in ../drawerPanel.ts, loaded with the drawer).
 */
export function isTyping(t: KeyTarget): boolean {
  if (!t) return false;
  if (t.tagName && FIELDS.has(t.tagName.toUpperCase())) return true;
  if (t.isContentEditable) return true;
  if (TYPING_ROLES.has(t.getAttribute?.('role') ?? '')) return true;
  return !!t.closest?.(TYPING_ANCESTOR);
}
