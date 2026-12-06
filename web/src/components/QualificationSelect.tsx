import type { ReactNode } from 'react';
import { MultiSelect } from '@mantine/core';
import { useQuery } from '@tanstack/react-query';
import { get } from '@/api/client';
import { P, useAuth } from '@/auth/AuthContext';
import { MAX_LISTED, qualificationOptions, type Qualification } from '@/pages/people/qualifications';

/** The qualification catalogue for a picker (0.41.0): only people who can see people may read it, so the others get no list (and no picker). */
export function useQualifications() {
  const { can } = useAuth();
  return useQuery({ queryKey: ['qualifications'], queryFn: () => get<Qualification[]>('/qualifications'), enabled: can(P.peopleView) });
}

/**
 * A template's, permit type's or crew type's required qualifications (0.41.0): up to ten, active ones plus any already chosen.
 * Shows nothing until the catalogue has loaded, so a person who cannot read it never sees (or sends) an empty list; the editors leave the field
 * out of what they send in that case, and the server keeps what it has.
 */
export function QualificationSelect({ value, onChange, label, description, error }: {
  value: string[]; onChange: (ids: string[]) => void; label: string; description?: string; error?: ReactNode;
}) {
  const { data } = useQualifications();
  if (!data) return null;
  return <MultiSelect label={label} description={description} searchable clearable maxValues={MAX_LISTED} data={qualificationOptions(data, value)}
    value={value} onChange={onChange} error={error} />;
}
