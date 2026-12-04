import dayjs from 'dayjs';

/** A post on the bulletin board (0.36.0), as GET /api/bulletin gives it. */
export type BulletinPost = {
  id: string; title: string; body: string; siteId: string | null; siteName: string | null; roleIds: string[];
  startsAt: string; endsAt: string | null; pinned: boolean; createdByName: string | null; createdAt: string;
};

/** A post in the manager's list: whether this manager may change it (a site-limited manager may not change a post for everyone). */
export type ManagedPost = BulletinPost & { canEdit: boolean };

export type BulletinInput = {
  title: string; body: string; siteId: string | null; roleIds: string[]; startsAt: string | null; endsAt: string | null; pinned: boolean;
};

const ESCAPES: Record<string, string> = { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' };

/**
 * A post's text as HTML: every character that could start markup is escaped and each line break becomes a <br>. Links are NOT made clickable
 * (a pasted address stays plain text), so what a poster types is all that appears.
 */
export function formatBody(body: string): string {
  return body.replace(/[&<>"']/g, (c) => ESCAPES[c]).replace(/\r\n|\r|\n/g, '<br>');
}

export type PostState = 'coming' | 'live' | 'ended';

/** Where a post is in its run: not started, on the board, or over. */
export function postState(p: Pick<BulletinPost, 'startsAt' | 'endsAt'>, now: Date = new Date()): PostState {
  if (new Date(p.startsAt).getTime() > now.getTime()) return 'coming';
  return p.endsAt && new Date(p.endsAt).getTime() <= now.getTime() ? 'ended' : 'live';
}

const PICKER_FORMAT = 'YYYY-MM-DD HH:mm:ss';

/** A stored ISO time as the value a Mantine 8 date-time picker holds: a local "YYYY-MM-DD HH:mm:ss" string (not a Date). */
export const toPickerValue = (iso: string | null | undefined): string | null => (iso ? dayjs(iso).format(PICKER_FORMAT) : null);

/** What the picker gave back (that local string) as an ISO time for the API; null for nothing chosen. */
export const pickerToIso = (value: string | null | undefined): string | null => (value ? dayjs(value).toISOString() : null);
