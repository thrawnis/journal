import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { Route, Routes } from 'react-router-dom';
import Login from '../pages/auth/Login';
import Register from '../pages/auth/Register';
import SetupMfa from '../pages/auth/SetupMfa';
import { authApi } from '../api/auth';
import { fakeAuth, httpError, renderApp } from '../test/render';
import { resetPasskeyAvailability } from '../utils/passkeyAvailability';

vi.mock('../api/auth', () => ({
  authApi: {
    config: vi.fn(async () => ({ registrationOpen: true })),
    login: vi.fn(), totpVerify: vi.fn(), recoveryVerify: vi.fn(), register: vi.fn(),
    totpSetup: vi.fn(), totpEnroll: vi.fn(), passkeySigninBegin: vi.fn(), passkeyLoginBegin: vi.fn(),
  },
}));

const tokens = { accessToken: 't', expiresAt: '2030-01-01T00:00:00Z', role: 'User', userName: 'alice' };

function routes(auth = fakeAuth({ status: 'signedOut' }), path = '/login', state?: unknown) {
  return renderApp(
    <Routes>
      <Route path="/login" element={<Login />} />
      <Route path="/register" element={<Register />} />
      <Route path="/setup" element={<SetupMfa />} />
      <Route path="/" element={<p>THE JOURNAL</p>} />
    </Routes>,
    { auth, path: state ? undefined : path, ...(state ? {} : {}) },
  );
}

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(authApi.config).mockImplementation(async () => ({ registrationOpen: true }));
  resetPasskeyAvailability();
});

/** Pretend the browser supports passkeys (jsdom doesn't). */
function browserWithPasskeys() {
  vi.stubGlobal('PublicKeyCredential', function PublicKeyCredential() {});
  Object.defineProperty(navigator, 'credentials', { value: { create: vi.fn(), get: vi.fn() }, configurable: true });
  return () => { vi.unstubAllGlobals(); Object.defineProperty(navigator, 'credentials', { value: undefined, configurable: true }); };
}

async function registerAndReachSetup() {
  const user = userEvent.setup();
  vi.mocked(authApi.register).mockResolvedValue({ userId: 'u9', requiresMfaSetup: true });
  routes(undefined, '/register');
  await user.type(await screen.findByLabelText('Username'), 'bob');
  await user.type(screen.getByLabelText('Password'), 'correct horse battery');
  await user.type(screen.getByLabelText('Password again'), 'correct horse battery');
  await user.click(screen.getByRole('button', { name: 'Continue' }));
  await screen.findByRole('button', { name: /Authenticator app/ });
}

describe('passkeys at this address', () => {
  it('offers a passkey when the server says it works here', async () => {
    const restore = browserWithPasskeys();
    try {
      vi.mocked(authApi.config).mockResolvedValue({ registrationOpen: true, passkeysAvailable: true, passkeyProblem: null });
      await registerAndReachSetup();
      expect(await screen.findByRole('button', { name: /Passkey/ })).toBeInTheDocument();
      expect(authApi.config).toHaveBeenCalledWith(window.location.origin);
    } finally { restore(); }
  });

  it("says why when the server isn't set up for this address, and offers the app instead", async () => {
    const restore = browserWithPasskeys();
    try {
      const problem = 'Passkeys aren\'t set up for https://journal.example.com. The server\'s owner needs to add https://journal.example.com to APP_ORIGINS in .env.';
      vi.mocked(authApi.config).mockResolvedValue({ registrationOpen: true, passkeysAvailable: false, passkeyProblem: problem });
      await registerAndReachSetup();
      expect(await screen.findByRole('note')).toHaveTextContent('add https://journal.example.com to APP_ORIGINS');
      expect(screen.queryByRole('button', { name: /Passkey/ })).not.toBeInTheDocument();
      expect(screen.getByRole('button', { name: /Authenticator app/ })).toBeInTheDocument();
    } finally { restore(); }
  });

  it('hides passkey sign-in, with the reason, on the sign-in page', async () => {
    const restore = browserWithPasskeys();
    try {
      vi.mocked(authApi.config).mockResolvedValue({ registrationOpen: false, passkeysAvailable: false, passkeyProblem: 'Passkeys only work over HTTPS.' });
      routes();
      expect(await screen.findByRole('note')).toHaveTextContent('Passkeys only work over HTTPS.');
      expect(screen.queryByRole('button', { name: 'Login with Passkey' })).not.toBeInTheDocument();
    } finally { restore(); }
  });
});

describe('ways to log in', () => {
  it('shows a button for each, SSO first, and asks for a password only when chosen', async () => {
    const restore = browserWithPasskeys();
    try {
      vi.mocked(authApi.config).mockResolvedValue({ registrationOpen: false, passkeysAvailable: true, passkeyProblem: null, sso: { name: 'Authelia' } });
      const user = userEvent.setup();
      routes();
      await screen.findByRole('button', { name: 'Login with SSO' });
      expect(screen.getAllByRole('button').map(b => b.textContent)).toEqual(['Login with SSO', 'Login with Passkey', 'Login with Password']);
      expect(screen.queryByLabelText('Username')).not.toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Login with Password' }));
      expect(screen.getByLabelText('Username')).toHaveFocus();
      expect(screen.queryByRole('button', { name: 'Login with SSO' })).not.toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: 'Other ways to log in' }));
      expect(screen.getByRole('button', { name: 'Login with SSO' })).toBeInTheDocument();
    } finally { restore(); }
  });

  it('leaves out SSO when the server has none', async () => {
    const restore = browserWithPasskeys();
    try {
      vi.mocked(authApi.config).mockResolvedValue({ registrationOpen: false, passkeysAvailable: true, passkeyProblem: null });
      routes();
      await screen.findByRole('button', { name: 'Login with Passkey' });
      expect(screen.getAllByRole('button').map(b => b.textContent)).toEqual(['Login with Passkey', 'Login with Password']);
    } finally { restore(); }
  });

  it('still offers the password when the server settings can\'t be read', async () => {
    vi.mocked(authApi.config).mockRejectedValue(new Error('down'));
    routes();
    expect(await screen.findByLabelText('Username')).toBeInTheDocument();
  });
});

