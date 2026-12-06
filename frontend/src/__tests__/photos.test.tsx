import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import DayCard from '../components/DayCard';
import { photosApi } from '../api/journal';
import { makeEntry, renderApp } from '../test/render';
import { dialogStore } from '../utils/dialogs';
import { photoCache } from '../utils/photoCache';
import { fit, isPlainJpeg, dataUrlToBlob, preparePhoto } from '../utils/photoResize';
import { isEmptyRow, preparePhotos, rowProblem, toImportFile, toReview } from '../utils/importReview';
import type { Entry, ParsedImport } from '../api/types';

vi.mock('../api/journal', () => ({
  entriesApi: { save: vi.fn(), remove: vi.fn(), setTags: vi.fn(), revisions: vi.fn(), get: vi.fn(), star: vi.fn(), mood: vi.fn(), moods: vi.fn(async () => []) },
  aiApi: { process: vi.fn() },
  tagsApi: { list: vi.fn(async () => []) },
  photosApi: { add: vi.fn(), picture: vi.fn(), remove: vi.fn(), order: vi.fn() },
}));

vi.mock('../utils/photoResize', async importOriginal => ({
  ...(await importOriginal<typeof import('../utils/photoResize')>()),
  preparePhoto: vi.fn(),
}));

const withPhotos = (entry: Entry, ids: string[]): Entry => ({ ...entry, photos: ids.map(id => ({ id, width: 1600, height: 1200 })) });

beforeEach(() => {
  vi.clearAllMocks();
  photoCache.clear();
  let n = 0;
  URL.createObjectURL = vi.fn(() => `blob:photo-${++n}`);
  URL.revokeObjectURL = vi.fn();
  vi.mocked(photosApi.picture).mockResolvedValue(new Blob(['x'], { type: 'image/jpeg' }));
});

/** Answers the next themed confirmation. */
async function answer(ok: boolean) {
  await waitFor(() => expect(dialogStore.current()).toBeDefined());
  const d = dialogStore.current()!;
  if (d.kind === 'confirm') d.resolve(ok);
  dialogStore.close(d.id);
}

describe('photo sizes', () => {
  it('makes the longest side fit, never bigger', () => {
    expect(fit(4000, 3000, 1600)).toEqual({ width: 1600, height: 1200 });
    expect(fit(3000, 4000, 1600)).toEqual({ width: 1200, height: 1600 });
    expect(fit(800, 600, 1600)).toEqual({ width: 800, height: 600 });
  });

  it('keeps only JPEGs with nothing hidden in them', () => {
    const jfif = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xDA, 0x00, 0x02];
    const exif = [0xFF, 0xD8, 0xFF, 0xE1, 0x00, 0x04, 0x00, 0x00, 0xFF, 0xDA, 0x00, 0x02];
    expect(isPlainJpeg(new Uint8Array(jfif))).toBe(true);
    expect(isPlainJpeg(new Uint8Array(exif))).toBe(false);
    expect(isPlainJpeg(new Uint8Array([0x89, 0x50, 0x4E, 0x47]))).toBe(false);
  });

  it('reads data URLs', () => {
    const b = dataUrlToBlob('data:image/png;base64,AAEC');
    expect(b.type).toBe('image/png');
    expect(b.size).toBe(3);
  });
});

