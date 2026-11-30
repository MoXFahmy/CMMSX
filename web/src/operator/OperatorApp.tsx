import { Center, Loader, Text, Title } from '@mantine/core';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect } from 'react';
import { Navigate, Route, Routes, useParams } from 'react-router';
import { OPERATOR_SIGNED_OUT } from './api';
import { ME_KEY, fetchMe, meStaleTime } from './session';
import { SetupPage } from './SetupPage';
import { Shell } from './Shell';
import { SignInPage } from './SignInPage';

/** Placeholder until the screens of the console arrive. */
function Soon({ title, children }: { title: string; children?: string }) {
  return <><Title order={2} mb="xs">{title}</Title><Text c="dimmed">{children ?? 'Coming up.'}</Text></>;
}

function ClientPage() {
  const { id } = useParams();
  return <Soon title="Client">{`Client ${id ?? ''}`}</Soon>;
}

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
        <Route index element={<Soon title="Clients" />} />
        <Route path="clients/:id" element={<ClientPage />} />
        <Route path="deletions" element={<Soon title="Deletions" />} />
        <Route path="operators" element={owner ? <Soon title="Operators" /> : <Navigate to="/operator" replace />} />
        <Route path="log" element={<Soon title="Log" />} />
        <Route path="*" element={<Navigate to="/operator" replace />} />
      </Route>
    </Routes>
  );
}

/** Everything under /operator: its own sign-in and setup pages, and the console behind a session. English only. */
export function OperatorApp() {
  return (
    <Routes>
      <Route path="/operator/sign-in" element={<SignInPage />} />
      <Route path="/operator/setup" element={<SetupPage />} />
      <Route path="/operator/*" element={<Signed />} />
    </Routes>
  );
}
