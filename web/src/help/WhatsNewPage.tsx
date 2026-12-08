import { useAuth } from '@/auth/AuthContext';
import { WhatsNewList } from './WhatsNewList';
import type { HelpContent } from './types';

/** /help/new: the newest six releases' What's new. */
export default function WhatsNewPage({ content }: { content: HelpContent }) {
  const { me } = useAuth();
  return <WhatsNewList releases={content.whatsNew.slice(0, 6)} perms={me?.permissions ?? null} />;
}
