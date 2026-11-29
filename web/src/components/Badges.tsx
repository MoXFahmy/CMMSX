import { ThemeIcon } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { IconBuilding, IconBuildingFactory2, IconDoor, IconLayersSubtract, IconMapPin, IconStack2, IconVectorTriangle, IconBox } from '@tabler/icons-react';
import type { AssetStatus, Criticality, LocationType } from '@/api/types';
import { listColorOf } from './listLabels';
import { StatusChip } from './StatusChip';
import { assetTone, criticalityTone, toneMantine } from './tones';

const statusColor: Record<AssetStatus, string> = {
  Active: toneMantine(assetTone('Active')), Inactive: toneMantine(assetTone('Inactive')), InStorage: toneMantine(assetTone('InStorage')),
  UnderRepair: toneMantine(assetTone('UnderRepair')), Disposed: toneMantine(assetTone('Disposed')),
};
const critColor: Record<Criticality, string> = {
  Low: toneMantine(criticalityTone('Low')), Medium: toneMantine(criticalityTone('Medium')), High: toneMantine(criticalityTone('High')), Critical: toneMantine(criticalityTone('Critical')),
};

export function StatusBadge({ status }: { status: AssetStatus }) {
  const { t } = useTranslation();
  const color = listColorOf('assetStatus', status, statusColor[status]);
  return <StatusChip tone={assetTone(status)} label={t(`status.${status}`)} customColor={color !== statusColor[status] ? color : undefined} />;
}

/** `variant` is kept for the callers that pass it; every criticality is now the same chip. */
export function CriticalityBadge({ value }: { value: Criticality; variant?: 'dot' | 'light' }) {
  const { t } = useTranslation();
  const color = listColorOf('criticality', value, critColor[value]);
  return <StatusChip tone={criticalityTone(value)} label={t(`criticality.${value}`)} customColor={color !== critColor[value] ? color : undefined} />;
}

export const statusColors = statusColor;
export const criticalityColors = critColor;

const typeIcon: Record<LocationType, typeof IconMapPin> = {
  Area: IconLayersSubtract, Building: IconBuilding, Floor: IconStack2, Room: IconDoor, Zone: IconVectorTriangle,
  ProductionLine: IconBuildingFactory2, Space: IconBox, Other: IconMapPin,
};

export function LocationTypeIcon({ type, size = 16 }: { type: LocationType; size?: number }) {
  const Icon = typeIcon[type] ?? IconMapPin;
  return <Icon size={size} stroke={1.6} />;
}

export function SiteIcon({ size = 26 }: { size?: number }) {
  return <ThemeIcon size={size} variant="light" radius="sm"><IconBuildingFactory2 size={size * 0.62} /></ThemeIcon>;
}
