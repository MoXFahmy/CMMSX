import { createContext, useContext, useEffect, useMemo, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import { useTranslation } from 'react-i18next';
import { get } from '@/api/client';
import type { Me, Terminology } from '@/api/types';
import i18n from '@/i18n';
import { loadedOf, setLoaded } from '@/support';
import { applyLanguage, isConsolePath, pickLanguage } from '@/language';
import { applyListLabels } from '@/components/listLabels';

type AuthValue = {
  me: Me | null;
  loading: boolean;
  can: (permission: string) => boolean;
  terms: Terminology;
  refresh: () => Promise<unknown>;
};

const defaultTerms: Terminology = { site: 'Site', sites: 'Sites', location: 'Location', locations: 'Locations', asset: 'Asset', assets: 'Assets' };
const arabicTerms: Terminology = { site: 'الموقع', sites: 'المواقع', location: 'المكان', locations: 'الأماكن', asset: 'الأصل', assets: 'الأصول' };
const AuthContext = createContext<AuthValue | null>(null);

export function AuthProvider({ children }: { children: ReactNode }) {
  const qc = useQueryClient();
  const { i18n: lang } = useTranslation(); // re-render when the language changes, for the terms
  const { data, isLoading, refetch } = useQuery({
    queryKey: ['me'],
    // Which sign-in this page loaded (0.30.1): every later call says so, and a tab whose cookie now belongs to someone else reloads.
    // No answer (signed out) means nothing loaded: nothing is sent until the next sign-in's /me.
    queryFn: () => get<Me>('/auth/me').then((m) => { setLoaded(loadedOf(m)); return m; }).catch(() => { setLoaded(undefined); return null; }),
    staleTime: 5 * 60_000,
  });
  useEffect(() => {
    const onUnauthorized = () => { setLoaded(undefined); qc.setQueryData(['me'], null); };
    window.addEventListener('cmms:unauthorized', onUnauthorized);
    return () => window.removeEventListener('cmms:unauthorized', onUnauthorized);
  }, [qc]);
  const me = data ?? null;
  // The organization's names for work types, priorities, asset statuses and criticality (0.21.0), before the screens render.
  const labelsKey = JSON.stringify(me?.tenant.settings.listLabels ?? {});
  useMemo(() => applyListLabels(i18n, me?.tenant.settings.listLabels), [labelsKey]); // eslint-disable-line react-hooks/exhaustive-deps
  // The account's language (the person's choice, else the organization's) wins over this device's last one.
  const accountLanguage = me ? pickLanguage(me.user.language) : null;
  useEffect(() => { if (accountLanguage && accountLanguage !== i18n.language && !isConsolePath(window.location.pathname)) applyLanguage(accountLanguage); }, [accountLanguage]);
  const value: AuthValue = {
    me,
    loading: isLoading,
    can: (p) => !!me?.permissions.includes(p),
    // The organization's names for site / location / asset, in the language showing.
    terms: lang.language === 'ar' ? (me?.tenant.settings.terminologyArabic ?? arabicTerms) : (me?.tenant.settings.terminology ?? defaultTerms),
    refresh: refetch,
  };
  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

/** The signed-in reader, or null where there is no provider (a component shown on its own): for what only needs the organization's settings. */
export const useAuthOptional = () => useContext(AuthContext);

export function useAuth() {
  const ctx = useContext(AuthContext);
  if (!ctx) throw new Error('useAuth must be used inside AuthProvider');
  return ctx;
}

export const P = {
  dashboardView: 'dashboard.view', locationsView: 'locations.view', locationsManage: 'locations.manage',
  assetsView: 'assets.view', assetsCreate: 'assets.create', assetsEdit: 'assets.edit', assetsDelete: 'assets.delete',
  assetsTransfer: 'assets.transfer', assetsNameplate: 'assets.nameplate', fmeaManage: 'fmea.manage', usersManage: 'users.manage', settingsManage: 'settings.manage',
  peopleView: 'people.view', peopleManage: 'people.manage', requestsView: 'requests.view', requestsCreate: 'requests.create', requestsManage: 'requests.manage',
  woView: 'workorders.view', woCreate: 'workorders.create', woEdit: 'workorders.edit', woExecute: 'workorders.execute', woClose: 'workorders.close', woDelete: 'workorders.delete', woLogForOthers: 'workorders.logForOthers',
  pmView: 'pm.view', pmManage: 'pm.manage', pmGenerate: 'pm.generate', metersRecord: 'meters.record',
  inventoryView: 'inventory.view', inventoryManage: 'inventory.manage', inventoryTransact: 'inventory.transact', inventoryApproveLevels: 'inventory.approveLevels',
  purchasingView: 'purchasing.view', purchasingCreate: 'purchasing.create', purchasingApprove: 'purchasing.approve', purchasingReceive: 'purchasing.receive',
  purchasingRequest: 'purchasing.request', purchasingApproveRequests: 'purchasing.approveRequests',
  suppliersManage: 'suppliers.manage', reportsView: 'reports.view',
  contractsView: 'contracts.view', contractsManage: 'contracts.manage',
  dashboardsManage: 'dashboards.manage', bulletinManage: 'bulletin.manage',
  permitsManage: 'permits.manage', permitsApprove: 'permits.approve', permitsIssue: 'permits.issue',
} as const;
