import { SimpleGrid } from '@mantine/core';
import { usePlaceFields, type PlaceFieldsProps } from './usePlaceFields';

/** The three linked fields in a grid; screens that need another layout call `usePlaceFields` and place the boxes themselves. */
export function PlacePicker({ cols = 2, ...p }: PlaceFieldsProps & { cols?: number }) {
  const f = usePlaceFields(p);
  return <SimpleGrid cols={{ base: 1, sm: cols }}>{f.site}{f.location}{f.asset}</SimpleGrid>;
}
