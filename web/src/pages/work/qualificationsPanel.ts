/**
 * Qualifications on the work order screens (0.41.0): the plain functions behind the needed list, a permit's holder and the form's "Add the team's members"
 * (the shared check shapes, chips and picker options are in lib/qualificationCheck). Every gap or warning sentence arrives from the server in the reader's
 * language and is shown as given; only the labels around them are translated on the web. The components only draw what these return.
 */

// ---------------- A permit's holder (B2) ----------------

/** A permit type that lists qualifications needs a holder picked from people or a contractor company: a typed name alone proves nothing. */
export const holderMustBePicked = (type?: { qualificationIds?: string[] | null } | null): boolean => (type?.qualificationIds?.length ?? 0) > 0;

/** True when the type needs a picked holder and neither a person nor a company is picked. */
export const holderBlocked = (type: { qualificationIds?: string[] | null } | null | undefined, v: { holderEmployeeId: string | null; holderCompanyId: string | null }): boolean =>
  holderMustBePicked(type) && !v.holderEmployeeId && !v.holderCompanyId;

// ---------------- The work order's own list ----------------

/**
 * The work order's own list changes from the list exactly as stored (`ownIds`, inactive ids and ids a permit type also needs included), never from the
 * merged "needed" rows: the PUT replaces the list with what is sent, so rebuilding it from what is shown would drop what is not shown.
 */
export const listAfterAdd = (own: string[], id: string): string[] => (own.includes(id) ? [...own] : [...own, id]);
export const listAfterRemove = (own: string[], id: string): string[] => own.filter((x) => x !== id);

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
