/**
 * The lines a stock-take sends (0.34.0): every line a count was entered for, including one equal to the system
 * quantity (it records that the part was counted), and none left empty.
 */
export function entered<T extends { counted: number | '' | null }>(lines: T[]): T[] {
  return lines.filter((l) => l.counted !== '' && l.counted !== null && l.counted !== undefined);
}
