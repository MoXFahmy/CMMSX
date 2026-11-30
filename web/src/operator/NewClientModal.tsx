import { Alert, Button, Group, Modal, Select, SimpleGrid, Stack, TextInput } from '@mantine/core';
import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router';
import { operatorApi, errorText } from './api';
import { CLIENTS_KEY, emptyPlan, planBody, planProblem, type PlanValues } from './clients';
import { PlanForm } from './PlanForm';
import { done } from './ui';

/** Creates a client: its name, short name, language, plan and first administrator, who is e-mailed an invitation. Owners only. */
export function NewClientModal({ opened, onClose }: { opened: boolean; onClose: () => void }) {
  const qc = useQueryClient();
  const navigate = useNavigate();
  const [name, setName] = useState('');
  const [slug, setSlug] = useState('');
  const [language, setLanguage] = useState('en');
  const [plan, setPlan] = useState<PlanValues>(emptyPlan());
  const [adminName, setAdminName] = useState('');
  const [adminEmail, setAdminEmail] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    if (opened) { setName(''); setSlug(''); setLanguage('en'); setPlan(emptyPlan()); setAdminName(''); setAdminEmail(''); setError(null); }
  }, [opened]);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const problem = planProblem(plan);
    if (problem) { setError(problem); return; }
    setBusy(true); setError(null);
    try {
      const res = await operatorApi<{ id: string }>('/clients', {
        method: 'POST',
        json: { name: name.trim(), slug: slug.trim() || null, defaultLanguage: language, ...planBody(plan), adminName: adminName.trim(), adminEmail: adminEmail.trim() },
      });
      await qc.invalidateQueries({ queryKey: CLIENTS_KEY });
      done(`${name.trim()} was created. ${adminName.trim()} has been e-mailed an invitation.`);
      onClose();
      navigate(`/operator/clients/${res.id}`);
    } catch (x) { setError(errorText(x)); }
    finally { setBusy(false); }
  };

  return (
    <Modal opened={opened} onClose={busy ? () => {} : onClose} title="New client" size="lg">
      <form onSubmit={submit}>
        <Stack>
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <TextInput label="Organization name" required maxLength={200} value={name} onChange={(e) => setName(e.currentTarget.value)} data-autofocus />
            <TextInput label="Short name" description="Lowercase letters, numbers and dashes; empty to choose one from the name" maxLength={60} value={slug} onChange={(e) => setSlug(e.currentTarget.value)} />
          </SimpleGrid>
          <Select label="Default language" data={[{ value: 'en', label: 'English' }, { value: 'ar', label: 'Arabic' }]} value={language} onChange={(v) => v && setLanguage(v)} allowDeselect={false} />
          <PlanForm value={plan} onChange={setPlan} />
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <TextInput label="Administrator's name" required maxLength={200} value={adminName} onChange={(e) => setAdminName(e.currentTarget.value)} />
            <TextInput label="Administrator's e-mail" description="They are e-mailed an invitation to choose a password" type="email" required value={adminEmail} onChange={(e) => setAdminEmail(e.currentTarget.value)} />
          </SimpleGrid>
          {error && <Alert color="red" role="alert">{error}</Alert>}
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose} disabled={busy}>Cancel</Button>
            <Button type="submit" loading={busy}>Create client</Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
