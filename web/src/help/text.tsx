import type { ReactNode } from 'react';

/** Looks up a label by its locale key (i18next's `t`, or a fake in tests). */
export type TFn = (key: string) => string;

type Token = { kind: 'text' | 'bold' | 'label'; value: string; bold?: boolean };

/** Splits into plain pieces, `**` marks and `[[key]]` labels; the separators are the odd entries. */
const PIECES = /(\*\*|\[\[[a-zA-Z0-9_.-]+\]\])/;

/**
 * Help text has two marks: `**bold**` and `[[key]]` (the app's own label). Nothing else is markup.
 * A `**` with no partner, and a `[[ ]]` that is not a key, stay as plain text. A label inside bold keeps `bold: true`.
 */
export const tokenize = (text: string): Token[] => {
  const parts = text.split(PIECES);
  const marks: number[] = [];
  parts.forEach((p, i) => { if (i % 2 === 1 && p === '**') marks.push(i); });
  const unpaired = marks.length % 2 === 1 ? marks[marks.length - 1] : -1;
  const out: Token[] = [];
  let bold = false;
  const add = (kind: 'text' | 'bold', value: string) => {
    const last = out[out.length - 1];
    if (last && last.kind === kind) last.value += value;
    else out.push({ kind, value });
  };
  parts.forEach((p, i) => {
    if (p === '') return;
    if (i % 2 === 0) { add(bold ? 'bold' : 'text', p); return; }
    if (p === '**') {
      if (i === unpaired) add(bold ? 'bold' : 'text', p);
      else bold = !bold;
      return;
    }
    out.push(bold ? { kind: 'label', value: p.slice(2, -2), bold: true } : { kind: 'label', value: p.slice(2, -2) });
  });
  return out;
};

/** The label keys a text uses, once each, in the order they first appear. */
export const labelKeys = (text: string): string[] => {
  const keys: string[] = [];
  for (const tok of tokenize(text)) if (tok.kind === 'label' && !keys.includes(tok.value)) keys.push(tok.value);
  return keys;
};

const shown = (tok: Token, t: TFn): string => (tok.kind === 'label' ? t(tok.value) : tok.value);

/** React nodes only: no `dangerouslySetInnerHTML`, so HTML in the text shows as text. */
export const renderHelpText = (text: string, t: TFn): ReactNode => {
  const nodes: ReactNode[] = [];
  let run: string[] = [];
  const flush = () => {
    if (run.length) nodes.push(<strong key={nodes.length}>{run.join('')}</strong>);
    run = [];
  };
  for (const tok of tokenize(text)) {
    if (tok.kind === 'bold' || tok.bold) { run.push(shown(tok, t)); continue; }
    flush();
    nodes.push(shown(tok, t));
  }
  flush();
  return <>{nodes}</>;
};

/** The same text without marks, for search, alt text and Ask CMX. */
export const plainHelpText = (text: string, t: TFn): string => tokenize(text).map((tok) => shown(tok, t)).join('');
