import { lazy, Suspense, useSyncExternalStore } from 'react';
import { Center, Loader } from '@mantine/core';
import { Navigate, Route, Routes, useLocation, useSearchParams } from 'react-router';
import { useAuth } from './auth/AuthContext';
import { AppLayout } from './components/AppLayout';
import { LazyBoundary } from './components/LazyBoundary';
import { LoginPage, RegisterPage } from './pages/AuthPages';
import { ForgotPasswordPage, SetPasswordPage } from './pages/PasswordPages';
import { HomePage } from './pages/home/HomePage';
import { LocationsPage } from './pages/locations/LocationsPage';
import { AssetsPage } from './pages/assets/AssetsPage';
import { AssetDetailPage } from './pages/assets/AssetDetailPage';
import { ComparePage } from './pages/assets/ComparePage';
import { AssetHealthPage } from './pages/assets/AssetHealthPage';
import { FmeaListPage } from './pages/fmea/FmeaListPage';
import { FmeaPage } from './pages/fmea/FmeaPage';
import { AssetFormPage } from './pages/assets/AssetFormPage';
import { SettingsPage } from './pages/settings/SettingsPage';
import { AccessReviewPage } from './pages/settings/AccessReviewPage';
import { AccessReviewPrintPage } from './print/AccessReviewPrintPage';
import { PermitPrintPage } from './print/PermitPrintPage';
import { PermitsListPage } from './pages/permits/PermitsListPage';
import { PermitBoardPage } from './pages/permits/PermitBoardPage';
import { PermitPage } from './pages/permits/PermitPage';
import { ComingSoonPage } from './pages/ComingSoonPage';
import { WorkOrdersPage } from './pages/work/WorkOrdersPage';
import { WorkOrderDetailPage } from './pages/work/WorkOrderDetailPage';
import { WorkOrderFormPage } from './pages/work/WorkOrderFormPage';
import { WorkGroupDetailPage, WorkGroupsPage } from './pages/work/WorkGroupPages';
import { WorkRequestsPage } from './pages/work/WorkRequestsPage';
import { RequestPrintPage } from './pages/work/RequestPrintPage';
import { PeoplePage } from './pages/people/PeoplePage';
import { PmPage } from './pages/pm/PmPage';
import { PmScheduleFormPage } from './pages/pm/PmScheduleFormPage';
import { TemplatePage } from './pages/pm/TemplatePage';
import { InventoryPage } from './pages/inventory/InventoryPage';
import { PartDetailPage } from './pages/inventory/PartDetailPage';
import { UnitsPage } from './pages/inventory/UnitsPage';
import { ToolsPage } from './pages/inventory/ToolsPage';
import { StockChangeDetailPage } from './pages/inventory/StockLevelChanges';
import { PartFormPage } from './pages/inventory/PartFormPage';
import { PurchasingPage } from './pages/purchasing/PurchasingPage';
import { PoFormPage } from './pages/purchasing/PoFormPage';
import { PoDetailPage, PoPrintPage } from './pages/purchasing/PoDetailPage';
import { RequestFormPage } from './pages/purchasing/RequestFormPage';
import { RequestDetailPage } from './pages/purchasing/RequestDetailPage';
import { ContractsPage } from './pages/contracts/ContractsPage';
import { ContractFormPage } from './pages/contracts/ContractFormPage';
import { ContractDetailPage } from './pages/contracts/ContractDetailPage';
import { MyApprovalsPage } from './pages/approvals/MyApprovalsPage';
import { WorkOrderPrintPage } from './pages/work/WorkOrderPrintPage';
import { ReportsPage, ReportViewPage } from './pages/reports/ReportsPage';
import { BudgetsPage } from './pages/reports/BudgetsPage';
import { KpiTrendsPage } from './pages/reports/KpiTrendsPage';
import { SchedulesPage } from './pages/reports/SchedulesPage';
import { DashboardsPage } from './pages/dashboards/DashboardsPage';
import { DashboardPage } from './pages/dashboards/DashboardPage';
import { AccountTwoStepPage } from './pages/account/AccountTwoStepPage';

import { TechApp } from './tech/TechApp';
import { OperatorApp } from './operator/OperatorApp';
import { LabelsPage } from './pages/labels/LabelsPage';
import { PlanningPage } from './pages/planning/PlanningPage';
import { AvailabilityPage } from './pages/planning/AvailabilityPage';
import { TimesheetPage } from './pages/planning/TimesheetPage';
import { QrRedirect } from './pages/QrRedirect';
import { ConfirmEmailPage } from './pages/AuthPages';
import { NetworkRefusedPage } from './pages/NetworkRefusedPage';
import { isNetworkRefused, subscribeNetworkRefused } from './pages/settings/networks';
import { RequestFeedbackPage } from './pages/work/RequestFeedbackPage';
import { TrustPage } from './pages/trust/TrustPage';
import { VerifyPage } from './pages/trust/VerifyPage';

