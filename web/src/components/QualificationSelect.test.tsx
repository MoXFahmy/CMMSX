import { describe, expect, it, vi } from 'vitest';
import { renderSeeded, withoutStyles } from '@/test/render';
import { QualificationSelect } from './QualificationSelect';

vi.mock('@/auth/AuthContext', async (orig) => ({ ...(await orig<typeof import('@/auth/AuthContext')>()), useAuth: () => ({ can: () => true }) }));

const q = (id: string, isActive = true) => ({ id, code: id.toUpperCase(), name: `Qualification ${id}`, nameAr: null, kind: 'Licence', validityMonths: null, remindDays: 30, isActive, rowVersion: 'a' });
const render = (catalogue: unknown[], value: string[]) =>
  withoutStyles(renderSeeded(<QualificationSelect label="Qualifications needed" value={value} onChange={() => {}} />, [[['qualifications'], catalogue]]));

describe('the qualifications-needed picker on templates, permit types and crew types', () => {
  it('shows nothing while the organization has no qualifications and none is chosen', () => {
    expect(render([], [])).toBe('');
  });
  it('shows nothing when every qualification is inactive and none is chosen', () => {
    expect(render([q('q1', false)], [])).toBe('');
  });
  it('shows once there is one to pick', () => {
    expect(render([q('q1')], [])).toContain('Qualifications needed');
  });
  it('still shows a saved choice, even an inactive one, so it can be cleared', () => {
    expect(render([q('q1', false)], ['q1'])).toContain('Qualifications needed');
  });
});
