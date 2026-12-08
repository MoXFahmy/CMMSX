import { describe, expect, it } from 'vitest';
import { useForm } from '@mantine/form';
import '@/i18n';
import { renderHtml } from '@/test/render';
import { EmployeeFields, blankEmployee, employeeSave, type EmployeeValues } from './PeoplePage';

const Harness = ({ shadow }: { shadow: boolean }) => {
  const form = useForm<EmployeeValues>({ initialValues: { ...blankEmployee, fullName: 'Ann Tech', userId: 'u1' } });
  return <EmployeeFields form={form} shadow={shadow} trades={[]} sites={[]} companies={[]} editing={null} orgHours={[]}
    users={[{ id: 'u1', fullName: 'Ann Login', email: 'ann@example.test', isServiceAccount: false } as never]} />;
};

/** The <input> tag whose label reads `label`. */
const inputOf = (html: string, label: string) => {
  const id = new RegExp(`<label[^>]*for="([^"]+)"[^>]*>${label}`).exec(html)?.[1];
  expect(id, `label ${label}`).toBeTruthy();
  return new RegExp(`<(?:input|textarea)[^>]*id="${id}"[^>]*>`).exec(html)?.[0] ?? '';
};

describe('People in shadow sync (0.45.0)', () => {
  it('in shadow the name input is disabled and the Login select is not', () => {
    const html = renderHtml(<Harness shadow />);
    expect(inputOf(html, 'Name')).toContain('disabled');
    expect(inputOf(html, 'Hourly rate')).toContain('disabled');
    expect(inputOf(html, 'Linked login')).not.toContain('disabled');
  });

  it('outside shadow everything can be edited', () => {
    const html = renderHtml(<Harness shadow={false} />);
    expect(inputOf(html, 'Name')).not.toContain('disabled');
    expect(inputOf(html, 'Linked login')).not.toContain('disabled');
  });

  it('Save in shadow sends only the login, to the login route', () => {
    const v = { ...blankEmployee, fullName: 'Ann', userId: 'u9' };
    expect(employeeSave(true, { id: 'e1', rowVersion: 'rv' } as never, v)).toEqual({ method: 'put', path: '/employees/e1/login', body: { userId: 'u9' } });
    expect(employeeSave(true, { id: 'e1' } as never, { ...v, userId: null })).toEqual({ method: 'put', path: '/employees/e1/login', body: { userId: null } });
    expect(employeeSave(false, { id: 'e1', rowVersion: 'rv' } as never, v)).toMatchObject({ method: 'put', path: '/employees/e1', body: { fullName: 'Ann', userId: 'u9', rowVersion: 'rv' } });
    expect(employeeSave(false, null, v)).toMatchObject({ method: 'post', path: '/employees' });
  });
});
