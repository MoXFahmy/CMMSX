import dayjs from 'dayjs';
import type { User } from '@/api/types';

/** The server's Overview (0.30.0): what Settings › Security › Overview shows. */
export type PersonRef = { id: string; name: string };
export type SecurityOverviewData = {
  twoStep: { people: number; using: number; missingByGroup: { group: string; people: PersonRef[] }[] };
  administrators: { id: string; name: string; twoStep: boolean; lastSignInAt: string | null }[];
  apiKeys: { id: string; name: string; prefix: string; serviceAccount: string | null; createdAt: string; lastUsedAt: string | null; expiresAt: string | null; old: boolean }[];
  inactive: { id: string; name: string; lastSignInAt: string | null; invitedAt: string | null; kind: 'no-sign-in' | 'invitation' }[];
  signedInWithoutTwoStep: PersonRef[];
  accessReview: AccessReview;
  /** 0.30.1: the organization's CWorks support account, for "See visits" (null until CWorks has ever opened it). */
  supportAccountId?: string | null;
};
export type AccessReview = { lastSignedOffAt: string | null; dueOn: string | null; overdue: boolean };

type T = (key: string, vars?: Record<string, unknown>) => string;

const day = (iso: string) => dayjs(iso).format('DD MMM YYYY');

/** The access review in words: overdue since a date, due on a date, or no review yet (an organization that never reviewed isn't overdue). */
export function dueText(t: T, review: AccessReview): string {
  if (!review.dueOn) return t('securityOverview.review.never');
  return t(review.overdue ? 'securityOverview.review.overdue' : 'securityOverview.review.due', { date: day(review.dueOn) });
}

/** The colour that goes with it. */
export const dueColor = (review: AccessReview) => (review.overdue ? 'red' : review.dueOn ? 'teal' : 'gray');

/** Why a person is in the quiet list. */
export function inactiveText(t: T, row: SecurityOverviewData['inactive'][number]): string {
  if (row.kind === 'invitation') return t('securityOverview.inactive.invitation', { date: row.invitedAt ? day(row.invitedAt) : '—' });
  return row.lastSignInAt ? t('securityOverview.inactive.noSignIn', { date: day(row.lastSignInAt) }) : t('securityOverview.inactive.neverSignedIn');
}

/** The group's name as the two-step rule shows it. */
export const groupName = (t: T, group: string) => t(`twoStep.group.${group}`);

/** The body that deactivates a person through the user update endpoint (the same one the Users tab saves with): everything unchanged, not active. */
export function deactivateBody(u: User) {
  return {
    fullName: u.fullName, email: u.email, jobTitle: u.jobTitle ?? '', phone: u.phone ?? '', isActive: false, roleIds: u.roles.map((r) => r.roleId),
    purchaseApprovalLimit: u.purchaseApprovalLimit ?? null, siteIds: u.siteIds ?? [], locationIds: u.locationIds ?? [], password: null, invite: false,
  };
}

/** R56: the sign-out button ends the sessions of the others, never your own; it shows only when someone else is listed. */
export const othersSignedIn = (list: PersonRef[], meId: string | undefined) => list.filter((p) => p.id !== meId);
export const isYou = (p: PersonRef, meId: string | undefined) => p.id === meId;
