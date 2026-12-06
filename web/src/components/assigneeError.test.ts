import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '@/api/client';
import { handleFormError } from './utils';

// A refused assign answers 400 on `assigneeIds`: the work order form shows it on that field (it is a form value, so no toast is raised as well).
describe('a 400 on assigneeIds', () => {
  it('lands on the field', () => {
    const setErrors = vi.fn();
    const form = { setErrors, getValues: () => ({ assigneeIds: [] }) } as never;
    handleFormError(form, new ApiError(400, 'Bad', { assigneeIds: "Omar Nabil can't be put on this job." }));
    expect(setErrors).toHaveBeenCalledWith({ assigneeIds: "Omar Nabil can't be put on this job." });
  });
});
