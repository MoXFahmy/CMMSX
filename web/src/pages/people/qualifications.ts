import dayjs from 'dayjs';
import { pick } from '@/components/bilingual';

/**
 * Qualifications, crews and tools (0.41.0): the plain functions behind the screens: how a state reads, its colour, a record's default expiry,
 * the bodies the forms send and the small choices of the report page. The components only draw them.
 */

export type QualificationKind = 'Licence' | 'Certificate' | 'Training';
export const QUALIFICATION_KINDS: readonly QualificationKind[] = ['Licence', 'Certificate', 'Training'];
export type QualificationStatus = 'Valid' | 'Ending' | 'Ended' | 'NotStarted' | 'None';

/** The most qualifications one template, permit type or crew type lists (the server's limit). */
export const MAX_LISTED = 10;

type Say = (key: string, options?: Record<string, unknown>) => string;

/** A person's state for a qualification, as the server answers it: `on` is the date it ended or starts, `daysLeft` counts down to its end. */
export type QualificationState = { status: string; on?: string | null; daysLeft?: number | null };

/** One catalogue entry (`GET /qualifications`); `name` is in the reader's language, `nameAr` as stored. */
export type Qualification = {
  id: string; code: string; name: string; nameAr: string | null; kind: QualificationKind; validityMonths: number | null; remindDays: number; isActive: boolean; rowVersion: string;
  usedBy?: { templates: number; permitTypes: number; people: number };
};

/** One of a person's records (`GET /employees/{id}/qualifications`). */
export type QualificationRecord = {
  id: string; employeeId: string; qualificationId: string; qualificationCode: string; qualificationName: string; kind: QualificationKind;
  number: string | null; issuedOn: string; expiresOn: string | null; issuedBy: string | null; notes: string | null; state: QualificationState; fileCount: number; rowVersion: string;
};

/** A team member a crew type's qualification is missing for. */
export type CrewMissing = { employeeId: string; name: string; teamName: string; qualification: string; state: QualificationState };

/** One crew type (`GET /crew-types`). */
export type CrewType = {
  id: string; code: string; name: string; nameAr: string | null; qualificationIds: string[]; qualifications: { id: string; name: string }[]; isActive: boolean;
  teams: number; missing: CrewMissing[]; rowVersion: string;
};

/** "3 templates, 1 permit type, 12 people": the catalogue's "used by" line, each count in its own plural form. */
export const usedByLine = (u: { templates: number; permitTypes: number; people: number }, t: Say): string => t('qual.usedByLine', {
  templates: t('qual.usedByTemplates', { count: u.templates }), permitTypes: t('qual.usedByPermitTypes', { count: u.permitTypes }), people: t('qual.usedByPeople', { count: u.people }),
});

/** The way a state reads: Valid; Ending in N days; Ended on {date}; Starts on {date}; None recorded. */
export function stateLabel(state: QualificationState, t: Say, formatDate: (d: string) => string): string {
  switch (state.status) {
    case 'Valid': return t('qual.state.valid');
    case 'Ending': {
      const n = state.daysLeft ?? 0;
      return n <= 0 ? t('qual.state.endingToday') : t('qual.state.ending', { count: n });
    }
    case 'Ended': return state.on ? t('qual.state.ended', { date: formatDate(state.on) }) : t('qual.chip.ended');
    case 'NotStarted': return state.on ? t('qual.state.starts', { date: formatDate(state.on) }) : t('qual.chip.starts');
    default: return t('qual.state.none');
  }
}

/** The short word of a state for a chip or a narrow column (the days and dates have their own columns). */
export function stateChip(status: string, t: Say): string {
  switch (status) {
    case 'Valid': return t('qual.state.valid');
    case 'Ending': return t('qual.chip.endingSoon');
    case 'Ended': return t('qual.chip.ended');
    case 'NotStarted': return t('qual.chip.starts');
    default: return t('qual.state.none');
  }
}

export function stateColor(status: string): 'green' | 'yellow' | 'red' | 'gray' {
  switch (status) {
    case 'Valid': return 'green';
    case 'Ending': return 'yellow';
    case 'Ended': return 'red';
    default: return 'gray';
  }
}

/** Licence, certificate or training, in the reader's language. */
export const kindLabel = (kind: string, t: Say): string => t(`qual.kind.${kind}`);

