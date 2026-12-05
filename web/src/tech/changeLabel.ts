/**
 * The Sync page's label key for a waiting change: videos and documents travel as photo.add with kind 'file', and the signature that
 * signs off a job's removed locks (0.40.0) as photo.add with its purpose.
 */
export const changeLabelKey = (c: { type: string; payload?: unknown }) => {
  const p = c.payload as { kind?: string; purpose?: string } | null | undefined;
  if (c.type === 'photo.add' && p?.kind === 'file') return 'tech.change.file';
  if (c.type === 'photo.add' && p?.kind === 'signature' && p.purpose === 'isolations-removed') return 'tech.change.lockout.signoff';
  return `tech.change.${c.type}`;
};
