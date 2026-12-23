import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import Admin from '../pages/Admin';
import { adminApi } from '../api/journal';
import type { AdminOverview } from '../api/types';
import { requestReauth } from '../utils/reauth';
import { fakeAuth, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({
  adminApi: { overview: vi.fn(), resetMfa: vi.fn(), resetPassword: vi.fn(), unlock: vi.fn(), setRegistration: vi.fn(), testEmail: vi.fn(), testAi: vi.fn() },
}));
vi.mock('../utils/reauth', async orig => ({ ...(await orig<typeof import('../utils/reauth')>()), requestReauth: vi.fn(async () => 'reauth-1') }));

const overview = (patch: Partial<AdminOverview> = {}): AdminOverview => ({
  accounts: [
    { id: 'a', userName: 'alice', role: 'Admin', createdAt: '2026-01-01T00:00:00Z', lastActiveAt: null, passkeys: 2, totp: true, secondFactor: true, locked: false, sso: false, entries: 120, you: true },
    { id: 'b', userName: 'bob', role: 'Standard', createdAt: '2026-02-01T00:00:00Z', lastActiveAt: null, passkeys: 0, totp: true, secondFactor: true, locked: true, sso: false, entries: 4, you: false },
  ],
  backup: { state: 'failing', lastSuccess: '2026-12-20T02:00:00Z', lastFile: 'x', lastSize: '12M', lastFailure: '2026-12-22T02:00:00Z', lastError: 'pg_dump failed' },
  backupAlerts: false, email: true, ai: { configured: true, embeddings: false, users: 1 }, sso: false, registration: 'first-only',
  ...patch,
});

beforeEach(() => { vi.clearAllMocks(); vi.mocked(adminApi.overview).mockResolvedValue(overview()); });
const admin = () => fakeAuth({ role: 'Admin' });

describe('the admin page', () => {
  it('is only for admins', () => {
    const { router } = renderApp(<Admin />, { path: '/admin' });
    expect(router.state.location.pathname).toBe('/');
    expect(adminApi.overview).not.toHaveBeenCalled();
  });

  it('shows the server and accounts, by counts only', async () => {
    renderApp(<Admin />, { auth: admin() });
    expect(await screen.findByText(/The last backup failed: pg_dump failed/)).toBeInTheDocument();
    expect(screen.getByText(/Set BACKUP_ALERT_EMAIL/)).toBeInTheDocument();
    const bob = screen.getByText('bob').closest('tr')!;
    expect(within(bob).getByText('locked')).toBeInTheDocument();
    expect(within(bob).getByText('authenticator')).toBeInTheDocument();
    // No account commands on your own account.
    const alice = screen.getByText('alice').closest('tr')!;
    expect(within(alice).queryByRole('button', { name: 'Reset two-step' })).not.toBeInTheDocument();
    expect(within(alice).getByText('2 passkeys, authenticator')).toBeInTheDocument();
  });

  it('confirms, checks identity, then resets a second step', async () => {
    const user = userEvent.setup();
    vi.mocked(adminApi.resetMfa).mockResolvedValue({} as never);
    renderApp(<Admin />, { auth: admin() });
    const bob = (await screen.findByText('bob')).closest('tr')!;
    await user.click(within(bob).getByRole('button', { name: 'Reset two-step' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Reset two-step sign-in' }));
    await waitFor(() => expect(adminApi.resetMfa).toHaveBeenCalledWith('b', 'reauth-1'));
    expect(requestReauth).toHaveBeenCalled();
  });

  it('shows a reset password once', async () => {
    const user = userEvent.setup();
    vi.mocked(adminApi.resetPassword).mockResolvedValue('temp-pass-123');
    renderApp(<Admin />, { auth: admin() });
    const bob = (await screen.findByText('bob')).closest('tr')!;
    await user.click(within(bob).getByRole('button', { name: 'Reset password' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Reset password' }));
    expect(await screen.findByText(/temp-pass-123/)).toBeInTheDocument();
  });

  it('unlocks, changes registration and runs the checks', async () => {
    const user = userEvent.setup();
    vi.mocked(adminApi.unlock).mockResolvedValue({} as never);
    vi.mocked(adminApi.setRegistration).mockResolvedValue('closed');
    vi.mocked(adminApi.testEmail).mockResolvedValue('owner@example.com');
    vi.mocked(adminApi.testAi).mockRejectedValue({ response: { status: 502, data: { message: 'The AI server is down.' } } });
    renderApp(<Admin />, { auth: admin() });
    await user.click(within((await screen.findByText('bob')).closest('tr')!).getByRole('button', { name: 'Unlock' }));
    await waitFor(() => expect(adminApi.unlock).toHaveBeenCalledWith('b', 'reauth-1'));
    await user.selectOptions(screen.getByLabelText('New accounts'), 'closed');
    await waitFor(() => expect(adminApi.setRegistration).toHaveBeenCalledWith('closed', 'reauth-1'));
    await user.click(screen.getByRole('button', { name: 'Send a test email' }));
    expect(await screen.findByText('Sent to owner@example.com')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Test the AI' }));
    expect(await screen.findByText('The AI server is down.')).toBeInTheDocument();
  });
});
