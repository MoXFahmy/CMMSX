import { describe, expect, it } from 'vitest';
import { useForm } from '@mantine/form';
import i18n from '@/i18n';
import en from '@/locales/en.json';
import ar from '@/locales/ar.json';
import { renderHtml, renderSeeded } from '@/test/render';
import type { TenantSettings } from '@/api/types';
import type { AiStatus } from '@/components/aiStatus';
import { AiSettings } from './AiSettings';
import { MonthLines } from './AiUsageSettings';
import type { AiUsageSummary } from './aiUsage';

const status: AiStatus = {
  configured: true, enabled: true, ceiling: 300, limit: 300, used: 4, renewsOn: '2026-12-31',
  readings: { available: true, ceiling: 100, limit: 100, used: 1, renewsOn: '2026-12-31' },
  manuals: { available: true, ceiling: 20, limit: 20, used: 2, renewsOn: '2026-12-31' },
};

function Host({ manual }: { manual?: number | null }) {
  const form = useForm({ initialValues: { name: 'Org', settings: { aiEnabled: true, aiMonthlyLimit: null, aiNameplateLimit: null, aiManualLimit: manual } as unknown as TenantSettings } });
  return <AiSettings form={form} editable />;
}

const usage = {
  ceiling: 300, limit: 300, used: 10, renewsOn: '2026-12-31',
  readings: { limit: 100, ceiling: 100, used: 3, cost: 0.0123 }, manuals: { limit: 20, ceiling: 20, used: 2, cost: 1.5 },
  months: [], byFeature: [{ feature: 'FmeaDraft', actions: 4, cost: 0.5 }, { feature: 'ManualReading', actions: 2, cost: 1.5 }], byPerson: [],
} as AiUsageSummary;

describe('AI settings: manual readings a month (0.39.0)', () => {
  it('shows the limit field beside the nameplate one, empty = the ceiling', () => {
    const html = renderSeeded(<Host />, [[['ai-status'], status]]);
    expect(html).toContain('Nameplate readings a month');
    expect(html).toContain('Manual readings a month');
    expect(html).toContain('placeholder="20"');
    expect(html.indexOf('Nameplate readings a month')).toBeLessThan(html.indexOf('Manual readings a month'));
  });
  it('shows the saved value, and 0 (off) as 0', () => {
    expect(renderSeeded(<Host manual={0} />, [[['ai-status'], status]])).toMatch(/Manual readings a month[\s\S]*value="0"/);
    expect(renderSeeded(<Host manual={7} />, [[['ai-status'], status]])).toContain('value="7"');
  });
  it('says that 0 turns it off', () => {
    expect(en.ai.manualHint).toContain('0 turns');
    expect(ar.ai.manualHint).toBeTruthy();
  });
});

describe('AI usage: manuals line and feature labels (0.39.0)', () => {
  it('shows the manual readings of the month with their cost', () => {
    const html = renderHtml(<MonthLines u={usage} />);
    expect(html).toContain('Manual readings: 2 of 20 this month');
    expect(html).toContain('$1.50');
    expect(html).toContain('Nameplate readings: 3 of 100 this month');
  });
  it('labels the two new features in both languages', () => {
    expect(en.ai.features).toMatchObject({ FmeaDraft: 'FMEA draft', ManualReading: 'Manual reading' });
    expect(ar.ai.features.FmeaDraft).toBeTruthy();
    expect(ar.ai.features.ManualReading).toBeTruthy();
    expect(i18n.getFixedT('en')('ai.features.FmeaDraft')).toBe('FMEA draft');
  });
});
