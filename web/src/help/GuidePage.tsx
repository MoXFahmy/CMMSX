import { Anchor, Badge, Button, Center, Group, Loader, Stack, Text, Title } from '@mantine/core';
import { IconDeviceDesktop, IconDeviceMobile } from '@tabler/icons-react';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { Link, Navigate, useLocation, useNavigate, useParams } from 'react-router';
import { useAuthOptional } from '@/auth/AuthContext';
import { LazyFailedInline } from '@/components/LazyBoundary';
import { useHelpContent } from './content';
import { doItNowTarget } from './doItNow';
import { GuideView } from './GuideView';
import { useHelpPlace } from './place';
import { useMarkRead } from './reads';
import { useHelp } from './shell/HelpProvider';
import type { TFn } from './text';
import type { Guide, HelpContent, Lang } from './types';

type ArticleProps = {
  guide: Guide;
  /** The guide's language: its text, labels and note titles; the page's own words stay in the app's language. */
  lang: Lang;
  related: Guide[];
  perms: string[] | null;
  /** The path Do it now starts from: the screen the drawer was opened on, or the guide page itself. */
  here: string;
  onDoItNow: (to: string) => void;
  onReadOther: () => void;
};

/**
 * A guide (spec §5): title, summary, the chips (device, roles, and "Needs: …" for each permission the user lacks, named as Settings › Roles
 * names it), Do it now (D24, D30, D36), the link to read it in the other language, the steps and the related guides.
 */
export function GuideArticle({ guide, lang, related, perms, here, onDoItNow, onReadOther }: ArticleProps) {
  const { t, i18n } = useTranslation();
  const fixed = i18n.getFixedT(lang);
  const tg: TFn = (key) => fixed(key);
  const dir = lang === 'ar' ? 'rtl' : 'ltr';
  const { base, device } = useHelpPlace();
  const target = doItNowTarget(guide, here, perms, device);
  const to = target.kind === 'go' || target.kind === 'list' ? target.to : null;
  const missing = perms === null ? [] : guide.permissions.filter((p) => !perms.includes(p));
  const DeviceIcon = guide.device === 'phone' ? IconDeviceMobile : IconDeviceDesktop;
  return (
    <Stack gap="lg" maw={760}>
      <Stack gap={6} dir={dir}>
        <Title order={3}>{guide.title}</Title>
        <Text c="dimmed">{guide.summary}</Text>
      </Stack>
      <Group gap="xs">
        <Badge variant="light" color="gray" leftSection={<DeviceIcon size={12} />}>{t(`help.device.${guide.device}`)}</Badge>
        {guide.roles.map((r) => <Badge key={r} variant="light">{t(r === 'requester' ? 'help.requester' : `help.path.${r}`)}</Badge>)}
        {missing.map((p) => <Badge key={p} variant="light" color="orange">{t('help.needs', { name: t(`help.perm.${p}`, { defaultValue: p }) })}</Badge>)}
      </Group>
      <Group gap="sm" align="center">
        {target.kind === 'phone' && <Text fw={500}>{t('help.openOnPhone')}</Text>}
        {(to !== null || target.kind === 'blocked') && (
          <Button data-help="help.do-it-now" disabled={to === null} onClick={() => { if (to !== null) onDoItNow(to); }}>
            {t('help.doItNow')}
          </Button>
        )}
        {target.kind === 'blocked' && <Text fz="sm" c="dimmed">{t('help.blocked')}</Text>}
        {target.kind === 'list' && <Text fz="sm" c="dimmed">{t(target.hint)}</Text>}
      </Group>
      <Anchor component="button" type="button" data-help="help.read-other" onClick={onReadOther} fz="sm" style={{ alignSelf: 'flex-start' }}>
        {t(lang === 'en' ? 'help.readInAr' : 'help.readInEn')}
      </Anchor>
      <GuideView guide={guide} t={tg} dir={dir} on={device} />
      {related.length > 0 && (
        <Stack gap={4}>
          <Title order={4}>{t('help.related')}</Title>
          {related.map((r) => <Anchor key={r.id} component={Link} to={`${base}/${r.id}`}>{r.title}</Anchor>)}
        </Stack>
      )}
    </Stack>
  );
}

/**
 * What the page shows in place of the guide while the other language loads, or after it failed to load: the failure message, whose Close
 * goes back to the guide in the page's own language (`onBack`).
 */
export function OtherLanguagePending({ failed, onBack }: { failed: boolean; onBack: () => void }) {
  return failed ? <LazyFailedInline message="help.loadFailed" onClose={onBack} /> : <Center py="xl"><Loader /></Center>;
}

/** The guide page at /help/:id (/tech/help/:id): the app's language, or the other one after "Read in …"; an unknown id goes to the help centre. */
export default function GuidePage({ content }: { content: HelpContent }) {
  const { id = '' } = useParams();
  const me = useAuthOptional()?.me ?? null;
  const { base } = useHelpPlace();
  const help = useHelp();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const [other, setOther] = useState(false);
  const lang: Lang = other ? (content.lang === 'ar' ? 'en' : 'ar') : content.lang;
  // The page's own language is already loaded; this is the other one's query while "Read in …" is on.
  const { data: otherContent, isError: otherFailed } = useHelpContent(lang);
  const shown = other ? otherContent : content;
  const known = content.guides.some((g) => g.id === id);
  useMarkRead(known ? id : null);
  if (!known) return <Navigate to={base} replace />;
  if (!shown) return <OtherLanguagePending failed={otherFailed} onBack={() => setOther(false)} />;
  const guide = shown.guides.find((g) => g.id === id);
  if (!guide) return <Navigate to={base} replace />;
  const related = guide.related.map((r) => shown.guides.find((g) => g.id === r)).filter((g): g is Guide => !!g);
  return (
    <GuideArticle
      guide={guide} lang={lang} related={related} perms={me?.permissions ?? null} here={pathname}
      onDoItNow={(to) => { navigate(to); help.open(guide.id); }} onReadOther={() => setOther((o) => !o)}
    />
  );
}
