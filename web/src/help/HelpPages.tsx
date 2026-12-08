import { Center, Loader } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { useParams } from 'react-router';
import { LazyFailed } from '@/components/LazyBoundary';
import { PageHeader } from '@/components/PageHeader';
import { useHelpContent } from './content';
import GuidePage from './GuidePage';
import HelpHome from './HelpHome';
import ModulePage from './ModulePage';
import PathPage from './PathPage';
import WhatsNewPage from './WhatsNewPage';

/** The help centre's pages (D1), loaded on demand from App.tsx: the help content in the app's language, then the page asked for. */
export default function HelpPages({ page }: { page: 'home' | 'guide' | 'path' | 'module' | 'new' }) {
  const { t } = useTranslation();
  const { id } = useParams();
  const { data: content, isError } = useHelpContent();
  const crumbs = page === 'home' ? undefined : [{ label: t('help.menuItem'), to: '/help' }];
  return (
    <>
      <PageHeader title={t('help.menuItem')} crumbs={crumbs} />
      {isError && <LazyFailed message="help.loadFailed" />}
      {!content && !isError && <Center py="xl"><Loader /></Center>}
      {content && page === 'home' && <HelpHome content={content} />}
      {/* A new guide starts in the app's language again. */}
      {content && page === 'guide' && <GuidePage key={id} content={content} />}
      {content && page === 'path' && <PathPage content={content} />}
      {content && page === 'module' && <ModulePage content={content} />}
      {content && page === 'new' && <WhatsNewPage content={content} />}
    </>
  );
}
