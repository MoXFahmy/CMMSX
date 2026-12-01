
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
  /** Null while some files could not be erased (filesNotDeleted > 0). */
  londonFilesErasedAt: string | null; filesNotDeleted: number; londonVersionsGoneBy: string;
  irelandPurgedAt: string | null; databaseCopiesGoneBy: string;
  /** The client's own time zone (IANA): the certificate's dates are the days and times there, whatever the reader's zone. */
  timeZone: string;
};

const inZone = (v: string | null | undefined, timeZone: string | undefined, withTime: boolean, locale: string): string => {
  if (!v) return '—';
  const d = new Date(v);
  if (Number.isNaN(d.getTime())) return v;
  const opts: Intl.DateTimeFormatOptions = { day: 'numeric', month: 'short', year: 'numeric', ...(withTime ? { hour: '2-digit', minute: '2-digit' } : {}) };
  try { return new Intl.DateTimeFormat(locale, { ...opts, timeZone }).format(d); } catch { return new Intl.DateTimeFormat(locale, opts).format(d); } // an unknown zone: the reader's own
};
/**
 * A moment as the day in the client's time zone ("11 Jan 2027"). Days that are only dates (gone-by dates) are shown with `fmtDate` as they are.
 * `locale`: English for the console; the client's pages pass the reader's (`dateLocale`).
 */
export const fmtDateIn = (v: string | null | undefined, timeZone: string | undefined, locale = 'en-GB') => inZone(v, timeZone, false, locale);
/** A moment as day and time in the client's time zone. */
export const fmtDateTimeIn = (v: string | null | undefined, timeZone: string | undefined, locale = 'en-GB') => inZone(v, timeZone, true, locale);

export const CERTIFICATE_KEY = (id: string) => ['operator', 'deletions', id, 'certificate'];

/**
 * Where the certificate stands, in one line. The copies in Ireland go within 35 days (about five weeks): an export copy is hidden at 30 days, but
 * its locked version goes a few days later, so the text never says 30. Only the FILE copies there are purged (the database snapshots in Ireland's
 * vault expire by the "Database backups gone by" date), so it always says "file copies", as the verify page does.
 */
export function statusLine(c: Pick<DeletionCertificate, 'final' | 'irelandPurgedAt' | 'filesNotDeleted'> & { timeZone?: string }): string {
  if (c.final && c.irelandPurgedAt) return `Final. The file copies kept in Ireland were purged on ${fmtDateIn(c.irelandPurgedAt, c.timeZone)}.`;
  const waiting: string[] = [];
  if (!c.irelandPurgedAt) waiting.push('the file copies kept in Ireland are still to be purged, within 35 days of the deletion (about five weeks)');
  if (c.filesNotDeleted > 0) waiting.push(filesText(c.filesNotDeleted));
  return `Provisional: ${waiting.join(', and ')}. The verify page shows this certificate as final once these are dealt with.`;
}

/** "2 files could not be erased". */
export const filesText = (n: number): string => `${n} ${n === 1 ? 'file' : 'files'} could not be erased`;

/** The records removed, biggest first, as "12 assets" lines; kinds with none are left out. */
export const countLines = (counts: Record<string, number>): { kind: string; count: number }[] =>
  Object.entries(counts).filter(([, n]) => n > 0).map(([kind, count]) => ({ kind, count })).sort((a, b) => b.count - a.count || a.kind.localeCompare(b.kind));

/** A rough check before sending (the server checks for real): something@something.something, no spaces. */
export const looksLikeAddress = (s: string): boolean => /^[^\s@;,<>]+@[^\s@;,<>]+\.[^\s@;,<>]+$/.test(s.trim());
