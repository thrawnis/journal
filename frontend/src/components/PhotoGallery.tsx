import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { photosApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { Entry, Photo } from '../api/types';
import { alertDialog, confirmDialog } from '../utils/dialogs';
import { photoCache } from '../utils/photoCache';
import { revealBlurred, useBlurShown } from '../utils/blur';
import { MAX_PHOTOS, preparePhoto } from '../utils/photoResize';
import Icon from './Icon';
import Modal from './Modal';
import styles from './PhotoGallery.module.css';

/** A photo's preview, fetched once and kept in memory. */
function usePreview(id: string) {
  const [url, setUrl] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    let live = true;
    photoCache.preview(id).then(u => { if (live) setUrl(u); }, () => { if (live) setFailed(true); });
    return () => { live = false; };
  }, [id]);
  return { url, failed };
}

function Thumb({ photo, label, onOpen }: { photo: Photo; label: string; onOpen: () => void }) {
  const { url, failed } = usePreview(photo.id);
  return (
    <button type="button" className={styles.thumb} onClick={onOpen} aria-label={label}
      style={{ aspectRatio: `${photo.width || 4} / ${photo.height || 3}` }}>
      {url ? <img src={url} alt="" draggable={false} /> : failed ? <Icon name="warn" size={18} label="Couldn't load" /> : <span className="spinner" />}
    </button>
  );
}

/** An entry's photos, below its text. Opening one shows it large, where it can be moved or removed (only looked at without `onChange`). */
export default function PhotoGallery({ entry, onChange, blurred }: { entry: Entry | null; onChange?: (e: Entry) => void; blurred?: boolean }) {
  const photos = entry?.photos ?? [];
  const [open, setOpen] = useState<number | null>(null);
  // A blurred entry's photos are blurred too, and open once the person confirms it's them.
  const shown = useBlurShown();
  const hidden = !!blurred && !shown;
  if (!entry || !photos.length) return null;
  const openAt = async (i: number) => { if (!hidden || (await revealBlurred())) setOpen(i); };
  return (
    <div className={`${styles.gallery} ${photos.length === 1 ? styles.single : ''} ${hidden ? styles.hidden : ''}`} aria-label="Photos" role="group">
      {photos.map((p, i) => (
        <Thumb key={p.id} photo={p} label={hidden ? `Blurred photo ${i + 1} of ${photos.length}` : `Photo ${i + 1} of ${photos.length}`} onOpen={() => void openAt(i)} />
      ))}
      {open !== null && photos[open] && !hidden && (
        <Viewer entry={entry} index={open} onIndex={setOpen} onClose={() => setOpen(null)} onChange={onChange} />
      )}
    </div>
  );
}

