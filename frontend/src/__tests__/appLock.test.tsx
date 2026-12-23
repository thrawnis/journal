import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { render, renderHook, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router-dom';
import { authApi } from '../api/auth';
import { refreshTokens } from '../api/client';
import { AuthProvider } from '../contexts/AuthContext';
import { useAuth } from '../contexts/auth';
import LockScreen from '../components/LockScreen';
import SecuritySection from '../pages/settings/SecuritySection';
import { ACTIVE_PING_MS, useAppLock } from '../utils/appLock';
import { requestReauth } from '../utils/reauth';
import { fakeAuth, httpError, renderApp } from '../test/render';

vi.mock('../api/client', async orig => ({ ...(await orig<typeof import('../api/client')>()), refreshTokens: vi.fn() }));
vi.mock('../api/journal', async orig => ({ ...(await orig<typeof import('../api/journal')>()), settingsApi: { get: vi.fn(async () => null), activity: vi.fn() } }));
vi.mock('../api/auth', () => ({
  authApi: {
    active: vi.fn(async () => ({})), unlockMethods: vi.fn(), unlockPasskeyBegin: vi.fn(), unlock: vi.fn(), unlockSignOut: vi.fn(async () => ({})),
    setAppLock: vi.fn(), logout: vi.fn(async () => ({})), logoutAll: vi.fn(),
    mfaStatus: vi.fn(async () => ({ passkeys: [], totpEnrolled: true, recoveryCodesLeft: 10, appLockMinutes: 0 })), sessions: vi.fn(async () => []),
  },
  ssoApi: { get: vi.fn(async () => ({ configured: false, name: '', links: [] })) },
  goTo: { url: vi.fn() },
}));
vi.mock('../utils/reauth', async orig => ({ ...(await orig<typeof import('../utils/reauth')>()), requestReauth: vi.fn(async () => 'reauth-1') }));

const tokens = { accessToken: 't', expiresAt: '2030-01-01T00:00:00Z', role: 'User', userName: 'alice' };
const setVisibility = (v: 'visible' | 'hidden') => {
  Object.defineProperty(document, 'visibilityState', { value: v, configurable: true });
  document.dispatchEvent(new Event('visibilitychange'));
};

beforeEach(() => { vi.clearAllMocks(); setVisibility('visible'); });
afterEach(() => vi.useRealTimers());

describe('locking while the app is open', () => {
  it('does nothing while the lock is off', () => {
    vi.useFakeTimers();
    const lock = vi.fn();
    renderHook(() => useAppLock(true, 0, lock));
    setVisibility('hidden');
    vi.advanceTimersByTime(3 * 60 * 60_000);
    setVisibility('visible');
    expect(lock).not.toHaveBeenCalled();
    expect(authApi.active).not.toHaveBeenCalled();
  });

  it('locks on coming back after the chosen time in the background, not before', () => {
    vi.useFakeTimers();
    const lock = vi.fn();
    renderHook(() => useAppLock(true, 5, lock));
    setVisibility('hidden');
    vi.advanceTimersByTime(4 * 60_000);
    setVisibility('visible');
    expect(lock).not.toHaveBeenCalled();
    setVisibility('hidden');
    vi.advanceTimersByTime(5 * 60_000);
    setVisibility('visible');
    expect(lock).toHaveBeenCalled();
  });

  it('locks after the chosen time with no taps, typing or scrolling, and taps keep it open', () => {
    vi.useFakeTimers();
    const lock = vi.fn();
    renderHook(() => useAppLock(true, 1, lock));
    vi.advanceTimersByTime(45_000);
    window.dispatchEvent(new Event('pointerdown'));
    vi.advanceTimersByTime(45_000);
    expect(lock).not.toHaveBeenCalled();
    vi.advanceTimersByTime(30_000);
    expect(lock).toHaveBeenCalled();
  });

  it('tells the server it is in use, at most once a minute', () => {
    vi.useFakeTimers();
    renderHook(() => useAppLock(true, 5, vi.fn()));
    expect(authApi.active).toHaveBeenCalledTimes(1);
    window.dispatchEvent(new Event('keydown'));
    window.dispatchEvent(new Event('scroll'));
    expect(authApi.active).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(ACTIVE_PING_MS);
    window.dispatchEvent(new Event('keydown'));
    expect(authApi.active).toHaveBeenCalledTimes(2);
  });
});

function Probe() {
  const { status, locked, lock } = useAuth();
  return <><p>status: {status}{locked ? ' (locked)' : ''}</p><button type="button" onClick={() => void lock()}>Lock now</button></>;
}

describe('the lock screen', () => {
  it('opens a locked app at start-up with a password, without signing in again', async () => {
    vi.mocked(refreshTokens).mockRejectedValueOnce(httpError(423, { code: 'locked' }));
    vi.mocked(authApi.unlockMethods).mockResolvedValue({ userName: 'alice', passkey: false, totp: false });
    vi.mocked(authApi.unlock).mockResolvedValue(tokens);
    render(<AuthProvider><Probe /></AuthProvider>);
    expect(await screen.findByText('status: locked')).toBeInTheDocument();

    renderApp(<LockScreen />, { auth: fakeAuth({ status: 'locked' }) });
    expect(await screen.findByText(/Signed in as alice/)).toBeInTheDocument();
    await userEvent.type(screen.getByLabelText('Password'), 'correct horse battery');
    await userEvent.click(screen.getByRole('button', { name: 'Unlock' }));
    expect(authApi.unlock).toHaveBeenCalledWith({ password: 'correct horse battery' });
  });

  it('covers the open app, keeps the page underneath, and unlocks with an authenticator code', async () => {
    vi.mocked(refreshTokens).mockResolvedValue(tokens);
    vi.mocked(authApi.unlockMethods).mockResolvedValue({ userName: 'alice', passkey: false, totp: true });
    vi.mocked(authApi.unlock).mockResolvedValue(tokens);
    render(<AuthProvider><Probe /><Locked /></AuthProvider>);
    await userEvent.click(await screen.findByRole('button', { name: 'Lock now' }));
    expect(await screen.findByText('status: signedIn (locked)')).toBeInTheDocument();
    const cover = await screen.findByRole('dialog', { name: 'Journal is locked' });
    await userEvent.type(within(cover).getByLabelText(/Code from your authenticator app/), '123 456');
    await userEvent.click(within(cover).getByRole('button', { name: 'Unlock' }));
    expect(authApi.unlock).toHaveBeenCalledWith({ totpCode: '123456' });
    expect(await screen.findByText('status: signedIn')).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: 'Journal is locked' })).not.toBeInTheDocument();
  });

  it('says when it did not match, and can sign out instead', async () => {
    const auth = fakeAuth({ status: 'locked' });
    vi.mocked(authApi.unlockMethods).mockResolvedValue({ userName: 'alice', passkey: false, totp: false });
    vi.mocked(authApi.unlock).mockRejectedValue(httpError(401, { message: "That didn't match. Please try again." }));
    renderApp(<LockScreen />, { auth });
    await userEvent.type(await screen.findByLabelText('Password'), 'wrong');
    await userEvent.click(screen.getByRole('button', { name: 'Unlock' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("That didn't match");
    expect(auth.unlocked).not.toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Sign out' }));
    expect(auth.signOut).toHaveBeenCalled();
  });
});

/** What the app shows over itself while locked (App's Root does this). */
function Locked() {
  const { locked } = useAuth();
  return locked ? <LockScreen /> : null;
}

describe('the setting', () => {
  it('turns the lock on after an identity check', async () => {
    vi.mocked(authApi.setAppLock).mockResolvedValue(15);
    const auth = fakeAuth();
    renderApp(<Routes><Route path="*" element={<SecuritySection />} /></Routes>, { auth });
    await userEvent.selectOptions(await screen.findByLabelText('Lock the app'), 'After 15 minutes away');
    expect(requestReauth).toHaveBeenCalled();
    await waitFor(() => expect(authApi.setAppLock).toHaveBeenCalledWith(15, 'reauth-1'));
    expect(auth.setSettings).toHaveBeenCalledWith(expect.objectContaining({ appLockMinutes: 15 }));
  });
});

