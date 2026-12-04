import { describe, expect, it, vi } from 'vitest';
import { renderHtml, withoutStyles } from '@/test/render';
import { ReportCell } from './ReportCell';
import { ReportBlock } from '@/pages/dashboards/ReportBlock';
import type { ReportResult } from '@/api/types';

vi.mock('./reportFmt', () => ({ useReportFmt: () => (v: unknown) => String(v ?? '') }));

const fmt = (v: unknown) => String(v ?? '');
const text = { key: 'name', type: 'text' as const };

describe('report cells, shared by the report page and the dashboards (0.36.0)', () => {
  it('indents a tree report\'s first column by level and bolds the upper levels', () => {
    const html = withoutStyles(renderHtml(<ReportCell row={{ name: 'Plant', level: 2 }} column={text} index={0} reportKey="x" fmt={fmt} />));
    expect(html).toContain('padding-inline-start:40px');
    expect(html).toContain('font-weight:400');
    expect(withoutStyles(renderHtml(<ReportCell row={{ name: 'Plant', level: 0 }} column={text} index={0} reportKey="x" fmt={fmt} />))).toContain('font-weight:700');
  });

  it('shows a status column as a chip and a plan month as counts', () => {
    const chip = withoutStyles(renderHtml(<ReportCell row={{ status: 'Late' }} column={{ key: 'status', type: 'text' }} index={1} reportKey="x" fmt={fmt} />));
    expect(chip).toContain('Late');
    expect(chip).not.toMatch(/^<p/);
    const plan = withoutStyles(renderHtml(<ReportCell row={{ m1: { done: 2, late: 0, missed: 1, cancelled: 0, planned: 0 } }} column={{ key: 'm1', type: 'plan' }} index={1} reportKey="x" fmt={fmt} />));
    expect(plan).toContain('>2<');
    expect(plan).toContain('>1<');
  });

  it('a dashboard table keeps the first rows of a tree report in the report\'s order, with their indentation', () => {
    const data = {
      key: 'x', title: 'X', summary: [], columns: [{ key: 'name', label: 'Name', type: 'text' }],
      rows: [{ name: 'A', level: 0 }, { name: 'A1', level: 1 }, { name: 'A1a', level: 2 }, { name: 'B', level: 0 }],
    } as unknown as ReportResult;
    const html = withoutStyles(renderHtml(<ReportBlock data={data} columns={null} view="table" />));
    expect(html.indexOf('>A<')).toBeLessThan(html.indexOf('>A1<'));
    expect(html.indexOf('>A1<')).toBeLessThan(html.indexOf('>A1a<'));
    expect(html.indexOf('>A1a<')).toBeLessThan(html.indexOf('>B<'));
    expect(html).toContain('padding-inline-start:40px');
  });
});
