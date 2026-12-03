import { afterEach, describe, expect, it, vi } from 'vitest';
import { jpegName, MAX_SIDE, QUALITY, shrink, shrinkPhoto, shrunkForm, shrunkSize } from './photos';

type FakeCanvas = {
  width: number; height: number; type: string; quality: number; drawn: number[];
  getContext(): { drawImage(image: unknown, x: number, y: number, w: number, h: number): void };
  toBlob(done: (b: Blob | null) => void, type: string, quality: number): void;
};

/** These tests have no browser: a fake createImageBitmap and canvas stand in, and record what the photo was drawn and encoded as. */
function fakeBrowser(width: number, height: number, encoded: Blob | null = new Blob([new Uint8Array(300 * 1024)], { type: 'image/jpeg' })) {
  const canvas: FakeCanvas = {
    width: 0, height: 0, type: '', quality: 0, drawn: [] as number[],
    getContext: () => ({ drawImage: (_: unknown, x: number, y: number, w: number, h: number) => { canvas.drawn = [x, y, w, h]; } }),
    toBlob(done: (b: Blob | null) => void, type: string, quality: number) { canvas.type = type; canvas.quality = quality; done(encoded); },
  };
  const close = vi.fn();
  vi.stubGlobal('createImageBitmap', vi.fn(async (b: Blob) => {
    if (b.type === 'text/plain') throw new Error('The source image could not be decoded.');
    return { width, height, close };
  }));
  vi.stubGlobal('document', { createElement: (tag: string) => (tag === 'canvas' ? canvas : null) });
  return { canvas, close };
}

afterEach(() => vi.unstubAllGlobals());

const camera = () => new File([new Uint8Array(6 * 1024 * 1024)], 'IMG_2041.PNG', { type: 'image/png' }); // 6 MB: over the AI's 5 MB image limit

describe('shrunkSize', () => {
  it('brings the longest side down to 1600 px and keeps the shape', () => {
    expect(shrunkSize(4032, 3024)).toEqual({ w: 1600, h: 1200 });
    expect(shrunkSize(3024, 4032)).toEqual({ w: 1200, h: 1600 });
    expect(shrunkSize(1000, 800, 500)).toEqual({ w: 500, h: 400 });
  });

  it('never enlarges a small photo', () => {
    expect(shrunkSize(800, 600)).toEqual({ w: 800, h: 600 });
    expect(shrunkSize(MAX_SIDE, 10)).toEqual({ w: MAX_SIDE, h: 10 });
  });
});

describe('jpegName', () => {
  it('names the JPEG after the original', () => {
    expect(jpegName('plate.png')).toBe('plate.jpg');
    expect(jpegName('IMG_2041.HEIC')).toBe('IMG_2041.jpg');
    expect(jpegName('name.plate.webp')).toBe('name.plate.jpg');
    expect(jpegName('plate')).toBe('plate.jpg');
    expect(jpegName('.png')).toBe('photo.jpg');
  });
});

describe('shrinking a photo', () => {
  it('draws a large camera photo at 1600 px and encodes it as JPEG 85 %', async () => {
    const { canvas, close } = fakeBrowser(4032, 3024);
    const out = await shrinkPhoto(camera());
    expect([canvas.width, canvas.height]).toEqual([1600, 1200]);
    expect(canvas.drawn).toEqual([0, 0, 1600, 1200]);
    expect([canvas.type, canvas.quality]).toEqual(['image/jpeg', QUALITY]);
    expect(QUALITY).toBe(0.85);
    expect(close).toHaveBeenCalled();
    expect([out.name, out.type]).toEqual(['IMG_2041.jpg', 'image/jpeg']);
    expect(out.size).toBeLessThan(5 * 1024 * 1024);
  });

  it('keeps a small photo its size', async () => {
    const { canvas } = fakeBrowser(640, 480);
    await shrink(new Blob(['x'], { type: 'image/jpeg' }));
    expect([canvas.width, canvas.height]).toEqual([640, 480]);
  });

  it('fails when the photo cannot be encoded', async () => {
    fakeBrowser(100, 100, null);
    await expect(shrink(new Blob(['x'], { type: 'image/jpeg' }))).rejects.toThrow();
  });
});

describe('the office upload form', () => {
  it('holds every picked photo shrunk, as JPEGs, in the order picked', async () => {
    fakeBrowser(4032, 3024);
    const form = await shrunkForm([camera(), new File(['b'], 'close-up.webp', { type: 'image/webp' })], () => new Error('unreadable'));
    const sent = form.getAll('photos') as File[];
    expect(sent.map((f) => [f.name, f.type])).toEqual([['IMG_2041.jpg', 'image/jpeg'], ['close-up.jpg', 'image/jpeg']]);
    expect(sent.every((f) => f.size < 5 * 1024 * 1024)).toBe(true);
  });

  it("names the photo that can't be opened", async () => {
    fakeBrowser(100, 100);
    const notAPhoto = new File(['x'], 'notes.png', { type: 'text/plain' });
    await expect(shrunkForm([camera(), notAPhoto], (f) => new Error(`${f.name} couldn't be opened`))).rejects.toThrow("notes.png couldn't be opened");
  });
});
