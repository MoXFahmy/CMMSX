import type { TFunction } from 'i18next';
import type { FrequencyUnit, PmReviewApplyInput, PmReviewRow, ReviewSuggestionName } from '@/api/types';

/** The review list shows 100 PMs a page (the server's own stop). */
export const REVIEW_PAGE_SIZE = 100;

/**
 * An interval in words: "every month", "every 15 days", "every 3 weeks", "every 5 years". Arabic counts the way the server's PM calendar does
 * (1, 2, 3 to 10, 11 to 99, 100), which the language's plural forms follow.
 */
export const intervalLabel = (frequency: number, unit: FrequencyUnit, t: TFunction): string => t(`pmReview.every.${unit}`, { count: frequency });

/** What the filter on the review list can hold: none chosen (the three that ask for action), one suggestion, or every PM. */
export type ReviewFilter = 'default' | 'getDone' | 'shorten' | 'lengthen' | 'all';
export const REVIEW_FILTERS: ReviewFilter[] = ['default', 'getDone', 'shorten', 'lengthen', 'all'];

/** The query of the review list: no suggestion at all means the server's default (the three suggestions). */
export const reviewParams = (f: { siteId: string | null; suggestion: ReviewFilter; page: number }) => ({
  siteId: f.siteId ?? undefined, suggestion: f.suggestion === 'default' ? undefined : f.suggestion, page: f.page, pageSize: REVIEW_PAGE_SIZE,
});

export const suggestionColor = (s: ReviewSuggestionName): string => (s === 'GetDone' ? 'red' : s === 'Shorten' ? 'orange' : s === 'Lengthen' ? 'teal' : 'gray');

/** Apply is offered for a shorten or lengthen suggestion only: the others carry no interval to apply. */
export const canApply = (r: Pick<PmReviewRow, 'suggestion' | 'suggestedFrequency' | 'suggestedUnit'>): boolean =>
  (r.suggestion === 'Shorten' || r.suggestion === 'Lengthen') && r.suggestedFrequency != null && r.suggestedUnit != null;

/** What Apply sends: the suggested interval and the row version the review showed (a PM edited since answers 409). */
export const applyBody = (r: PmReviewRow): PmReviewApplyInput => ({ frequency: r.suggestedFrequency!, unit: r.suggestedUnit!, rowVersion: r.rowVersion });

/** The question before Apply, with both intervals. */
export const applyAsk = (r: PmReviewRow, t: TFunction): string =>
  t('pmReview.applyAsk', { code: r.code, from: intervalLabel(r.frequency, r.unit, t), to: intervalLabel(r.suggestedFrequency!, r.suggestedUnit!, t) });

/** The share of PMs done on time as a whole percent, or null when none fell due. */
export const compliancePercent = (c: number | null): number | null => (c == null ? null : Math.round(c * 100));
