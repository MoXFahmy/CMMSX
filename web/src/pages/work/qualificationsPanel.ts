/**
 * Qualifications on the work order screens (0.41.0): the plain functions behind the needed list, the chips on the assignee rows, the assignee picker's
 * greyed people, a permit's holder and the form's "Add the team's members". Every gap or warning sentence arrives from the server in the reader's
 * language and is shown as given; only the labels around them are translated on the web. The components only draw what these return.
 */

export type GapLevel = 'block' | 'warn';

/** One person's missing qualification on the work order as the detail answers it: `text` is the sentence in the reader's language. */
export type Gap = { employeeId: string; qualificationId: string; level: GapLevel; text: string };

/** A qualification the work order needs: from a permit type (blocks), its template or what a person added (warns). `name` is already in the reader's language. */
export type Needed = { id: string; name: string; level: GapLevel; source: 'permitType' | 'template' | 'added'; permitType?: { id: string; name: string } | null };

/** The detail's `qualifications`: what is needed, who lacks it, and the banner for the first blocking gap (null when none). */
export type WorkOrderQualifications = { needed: Needed[]; gaps: Gap[]; banner: string | null };

/** `POST /qualifications/check`: for each asked person, "block", "warn" or null and the sentences. */
export type CheckPerson = { employeeId: string; level: GapLevel | null; messages: string[] };
export type CheckAnswer = { day: string; people: CheckPerson[] };

/** The red or yellow chip for a person's row: red wins; none without gaps. `text` joins the sentences of the winning level, for the tooltip. */
export function chipFor(gaps: Gap[], employeeId: string): { color: 'red' | 'yellow'; text: string } | null {
  const mine = gaps.filter((g) => g.employeeId === employeeId);
  const blocks = mine.filter((g) => g.level === 'block');
  if (blocks.length > 0) return { color: 'red', text: blocks.map((g) => g.text).join(' ') };
  return mine.length > 0 ? { color: 'yellow', text: mine.map((g) => g.text).join(' ') } : null;
}

/** The sentences under the banner: the blocking reasons first, then the warnings, each sentence once. */
export function gapLines(gaps: Gap[]): { blocks: string[]; warns: string[] } {
  const once = (level: GapLevel) => [...new Set(gaps.filter((g) => g.level === level).map((g) => g.text))];
  return { blocks: once('block'), warns: once('warn') };
}

/** Whether the work order shows anything about qualifications at all (nothing set up = no banner, no needed list, no chips). */
export const hasQualifications = (q: WorkOrderQualifications | null | undefined): boolean => !!q && (q.needed.length > 0 || q.gaps.length > 0);

// ---------------- The assignee picker ----------------

export type PickerPerson = { id: string; fullName: string; label?: string };
export type PickerOption = { value: string; label: string; disabled: boolean; description: string | undefined };

/**
 * The picker's options: a blocked person is greyed with the reason, a person who only warns stays pickable with the message. People already chosen are
 * never greyed, so they can still be taken off (the server checks only people being added).
 */
export function pickerOptions(people: PickerPerson[], check: CheckAnswer | null | undefined, chosen: string[] = []): PickerOption[] {
  const byPerson = new Map((check?.people ?? []).map((p) => [p.employeeId, p]));
  return people.map((p) => {
    const found = byPerson.get(p.id);
    const text = found && found.level && found.messages.length > 0 ? found.messages.join(' ') : undefined;
    return { value: p.id, label: p.label ?? p.fullName, disabled: found?.level === 'block' && !chosen.includes(p.id), description: text };
  });
}

/** At most this many people go into one check (the server's limit). */
export const MAX_CHECKED = 100;

/** The body of `POST /qualifications/check` for a work order form: a saved work order by its id, else the plan of new work (template, asset, site). */
export function checkBody(v: { workOrderId?: string | null; pmTaskId?: string | null; assetId?: string | null; siteId?: string | null; day?: string | null; employeeIds: string[] }) {
  return {
    workOrderId: v.workOrderId ?? null, pmTaskId: v.workOrderId ? null : v.pmTaskId ?? null, assetId: v.workOrderId ? null : v.assetId ?? null,
    siteId: v.workOrderId ? null : v.siteId ?? null, day: v.day || null, employeeIds: v.employeeIds.slice(0, MAX_CHECKED),
  };
}

// ---------------- A permit's holder (B2) ----------------

/** A permit type that lists qualifications needs a holder picked from people or a contractor company: a typed name alone proves nothing. */
export const holderMustBePicked = (type?: { qualificationIds?: string[] | null } | null): boolean => (type?.qualificationIds?.length ?? 0) > 0;

/** True when the type needs a picked holder and neither a person nor a company is picked. */
export const holderBlocked = (type: { qualificationIds?: string[] | null } | null | undefined, v: { holderEmployeeId: string | null; holderCompanyId: string | null }): boolean =>
  holderMustBePicked(type) && !v.holderEmployeeId && !v.holderCompanyId;

// ---------------- The work order's own list ----------------

/** The ids of the list a work order carries itself: those its template gave it and those a person added (a permit type's are not its own). */
export const ownListIds = (needed: Needed[]): string[] => needed.filter((n) => n.source !== 'permitType').map((n) => n.id);

export const listAfterAdd = (needed: Needed[], id: string): string[] => { const own = ownListIds(needed); return own.includes(id) ? own : [...own, id]; };
export const listAfterRemove = (needed: Needed[], id: string): string[] => ownListIds(needed).filter((x) => x !== id);

/** The sentences a save answered with (`qualificationWarnings`), each shown as a notice after the save has worked. */
export function savedQualificationWarnings(answer: unknown): string[] {
  const w = (answer as { qualificationWarnings?: unknown } | null | undefined)?.qualificationWarnings;
  return Array.isArray(w) ? w.filter((x): x is string => typeof x === 'string' && x.length > 0) : [];
}

// ---------------- "Add the team's members" on the form ----------------

/**
 * Of a team's members, who goes into the picker: those it offers and can use. Members it greys (blocked) are left off and counted; members it does not offer
 * (another site, inactive) are not mentioned, as the server's count is of the members who work at the job's site.
 */
export function teamMembersToAdd(memberIds: string[], options: { value: string; disabled: boolean }[], current: string[]): { add: string[]; blocked: string[]; eligible: number } {
  const offered = new Map(options.map((o) => [o.value, o]));
  const here = [...new Set(memberIds)].filter((id) => offered.has(id));
  const blocked = here.filter((id) => offered.get(id)!.disabled && !current.includes(id));
  return { add: here.filter((id) => !offered.get(id)!.disabled && !current.includes(id)), blocked, eligible: here.length };
}