describe('photo gallery', () => {
  it('shows an entry\'s photos below its text and opens one large', async () => {
    const user = userEvent.setup();
    renderApp(<DayCard date="2026-12-02" entry={withPhotos(makeEntry('2026-12-02', 'Beach day', 1), ['p1', 'p2'])} today="2026-12-02" onEntryChange={vi.fn()} />);
    const gallery = screen.getByRole('group', { name: 'Photos' });
    await waitFor(() => expect([...gallery.querySelectorAll('img')].map(i => i.getAttribute('src'))).toEqual(['blob:photo-1', 'blob:photo-2']));
    expect(photosApi.picture).toHaveBeenCalledWith('p1', true);

    await user.click(screen.getByRole('button', { name: 'Photo 2 of 2' }));
    const dialog = await screen.findByRole('dialog', { name: 'Photo 2 of 2' });
    await waitFor(() => expect(photosApi.picture).toHaveBeenCalledWith('p2'));
    expect(within(dialog).getByRole('button', { name: 'Move later' })).toBeDisabled();
    await user.click(within(dialog).getByRole('button', { name: 'Previous photo' }));
    expect(await screen.findByRole('dialog', { name: 'Photo 1 of 2' })).toBeInTheDocument();
  });

  it('moves a photo and removes one after asking', async () => {
    const user = userEvent.setup();
    const entry = withPhotos(makeEntry('2026-12-02', 'Beach day', 1), ['p1', 'p2']);
    const onChange = vi.fn();
    vi.mocked(photosApi.order).mockResolvedValue(withPhotos(entry, ['p2', 'p1']));
    vi.mocked(photosApi.remove).mockResolvedValue(withPhotos(entry, ['p1']));
    renderApp(<DayCard date="2026-12-02" entry={entry} today="2026-12-02" onEntryChange={onChange} />);

    await user.click(screen.getByRole('button', { name: 'Photo 1 of 2' }));
    await user.click(await screen.findByRole('button', { name: 'Move later' }));
    expect(photosApi.order).toHaveBeenCalledWith(entry.id, ['p2', 'p1']);
    expect(onChange).toHaveBeenCalledWith(entry.id, expect.objectContaining({ photos: [expect.objectContaining({ id: 'p2' }), expect.objectContaining({ id: 'p1' })] }));

    // Saying no keeps it.
    const removeBtn = screen.getByRole('button', { name: 'Remove' });
    void user.click(removeBtn);
    await answer(false);
    expect(photosApi.remove).not.toHaveBeenCalled();
    void user.click(removeBtn);
    await answer(true);
    await waitFor(() => expect(photosApi.remove).toHaveBeenCalled());
  });

  it('adds photos made small in the browser, to a day not written in yet', async () => {
    const user = userEvent.setup();
    const made = { image: new Blob(['small']), thumb: new Blob(['tiny']), width: 1600, height: 1200 };
    vi.mocked(preparePhoto).mockResolvedValue(made);
    const created = withPhotos(makeEntry('2026-12-02', '', 0), ['p1']);
    vi.mocked(photosApi.add).mockResolvedValueOnce(created).mockResolvedValueOnce(withPhotos(created, ['p1', 'p2']));
    const onChange = vi.fn();
    renderApp(<DayCard date="2026-12-02" entry={null} today="2026-12-02" onEntryChange={onChange} />);

    const files = [new File(['a'], 'a.jpg', { type: 'image/jpeg' }), new File(['b'], 'b.jpg', { type: 'image/jpeg' })];
    await user.upload(screen.getByLabelText('Choose photos'), files);
    await waitFor(() => expect(photosApi.add).toHaveBeenCalledTimes(2));
    expect(preparePhoto).toHaveBeenCalledWith(files[0]);
    expect(photosApi.add).toHaveBeenNthCalledWith(1, '2026-12-02', made);
    expect(onChange).toHaveBeenCalledWith('2026-12-02', created);
  });

  it('says which photos couldn\'t be added', async () => {
    const user = userEvent.setup();
    vi.mocked(preparePhoto).mockRejectedValue(new Error("That picture couldn't be read. Try a JPEG or PNG."));
    renderApp(<DayCard date="2026-12-02" entry={null} today="2026-12-02" onEntryChange={vi.fn()} />);
    await user.upload(screen.getByLabelText('Choose photos'), new File(['a'], 'odd.heic', { type: 'image/heic' }));
    await waitFor(() => expect(dialogStore.current()?.message).toContain("odd.heic: That picture couldn't be read."));
    dialogStore.clearAll();
    expect(photosApi.add).not.toHaveBeenCalled();
  });
});

describe('photos on the import review screen', () => {
  const parsed: ParsedImport = {
    days: [{ date: '2025-03-01', content: '', tags: [], words: 0, photos: ['data:image/jpeg;base64,AAEC'] }],
    warnings: [], undated: null,
  };

  it('counts a row with only photos as something to import, and sends them back', async () => {
    const [row] = toReview(parsed);
    expect(row.include).toBe(true);
    expect(isEmptyRow(row)).toBe(false);
    expect(rowProblem(row)).toBeUndefined();
    const json = JSON.parse(await toImportFile([{ ...row, photos: [{ image: row.photos![0].image, thumb: 'data:image/jpeg;base64,AA==' }] }]).text());
    expect(json.entries[0].photos).toEqual([{ image: 'data:image/jpeg;base64,AAEC', thumb: 'data:image/jpeg;base64,AA==' }]);
  });

  it('keeps a picture as it is when it can\'t be made ready', async () => {
    vi.mocked(preparePhoto).mockRejectedValue(new Error('no'));
    const progress = vi.fn();
    const [row] = await preparePhotos(toReview(parsed), progress);
    expect(row.photos).toEqual([{ image: 'data:image/jpeg;base64,AAEC' }]);
    expect(progress).toHaveBeenCalledWith(1, 1);
  });
});
