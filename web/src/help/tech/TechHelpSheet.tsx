import { Center, Drawer, Loader, Text } from '@mantine/core';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useLocation } from 'react-router';
import { useAuthOptional } from '@/auth/AuthContext';
import { LazyFailedInline } from '@/components/LazyBoundary';
import { useHelpContent, useRetryHelp } from '../content';
import { HelpDrawerBody } from '../HelpDrawer';
import { HelpPlaceContext, PHONE } from '../place';
import { useMarkRead } from '../reads';
import { useHelp } from '../shell/HelpProvider';
import { useHelpDot } from '../shell/useHelpDot';

type ViewProps = {
  opened: boolean;
  onClose: () => void;
  /** The help content could not load: the failure message with Close (`onFailedClose`) in place of the loader. */
  failed: boolean;
  onFailedClose: () => void;
  /** The sheet's body once the content is there; a loader until then. */
  children?: ReactNode;
  /** For tests without a DOM: rendered in place, with no portal and no transition. */
  inPlace?: boolean;
};

/**
 * The phone's help sheet around its body (spec §7): a bottom sheet 85 % high, modal (Mantine's own Esc and focus return), with only shell
 * words before the content is there (help.menuItem, help.loadFailed). `data-help-drawer` tells focus inside it from focus on the page.
 */
export function TechHelpSheetView({ opened, onClose, failed, onFailedClose, children, inPlace = false }: ViewProps) {
  const { t } = useTranslation();
  return (
    <Drawer
      opened={opened} onClose={onClose} position="bottom" size="85%" title={<Text fw={600}>{t('help.menuItem')}</Text>} data-help-drawer
      {...(inPlace ? { withinPortal: false, transitionProps: { duration: 0 } } : {})}
    >
      {failed && <LazyFailedInline message="help.loadFailed" onClose={onFailedClose} />}
      {children ?? (!failed && <Center py="xl"><Loader size="sm" /></Center>)}
    </Drawer>
  );
}

/**
 * The technician header's "?" sheet (spec §7), which HelpProvider's phone variant loads the first time help opens: the desktop drawer's
 * body (What's new while unseen, this screen's guides, the search, All help, or one guide) with its links under /tech/help.
 */
export default function TechHelpSheet() {
  const help = useHelp();
  const { pathname } = useLocation();
  const perms = useAuthOptional()?.me?.permissions ?? null;
  const unseen = useHelpDot();
  const { data: content, isError } = useHelpContent();
  const retry = useRetryHelp();
  useMarkRead(help.guideId);
  return (
    // Close on a failure forgets it, so the help loads again (the content never goes stale, so nothing else would try).
    <TechHelpSheetView opened={help.opened} onClose={help.close} failed={isError} onFailedClose={() => { retry(); help.close(); }}>
      {content && (
        <HelpPlaceContext.Provider value={PHONE}>
          <HelpDrawerBody content={content} pathname={pathname} pinned={help.pinned} guideId={help.guideId} perms={perms} unseen={unseen}
            onOpenGuide={(id) => help.open(id ?? undefined)} onClose={help.close} />
        </HelpPlaceContext.Provider>
      )}
    </TechHelpSheetView>
  );
}
