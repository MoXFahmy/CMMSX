/**
 * Qualification checks shared by the work order screens and the pickers (0.41.0): the shapes the work order detail and `POST /qualifications/check`
 * answer with, the red or yellow chip of a person, the sentences under the banner and the greyed people of an assignee picker. Every gap or warning
 * sentence arrives from the server in the reader's language and is shown as given.
 */

export type GapLevel = 'block' | 'warn';

/** One person's missing qualification on the work order as the detail answers it: `text` is the sentence in the reader's language. */
export type Gap = { employeeId: string; qualificationId: string; level: GapLevel; text: string };

/** A qualification the work order needs: from a permit type (blocks), its template or what a person added (warns). `name` is already in the reader's language. */
export type Needed = { id: string; name: string; level: GapLevel; source: 'permitType' | 'template' | 'added'; permitType?: { id: string; name: string } | null };

/** The detail's `qualifications`: what is needed, who lacks it, and the banner for the first blocking gap (null when none). */
export type WorkOrderQualifications = { needed: Needed[]; gaps: Gap[]; banner: string | null; ownIds?: string[] };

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

// ---------------- The assignee picker ----------------

export type PickerPerson = { id: string; fullName: string; label?: string };
export type PickerOption = { value: string; label: string; disabled: boolean; description: string | undefined };

/**
 * The picker's options: a blocked person is greyed with the reason, a person who only warns stays pickable with the message. People already chosen are
 * never greyed, so they can still be taken off (the server checks only people being added). With an answer, a person it does not cover (past the
 * first {@link MAX_CHECKED}) shows `notChecked`, so no mark is not read as "qualified".
 */
export function pickerOptions(people: PickerPerson[], check: CheckAnswer | null | undefined, chosen: string[] = [], notChecked?: string): PickerOption[] {
  const byPerson = new Map((check?.people ?? []).map((p) => [p.employeeId, p]));
  return people.map((p) => {
    const found = byPerson.get(p.id);
    const text = found && found.level && found.messages.length > 0 ? found.messages.join(' ') : check && !found ? notChecked : undefined;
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

