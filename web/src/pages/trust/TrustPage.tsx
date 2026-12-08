import { Anchor, Card, Center, Container, Group, List, Loader, Stack, Text, Title } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { LanguageSwitch } from '@/components/LanguageSwitch';
import { appVersionLabel, fmtDate } from '@/components/utils';
import { LAST_UPDATED, contactHref, sections, trustView, type TrustInfo, type TrustItem } from './trust';
import { useTrustInfo } from './useTrustInfo';

/** The frame the two public trust pages share: the name, the language switch (this device only), and the page itself. */
export function TrustFrame({ children }: { children: React.ReactNode }) {
  const { t } = useTranslation();
  return (
    <Container size={760} py="xl">
      <Stack gap="lg">
        <Group justify="space-between" wrap="nowrap">
          <Group gap="sm" wrap="nowrap"><img src="/favicon.svg" width={32} height={32} alt="" /><Title order={3} fw={600}>{t('app.name')}</Title></Group>
          <LanguageSwitch saveToAccount={false} />
        </Group>
        {children}
        <Text c="dimmed" fz="xs" ta="center" data-help-mask>{appVersionLabel(t)}</Text>
      </Stack>
    </Container>
  );
}

/** Runs of list items are one list; paragraphs stand alone. */
function Items({ items }: { items: TrustItem[] }) {
  const { t } = useTranslation();
  const out: React.ReactNode[] = [];
  for (let i = 0; i < items.length; i++) {
    if (items[i].kind === 'p') { out.push(<Text key={items[i].key} fz="sm">{t(items[i].key)}</Text>); continue; }
    const run: TrustItem[] = [];
    while (i < items.length && items[i].kind === 'li') run.push(items[i++]);
    i--;
    out.push(<List key={run[0].key} fz="sm" spacing={4}>{run.map((r) => <List.Item key={r.key}>{t(r.key)}</List.Item>)}</List>);
  }
  return <>{out}</>;
}

/** "How to report a security problem": the contact if the owner set one, otherwise CWorks through the usual support route (D10). */
function Report({ info, items }: { info: TrustInfo; items: TrustItem[] }) {
  const { t } = useTranslation();
  const contact = contactHref(info.securityContact) ? info.securityContact : null; // a contact the page can't make a safe link of is no contact
  // The contact sits inside its sentence ("Contact us at …"), in the reader's language.
  const [before, after = ''] = t('trust.report.contact', { contact: '\u0001' }).split('\u0001');
  const href = contactHref(contact);
  return (
    <>
      <Items items={items} />
      {contact
        ? <Text fz="sm">{before}<bdi>{href ? <Anchor href={href} fz="sm">{contact}</Anchor> : contact}</bdi>{after}</Text>
        : <Text fz="sm">{t('trust.report.noContact')}</Text>}
    </>
  );
}

/** `/trust` (0.30.0): how CMX protects client data. Until the owner publishes it (D9) it says only that it is coming soon. */
export function TrustPage() {
  const { t } = useTranslation();
  const { data, isLoading } = useTrustInfo();
  const view = trustView(data);
  return (
    <TrustFrame>
      {isLoading && <Center py="xl"><Loader /></Center>}
      {!isLoading && view === 'coming-soon' && <Card withBorder padding="xl"><Text ta="center" fw={500}>{t('trust.comingSoon')}</Text></Card>}
      {!isLoading && view === 'page' && data && (
        <Stack gap="md">
          <Stack gap={4}><Title order={2}>{t('trust.title')}</Title><Text c="dimmed" fz="sm">{t('trust.intro')}</Text></Stack>
          {sections().map((s) => (
            <Card key={s.id} withBorder padding="lg"><Stack gap="xs">
              <Title order={4}>{t(s.title)}</Title>
              {s.id === 'report' ? <Report info={data} items={s.items} /> : <Items items={s.items} />}
            </Stack></Card>
          ))}
          <Group justify="space-between">
            <Text c="dimmed" fz="xs">{t('trust.lastUpdated', { date: fmtDate(LAST_UPDATED) })}</Text>
            <Anchor component={Link} to="/trust/verify" fz="sm">{t('trust.verifyLink')}</Anchor>
          </Group>
        </Stack>
      )}
    </TrustFrame>
  );
}
