import { useQuery } from '@tanstack/react-query';
import { get } from '@/api/client';
import { TRUST_INFO_KEY, type TrustInfo } from './trust';

/** Whether the trust page is published and where to report a problem (`GET /api/trust/info`, public). A failed answer reads as "not published". */
export function useTrustInfo() {
  return useQuery({ queryKey: TRUST_INFO_KEY, queryFn: () => get<TrustInfo>('/trust/info'), retry: false, staleTime: 5 * 60_000 });
}
