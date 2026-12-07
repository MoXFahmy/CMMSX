import { ActionIcon, Indicator, Tooltip } from '@mantine/core';
import { IconHelp } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { useHelp } from './HelpProvider';
import { useHelpDot } from './useHelpDot';

/**
 * The top bar's "?" (spec §6): opens the drawer on this screen's guides; it carries the What's new dot while there is something unseen,
 * and its name then says so too (the dot alone is only seen).
 */
export function HelpButton() {
  const { t } = useTranslation();
  const help = useHelp();
  const dot = useHelpDot();
  return (
    <Tooltip label={t('help.forThisScreen')} withArrow>
      <Indicator size={8} offset={7} color="red" disabled={!dot}>
        <ActionIcon variant="subtle" color="gray" size="lg" data-help="shell.help" aria-label={dot ? t('help.forThisScreenNew') : t('help.forThisScreen')} onClick={(e) => help.open(undefined, e.currentTarget)}>
          <IconHelp size={18} />
        </ActionIcon>
      </Indicator>
    </Tooltip>
  );
}
