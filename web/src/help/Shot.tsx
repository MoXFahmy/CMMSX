import { ActionIcon, Box, Center, Group, Modal, Text } from '@mantine/core';
import { useElementSize } from '@mantine/hooks';
import { IconArrowsMaximize } from '@tabler/icons-react';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { overlayFor } from './overlay';
import type { ShotRef } from './types';

type FrameProps = {
  shot: ShotRef & { url: string }; anchor?: string; n: number; alt: string; dir: 'ltr' | 'rtl';
  /**
   * Given, a small button below the picture's end corner opens it full size (never over the picture, where it could hide a highlighted
   * control); its name is `zoomLabel`, with the step's number, never the step's text. A click on the picture does the same for a mouse.
   */
  zoomLabel?: string; onZoom?: () => void;
  /** The picture failed to load (the phone offline without it). */
  onError?: () => void;
};

/** The picture with its highlight and numbered badge, placed by the width the picture is shown at (measured after the first render). */
function ShotFrame({ shot, anchor, n, alt, dir, zoomLabel, onZoom, onError }: FrameProps) {
  const { ref, width } = useElementSize<HTMLDivElement>();
  const o = anchor && width > 0 ? overlayFor(shot, anchor, n, width, dir) : null;
  return (
    <>
      <Box ref={ref} pos="relative" style={{ lineHeight: 0 }}>
        {/* The click is for a mouse only: the picture stays out of the tab order, and the button below is the way in for a keyboard. */}
        <img
          src={shot.url} loading="lazy" width={shot.w} height={shot.h} alt={alt} onClick={onZoom} onError={onError}
          style={{ display: 'block', width: '100%', height: 'auto', borderRadius: 8, cursor: onZoom ? 'zoom-in' : undefined }}
        />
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
      {onZoom && (
        <Group justify="flex-end" mt={4}>
          <ActionIcon variant="default" size="md" aria-label={zoomLabel} onClick={onZoom}>
            <IconArrowsMaximize size={16} />
          </ActionIcon>
        </Group>
      )}
    </>
  );
}

type ShotProps = {
  shot: ShotRef; anchor?: string; n: number; alt: string; dir: 'ltr' | 'rtl'; cap?: number;
  /** Where the guide is read: on the phone the picture takes the whole width (spec §7) and a missing one is "not on this phone yet". */
  on?: 'desktop' | 'phone';
};

/**
 * A step's picture (spec §5): shown at most at its natural size (and `cap` CSS pixels wide, for a phone guide on the desktop), or across the
 * whole width on the phone (spec §7), with the highlight of the step's control. The button below its end corner, named with the step's
 * number, opens the picture full size in a dialog with the same highlight; so does a mouse click on the picture, which is no button (its alt
 * text is the step's, and a button's name would repeat it). A picture not shipped with this build (the phone keeps none offline, D11), or
 * the one that failed to load (`failedUrl`, the phone offline without it, spec §7), is a grey box saying so: "not on this phone yet" on the
 * phone, "not available" on the desktop. Another picture in its place (the other language's) is tried again.
 */
export function ShotView({ shot, anchor, n, alt, dir, cap, on = 'desktop', failedUrl, onFailed }: ShotProps & { failedUrl: string | null; onFailed: (url: string) => void }) {
  const { t } = useTranslation();
  const [full, setFull] = useState(false);
  const natural = shot.w / (shot.scale || 1);
  const maxWidth = on === 'phone' ? '100%' : Math.min(natural, cap ?? natural);
  const { url } = shot;
  if (url === null || url === failedUrl) {
    return (
      <Center bg="var(--mantine-color-default-hover)" style={{ maxWidth, width: '100%', aspectRatio: `${shot.w} / ${shot.h}`, borderRadius: 8 }}>
        <Text fz="sm" c="dimmed">{on === 'phone' ? t('help.pictureMissing') : t('help.pictureUnavailable')}</Text>
      </Center>
    );
  }
  const frame = { shot: { ...shot, url }, anchor, n, alt, dir };
  return (
    <>
      <Box maw={maxWidth} w="100%">
        <ShotFrame {...frame} zoomLabel={t('help.fullSizeStep', { n })} onZoom={() => setFull(true)} onError={() => onFailed(url)} />
      </Box>
      {full && (
        <Modal opened onClose={() => setFull(false)} size={natural + 34} withCloseButton centered>
          <ShotFrame {...frame} />
        </Modal>
      )}
    </>
  );
}

/**
 * ShotView with the picture that failed to load. It is kept by its URL, so "Read in العربية" (the same Shot for the step's other picture)
 * tries the new one, and it is forgotten when the signal comes back, so the picture is tried again.
 */
export function Shot(props: ShotProps) {
  const [failedUrl, setFailedUrl] = useState<string | null>(null);
  useEffect(() => {
    if (failedUrl === null) return;
    const again = () => setFailedUrl(null);
    window.addEventListener('online', again);
    return () => window.removeEventListener('online', again);
  }, [failedUrl]);
  return <ShotView {...props} failedUrl={failedUrl} onFailed={setFailedUrl} />;
}