function Viewer({ entry, index, onIndex, onClose, onChange }: {
  entry: Entry; index: number; onIndex: (i: number) => void; onClose: () => void; onChange?: (e: Entry) => void;
}) {
  const photos = entry.photos ?? [];
  const photo = photos[index];
  const preview = usePreview(photo.id).url;
  // The full picture, for the photo it belongs to (another photo's is never shown).
  const [loaded, setLoaded] = useState<{ id: string; url: string } | null>(null);
  const full = loaded?.id === photo.id ? loaded.url : null;
  const [busy, setBusy] = useState(false);

  // The full picture is fetched when shown and let go when another is (or the viewer closes).
  useEffect(() => {
    let url: string | null = null;
    let live = true;
    photosApi.picture(photo.id).then(blob => {
      url = URL.createObjectURL(blob);
      if (live) setLoaded({ id: photo.id, url }); else URL.revokeObjectURL(url);
    }, () => undefined);
    return () => { live = false; if (url) URL.revokeObjectURL(url); };
  }, [photo.id]);

  const go = (d: number) => { const i = index + d; if (i >= 0 && i < photos.length) onIndex(i); };

  const move = async (d: number) => {
    const ids = photos.map(p => p.id);
    const to = index + d;
    if (to < 0 || to >= ids.length) return;
    [ids[index], ids[to]] = [ids[to], ids[index]];
    setBusy(true);
    try {
      onChange?.(await photosApi.order(entry.id, ids));
      onIndex(to);
    } catch (err) {
      await alertDialog(errorMessage(err, "The photos couldn't be moved."));
    } finally { setBusy(false); }
  };

  const remove = async () => {
    if (!(await confirmDialog("Remove this photo from the entry? It can't be brought back.", { confirmLabel: 'Remove', danger: true }))) return;
    setBusy(true);
    try {
      const e = await photosApi.remove(photo.id);
      photoCache.forget(photo.id);
      const left = e.photos?.length ?? 0;
      if (!left) onClose(); else onIndex(Math.min(index, left - 1));
      onChange?.(e);
    } catch (err) {
      await alertDialog(errorMessage(err, "The photo couldn't be removed."));
    } finally { setBusy(false); }
  };

  const footer = onChange && (
    <>
      {photos.length > 1 && <>
        <button type="button" className="btn btn-small" disabled={busy || index === 0} onClick={() => void move(-1)}>Move earlier</button>
        <button type="button" className="btn btn-small" disabled={busy || index === photos.length - 1} onClick={() => void move(1)}>Move later</button>
      </>}
      <button type="button" className="btn btn-small btn-danger" disabled={busy} onClick={() => void remove()}><Icon name="trash" size={16} /> Remove</button>
    </>
  );

  return (
    <Modal title={photos.length > 1 ? `Photo ${index + 1} of ${photos.length}` : 'Photo'} onClose={onClose} wide footer={footer}>
      <div className={styles.viewer} tabIndex={-1}
        onKeyDown={e => {
          if (e.key === 'ArrowLeft') { e.preventDefault(); go(-1); }
          else if (e.key === 'ArrowRight') { e.preventDefault(); go(1); }
        }}>
        {photos.length > 1 && (
          <button type="button" className={`${styles.nav} ${styles.prev}`} aria-label="Previous photo" disabled={index === 0} onClick={() => go(-1)}>
            <Icon name="back" size={22} />
          </button>
        )}
        <div className={styles.frame} style={{ aspectRatio: `${photo.width || 4} / ${photo.height || 3}` }}>
          {full || preview ? <img src={full ?? preview!} alt={`Photo ${index + 1}`} /> : <span className="spinner" />}
        </div>
        {photos.length > 1 && (
          <button type="button" className={`${styles.nav} ${styles.next}`} aria-label="Next photo" disabled={index === photos.length - 1} onClick={() => go(1)}>
            <Icon name="forward" size={22} />
          </button>
        )}
      </div>
    </Modal>
  );
}

/**
 * "Add photos": pictures are made small in the browser (which also drops where they were taken) and
 * added to the end of the gallery one by one. `entryKey` is the entry's id, or a day's date (its first
 * entry, made if there's none yet).
 */
export function AddPhotos({ entryKey, count, onChange }: { entryKey: string; count: number; onChange: (e: Entry) => void }) {
  const input = useRef<HTMLInputElement>(null);
  // A blank day's first photo makes its entry, after which the card knows it by its id: later uploads use that.
  const latest = useRef({ entryKey, onChange });
  useLayoutEffect(() => { latest.current = { entryKey, onChange }; });
  const [progress, setProgress] = useState<{ done: number; total: number } | null>(null);

  const add = async (files: File[]) => {
    const room = MAX_PHOTOS - count;
    const chosen = files.slice(0, Math.max(0, room));
    const problems: string[] = [];
    if (files.length > chosen.length) problems.push(`An entry can hold up to ${MAX_PHOTOS} photos, so ${files.length - chosen.length === 1 ? 'one was' : `${files.length - chosen.length} were`} left out.`);
    for (let i = 0; i < chosen.length; i++) {
      setProgress({ done: i, total: chosen.length });
      try {
        const photo = await preparePhoto(chosen[i]);
        const e = await photosApi.add(latest.current.entryKey, photo);
        latest.current.onChange(e);
        await new Promise(r => setTimeout(r, 0));   // let the card take in the entry before the next one
      } catch (err) {
        // Pictures the browser can't read or shrink say why themselves; the server's reasons come through errorMessage.
        const why = err instanceof Error && !(err as { isAxiosError?: boolean }).isAxiosError ? err.message : errorMessage(err, "It couldn't be added.");
        problems.push(`${chosen[i].name}: ${why}`);
      }
    }
    setProgress(null);
    if (problems.length) await alertDialog(problems.join('\n'), { title: "Some photos weren't added" });
  };

  if (count >= MAX_PHOTOS) return null;
  return (
    <>
      <button type="button" className={styles.addBtn} disabled={!!progress} onClick={() => input.current?.click()}>
        {progress
          ? <><span className="spinner" /> Adding {progress.total > 1 ? `${progress.done + 1} of ${progress.total}` : 'photo'}…</>
          : <><Icon name="photo" size={14} /> Add photos</>}
      </button>
      <input ref={input} type="file" accept="image/*" multiple hidden aria-label="Choose photos"
        onChange={e => { const files = [...(e.target.files ?? [])]; e.target.value = ''; if (files.length) void add(files); }} />
    </>
  );
}
