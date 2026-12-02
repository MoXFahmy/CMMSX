import { SupportBanner } from '@/components/SupportBanner';
import { SupportStrip } from '@/components/SupportStrip';
import type { Support } from '@/support';

/** The line under the header about CWorks support: the operator's strip when they are in as support, else the client's banner (when anyone is in). */
export function SupportLine({ support, names }: { support?: Support | null; names?: readonly string[] | null }) {
  return support ? <SupportStrip support={support} /> : <SupportBanner names={names} />;
}
