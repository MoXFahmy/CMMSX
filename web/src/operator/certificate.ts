import { fmtDate } from './clients';

/** What `GET /api/operator/deletions/{id}/certificate` answers (DeletionCertificates.cs). Dates are ISO times, except the "gone by" days (yyyy-MM-dd). */
export type DeletionCertificate = {
  code: string;
  /** True once the Ireland purge has been marked; until then the certificate is provisional. */
  final: boolean;
  clientName: string; clientId: string; createdAt: string;
  /** When the deletion finished (not when it was asked for). */
  deletedAt: string; deletedBy: string;
  counts: Record<string, number>;
  exportUsed: boolean; skippedExportReason: string | null;
  londonFilesErasedAt: string; londonVersionsGoneBy: string;
  irelandPurgedAt: string | null; databaseCopiesGoneBy: string;
};

export const CERTIFICATE_KEY = (id: string) => ['operator', 'deletions', id, 'certificate'];

/**
 * Where the certificate stands, in one line. The copies in Ireland go within 35 days (about five weeks): an export copy is hidden at 30 days, but
 * its locked version goes a few days later, so the text never says 30.
 */
export function statusLine(c: Pick<DeletionCertificate, 'final' | 'irelandPurgedAt'>): string {
  return c.final && c.irelandPurgedAt
    ? `Final. The copies kept in Ireland were purged on ${fmtDate(c.irelandPurgedAt)}.`
    : 'Provisional. The copies kept in Ireland are still to be purged, within 35 days of the deletion (about five weeks). A final certificate with the same code follows.';
}

/** The records removed, biggest first, as "12 assets" lines; kinds with none are left out. */
export const countLines = (counts: Record<string, number>): { kind: string; count: number }[] =>
  Object.entries(counts).filter(([, n]) => n > 0).map(([kind, count]) => ({ kind, count })).sort((a, b) => b.count - a.count || a.kind.localeCompare(b.kind));

/** A rough check before sending (the server checks for real): something@something.something, no spaces. */
export const looksLikeAddress = (s: string): boolean => /^[^\s@;,<>]+@[^\s@;,<>]+\.[^\s@;,<>]+$/.test(s.trim());
