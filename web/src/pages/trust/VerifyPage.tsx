import { useEffect, useRef, useState } from 'react';
import { Alert, Anchor, Button, Card, Group, Loader, Stack, Text, TextInput, Title } from '@mantine/core';
import { useTranslation } from 'react-i18next';
import { Link, useSearchParams } from 'react-router';
import { get } from '@/api/client';
import { TrustFrame } from './TrustPage';
import { deletionFacts, reviewFacts, showTrustLink, verifyFailure, type Fact, type VerifyResult } from './trust';
import { useTrustInfo } from './useTrustInfo';

/** `/trust/verify` (0.30.0): checks the code printed on a signed access review or a deletion certificate. Works whether or not the trust page is published. */
export function VerifyPage() {
  const { t } = useTranslation();
  const [params, setParams] = useSearchParams();
  const fromUrl = params.get('code')?.trim() ?? '';
  const [code, setCode] = useState(fromUrl);
  const [state, setState] = useState<'idle' | 'checking' | 'found' | 'not-found' | 'rate-limited' | 'error'>('idle');
  const [result, setResult] = useState<VerifyResult | null>(null);
  const latest = useRef(0);
  const { data: info } = useTrustInfo();

  const check = async (typed: string) => {
    const text = typed.trim();
    if (!text) return;
    const mine = ++latest.current;
    setState('checking'); setResult(null);
    try {
      const r = await get<VerifyResult>('/trust/verify', { code: text });
      if (mine === latest.current) { setResult(r); setState('found'); }
    } catch (e) {
      if (mine === latest.current) setState(verifyFailure(e));
    }
  };

  // A code in the address is checked at once.
  useEffect(() => { if (fromUrl) { setCode(fromUrl); void check(fromUrl); } /* eslint-disable-next-line react-hooks/exhaustive-deps */ }, [fromUrl]);

  const submit = (e: React.FormEvent) => {
    e.preventDefault();
    const text = code.trim();
    if (!text) return;
    if (text === fromUrl) void check(text); else setParams({ code: text }, { replace: true });
  };

  const facts: Fact[] = result ? (result.kind === 'access-review' ? reviewFacts(t, result) : deletionFacts(t, result)) : [];
  return (
    <TrustFrame>
      <Stack gap="md">
        <Stack gap={4}><Title order={2}>{t('trustVerify.title')}</Title><Text c="dimmed" fz="sm">{t('trustVerify.intro')}</Text></Stack>
        <form onSubmit={submit}>
          <Group align="flex-end" wrap="nowrap">
            <TextInput style={{ flex: 1 }} label={t('trustVerify.codeLabel')} placeholder={t('trustVerify.codePlaceholder')} value={code} dir="ltr"
              onChange={(e) => setCode(e.currentTarget.value)} autoComplete="off" spellCheck={false} maxLength={40} />
            <Button type="submit" loading={state === 'checking'} disabled={!code.trim()}>{t('trustVerify.check')}</Button>
          </Group>
        </form>
        {state === 'checking' && <Group gap="xs"><Loader size="xs" /><Text c="dimmed" fz="sm">{t('trustVerify.checking')}</Text></Group>}
        {state === 'not-found' && <Alert color="gray" variant="light">{t('trustVerify.notFound')}</Alert>}
        {state === 'rate-limited' && <Alert color="orange" variant="light">{t('trustVerify.rateLimited')}</Alert>}
        {state === 'error' && <Alert color="yellow" variant="light">{t('trustVerify.error')}</Alert>}
        {state === 'found' && result && (
          <Card withBorder padding="lg"><Stack gap="sm">
            <Title order={4}>{t(result.kind === 'access-review' ? 'trustVerify.review.title' : 'trustVerify.deletion.title')}</Title>
            <Stack gap={6}>
              {facts.map((f) => (
                <Group key={f.label} gap="md" align="flex-start" wrap="nowrap">
                  <Text c="dimmed" fz="sm" w={190} style={{ flexShrink: 0 }}>{f.label}</Text>
                  <Text fz="sm" style={{ overflowWrap: 'anywhere' }}>{f.value}</Text>
                </Group>
              ))}
            </Stack>
            <Text c="dimmed" fz="sm">{t(result.kind === 'access-review' ? 'trustVerify.review.note' : result.final ? 'trustVerify.deletion.note' : 'trustVerify.deletion.noteProvisional')}</Text>
          </Stack></Card>
        )}
        {showTrustLink(info) && <Anchor component={Link} to="/trust" fz="sm">{t('trustVerify.back')}</Anchor>}
      </Stack>
    </TrustFrame>
  );
}
