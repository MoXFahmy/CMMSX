import { Badge } from '@mantine/core';
import type { ComponentType } from 'react';
import { toneIcon, type Tone } from './tones';

type IconType = ComponentType<{ size?: number | string; stroke?: number | string; 'aria-hidden'?: boolean }>;

/**
 * The one status chip: icon + word + tone colour (never colour alone). `customColor` is an organization's own list colour
 * (ruling P3): a Mantine light badge that keeps the tone's icon. `icon` overrides the tone's icon; `muted` softens it (Closed).
 */
export function StatusChip({ tone, label, customColor, size = 'sm', icon, muted }: { tone: Tone; label: string; customColor?: string; size?: 'sm' | 'md'; icon?: IconType; muted?: boolean }) {
  const Icon: IconType = icon ?? toneIcon(tone);
  const px = size === 'md' ? 14 : 12;
  if (customColor) {
    return (
      <Badge color={customColor} variant="light" size={size} leftSection={<Icon size={px} aria-hidden />} style={{ maxWidth: 'none', flexShrink: 0 }} styles={{ label: { overflow: 'visible' } }}>{label}</Badge>
    );
  }
  return (
    <span
      data-tone={tone}
      style={{
        display: 'inline-flex', alignItems: 'center', gap: 4, flexShrink: 0, whiteSpace: 'nowrap',
        height: size === 'md' ? 24 : 20, paddingInline: size === 'md' ? 9 : 7, borderRadius: 4,
        fontSize: size === 'md' ? 13 : 12, fontWeight: 600, lineHeight: 1,
        background: `var(--cmx-${tone}-bg)`, color: `var(--cmx-${tone}-fg)`,
        border: `1px solid ${tone === 'open' ? 'var(--cmx-open)' : 'transparent'}`,
        opacity: muted ? 0.75 : undefined,
      }}
    >
      <Icon size={px} stroke={2} aria-hidden />
      {label}
    </span>
  );
}
