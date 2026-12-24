import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router-dom';
import Login from '../pages/auth/Login';
import SsoReturn from '../pages/auth/SsoReturn';
import { forgetSsoFinish } from '../utils/ssoFinish';
import SecuritySection from '../pages/settings/SecuritySection';
import { authApi, goTo, ssoApi } from '../api/auth';
import { requestReauth } from '../utils/reauth';
import { fakeAuth, httpError, renderApp } from '../test/render';
import { resetPasskeyAvailability } from '../utils/passkeyAvailability';

vi.mock('../api/auth', () => ({
  authApi: {
    config: vi.fn(), login: vi.fn(), passkeySigninBegin: vi.fn(),
    mfaStatus: vi.fn(async () => ({ passkeys: [], totpEnrolled: true, recoveryCodesLeft: 10 })),
    sessions: vi.fn(async () => []),
  },
  ssoApi: { get: vi.fn(), begin: vi.fn(), link: vi.fn(), finish: vi.fn(), remove: vi.fn() },
  goTo: { url: vi.fn() },
}));
vi.mock('../utils/reauth', async importOriginal => ({ ...(await importOriginal<typeof import('../utils/reauth')>()), requestReauth: vi.fn(async () => 'reauth-1') }));

const tokens = { accessToken: 't', expiresAt: '2030-01-01T00:00:00Z', role: 'User', userName: 'alice' };

function pages(path: string, auth = fakeAuth({ status: 'signedOut' })) {
  return renderApp(
    <Routes>
      <Route path="/login" element={<Login />} />
      <Route path="/sso" element={<SsoReturn />} />
      <Route path="/settings/security" element={<SecuritySection />} />
      <Route path="/" element={<p>THE JOURNAL</p>} />
    </Routes>,
    { auth, path },
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  resetPasskeyAvailability();
  forgetSsoFinish();
  vi.mocked(authApi.config).mockResolvedValue({ registrationOpen: false, sso: { name: 'Authelia' } });
  vi.mocked(ssoApi.get).mockResolvedValue({ configured: true, name: 'Authelia', links: [] });
});

describe('signing in with single sign-on', () => {
  it('offers the provider when the server has one, and goes there', async () => {
    const user = userEvent.setup();
    vi.mocked(ssoApi.begin).mockResolvedValue('https://auth.example.com/api/oidc/authorization?x=1');
    pages('/login');
    await user.click(await screen.findByLabelText('Keep me signed in on this device'));
    await user.click(await screen.findByRole('button', { name: 'Login with SSO' }));
    expect(ssoApi.begin).toHaveBeenCalledWith(false);
    expect(goTo.url).toHaveBeenCalledWith('https://auth.example.com/api/oidc/authorization?x=1');
  });

  it("doesn't offer it when the server has none", async () => {
    vi.mocked(authApi.config).mockResolvedValue({ registrationOpen: false, sso: null });
    pages('/login');
    // Passwords are the only way in here (no passkeys in jsdom), so the form is there right away.
    expect(await screen.findByLabelText('Username')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Login' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /Login with|Other ways/ })).not.toBeInTheDocument();
  });

  it('shows why starting failed', async () => {
    const user = userEvent.setup();
    vi.mocked(ssoApi.begin).mockRejectedValue(httpError(400, { message: 'Add https://x.example to APP_ORIGINS.' }));
    pages('/login');
    await user.click(await screen.findByRole('button', { name: 'Login with SSO' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Add https://x.example to APP_ORIGINS.');
    expect(goTo.url).not.toHaveBeenCalled();
  });

  it('finishes the sign-in on the way back and opens the journal', async () => {
    vi.mocked(ssoApi.finish).mockResolvedValue({ mode: 'signin', tokens });
    const { auth } = pages('/sso');
    expect(await screen.findByText('THE JOURNAL')).toBeInTheDocument();
    expect(auth.signedIn).toHaveBeenCalledWith(tokens);
    expect(ssoApi.finish).toHaveBeenCalledTimes(1);
  });

  it('explains an account that isn’t connected yet, with a way back', async () => {
    vi.mocked(ssoApi.finish).mockRejectedValue(httpError(400, { code: 'not_linked', mode: 'signin',
      message: 'No journal account is connected to this Authelia account. Sign in with your password, then connect it under Settings → Security.' }));
    pages('/sso');
    expect(await screen.findByRole('alert')).toHaveTextContent('Settings → Security');
    expect(screen.getByRole('link', { name: 'Back to sign-in' })).toHaveAttribute('href', '/login');
  });
});

describe('connecting it in Settings → Security', () => {
  it('confirms identity, then goes to the provider', async () => {
    const user = userEvent.setup();
    vi.mocked(ssoApi.link).mockResolvedValue('https://auth.example.com/authorize');
    pages('/settings/security', fakeAuth());
    await user.click(await screen.findByRole('button', { name: 'Connect Authelia' }));
    expect(requestReauth).toHaveBeenCalled();
    expect(ssoApi.link).toHaveBeenCalledWith('reauth-1');
    expect(goTo.url).toHaveBeenCalledWith('https://auth.example.com/authorize');
  });

  it('comes back to Security saying it worked', async () => {
    vi.mocked(ssoApi.finish).mockResolvedValue({ mode: 'link' });
    vi.mocked(ssoApi.get).mockResolvedValue({ configured: true, name: 'Authelia', links: [{ id: 3, name: 'alice', createdAt: '2026-12-20T10:00:00Z', lastUsedAt: null }] });
    pages('/sso', fakeAuth());
    expect(await screen.findByText(/Single sign-on is connected/)).toHaveAttribute('role', 'status');
    expect(await screen.findByText('alice')).toBeInTheDocument();
  });

  it('a failed connect goes back to Settings, not to sign-in', async () => {
    vi.mocked(ssoApi.finish).mockRejectedValue(httpError(400, { code: 'taken', mode: 'link', message: 'That Authelia account is connected to another journal account.' }));
    pages('/sso', fakeAuth());
    expect(await screen.findByRole('alert')).toHaveTextContent('another journal account');
    expect(screen.getByRole('link', { name: 'Back to Settings' })).toHaveAttribute('href', '/settings/security');
  });

  it('disconnects only after a confirmation and an identity check', async () => {
    const user = userEvent.setup();
    vi.mocked(ssoApi.get).mockResolvedValue({ configured: true, name: 'Authelia', links: [{ id: 3, name: 'alice', createdAt: '2026-12-20T10:00:00Z', lastUsedAt: null }] });
    vi.mocked(ssoApi.remove).mockResolvedValue({} as never);
    pages('/settings/security', fakeAuth());
    await user.click(await screen.findByRole('button', { name: 'Disconnect' }));
    const dialog = await screen.findByRole('alertdialog');
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(ssoApi.remove).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Disconnect' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Disconnect' }));
    await waitFor(() => expect(ssoApi.remove).toHaveBeenCalledWith(3, 'reauth-1'));
  });

  it('shows nothing about single sign-on when the server has none', async () => {
    vi.mocked(ssoApi.get).mockResolvedValue({ configured: false, name: 'single sign-on', links: [] });
    pages('/settings/security', fakeAuth());
    await waitFor(() => expect(ssoApi.get).toHaveBeenCalled());
    expect(screen.queryByRole('heading', { name: 'Single sign-on' })).not.toBeInTheDocument();
  });
});
