/**
 * Photos are shrunk before they are sent, on the phone and in the office alike (0.32.0): the longest side at most 1600 pixels, JPEG at 85 %.
 * A phone photo of ~4 MB becomes ~300 KB, well under the AI's 5 MB image limit, so a nameplate reading never fails on size.
 */
export const MAX_SIDE = 1600;
export const QUALITY = 0.85;

/** The size a photo of `width` × `height` is drawn at: its longest side at most `maxSide`, never enlarged. */
export function shrunkSize(width: number, height: number, maxSide = MAX_SIDE): { w: number; h: number } {
  const scale = Math.min(1, maxSide / Math.max(width, height));
  return { w: Math.round(width * scale), h: Math.round(height * scale) };
}

/** Shrinks a photo before it is queued or sent: longest side at most `maxSide` pixels, JPEG at 85 % (a phone photo of ~4 MB becomes ~300 KB). */
export async function shrink(file: Blob, maxSide = MAX_SIDE): Promise<Blob> {
  const bitmap = await createImageBitmap(file);
  const { w, h } = shrunkSize(bitmap.width, bitmap.height, maxSide);
  const canvas = document.createElement('canvas');
  canvas.width = w;
  canvas.height = h;
  canvas.getContext('2d')!.drawImage(bitmap, 0, 0, w, h);
  bitmap.close();
  return new Promise((resolve, reject) => canvas.toBlob((b) => (b ? resolve(b) : reject(new Error('Could not read the photo.'))), 'image/jpeg', QUALITY));
}

/** A file's name as the JPEG it becomes ("plate.png" → "plate.jpg"). */
export const jpegName = (name: string) => `${name.replace(/\.\w+$/, '') || 'photo'}.jpg`;

/** A picked photo as it is uploaded: shrunk, a JPEG named after the original. */
export async function shrinkPhoto(file: File, maxSide = MAX_SIDE): Promise<File> {
  return new File([await shrink(file, maxSide)], jpegName(file.name), { type: 'image/jpeg' });
}

/** The upload form for picked photos: each one shrunk (as above) and added under `field`, in order. One that can't be opened rejects with `unreadable(file)`. */
export async function shrunkForm(files: File[], unreadable: (file: File) => Error, field = 'photos'): Promise<FormData> {
  const photos = await Promise.all(files.map((f) => shrinkPhoto(f).catch(() => { throw unreadable(f); })));
  const form = new FormData();
  for (const p of photos) form.append(field, p);
  return form;
}