/** The last valid day of a record issued on `issuedOn`: the qualification's months later, less a day; none when it has no validity. */
export function defaultExpiry(issuedOn: string, months?: number | null): string | null {
  if (!months || !issuedOn) return null;
  return dayjs(issuedOn).add(months, 'month').subtract(1, 'day').format('YYYY-MM-DD');
}

// ---------------- Bodies the forms send ----------------

export type QualificationValues = { code: string; name: string; nameAr: string; kind: QualificationKind; validityMonths: number | ''; remindDays: number | ''; isActive: boolean };

/** The edit form's values from a catalogue row: the names as stored (the server answers both texts raw), whatever the reader's language. */
export const qualificationValues = (x: Qualification): QualificationValues => ({ code: x.code, name: x.name, nameAr: x.nameAr ?? '', kind: x.kind, validityMonths: x.validityMonths ?? '', remindDays: x.remindDays, isActive: x.isActive });
/** A catalogue row's name in the reader's language. */
export const qualificationName = (x: { name: string; nameAr?: string | null }) => pick(x.name, x.nameAr);

export function qualificationBody(v: QualificationValues, rowVersion?: string) {
  return { code: v.code.trim(), name: v.name.trim(), nameAr: v.nameAr.trim() || null, kind: v.kind, validityMonths: v.validityMonths === '' ? null : v.validityMonths,
    remindDays: v.remindDays === '' ? 0 : v.remindDays, isActive: v.isActive, rowVersion };
}

export type CrewTypeValues = { code: string; name: string; nameAr: string; qualificationIds: string[]; isActive: boolean };

export const crewTypeValues = (x: CrewType): CrewTypeValues => ({ code: x.code, name: x.name, nameAr: x.nameAr ?? '', qualificationIds: x.qualificationIds, isActive: x.isActive });

export function crewTypeBody(v: CrewTypeValues, rowVersion?: string) {
  return { code: v.code.trim(), name: v.name.trim(), nameAr: v.nameAr.trim() || null, qualificationIds: v.qualificationIds, isActive: v.isActive, rowVersion };
}

export type RecordValues = { qualificationId: string | null; number: string; issuedOn: string; expiresOn: string; issuedBy: string; notes: string };

/** A record's body: blank texts are none, and an empty expiry takes the qualification's default on the server. */
export function recordBody(v: RecordValues, rowVersion?: string) {
  const text = (s: string) => s.trim() || null;
  return { qualificationId: v.qualificationId, number: text(v.number), issuedOn: v.issuedOn, expiresOn: v.expiresOn || null, issuedBy: text(v.issuedBy), notes: text(v.notes), rowVersion };
}

/** A blank record for a qualification issued on `today`, its expiry already worked out from the qualification's validity. */
export function newRecordValues(q: Pick<Qualification, 'id' | 'validityMonths'> | null, today: string): RecordValues {
  return { qualificationId: q?.id ?? null, number: '', issuedOn: today, expiresOn: defaultExpiry(today, q?.validityMonths) ?? '', issuedBy: '', notes: '' };
}

/** "Renew": a new record of the same qualification with the same number and issuer, issued today and valid for the qualification's period. */
export function renewValues(r: Pick<QualificationRecord, 'qualificationId' | 'number' | 'issuedBy'>, q: Pick<Qualification, 'validityMonths'> | undefined, today: string): RecordValues {
  return { qualificationId: r.qualificationId, number: r.number ?? '', issuedOn: today, expiresOn: defaultExpiry(today, q?.validityMonths) ?? '', issuedBy: r.issuedBy ?? '', notes: '' };
}

/** Select options of qualifications to pick from: the active ones and any already chosen (kept even when made inactive since). */
export function qualificationOptions(list: Pick<Qualification, 'id' | 'code' | 'name' | 'nameAr' | 'isActive'>[] | undefined, chosen: string[] = []) {
  return (list ?? []).filter((q) => q.isActive || chosen.includes(q.id)).map((q) => ({ value: q.id, label: `${q.code} · ${pick(q.name, q.nameAr)}` }));
}

