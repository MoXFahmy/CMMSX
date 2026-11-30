import type { TFunction } from 'i18next';

/** What `GET /users/seats` says: people by type, and the plan's limit for each (null = no limit). */
export type Seats = { office: number; officeLimit: number | null; technicians: number; technicianLimit: number | null; requesters: number };

/** "4 of 5 office users · 12 of 15 technicians · 31 requesters"; a type with no limit shows just its count ("4 office users"). */
export function seatsLine(s: Seats, t: TFunction): string {
  return [
    s.officeLimit === null ? t('seats.office', { count: s.office }) : t('seats.officeOf', { used: s.office, count: s.officeLimit }),
    s.technicianLimit === null ? t('seats.technician', { count: s.technicians }) : t('seats.technicianOf', { used: s.technicians, count: s.technicianLimit }),
    t('seats.requester', { count: s.requesters }),
  ].join(' · ');
}
