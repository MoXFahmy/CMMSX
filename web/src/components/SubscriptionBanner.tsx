import { Alert } from '@mantine/core';
import { IconLock } from '@tabler/icons-react';
import { useTranslation } from 'react-i18next';
import { bannerDate, subscriptionBanner, type Subscription } from '@/subscription';

/**
 * The read-only notice (0.29.4): shown at the top of the web app and the technician view while the subscription is read-only, the shadow
 * notice while CMX copies the data from 4CSQL every night (0.45.0, a support visit sees it too), the setup notice while CWorks moves the
 * data from 4CSQL, except to CWorks support itself (<c>inVisit</c>, 0.30.1), and the practice-copy notice (0.45.0).
 * <c>timeZone</c> is the organization's, for the time of the last copy.
 */
export function SubscriptionBanner({ subscription, mb = 'md', inVisit = false, timeZone }: { subscription: Subscription | null | undefined; mb?: string; inVisit?: boolean; timeZone?: string }) {
  const { i18n } = useTranslation(); // re-render when the language changes
  void i18n.language;
  const text = subscriptionBanner(subscription, bannerDate, inVisit, timeZone);
  if (!text) return null;
  return <Alert color="orange" variant="light" icon={<IconLock size={18} />} mb={mb} role="status">{text}</Alert>;
}
