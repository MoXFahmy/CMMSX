import { Center, Loader, Text, useDirection } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect } from 'react';
import { Navigate, Route, Routes } from 'react-router';
import { applyLanguage } from '@/language';
import { OPERATOR_SIGNED_OUT } from './api';
import { ClientPage } from './ClientPage';
import { ClientsPage } from './ClientsPage';
import { DeletionCertificatePage } from './DeletionCertificatePage';
import { DeletionsPage } from './DeletionsPage';
import { LogPage } from './LogPage';
import { OperatorsPage } from './OperatorsPage';
import { ME_KEY, fetchMe, meStaleTime } from './session';
import { SetupPage } from './SetupPage';
import { Shell } from './Shell';
import { SignInPage } from './SignInPage';

/** The console's pages behind a session: anyone without one goes to the sign-in page. */
function Signed() {
  const qc = useQueryClient();
  const me = useQuery({
    queryKey: ME_KEY,
    queryFn: fetchMe,
    staleTime: (q) => meStaleTime(q.state.data),
    retry: false,
  });
  useEffect(() => {
    const out = () => qc.setQueryData(ME_KEY, null);
    window.addEventListener(OPERATOR_SIGNED_OUT, out);
    return () => window.removeEventListener(OPERATOR_SIGNED_OUT, out);
  }, [qc]);
  if (me.isLoading) return <Center h="100vh"><Loader /></Center>;
  if (me.isError) return <Center h="100vh"><Text c="red">{me.error.message}</Text></Center>;
  if (!me.data) return <Navigate to="/operator/sign-in" replace />;
  const owner = me.data.role === 'Owner';
  return (
    <Routes>
      <Route element={<Shell me={me.data} onSignedOut={() => qc.setQueryData(ME_KEY, null)} />}>
        <Route index element={<ClientsPage />} />
        <Route path="clients/:id" element={<ClientPage />} />
        <Route path="deletions" element={<DeletionsPage />} />
        <Route path="deletions/:id/certificate" element={<DeletionCertificatePage />} />
        <Route path="operators" element={owner ? <OperatorsPage /> : <Navigate to="/operator" replace />} />
        <Route path="log" element={<LogPage />} />
        <Route path="*" element={<Navigate to="/operator" replace />} />
      </Route>
    </Routes>
  );
}

/** Everything under /operator: its own sign-in and setup pages, and the console behind a session. English only. */
export function OperatorApp() {
  const { setDirection } = useDirection();
  useEffect(() => {
    applyLanguage('en', { remember: false });
    setDirection('ltr');
  }, [setDirection]);
  return (
    <Routes>
      <Route path="/operator/sign-in" element={<SignInPage />} />
      <Route path="/operator/setup" element={<SetupPage />} />
      <Route path="/operator/*" element={<Signed />} />
    </Routes>
  );
}
