import {
  IconAlertTriangle, IconBeach, IconBook, IconBox, IconCalendarRepeat, IconCalendarWeek, IconChartBar, IconClipboardText, IconClockHour4, IconCoin,
  IconDeviceMobile, IconFileCertificate, IconHeartbeat, IconHelp, IconLayoutDashboard, IconLayoutGrid, IconMap, IconMapPin, IconPackage, IconSettings,
  IconShieldLock, IconShoppingCart, IconSignature, IconStack2, IconTool, IconUserCircle, IconUsers, type TablerIcon,
} from '@tabler/icons-react';
import { MENU_MODULES } from '@/components/menuModules';
import type { ModuleText } from './types';

/**
 * A help module's icon by its Tabler name (modules.json `icon`): the menu's own icons (AppLayout.tsx), so a module looks as it does in the
 * menu, and the few chosen for the modules the menu does not have (the account, the phone, help itself).
 */
export const MODULE_ICONS: Record<string, TablerIcon> = {
  IconLayoutDashboard, IconLayoutGrid, IconMapPin, IconBox, IconClipboardText, IconTool, IconCalendarRepeat, IconPackage, IconShoppingCart, IconChartBar,
  IconSettings, IconUsers, IconCalendarWeek, IconStack2, IconSignature, IconFileCertificate, IconBeach, IconClockHour4, IconCoin, IconHeartbeat,
  IconAlertTriangle, IconShieldLock, IconMap, IconUserCircle, IconDeviceMobile, IconHelp, IconBook,
};

/** The icon for a Tabler name; an unknown name shows a book. */
export const moduleIcon = (name: string): TablerIcon => (Object.prototype.hasOwnProperty.call(MODULE_ICONS, name) ? MODULE_ICONS[name] : IconBook);

/**
 * Whether the user can open a module (else the grid says "Not in your role"): a menu module by the menu's own permissions (MENU_MODULES),
 * another by its `anyOf`, else open to all. No permissions known (offline) counts as allowed.
 */
export function moduleOpen(module: Pick<ModuleText, 'key' | 'anyOf'>, perms: string[] | null): boolean {
  if (perms === null) return true;
  const anyOf = MENU_MODULES.find((m) => m.key === module.key)?.anyOf ?? module.anyOf;
  return !anyOf || anyOf.length === 0 || anyOf.some((p) => perms.includes(p));
}
