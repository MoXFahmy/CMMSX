import { Component, type ReactNode } from 'react';
import { Button, Center, Stack, Text } from '@mantine/core';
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

type Props = {
  children: ReactNode; /** The translation key of the message shown when the page can't load. */ message: string;
  /** False for a piece shown over a form someone is filling in: a stale file shows the message only, and never reloads the page by itself (default true). */
  reload?: boolean;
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

  render() {
    return this.state.failed ? <LazyFailed message={this.props.message} /> : this.props.children;
  }
}
