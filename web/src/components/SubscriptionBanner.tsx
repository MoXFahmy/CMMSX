import { Alert } from '@mantine/core';
import { IconLock } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { bannerDate, subscriptionBanner, type Subscription } from '@/subscription';

/**
 * The read-only notice (0.29.4): shown at the top of the web app and the technician view while the subscription is read-only, and the
 * setup notice while CWorks moves the data from 4CSQL, except to CWorks support itself (<c>inVisit</c>, 0.30.1).
 */
export function SubscriptionBanner({ subscription, mb = 'md', inVisit = false }: { subscription: Subscription | null | undefined; mb?: string; inVisit?: boolean }) {
  const { i18n } = useTranslation(); // re-render when the language changes
  void i18n.language;
  const text = subscriptionBanner(subscription, bannerDate, inVisit);
  if (!text) return null;
  return <Alert color="orange" variant="light" icon={<IconLock size={18} />} mb={mb} role="status">{text}</Alert>;
}
