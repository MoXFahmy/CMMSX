import { Box, Center, Modal, Text, UnstyledButton } from '@mantine/core';
import { useElementSize } from '@mantine/hooks';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { overlayFor } from './overlay';
import type { ShotRef } from './types';

type FrameProps = { shot: ShotRef & { url: string }; anchor?: string; n: number; alt: string; dir: 'ltr' | 'rtl' };

/** The picture with its highlight and numbered badge, placed by the width the picture is shown at (measured after the first render). */
function ShotFrame({ shot, anchor, n, alt, dir }: FrameProps) {
  const { ref, width } = useElementSize<HTMLDivElement>();
  const o = anchor && width > 0 ? overlayFor(shot, anchor, n, width, dir) : null;
  return (
    <Box ref={ref} pos="relative" style={{ lineHeight: 0 }}>
      <img src={shot.url} loading="lazy" width={shot.w} height={shot.h} alt={alt} style={{ display: 'block', width: '100%', height: 'auto', borderRadius: 8 }} />
      {o && (
        <div aria-hidden style={{ position: 'absolute', inset: 0, pointerEvents: 'none' }}>
          <div style={{ position: 'absolute', ...o.box, border: '3px solid var(--mantine-primary-color-6)', borderRadius: 8 }} />
          <div style={{
            position: 'absolute', ...o.badge, width: 22, height: 22, borderRadius: 11, background: 'var(--mantine-primary-color-6)', color: 'white',
            fontSize: 12, fontWeight: 700, lineHeight: '22px', textAlign: 'center',
          }}>{o.n}</div>
        </div>
      )}
    </Box>
  );
}

/**
 * A step's picture (spec §5): shown at most at its natural size (and `cap` CSS pixels wide, for a phone guide on the desktop), with the
 * highlight of the step's control. Pressing it opens the picture full size in a dialog with the same highlight. A picture not shipped with
 * this build (the phone keeps none offline, D11) is a grey box saying so.
 */
export function Shot({ shot, anchor, n, alt, dir, cap }: { shot: ShotRef; anchor?: string; n: number; alt: string; dir: 'ltr' | 'rtl'; cap?: number }) {
  const { t } = useTranslation();
  const [full, setFull] = useState(false);
  const natural = shot.w / (shot.scale || 1);
  const maxWidth = Math.min(natural, cap ?? natural);
  const { url } = shot;
  if (url === null) {
    return (
      <Center bg="var(--mantine-color-default-hover)" style={{ maxWidth, width: '100%', aspectRatio: `${shot.w} / ${shot.h}`, borderRadius: 8 }}>
        <Text fz="sm" c="dimmed">{t('help.pictureMissing')}</Text>
      </Center>
    );
  }
  const frame = { shot: { ...shot, url }, anchor, n, alt, dir };
  return (
    <>
      <UnstyledButton onClick={() => setFull(true)} style={{ display: 'block', maxWidth, width: '100%', cursor: 'zoom-in' }}>
        <ShotFrame {...frame} />
      </UnstyledButton>
      {full && (
        <Modal opened onClose={() => setFull(false)} size={natural + 34} withCloseButton centered>
          <ShotFrame {...frame} />
        </Modal>
      )}
    </>
  );
}