describe('sign in', () => {
  it('asks for the second step, then signs in with an authenticator code', async () => {
    const user = userEvent.setup();
    vi.mocked(authApi.login).mockResolvedValue({ requiresMfa: true, userId: 'u1', methods: { passkey: false, totp: true, recovery: true } });
    vi.mocked(authApi.totpVerify).mockResolvedValue(tokens);
    const { auth } = routes();
    await user.type(await screen.findByLabelText('Username'), ' alice ');
    await user.type(screen.getByLabelText('Password'), 'correct horse battery');
    await user.click(screen.getByRole('button', { name: 'Login' }));
    expect(authApi.login).toHaveBeenCalledWith('alice', 'correct horse battery', true);
    await user.type(await screen.findByLabelText(/6-digit code/), '123 456');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(authApi.totpVerify).toHaveBeenCalledWith('u1', '123456');
    expect(auth.signedIn).toHaveBeenCalledWith(tokens);
    expect(await screen.findByText('THE JOURNAL')).toBeInTheDocument();
  });

  it('can use a recovery code instead', async () => {
    const user = userEvent.setup();
    vi.mocked(authApi.login).mockResolvedValue({ requiresMfa: true, userId: 'u1', methods: { passkey: false, totp: true, recovery: true } });
    vi.mocked(authApi.recoveryVerify).mockRejectedValueOnce(httpError(401, { message: "That recovery code isn't valid (each one works only once)." })).mockResolvedValue(tokens);
    routes();
    await user.type(await screen.findByLabelText('Username'), 'alice');
    await user.type(screen.getByLabelText('Password'), 'pw-long-enough');
    await user.click(screen.getByRole('button', { name: 'Login' }));
    await user.click(await screen.findByRole('button', { name: 'Use a recovery code' }));
    await user.type(screen.getByLabelText('Recovery code'), 'used-code');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(/works only once/);
    await user.type(screen.getByLabelText('Recovery code'), 'good-code');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(await screen.findByText('THE JOURNAL')).toBeInTheDocument();
  });

  it('shows the server\'s message for a wrong password', async () => {
    const user = userEvent.setup();
    vi.mocked(authApi.login).mockRejectedValue(httpError(401, { message: 'Wrong username or password.' }));
    routes();
    await user.type(await screen.findByLabelText('Username'), 'alice');
    await user.type(screen.getByLabelText('Password'), 'nope-nope-nope');
    await user.click(screen.getByRole('button', { name: 'Login' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Wrong username or password.');
  });

  it('only links to registration when it is open', async () => {
    vi.mocked(authApi.config).mockResolvedValueOnce({ registrationOpen: false });
    routes();
    await waitFor(() => expect(authApi.config).toHaveBeenCalled());
    expect(screen.queryByText('Create an account')).not.toBeInTheDocument();
  });
});

describe('create account', () => {
  it('checks the username and password before sending', async () => {
    const user = userEvent.setup();
    routes(undefined, '/register');
    await user.type(await screen.findByLabelText('Username'), 'al');
    await user.type(screen.getByLabelText('Password'), 'short');
    await user.type(screen.getByLabelText('Password again'), 'short');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(authApi.register).not.toHaveBeenCalled();
    expect(screen.getByRole('alert')).toHaveTextContent(/12 characters/);
  });

  it('goes on to set up the second step', async () => {
    const user = userEvent.setup();
    vi.mocked(authApi.register).mockResolvedValue({ userId: 'u9', requiresMfaSetup: true });
    vi.mocked(authApi.totpSetup).mockResolvedValue({ sharedKey: 'abcd efgh', authenticatorUri: 'otpauth://totp/Journal:bob?secret=ABCDEFGH' });
    vi.mocked(authApi.totpEnroll).mockResolvedValue({ tokens, recoveryCodes: ['aaaa-1111', 'bbbb-2222'] });
    const { auth } = routes(undefined, '/register');
    await user.type(await screen.findByLabelText('Username'), 'bob');
    await user.type(screen.getByLabelText('Password'), 'correct horse battery');
    await user.type(screen.getByLabelText('Password again'), 'correct horse battery');
    await user.click(screen.getByRole('button', { name: 'Continue' }));
    expect(authApi.register).toHaveBeenCalledWith('bob', 'correct horse battery', expect.any(String));
    await user.click(await screen.findByRole('button', { name: /Authenticator app/ }));
    expect(await screen.findByText('abcd efgh')).toBeInTheDocument();
    await user.type(screen.getByLabelText(/6-digit code/), '654321');
    await user.click(screen.getByRole('button', { name: 'Finish setup' }));
    expect(authApi.totpEnroll).toHaveBeenCalledWith('u9', '654321');
    // Recovery codes must be acknowledged before going on.
    expect(await screen.findByText('aaaa-1111')).toBeInTheDocument();
    const open = screen.getByRole('button', { name: 'Open my journal' });
    expect(open).toBeDisabled();
    expect(auth.signedIn).not.toHaveBeenCalled();
    await user.click(screen.getByLabelText("I've saved these codes"));
    await user.click(open);
    expect(auth.signedIn).toHaveBeenCalledWith(tokens);
  });

  it('setup without a sign-in goes back to sign in', async () => {
    routes(undefined, '/setup');
    expect(await screen.findByRole('button', { name: 'Login' })).toBeInTheDocument();
  });
});
