import { ActionIcon, Indicator, Tooltip } from '@mantine/core';
import { IconHelp } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { useHelp } from './HelpProvider';
import { useHelpDot } from './useHelpDot';

/**
 * The top bar's "?" (spec §6): opens the drawer on this screen's guides; it carries the What's new dot while there is something unseen,
 * and its name then says so too (the dot alone is only seen). `phone`: the technician header's 48 px icon (F1), which opens the phone's
 * help sheet, with no tooltip (a touch screen has no hover).
 */
export function HelpButton({ phone = false }: { phone?: boolean }) {
  const { t } = useTranslation();
  const help = useHelp();
  const dot = useHelpDot();
  const button = (
    <Indicator size={8} offset={phone ? 14 : 7} color="red" disabled={!dot}>
      <ActionIcon
        variant="subtle" color="gray" size={phone ? 48 : 'lg'} {...(phone ? { 'data-help': 'tech.shell.help' } : { 'data-help': 'shell.help' })}
        aria-label={dot ? t('help.forThisScreenNew') : t('help.forThisScreen')} onClick={(e) => help.open(undefined, e.currentTarget)}
      >
        <IconHelp size={phone ? 20 : 18} />
      </ActionIcon>
    </Indicator>
  );
  return phone ? button : <Tooltip label={t('help.forThisScreen')} withArrow>{button}</Tooltip>;
}
