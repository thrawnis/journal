import { entriesApi } from '../api/journal';
import { errorMessage, statusOf } from '../api/client';
import type { Entry } from '../api/types';
import { ConflictError, RefusedError } from './entrySaver';

/** Saves a day, turning the server's answers into what EntrySaver understands. */
export async function saveEntry(date: string, content: string, baseVersion: number) {
  try {
    return await entriesApi.save(date, content, baseVersion);
  } catch (err) {
    const status = statusOf(err);
    if (status === 409) throw new ConflictError((err as { response: { data: { current: Entry | null } } }).response.data.current ?? null);
    if (status === 400 || status === 413) throw new RefusedError(errorMessage(err, "This couldn't be saved."));
    throw err;
  }
}
