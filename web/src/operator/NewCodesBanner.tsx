import { Alert, Button, Checkbox, Modal, Stack, Text, TextInput } from '@mantine/core';
import { useQueryClient } from '@tanstack/react-query';
import { useState, type FormEvent } from 'react';
import { errorText, operatorApi } from './api';
import { ME_KEY, needsNewCodes } from './session';
import { RecoveryCodeList } from './SetupPage';
import type { OperatorMe } from './api';

/**
 * Shown at the top of the console while the operator still holds recovery codes in the format from before 0.30.0. "Make new codes" asks for
 * a current authenticator code, replaces all ten codes and shows the new ones once; the old ones stop working.
 */
export function NewCodesBanner({ me }: { me: OperatorMe }) {
  const qc = useQueryClient();
  const [open, setOpen] = useState(false);
  const [code, setCode] = useState('');
  const [codes, setCodes] = useState<string[] | null>(null);
  const [saved, setSaved] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  if (!needsNewCodes(me) && !codes) return null;

  const close = () => {
    setOpen(false); setCode(''); setCodes(null); setSaved(false); setError(null);
    qc.invalidateQueries({ queryKey: ME_KEY }); // the banner goes once the server no longer lists old codes
  };
  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setBusy(true); setError(null);
    try {
      const r = await operatorApi<{ codes: string[] }>('/auth/me/recovery-codes', { method: 'POST', json: { code: code.trim() } });
      setCodes(r.codes);
    } catch (err) { setError(errorText(err)); setCode(''); }
    finally { setBusy(false); }
  };

  return (
    <>
      {needsNewCodes(me) && (
        <Alert color="yellow" mb="md" title="Your recovery codes use an old format">
          <Text size="sm" mb="xs">Your recovery codes use an old format. Make new ones.</Text>
          <Button size="xs" onClick={() => setOpen(true)}>Make new recovery codes</Button>
        </Alert>
      )}
      <Modal opened={open || !!codes} onClose={codes && !saved ? () => undefined : close} closeOnClickOutside={false} closeOnEscape={!codes || saved}
        withCloseButton={!codes || saved} title="Make new recovery codes">
        {codes ? (
          <Stack>
            <Text size="sm">Each code works once if you lose your authenticator app. The old codes no longer work. These are shown only now.</Text>
            <RecoveryCodeList codes={codes} />
            <Checkbox label="I've saved these" checked={saved} onChange={(ev) => setSaved(ev.currentTarget.checked)} />
            <Button disabled={!saved} onClick={close}>Done</Button>
          </Stack>
        ) : (
          <form onSubmit={submit}>
            <Stack>
              <Text size="sm">Enter the 6-digit code from your authenticator app. All ten of your current recovery codes will stop working.</Text>
              <TextInput label="Authenticator code" inputMode="numeric" autoComplete="one-time-code" maxLength={6} value={code}
                onChange={(ev) => setCode(ev.currentTarget.value)} data-autofocus />
              {error && <Alert color="red">{error}</Alert>}
              <Button type="submit" loading={busy} disabled={code.trim().length !== 6}>Make new codes</Button>
            </Stack>
          </form>
        )}
      </Modal>
    </>
  );
}
