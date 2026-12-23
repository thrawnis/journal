import type { ReactElement } from 'react';
import { render } from '@testing-library/react';
import { createMemoryRouter, RouterProvider } from 'react-router-dom';
import { vi } from 'vitest';
import { AuthCtx, type AuthState } from '../contexts/auth';
import type { Entry, Settings } from '../api/types';
import DialogHost from '../components/DialogHost';
import ReauthHost from '../components/ReauthHost';

export const baseSettings: Settings = {
  userName: 'alice', role: 'User', theme: 'system', fontSize: 'medium', pageWidth: 'normal', weekStartsOn: 0, timeZoneId: 'UTC',
  aiEnabled: false, aiAutoSummary: true, aiAutoTags: true, aiSearch: true, aiServerConfigured: true, aiSemanticSearch: true,
  createdAt: '2026-01-01T00:00:00Z', moodEnabled: false, aiBlurSuggest: true, aiBlurTopics: ['health', 'sexual', 'mental', 'other'],
  appLockMinutes: 0,
};

export function fakeAuth(patch: Partial<AuthState> = {}, settings: Partial<Settings> = {}): AuthState {
  return {
    status: 'signedIn', userName: 'alice', role: 'User', settings: { ...baseSettings, ...settings },
    signedIn: vi.fn(async () => {}), signOut: vi.fn(async () => {}), locked: false, lock: vi.fn(async () => {}), unlocked: vi.fn(async () => {}), dropSession: vi.fn(), setSettings: vi.fn(), retry: vi.fn(async () => {}),
    ...patch,
  };
}

export function renderApp(ui: ReactElement, { auth = fakeAuth(), path = '/' }: { auth?: AuthState; path?: string } = {}) {
  // A data router (like the app's), so pages using useBlocker work in tests.
  const router = createMemoryRouter([{ path: '*', element: <>{ui}<DialogHost /><ReauthHost /></> }], { initialEntries: [path] });
  return {
    auth,
    router,
    ...render(
      <AuthCtx.Provider value={auth}>
        <RouterProvider router={router} />
      </AuthCtx.Provider>,
    ),
  };
}

export const makeEntry = (date: string, content: string, version = 1, patch: Partial<Entry> = {}): Entry => ({
  id: `id-${date}`, date, precision: 'day', period: date, title: null, content, version, wordCount: content.split(/\s+/).filter(Boolean).length,
  createdAt: '2026-12-02T10:00:00Z', updatedAt: '2026-12-02T10:00:00Z', tags: [], summary: null, aiStale: false,
  aiProcessedAt: null, aiError: null, starred: false, ...patch,
});

/** An axios-shaped error. */
export const httpError = (status: number, data: unknown = {}) => Object.assign(new Error(`HTTP ${status}`), { response: { status, data } });
