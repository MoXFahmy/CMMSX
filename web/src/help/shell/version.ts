/**
 * D29: true when release `a` is newer than release `b`, comparing each part as a number (0.100.0 is newer than 0.43.0). An empty or missing
 * part counts as 0, so any release is newer than ''. One copy, used by the build's meta module and the What's new dot.
 */
export function newer(a: string, b: string): boolean {
  const pa = a.split('.').map((x) => Number(x) || 0);
  const pb = b.split('.').map((x) => Number(x) || 0);
  for (let i = 0; i < Math.max(pa.length, pb.length); i++) {
    const d = (pa[i] ?? 0) - (pb[i] ?? 0);
    if (d !== 0) return d > 0;
  }
  return false;
}
