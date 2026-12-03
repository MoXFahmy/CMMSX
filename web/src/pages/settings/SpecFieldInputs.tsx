import { Checkbox, NumberInput, SimpleGrid, Stack, TextInput } from '@mantine/core';
import type { UseFormReturnType } from '@mantine/form';
import { useTranslation } from 'react-i18next';

type Num = number | string | null | undefined;
const num = (v: Num): number | null => (v === '' || v === null || v === undefined ? null : Number(v));

/** The editor's values as the server gets them: unit and range only for Number fields (cleared otherwise); min/max as real numbers (NumberInput can hand back text while typing), blank as null. */
export function specFieldBody<T extends { dataType: string; unit: string; min: Num; max: Num }>(v: T) {
  const isNumber = v.dataType === 'Number';
  return { ...v, unit: isNumber ? v.unit : '', min: isNumber ? num(v.min) : null, max: isNumber ? num(v.max) : null };
}

/** The Specification tick and Arabic label (any field type), and the unit and range (Number fields only). */
export function SpecFieldInputs({ form, dataType }: { form: UseFormReturnType<any>; dataType: string }) {
  const { t } = useTranslation();
  return (
    <Stack gap="xs">
      <Checkbox label={t('settings.specification')} description={t('settings.specificationHint')} {...form.getInputProps('isSpecification', { type: 'checkbox' })} />
      <TextInput label={t('settings.labelAr')} maxLength={200} dir="rtl" {...form.getInputProps('labelAr')} />
      {dataType === 'Number' && (
        <SimpleGrid cols={3}>
          <TextInput label={t('settings.unit')} description={t('settings.unitHint')} maxLength={20} {...form.getInputProps('unit')} />
          <NumberInput label={t('settings.min')} {...form.getInputProps('min')} />
          <NumberInput label={t('settings.max')} {...form.getInputProps('max')} />
        </SimpleGrid>
      )}
    </Stack>
  );
}
