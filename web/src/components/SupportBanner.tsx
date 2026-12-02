import { Alert } from '@mantine/core';
import { IconHeadset } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { supportBanner } from '@/support';

/** The notice the organization's own people see while CWorks support is working in it (0.30.1), naming who. */
export function SupportBanner({ names, mb = 'md' }: { names: readonly string[] | null | undefined; mb?: string }) {
  const { t } = useTranslation();
  const text = supportBanner(names, t);
  if (!text) return null;
  return <Alert color="blue" variant="light" icon={<IconHeadset size={18} />} mb={mb} role="status">{text}</Alert>;
}
