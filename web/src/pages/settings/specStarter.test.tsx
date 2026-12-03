import { describe, expect, it } from 'vitest';
import { useForm } from '@mantine/form';
import '@/i18n';
import type { SpecStarter } from '@/api/types';
import { renderHtml, withoutStyles } from '@/test/render';
import { SpecStarterForm, attachBody } from './SpecStarterDialog';
import { SpecFieldInputs, specFieldBody } from './SpecFieldInputs';

const starters: SpecStarter[] = [
  { key: 'motor', name: 'Electric motor', ratings: [
    { key: 'power', label: 'Power', type: 'Number', unit: 'kW', options: null },
    { key: 'voltage', label: 'Voltage', type: 'Number', unit: 'V', options: null },
    { key: 'enclosure', label: 'Enclosure', type: 'Select', unit: null, options: ['IP55', 'IP65'] },
  ] },
  { key: 'pump', name: 'Pump', ratings: [{ key: 'flow', label: 'Flow', type: 'Number', unit: 'm³/h', options: null }] },
];

const html = (node: React.ReactNode) => withoutStyles(renderHtml(node));

function Inputs({ dataType }: { dataType: string }) {
  const form = useForm({ initialValues: { dataType, isSpecification: true, unit: '', min: '' as number | '', max: '' as number | '', labelAr: '' } });
  return <SpecFieldInputs form={form} dataType={dataType} />;
}

describe('specification templates (0.32.0)', () => {
  it('dialog lists starters with their ratings and units', () => {
    const out = html(<SpecStarterForm starters={starters} categories={[{ id: 'c1', name: 'Pumps' }]} busy={false} onAttach={() => {}} />);
    expect(out).toContain('Electric motor');
    expect(out).toContain('Pump');
    // The first starter is selected: its ratings show, all ticked, each with its unit.
    for (const w of ['Power', 'Voltage', 'Enclosure', 'kW', 'V']) expect(out).toContain(w);
    expect(out.match(/type="checkbox"[^>]*checked/g)?.length).toBe(3);
    // No category yet: Attach is disabled.
    expect(out.match(/<button[^>]*>(?:(?!<\/button>)[\s\S])*Attach/)?.[0]).toContain('disabled');
  });

  it('attach body carries categories and ticked keys', () => {
    expect(attachBody(['c1', 'c2'], ['power', 'voltage'])).toEqual({ categoryIds: ['c1', 'c2'], ratingKeys: ['power', 'voltage'] });
    expect(attachBody([], [])).toEqual({ categoryIds: [], ratingKeys: [] });
  });

  it('shows a loader while loading and an error when loading fails, not the empty message', () => {
    const base = { starters: [], categories: [], busy: false, onAttach: () => {} };
    const loading = html(<SpecStarterForm {...base} loading />);
    expect(loading).not.toContain('No templates available.');
    expect(loading).not.toContain('Could not load');
    const failed = html(<SpecStarterForm {...base} failed />);
    expect(failed).toContain('Could not load the templates.');
    expect(failed).not.toContain('No templates available.');
    expect(html(<SpecStarterForm {...base} />)).toContain('No templates available.');
  });

  it('field body clears unit and range for non-Number fields and sends real numbers', () => {
    const v = { dataType: 'Text', unit: 'kW', min: 1 as number | string, max: 5 as number | string };
    expect(specFieldBody(v)).toMatchObject({ unit: '', min: null, max: null });
    expect(specFieldBody({ ...v, dataType: 'Number' })).toMatchObject({ unit: 'kW', min: 1, max: 5 });
    expect(specFieldBody({ ...v, dataType: 'Number', min: '', max: '' })).toMatchObject({ min: null, max: null });
    // NumberInput can hand back text while typing.
    expect(specFieldBody({ ...v, dataType: 'Number', min: '1.0', max: '2.50' })).toMatchObject({ min: 1, max: 2.5 });
  });

  it('unit and range inputs show only for Number fields', () => {
    const number = html(<Inputs dataType="Number" />);
    for (const w of ['Specification', 'Unit', 'Min', 'Max', 'Arabic label']) expect(number).toContain(w);
    const text = html(<Inputs dataType="Text" />);
    // The tick and the Arabic label are for any type; unit and range are not.
    expect(text).toContain('Specification');
    expect(text).toContain('Arabic label');
    for (const w of ['Unit', 'Min', 'Max']) expect(text).not.toContain(`>${w}`);
  });
});