// 0.42.0 (D19): the map page loads on demand, so its code (and MapLibre behind it) never weighs on the first page.
const MapPage = lazy(() => import('./pages/map/MapPage'));
// 0.43.0 (D1, D2): the help centre loads on demand; only the help shell (src/help/shell) is in the first load.
const HelpPages = lazy(() => import('./help/HelpPages'));

export function App() {
  const { me, loading } = useAuth();
  const location = useLocation();
  const networkRefused = useSyncExternalStore(subscribeNetworkRefused, isNetworkRefused);
  // The public trust page and the verification check (0.30.0) need no sign-in, and are shown the same to people who are signed in, also outside their allowed networks (R59).
  const trustPath = location.pathname.replace(/\/+$/, '');
  if (trustPath === '/trust') return <Routes><Route path="/trust" element={<TrustPage />} /></Routes>;
  if (trustPath === '/trust/verify') return <Routes><Route path="/trust/verify" element={<VerifyPage />} /></Routes>;
  // An office user outside the organization's allowed networks (0.30.0): the whole page says so, with a sign-out button.
  if (networkRefused) return <NetworkRefusedPage />;
  // The technician view's start page works without a connection or a sign-in check (the Android app opens here).
  if (location.pathname === '/tech' || location.pathname.startsWith('/tech/')) return <TechApp />;
  // The CWorks console (0.29.4) has its own sign-in and cookies: never behind the client sign-in check.
  if (location.pathname === '/operator' || location.pathname.startsWith('/operator/')) return <OperatorApp />;
  // The requester's single-use answer page works with or without a sign-in (0.10.0).
  if (location.pathname.startsWith('/feedback/')) return <Routes><Route path="/feedback/:token" element={<RequestFeedbackPage />} /></Routes>;
  // The e-mailed password pages (0.29.4) work with or without a session, and are never sent through the sign-in redirect.
  const path = location.pathname.replace(/\/+$/, '');
  if (path === '/set-password') return <Routes><Route path="/set-password" element={<SetPasswordPage />} /></Routes>;
  if (path === '/forgot-password') return <Routes><Route path="/forgot-password" element={<ForgotPasswordPage />} /></Routes>;
  if (loading) return <Center h="100vh"><Loader /></Center>;
  if (!me) {
    return (
      <Routes>
        <Route path="/login" element={<LoginPage />} />
        <Route path="/register" element={<RegisterPage />} />
        <Route path="/confirm-email" element={<ConfirmEmailPage />} />
        <Route path="*" element={<Navigate to={`/login?next=${encodeURIComponent(location.pathname + location.search)}`} replace />} />
      </Routes>
    );
  }
  return (
    <Routes>
      <Route path="purchasing/orders/:id/print" element={<PoPrintPage />} />
      <Route path="work-requests/:id/print" element={<RequestPrintPage />} />
      <Route path="work-orders/:id/print" element={<WorkOrderPrintPage />} />
      <Route path="settings/security/access-reviews/:id/print" element={<AccessReviewPrintPage />} />
      <Route path="permits/:id/print" element={<PermitPrintPage />} />
      <Route path="labels" element={<LabelsPage />} />
      <Route path="q/:type/:id" element={<QrRedirect />} />
      <Route element={<AppLayout />}>
        <Route index element={<HomePage />} />
        <Route path="locations" element={<LocationsPage />} />
        <Route path="assets" element={<AssetsPage />} />
        <Route path="assets/new" element={<AssetFormPage />} />
        <Route path="assets/compare" element={<ComparePage />} />
        <Route path="assets/health" element={<AssetHealthPage />} />
        <Route path="failure-modes" element={<FmeaListPage />} />
        <Route path="failure-modes/:categoryId" element={<FmeaPage />} />
        <Route path="assets/:id" element={<AssetDetailPage />} />
        <Route path="assets/:id/edit" element={<AssetFormPage />} />
        <Route path="work-orders" element={<WorkOrdersPage />} />
        <Route path="planning" element={<PlanningPage />} />
        <Route path="planning/availability" element={<AvailabilityPage />} />
        <Route path="planning/timesheet" element={<TimesheetPage />} />
        <Route path="work-orders/new" element={<WorkOrderFormPage />} />
        <Route path="work-orders/:id" element={<WorkOrderDetailPage />} />
        <Route path="work-orders/:id/edit" element={<WorkOrderFormPage />} />
        <Route path="work-groups" element={<WorkGroupsPage />} />
        <Route path="work-groups/:id" element={<WorkGroupDetailPage />} />
        <Route path="permits" element={<PermitsListPage />} />
        <Route path="permits/board" element={<PermitBoardPage />} />
        <Route path="permits/:id" element={<PermitPage />} />
        <Route path="map" element={<LazyBoundary message="map.loadFailed"><Suspense fallback={<Loader />}><MapPage /></Suspense></LazyBoundary>} />
        <Route path="work-requests" element={<WorkRequestsPage />} />
        <Route path="people" element={<PeoplePage />} />
        <Route path="pm" element={<PmPage />} />
        <Route path="pm/schedules/new" element={<PmScheduleFormPage />} />
        <Route path="pm/schedules/:id" element={<PmScheduleFormPage />} />
        <Route path="pm/templates/:id" element={<TemplatePage />} />
        <Route path="pm/:tab" element={<PmPage />} />
        <Route path="inventory" element={<InventoryPage />} />
        <Route path="inventory/units" element={<UnitsPage />} />
        <Route path="inventory/tools" element={<ToolsPage />} />
        <Route path="inventory/stock-changes/:id" element={<StockChangeDetailPage />} />
        <Route path="inventory/parts/new" element={<PartFormPage />} />
        <Route path="inventory/parts/:id" element={<PartDetailPage />} />
        <Route path="inventory/parts/:id/edit" element={<PartFormPage />} />
        <Route path="inventory/:tab" element={<InventoryPage />} />
        <Route path="purchasing" element={<PurchasingPage />} />
        <Route path="purchasing/orders/new" element={<PoFormPage />} />
        <Route path="purchasing/orders/:id" element={<PoDetailPage />} />
        <Route path="purchasing/orders/:id/edit" element={<PoFormPage />} />
        <Route path="approvals" element={<MyApprovalsPage />} />
        <Route path="contracts" element={<ContractsPage />} />
        <Route path="contracts/new" element={<ContractFormPage />} />
        <Route path="contracts/:id" element={<ContractDetailPage />} />
        <Route path="contracts/:id/edit" element={<ContractFormPage />} />
        <Route path="purchasing/requests/new" element={<RequestFormPage />} />
        <Route path="purchasing/requests/:id" element={<RequestDetailPage />} />
        <Route path="purchasing/requests/:id/edit" element={<RequestFormPage />} />
        <Route path="purchasing/:tab" element={<PurchasingPage />} />
        <Route path="reports" element={<ReportsPage />} />
        <Route path="reports/budgets" element={<BudgetsPage />} />
        <Route path="reports/kpis" element={<KpiTrendsPage />} />
        <Route path="reports/schedules" element={<SchedulesPage />} />
        <Route path="dashboards" element={<DashboardsPage />} />
        <Route path="dashboards/:id" element={<DashboardPage />} />
        <Route path="reports/:key" element={<ReportViewPage />} />
        <Route path="account/two-step" element={<AccountTwoStepPage />} />
        <Route path="settings/security/access-reviews/:id" element={<AccessReviewPage />} />
        <Route path="settings/*" element={<SettingsPage />} />
        <Route path="help" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><HelpPages page="home" /></Suspense></LazyBoundary>} />
        <Route path="help/new" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><HelpPages page="new" /></Suspense></LazyBoundary>} />
        <Route path="help/path/:role" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><HelpPages page="path" /></Suspense></LazyBoundary>} />
        <Route path="help/module/:module" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><HelpPages page="module" /></Suspense></LazyBoundary>} />
        <Route path="help/:id" element={<LazyBoundary message="help.loadFailed"><Suspense fallback={<Loader />}><HelpPages page="guide" /></Suspense></LazyBoundary>} />
        <Route path="soon/:module" element={<ComingSoonPage />} />
        <Route path="login" element={<AfterLogin />} />
        <Route path="register" element={<AfterLogin />} />
        <Route path="*" element={<Navigate to="/" replace />} />
      </Route>
    </Routes>
  );
}

/** Once signed in, leave /login for the page the user originally asked for (same-origin paths only). */
function AfterLogin() {
  const [params] = useSearchParams();
  const next = params.get('next');
  const safe = next && next.startsWith('/') && !next.startsWith('//') && !next.startsWith('/login') ? next : '/';
  return <Navigate to={safe} replace />;
}
