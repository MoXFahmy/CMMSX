import type { PathRole } from './types';

/** The path roles in the order the start cards show them, before the user's own card moves first. */
export const PATH_ORDER: readonly PathRole[] = ['technician', 'engineer', 'storekeeper', 'admin'];

/**
 * D28 (Exact values "Start card / path"): the start card and path that fit a user, shared by the desktop and the phone.
 * `workorders.execute` without `workorders.edit` → technician; otherwise `inventory.transact` without `workorders.edit` → store keeper;
 * otherwise `users.manage` → administrator; otherwise engineer. No permissions known (the phone offline) → technician.
 */
export function suggestedPath(perms: string[] | null): PathRole {
  if (perms === null) return 'technician';
  const has = (p: string) => perms.includes(p);
  if (has('workorders.execute') && !has('workorders.edit')) return 'technician';
  if (has('inventory.transact') && !has('workorders.edit')) return 'storekeeper';
  if (has('users.manage')) return 'admin';
  return 'engineer';
}

/** The four path roles with the user's own first. */
export function startOrder(perms: string[] | null): PathRole[] {
  const mine = suggestedPath(perms);
  return [mine, ...PATH_ORDER.filter((r) => r !== mine)];
}

/**
 * B16, D10: the paths `/tech/help` shows. The Technician path, with the Store keeper path first for `inventory.transact` without
 * `workorders.execute`; offline (no permissions known) both, the Technician path first.
 */
export function phonePaths(perms: string[] | null): PathRole[] {
  if (perms === null) return ['technician', 'storekeeper'];
  return perms.includes('inventory.transact') && !perms.includes('workorders.execute') ? ['storekeeper', 'technician'] : ['technician'];
}
