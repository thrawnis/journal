import { journalsApi } from '../api/journal';
import type { PrivateStatus } from '../api/types';
import { requestReauth } from './reauth';

/**
 * Private journals: hidden from the feed, search, On this day and Ask until the person confirms it's them,
 * then shown on this device for as long as they keep using the app. `version` changes whenever they're
 * shown or hidden, so pages that list entries load them again.
 */
let status: PrivateStatus = { count: 0, shownUntil: null };
let version = 0;
let loading: Promise<PrivateStatus> | null = null;
const listeners = new Set<() => void>();
const emit = () => listeners.forEach(l => l());

function set(next: PrivateStatus, changed: boolean) {
  status = next;
  if (changed) version++;
  emit();
}

export const privateJournals = {
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  get: () => status,
  version: () => version,
  /** Whether they're hidden now (an expired "shown" counts as hidden). */
  hidden: (s: PrivateStatus = status) => !s.shownUntil || new Date(s.shownUntil).getTime() <= Date.now(),
  refresh(): Promise<PrivateStatus> {
    loading ??= journalsApi.privateStatus()
      .then(s => { set(s, privateJournals.hidden(s) !== privateJournals.hidden()); return s; })
      .finally(() => { loading = null; });
    return loading;
  },
  /** Asks the person to confirm it's them, then shows private journals. False if they didn't. */
  async show(): Promise<boolean> {
    const token = await requestReauth('Confirm it\'s you to show your private journals.');
    if (!token) return false;
    const { shownUntil } = await journalsApi.showPrivate(token);
    set({ ...status, shownUntil }, true);
    return true;
  },
  async hide() {
    await journalsApi.hidePrivate();
    set({ ...status, shownUntil: null }, true);
  },
  /** Signed out: forgotten. */
  clear() { status = { count: 0, shownUntil: null }; version++; emit(); },
};
