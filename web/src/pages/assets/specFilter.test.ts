import { describe, expect, it } from 'vitest';
import { toQuery } from '@/api/client';
import { apiQuery } from '@/components/list/apiQueries';
import { viewQuery } from '@/components/list/useListParams';
import { cleanSpecParams, parseSpecParam, rowsFromAddress, specParams, SPEC_MAX_ROWS } from './specFilter';

describe('specParams', () => {
  it('writes a range, a choice and a contains term', () => {
    expect(specParams([
      { key: 'power_kw', kind: 'range', from: '15', to: '22' },
      { key: 'insulation_class', kind: 'choice', values: ['F', 'H'] },
      { key: 'frame_size', kind: 'contains', text: '132' },
    ])).toEqual(['power_kw:15..22', 'insulation_class:=F|H', 'frame_size:~132']);
  });

  it('writes open-ended ranges and a single value as a range of one', () => {
    expect(specParams([{ key: 'a', kind: 'range', from: '15', to: '' }, { key: 'b', kind: 'range', from: '', to: '22' }, { key: 'c', kind: 'range', from: '7.5', to: '7.5' }]))
      .toEqual(['a:15..', 'b:..22', 'c:7.5..7.5']);
  });

  it('drops empty rows', () => {
    expect(specParams([
      { key: 'a', kind: 'range', from: '', to: ' ' }, { key: 'b', kind: 'choice', values: [] }, { key: 'c', kind: 'contains', text: '  ' }, { key: '', kind: 'contains', text: 'x' },
    ])).toEqual([]);
  });

  it('never writes a term the server refuses: from above to, text that is not a number, a choice with a bar', () => {
    expect(specParams([
      { key: 'a', kind: 'range', from: '30', to: '22' }, { key: 'b', kind: 'range', from: 'abc', to: '' }, { key: 'c', kind: 'range', from: '1e3', to: '' },
      { key: 'd', kind: 'choice', values: ['F|H'] },
    ])).toEqual([]);
    expect(specParams([{ key: 'd', kind: 'choice', values: ['F|H', 'B'] }])).toEqual(['d:=B']);
  });

  it('keeps negative and decimal numbers, and trims', () => {
    expect(specParams([{ key: 't', kind: 'range', from: ' -20.5 ', to: '40' }])).toEqual(['t:-20.5..40']);
  });

  it('allows four rows', () => { expect(SPEC_MAX_ROWS).toBe(4); });
});

describe('parseSpecParam', () => {
  it('reads each form back, so a saved view reopens as it was', () => {
    for (const raw of ['power_kw:15..22', 'a:15..', 'b:..22', 'insulation_class:=F|H', 'frame_size:~132']) {
      const term = parseSpecParam(raw)!;
      expect(specParams([term])).toEqual([raw]);
    }
  });

  it('refuses junk and a backwards range', () => {
    expect(parseSpecParam('junk')).toBeNull();
    expect(parseSpecParam('a:30..22')).toBeNull();
    expect(parseSpecParam('a:')).toBeNull();
    expect(parseSpecParam(':5..6')).toBeNull();
  });

  it('cleanSpecParams keeps only terms the server accepts', () => {
    expect(cleanSpecParams(['a:1..2', 'junk', 'b:9..1', 'c:~x'])).toEqual(['a:1..2', 'c:~x']);
  });
});

describe('the filter in the address, the query and the saved view', () => {
  const address = new URLSearchParams([['categoryId', 'c1'], ['spec', 'power_kw:15..22'], ['spec', 'insulation_class:=F|H']]);

  it('the list asks the server with one spec value each, repeated', () => {
    const q = apiQuery('assets', address, () => true);
    expect(q.spec).toEqual(['power_kw:15..22', 'insulation_class:=F|H']);
    const sp = new URLSearchParams(toQuery(q).replace(/^\?/, ''));
    expect(sp.getAll('spec')).toEqual(['power_kw:15..22', 'insulation_class:=F|H']);
    expect(sp.getAll('categoryId')).toEqual(['c1']);
  });

  it('a junk spec in the address is left out of the request', () => {
    expect(apiQuery('assets', new URLSearchParams('spec=junk'), () => true).spec).toBeUndefined();
  });

  it('a saved view keeps every spec value and reloads them', () => {
    const saved = viewQuery(address);
    expect(new URLSearchParams(saved).getAll('spec').sort()).toEqual(['insulation_class:=F|H', 'power_kw:15..22']);
    expect(apiQuery('assets', new URLSearchParams(saved), () => true).spec).toHaveLength(2);
  });

  it('other lists still join a list of values with commas', () => {
    expect(toQuery({ status: ['Open', 'Closed'] })).toBe('?status=Open%2CClosed');
  });
});

describe('rowsFromAddress', () => {
  const address = ['power_kw:15..22', 'insulation_class:=F|H', 'pipe_mm:~50', 'junk'];

  it('shows the terms of an address whose category and spec values changed together (a saved view, back)', () => {
    const rows = rowsFromAddress(address, ['power_kw', 'insulation_class']);
    expect(specParams(rows)).toEqual(['power_kw:15..22', 'insulation_class:=F|H']);
  });

  it('drops terms whose field does not apply to the category, and unreadable ones', () => {
    expect(rowsFromAddress(address, ['pipe_mm']).map((r) => r.key)).toEqual(['pipe_mm']);
    expect(rowsFromAddress(address, [])).toEqual([]);
  });

  it('keeps every readable term while the fields are not loaded yet', () => {
    expect(rowsFromAddress(address, null)).toHaveLength(3);
  });
});