/** The team body: the crew's lead and type are always sent, because this form shows them (pages from before 0.41.0 leave them alone). */
export function teamBody(v: { code: string; name: string; siteId: string | null; color: string; memberIds: string[]; isActive: boolean; leadEmployeeId: string | null; crewTypeId: string | null }, rowVersion?: string) {
  const lead = v.leadEmployeeId && v.memberIds.includes(v.leadEmployeeId) ? v.leadEmployeeId : null;
  return { ...v, color: v.color || null, leadEmployeeId: lead, crewTypeId: v.crewTypeId, managesCrew: true, rowVersion };
}

/** What a save answers with warnings: each one is shown as a yellow notice, after the save has worked. */
export function savedWarnings(answer: unknown, key = 'warnings'): string[] {
  const w = (answer as Record<string, unknown> | null | undefined)?.[key];
  return Array.isArray(w) ? w.filter((x): x is string => typeof x === 'string' && x.length > 0) : [];
}

// ---------------- Template tools ----------------

export type ToolLine = { partId: string; label: string; quantity: number | ''; plannedHours: number | ''; rate: number | null };

export const MAX_TOOL_QUANTITY = 10, MAX_TOOL_LINES = 30, MAX_PLANNED_HOURS = 1000;

/** A line's planned cost: planned hours × quantity × the part's hourly rate; null while the rate is not known (a line not saved yet). */
export function toolLineCost(l: Pick<ToolLine, 'quantity' | 'plannedHours' | 'rate'>): number | null {
  if (l.rate === null) return null;
  return Math.round(Number(l.plannedHours || 0) * Number(l.quantity || 0) * l.rate * 100) / 100;
}

/** The body's tool lines: no hours means none planned. */
export function toolsBody(lines: ToolLine[]) {
  return lines.map((l) => ({ partId: l.partId, quantity: Number(l.quantity || 1), plannedHours: l.plannedHours === '' ? null : l.plannedHours }));
}

/** The query of the template Tools picker: tool parts only, matching what was typed (the lookup returns at most 30 rows, so search is how any tool part is found). */
export const toolLookupParams = (search: string): Record<string, string | undefined> => ({ tool: 'true', search: search.trim() || undefined });

/** The tool parts to choose from (`GET /parts/lookup?tool=true`), minus those already listed. */
export function toolPartChoices(parts: { id: string; partNumber: string; name: string }[] | undefined, taken: string[] = []) {
  const seen = new Map<string, string>();
  for (const u of parts ?? []) if (!seen.has(u.id) && !taken.includes(u.id)) seen.set(u.id, `${u.partNumber} · ${u.name}`);
  return [...seen].map(([value, label]) => ({ value, label })).sort((a, b) => a.label.localeCompare(b.label));
}

// ---------------- The part form ----------------

/**
 * Whether a 0.41.0 picker (qualifications, crew types) shows in a form that existed before: only once its list has loaded and has something to pick,
 * or when a value is already saved (so a removed or inactive one can still be cleared). An organization that sets nothing up sees no new empty field.
 */
export const showPicker = (list: readonly unknown[] | null | undefined, hasValue: boolean): boolean => !!list && (list.length > 0 || hasValue);

/** A part is a tool only when its pieces have serial numbers: the flag and the charge are shown, and sent, only then. */
export function toolFields(serial: boolean, v: { isTool: boolean; toolRate: number | '' }): { isTool?: boolean; toolRate?: number } {
  return serial ? { isTool: v.isTool, toolRate: v.toolRate === '' ? 0 : v.toolRate } : {};
}

// ---------------- The Expiring qualifications report ----------------

/** The "Show ended" box: ticked is the report's default and sends nothing; unticked sends 'false' (the page only sends what is ticked otherwise). */
export const showEndedArg = (ticked: boolean): 'false' | undefined => (ticked ? undefined : 'false');
/** Whether the box is ticked, from the address's `showEnded` (anything but 'false'). */
export const showEndedTicked = (param: string | null | undefined): boolean => param !== 'false';

/** The days the Expiring report is read with: 30, 60 or 90, and anything else as 60 (as the server reads it). */
export const expiringDays = (days: unknown): string => (['30', '60', '90'].includes(String(days)) ? String(days) : '60');

/** A report's choice list as a select: its options and the value chosen (the address's, else the report's default). */
export function choiceSelect(param: { options?: { value: string; label: string }[]; default?: string | number }, chosen: string | null | undefined) {
  const data = param.options ?? [];
  const value = chosen && data.some((o) => o.value === chosen) ? chosen : param.default !== undefined ? String(param.default) : null;
  return { data, value };
}
