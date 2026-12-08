import { useEffect, useState } from 'react';
import { latest } from 'virtual:cmx-help/meta';
import { isUnseen, SEEN_EVENT } from './seen';

/**
 * The What's new dot: true while the newest release's What's new is unseen. Read in an effect (no browser objects while rendering), and again
 * when What's new is opened (the `cmx-help-seen` event) or another tab changes the value.
 */
export function useHelpDot(): boolean {
  const [dot, setDot] = useState(false);
  useEffect(() => {
    const read = () => {
      try {
        setDot(isUnseen(latest, window.localStorage));
      } catch {
        setDot(false); // no localStorage at all
      }
    };
    read();
    window.addEventListener(SEEN_EVENT, read);
    window.addEventListener('storage', read);
    return () => {
      window.removeEventListener(SEEN_EVENT, read);
      window.removeEventListener('storage', read);
    };
  }, []);
  return dot;
}
