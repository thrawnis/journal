/**
 * Photos are made small in the browser before they're sent: at most 1600 pixels on the longest side,
 * as a JPEG of about 300 KB, with a 480-pixel preview. Drawing a picture again also drops its hidden
 * details (camera, time, the place it was taken).
 */
export const MAX_EDGE = 1600;
export const THUMB_EDGE = 480;
/** Aim for pictures no bigger than this; the quality is lowered until they fit. */
export const TARGET_BYTES = 600_000;
/** The most the server takes (picture, preview). */
export const MAX_BYTES = 3_000_000;
export const MAX_THUMB_BYTES = 400_000;
/** The most photos an entry can hold. */
export const MAX_PHOTOS = 50;

export interface PreparedPhoto { image: Blob; thumb: Blob; width: number; height: number }

/** The size a picture is drawn at so its longest side is at most `max` (never made bigger). */
export function fit(width: number, height: number, max: number) {
  const scale = Math.min(1, max / Math.max(width, height, 1));
  return { width: Math.max(1, Math.round(width * scale)), height: Math.max(1, Math.round(height * scale)) };
}

/**
 * A JPEG with nothing hidden in it: no Exif or XMP block (where cameras put the place, time and device).
 * Such a file is kept as it is, so a photo exported and imported again stays the same.
 */
export function isPlainJpeg(b: Uint8Array): boolean {
  if (b.length < 4 || b[0] !== 0xFF || b[1] !== 0xD8) return false;
  let i = 2;
  while (i + 4 <= b.length) {
    if (b[i] !== 0xFF) return false;
    const marker = b[i + 1];
    if (marker === 0xFF) { i++; continue; }
    if (marker === 0xDA || marker === 0xD9) return true;   // the picture itself starts: nothing hidden before it
    if (marker === 0xE1) return false;                      // APP1: Exif or XMP
    const len = (b[i + 2] << 8) | b[i + 3];
    if (len < 2) return false;
    i += 2 + len;
  }
  return false;
}

/** Reads a picture the browser can show (JPEG, PNG, WebP, GIF, and HEIC where supported), turned the right way up. */
async function decode(file: Blob): Promise<ImageBitmap> {
  try {
    return await createImageBitmap(file, { imageOrientation: 'from-image' });
  } catch {
    throw new Error("That picture couldn't be read. Try a JPEG or PNG.");
  }
}

function encode(bitmap: ImageBitmap, width: number, height: number, quality: number): Promise<Blob> {
  const canvas = document.createElement('canvas');
  canvas.width = width;
  canvas.height = height;
  const ctx = canvas.getContext('2d');
  if (!ctx) return Promise.reject(new Error("This browser can't make photos smaller."));
  ctx.fillStyle = '#fff';   // transparent parts of a PNG would turn black in a JPEG
  ctx.fillRect(0, 0, width, height);
  ctx.imageSmoothingQuality = 'high';
  ctx.drawImage(bitmap, 0, 0, width, height);
  return new Promise((resolve, reject) =>
    canvas.toBlob(b => b ? resolve(b) : reject(new Error("The photo couldn't be made smaller.")), 'image/jpeg', quality));
}

/**
 * Makes a picture ready to add to an entry: at most 1600 pixels, about 300 KB, with a preview.
 * `keepPlain` keeps a JPEG that's already small enough and has nothing hidden in it as it is (for imports).
 */
export async function preparePhoto(file: Blob, { keepPlain = false } = {}): Promise<PreparedPhoto> {
  const bitmap = await decode(file);
  try {
    const size = fit(bitmap.width, bitmap.height, MAX_EDGE);
    let image: Blob | null = null;
    if (keepPlain && file.size <= MAX_BYTES && size.width === bitmap.width && size.height === bitmap.height
        && isPlainJpeg(new Uint8Array(await file.slice(0, 256 * 1024).arrayBuffer())))
      image = file;
    for (const quality of [0.82, 0.72, 0.62, 0.5]) {
      if (image) break;
      const made = await encode(bitmap, size.width, size.height, quality);
      if (made.size <= TARGET_BYTES || quality === 0.5) image = made;
    }
    const t = fit(bitmap.width, bitmap.height, THUMB_EDGE);
    const thumb = await encode(bitmap, t.width, t.height, 0.75);
    if (image!.size > MAX_BYTES || thumb.size > MAX_THUMB_BYTES) throw new Error('That photo is too large, even made smaller.');
    return { image: image!, thumb, ...size };
  } finally {
    bitmap.close();
  }
}

/** A data URL ("data:image/jpeg;base64,…") as a blob. */
export function dataUrlToBlob(url: string): Blob {
  const m = /^data:([^;,]+);base64,(.*)$/s.exec(url);
  if (!m) throw new Error('Not a picture.');
  const bin = atob(m[2]);
  const bytes = new Uint8Array(bin.length);
  for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
  return new Blob([bytes], { type: m[1] });
}

/** A blob as a data URL. */
export function blobToDataUrl(blob: Blob): Promise<string> {
  return new Promise((resolve, reject) => {
    const r = new FileReader();
    r.onload = () => resolve(String(r.result));
    r.onerror = () => reject(r.error ?? new Error("The photo couldn't be read."));
    r.readAsDataURL(blob);
  });
}
