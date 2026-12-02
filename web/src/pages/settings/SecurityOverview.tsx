import { Alert, Anchor, Badge, Button, Card, Group, Stack, Table, Text, Title } from '@mantine/core';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { Link } from 'react-router';
import { P, useAuth } from '@/auth/AuthContext';
import { get, post, put } from '@/api/client';
import type { User } from '@/api/types';
import { confirmAction } from '@/components/confirm';
import { fmtDate, fmtDateTime, fromNow, notifyError, notifySuccess } from '@/components/utils';
import { showTrustLink } from '../trust/trust';
import { useTrustInfo } from '../trust/useTrustInfo';
import { deactivateBody, dueColor, dueText, groupName, inactiveText, isYou, othersSignedIn, type PersonRef, type SecurityOverviewData } from './securityOverview';

const Names = ({ people }: { people: PersonRef[] }) => <Text fz="sm">{people.map((p) => p.name).join(', ')}</Text>;

/** Settings › Security › Overview (0.30.0): coverage, administrators, API keys, quiet accounts, who is signed in without two-step, and when the access review is due. */
export function SecurityOverview({ editable }: { editable: boolean }) {
  const { t } = useTranslation();
  const qc = useQueryClient();
  const { me, can } = useAuth();
  const meId = me?.user.id;
  // People limited to some sites can't open this page (the server refuses with 403, whose text the client replaces): they are told so, and nothing is fetched.
  const limited = me?.access?.limited === true;
  const canDeactivate = editable && can(P.usersManage);
  const { data, error, isLoading } = useQuery({ queryKey: ['security-overview'], queryFn: () => get<SecurityOverviewData>('/settings/security/overview'), retry: false, enabled: !limited });
  const refresh = () => qc.invalidateQueries({ queryKey: ['security-overview'] });
  const { data: trust } = useTrustInfo(); // the link to the public trust page shows only once it is published (0.30.0)

  const signOut = useMutation({
    mutationFn: () => post('/settings/security/sign-out-uncovered'),
    onSuccess: async () => { notifySuccess(t('securityOverview.signedIn.done')); await refresh(); },
    onError: (e) => notifyError(e),
  });
  const deactivate = (p: PersonRef) => confirmAction(t('securityOverview.inactive.deactivateQuestion', { name: p.name }), async () => {
    try {
      // The Users tab's own update: the person as they are, not active.
      const user = (await get<User[]>('/users')).find((u) => u.id === p.id);
      if (!user) throw new Error(t('securityOverview.inactive.notFound'));
      await put(`/users/${p.id}`, deactivateBody(user));
      notifySuccess(t('securityOverview.inactive.deactivated', { name: p.name }));
      await qc.invalidateQueries({ queryKey: ['users'] });
      await refresh();
    } catch (e) { notifyError(e); }
  });

  if (limited) return <Alert color="yellow" variant="light" maw={640}>{t('securityOverview.limited')}</Alert>;
  if (error) return <Alert color="yellow" variant="light" maw={640}>{error.message}</Alert>;
  if (isLoading || !data) return <Text c="dimmed">{t('securityOverview.loading')}</Text>;

  const { twoStep, administrators, apiKeys, inactive, signedInWithoutTwoStep: signedIn, accessReview } = data;
  return (
    <Stack maw={900}>
      <Text c="dimmed" fz="sm">{t('securityOverview.intro')}</Text>
      {showTrustLink(trust) && <Anchor href="/trust" target="_blank" rel="noopener" fz="sm">{t('securityOverview.trustLink')}</Anchor>}

      <Card><Stack gap="xs">
        <Title order={5}>{t('securityOverview.twoStep.title')}</Title>
        <Text fz="sm">{t('securityOverview.twoStep.summary', { using: twoStep.using, people: twoStep.people })}</Text>
        {twoStep.missingByGroup.length === 0 && <Text c="dimmed" fz="sm">{t('securityOverview.twoStep.noRule')}</Text>}
        {twoStep.missingByGroup.length > 0 && twoStep.missingByGroup.every((g) => g.people.length === 0) && <Text c="dimmed" fz="sm">{t('securityOverview.twoStep.allSet')}</Text>}
        {twoStep.missingByGroup.filter((g) => g.people.length > 0).map((g) => (
          <div key={g.group}><Text fz="sm" fw={500}>{t('securityOverview.twoStep.missing', { group: groupName(t, g.group) })}</Text><Names people={g.people} /></div>
        ))}
      </Stack></Card>

      <Card><Stack gap="xs">
        <div><Title order={5}>{t('securityOverview.administrators.title')}</Title><Text c="dimmed" fz="sm">{t('securityOverview.administrators.intro')}</Text></div>
        {administrators.length === 0 ? <Text c="dimmed" fz="sm">{t('securityOverview.administrators.none')}</Text> : (
          <Table verticalSpacing="xs"><Table.Thead><Table.Tr>
            <Table.Th>{t('common.name')}</Table.Th><Table.Th>{t('securityOverview.administrators.twoStep')}</Table.Th><Table.Th>{t('securityOverview.administrators.lastSignIn')}</Table.Th>
          </Table.Tr></Table.Thead><Table.Tbody>{administrators.map((a) => (
            <Table.Tr key={a.id}>
              <Table.Td>{a.name}</Table.Td>
              <Table.Td><Badge variant="light" color={a.twoStep ? 'teal' : 'red'}>{t(a.twoStep ? 'securityOverview.administrators.on' : 'securityOverview.administrators.off')}</Badge></Table.Td>
              <Table.Td>{a.lastSignInAt ? fromNow(a.lastSignInAt) : t('securityOverview.administrators.never')}</Table.Td>
            </Table.Tr>))}</Table.Tbody></Table>
        )}
      </Stack></Card>

      <Card><Stack gap="xs">
        <div><Title order={5}>{t('securityOverview.signedIn.title')}</Title><Text c="dimmed" fz="sm">{t('securityOverview.signedIn.intro')}</Text></div>
        {signedIn.length === 0 ? <Text c="dimmed" fz="sm">{t('securityOverview.signedIn.none')}</Text> : (
          <>
            <Text fz="sm">{signedIn.map((p) => (isYou(p, meId) ? `${p.name} (${t('securityOverview.signedIn.you')})` : p.name)).join(', ')}</Text>
            {signedIn.some((p) => isYou(p, meId)) && <Text fz="sm" c="dimmed">{t('securityOverview.signedIn.setUpYours')} <Link to="/account/two-step">{t('securityOverview.signedIn.setUpLink')}</Link></Text>}
            {editable && othersSignedIn(signedIn, meId).length > 0 && <Group><Button color="red" variant="light" loading={signOut.isPending} onClick={() => confirmAction(t('securityOverview.signedIn.signOutQuestion'), () => signOut.mutate())}>{t('securityOverview.signedIn.signOut')}</Button></Group>}
          </>
        )}
      </Stack></Card>

      <Card><Stack gap="xs">
        <div><Title order={5}>{t('securityOverview.apiKeys.title')}</Title><Text c="dimmed" fz="sm">{t('securityOverview.apiKeys.intro')}</Text></div>
        {apiKeys.length === 0 ? <Text c="dimmed" fz="sm">{t('securityOverview.apiKeys.none')}</Text> : (
          <Table verticalSpacing="xs"><Table.Thead><Table.Tr>
            <Table.Th>{t('common.name')}</Table.Th><Table.Th>{t('securityOverview.apiKeys.account')}</Table.Th><Table.Th>{t('securityOverview.apiKeys.created')}</Table.Th>
            <Table.Th>{t('securityOverview.apiKeys.lastUsed')}</Table.Th><Table.Th>{t('securityOverview.apiKeys.expires')}</Table.Th>
          </Table.Tr></Table.Thead><Table.Tbody>{apiKeys.map((k) => (
            <Table.Tr key={k.id}>
              <Table.Td><Group gap="xs"><Text fz="sm">{k.name}</Text>{k.old && <Badge variant="light" color="yellow">{t('securityOverview.apiKeys.old')}</Badge>}</Group></Table.Td>
              <Table.Td>{k.serviceAccount ?? '—'}</Table.Td>
              <Table.Td>{fmtDateTime(k.createdAt)}</Table.Td>
              <Table.Td>{k.lastUsedAt ? fromNow(k.lastUsedAt) : t('securityOverview.apiKeys.notYet')}</Table.Td>
              <Table.Td>{k.expiresAt ? fmtDate(k.expiresAt) : t('securityOverview.apiKeys.never')}</Table.Td>
            </Table.Tr>))}</Table.Tbody></Table>
        )}
      </Stack></Card>

      <Card><Stack gap="xs">
        <div><Title order={5}>{t('securityOverview.inactive.title')}</Title><Text c="dimmed" fz="sm">{t('securityOverview.inactive.intro')}</Text></div>
        {inactive.length === 0 ? <Text c="dimmed" fz="sm">{t('securityOverview.inactive.none')}</Text> : (
          <Table verticalSpacing="xs"><Table.Tbody>{inactive.map((p) => (
            <Table.Tr key={p.id}>
              <Table.Td>{p.name}</Table.Td>
              <Table.Td><Text fz="sm" c="dimmed">{inactiveText(t, p)}</Text></Table.Td>
              <Table.Td ta="end">{canDeactivate && <Button size="compact-xs" variant="subtle" color="red" onClick={() => deactivate(p)}>{t('securityOverview.inactive.deactivate')}</Button>}</Table.Td>
            </Table.Tr>))}</Table.Tbody></Table>
        )}
      </Stack></Card>

      <Card><Stack gap="xs">
        <div><Title order={5}>{t('securityOverview.review.title')}</Title><Text c="dimmed" fz="sm">{t('securityOverview.review.intro')}</Text></div>
        <Group><Badge variant="light" color={dueColor(accessReview)} size="lg">{dueText(t, accessReview)}</Badge></Group>
        {accessReview.lastSignedOffAt && <Text c="dimmed" fz="xs">{t('securityOverview.review.lastSigned', { date: fmtDate(accessReview.lastSignedOffAt) })}</Text>}
      </Stack></Card>

      <Card><Stack gap="xs">
        <Text fz="sm">{t('support.settingsLine')}</Text>
        {data.supportAccountId && <Anchor component={Link} to={`/settings/activity?userId=${data.supportAccountId}`} fz="sm">{t('support.seeVisits')}</Anchor>}
      </Stack></Card>
    </Stack>
  );
}
