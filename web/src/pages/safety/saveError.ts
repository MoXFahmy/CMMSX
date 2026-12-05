import { ApiError } from '@/api/client';
import { notifyError } from '@/components/utils';

/**
 * A refused save of a library item: the server's sentences are shown (a limit on a gas reading or a question has no field of its own on
 * the form), and when someone else saved first (409) the screen reloads so the person sees what is stored.
 */
export function showSaveError(e: unknown, setErrors: (errors: Record<string, string>) => void, reload: () => unknown): void {
  if (e instanceof ApiError && e.status === 409) { notifyError(e); void reload(); return; }
  if (e instanceof ApiError && Object.keys(e.fieldErrors).length) {
    setErrors(e.fieldErrors);
    notifyError(new Error([...new Set(Object.values(e.fieldErrors))].join(' ')));
    return;
  }
  notifyError(e);
}
