import { Stack, Tabs } from '@mantine/core';
import { useSearchParams } from 'react-router';
import { useTranslation } from 'react-i18next';
import { StockRecommendations } from './StockRecommendations';
import { SlowStock } from './SlowStock';
import { CriticalSpares } from './CriticalSpares';
import { StockLevelChanges } from './StockLevelChanges';

/** The sub-tabs of Inventory › Stock levels (0.38.0). */
export const STOCK_SUBTABS = ['recommendations', 'slow', 'critical-spares', 'changes'] as const;
export type StockSubtab = (typeof STOCK_SUBTABS)[number];

/** The sub-tab named in the address (`sub`), or the first. */
export const subtabOf = (v: string | null): StockSubtab => (STOCK_SUBTABS as readonly string[]).includes(v ?? '') ? (v as StockSubtab) : 'recommendations';

/** Inventory › Stock levels: what the stock-level optimiser recommends, the slow list, the critical spares and the proposed changes. */
export function StockLevelsTab() {
  const { t } = useTranslation();
  const [params, setParams] = useSearchParams();
  const sub = subtabOf(params.get('sub'));
  return (
    <Stack>
      <Tabs value={sub} onChange={(v) => v && setParams(v === 'recommendations' ? {} : { sub: v }, { replace: true })} keepMounted={false}>
        <Tabs.List mb="md">
          {STOCK_SUBTABS.map((x) => <Tabs.Tab key={x} value={x}>{t(`stock.sub.${x}`)}</Tabs.Tab>)}
        </Tabs.List>
        <Tabs.Panel value="recommendations"><StockRecommendations /></Tabs.Panel>
        <Tabs.Panel value="slow"><SlowStock /></Tabs.Panel>
        <Tabs.Panel value="critical-spares"><CriticalSpares /></Tabs.Panel>
        <Tabs.Panel value="changes"><StockLevelChanges /></Tabs.Panel>
      </Tabs>
    </Stack>
  );
}
