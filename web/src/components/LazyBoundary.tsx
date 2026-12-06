import { Component, type ReactNode } from 'react';
import { Alert, Button, Center, Group, Stack, Text } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { reloadOnceOnStaleChunk } from './staleChunk';

/** What a lazy page shows when its file can't load: its message (a translation key) and Refresh. */
export function LazyFailed({ message }: { message: string }) {
  const { t } = useTranslation();
  return (
    <Center mih={240} p="md">
      <Stack align="center" gap="sm">
        <Text c="dimmed" ta="center">{t(message)}</Text>
        <Button variant="light" onClick={() => window.location.reload()}>{t('common.refresh')}</Button>
      </Stack>
    </Center>
  );
}

/**
 * What a piece shown over a form shows when its file can't load (final review F8): a small alert with its message and, given `onClose`, Close.
 * No Refresh: reloading would lose what is typed in the form under it.
 */
export function LazyFailedInline({ message, onClose }: { message: string; onClose?: () => void }) {
  const { t } = useTranslation();
  return (
    <Alert color="orange" p="xs" role="alert">
      <Group justify="space-between" wrap="nowrap" gap="xs">
        <Text fz="sm">{t(message)}</Text>
        {onClose && <Button size="xs" variant="default" onClick={onClose}>{t('common.close')}</Button>}
      </Group>
    </Alert>
  );
}

type Props = {
  children: ReactNode; /** The translation key of the message shown when the page can't load. */ message: string;
  /**
   * False for a piece shown over something someone is filling in: a stale file never reloads the page by itself (no `vite:preloadError`
   * listener; default true). With `onClose`, a failure shows the small alert with Close and no Refresh (a piece over a form); without
   * `onClose`, it shows the message with Refresh, which only reloads when the person presses it.
   */
  reload?: boolean;
  /** With `reload={false}`: given, the failure shows the small alert, and Close on it clears the failure and calls this (a dialog's onClose, so whoever opened it knows it is shut). */
  onClose?: () => void;
};
type State = { failed: boolean };

/**
 * 0.42.0: put around a lazy route (outside its Suspense). When the page's file fails to load, the route shows `message` with Refresh
 * instead of the whole app going blank; while it is on screen, a stale file reloads the page once by itself (staleChunk.ts). React keeps
 * a lazy page's failure, so Refresh (a new page load) is the way back.
 */
export class LazyBoundary extends Component<Props, State> {
  state: State = { failed: false };

  static getDerivedStateFromError(_error: unknown): State {
    return { failed: true };
  }

  componentDidCatch(error: unknown) {
    console.error('A page failed to load:', error);
  }

  componentDidMount() {
    if (this.props.reload === false) return;
    window.addEventListener('vite:preloadError', this.onPreloadError);
  }

  componentWillUnmount() {
    if (this.props.reload === false) return;
    window.removeEventListener('vite:preloadError', this.onPreloadError);
  }

  private onPreloadError = (event: Event) => {
    let storage: Storage;
    try { storage = window.sessionStorage; } catch { return; }
    reloadOnceOnStaleChunk(event, storage, Date.now(), navigator.onLine, () => window.location.reload());
  };

  /** Close on the small alert: the failure is cleared and the opener told (it closes the dialog, so the boundary goes with it). */
  close = () => {
    this.setState({ failed: false });
    this.props.onClose?.();
  };

  render() {
    if (!this.state.failed) return this.props.children;
    return this.props.reload === false && this.props.onClose
      ? <LazyFailedInline message={this.props.message} onClose={this.close} />
      : <LazyFailed message={this.props.message} />;
  }
}
