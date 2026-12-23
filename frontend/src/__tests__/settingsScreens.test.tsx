import { beforeEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { createMemoryRouter, RouterProvider } from 'react-router-dom';
import { SettingsHome, SettingsScreen } from '../pages/settings/Settings';
import UserMenu from '../components/UserMenu';
import { settingsApi } from '../api/journal';
import { AuthCtx } from '../contexts/auth';
import { fakeAuth } from '../test/render';

vi.mock('../api/journal', () => ({
  settingsApi: { update: vi.fn(), deleteAccount: vi.fn() },
  transferApi: { export: vi.fn() },
  aiApi: { status: vi.fn(async () => ({ serverConfigured: true, semanticSearch: true, enabled: false, entries: 0, processed: 0, failed: 0 })), deleteData: vi.fn() },
  tagsApi: { list: vi.fn(async () => []) },
  remindersApi: { get: vi.fn(async () => ({ smtpConfigured: false })) },
}));

beforeEach(() => vi.clearAllMocks());

function app(path: string, auth = fakeAuth()) {
  const router = createMemoryRouter([
    { path: '/settings', element: <><UserMenu /><SettingsHome /></> },
    { path: '/settings/:screen', element: <><UserMenu /><SettingsScreen /></> },
    { path: '*', element: <p>elsewhere</p> },
  ], { initialEntries: [path] });
  render(<AuthCtx.Provider value={auth}><RouterProvider router={router} /></AuthCtx.Provider>);
  return { router, auth };
}

describe('Settings screens', () => {
  it('lists the screens, each on its own page', async () => {
    const { router } = app('/settings');
    const list = screen.getByRole('heading', { name: 'Settings' }).parentElement!;
    for (const name of ['Profile', 'Appearance & writing', 'Reminders', 'AI', 'Import & export', 'Tags', 'Security', 'Trash', "What's new"])
      expect(within(list).getByRole('link', { name: new RegExp(`^${name}`) })).toBeInTheDocument();
    await userEvent.click(within(list).getByRole('link', { name: /^Appearance & writing/ }));
    expect(router.state.location.pathname).toBe('/settings/appearance');
    expect(await screen.findByRole('combobox', { name: 'Theme' })).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: 'Time zone' })).not.toBeInTheDocument();
    for (const l of screen.getAllByRole('link', { name: 'Settings' })) expect(l).toHaveAttribute('href', '/settings');
    expect(screen.getByRole('navigation', { name: 'Settings' })).toContainElement(screen.getByRole('link', { name: 'Security' }));
  });

  it('sends old one-page links to their screen, and unknown screens back to the list', async () => {
    const { router } = app('/settings#ai');
    await waitFor(() => expect(router.state.location.pathname).toBe('/settings/ai'));
    await router.navigate('/settings#account');
    await waitFor(() => expect(router.state.location.pathname).toBe('/settings/profile'));
    await router.navigate('/settings/nope');
    await waitFor(() => expect(router.state.location.pathname).toBe('/settings'));
  });

  it('keeps import and export apart on one screen', () => {
    app('/settings/transfer');
    expect(screen.getByRole('region', { name: 'Export' })).toContainElement(screen.getByRole('button', { name: 'Download' }));
    expect(screen.getByRole('region', { name: 'Import' })).toContainElement(screen.getByRole('link', { name: 'Import a file…' }));
  });

  it('the profile has the time zone and week, and signs out', async () => {
    const auth = fakeAuth();
    vi.mocked(settingsApi.update).mockResolvedValue({ ...auth.settings!, weekStartsOn: 1 });
    app('/settings/profile', auth);
    const profile = screen.getByRole('region', { name: 'Profile' });
    expect(profile).toHaveTextContent('Signed in as alice');
    await userEvent.selectOptions(within(profile).getByRole('combobox', { name: 'Weeks start on' }), 'Monday');
    await waitFor(() => expect(settingsApi.update).toHaveBeenCalledWith({ weekStartsOn: 1 }));
    expect(within(profile).getByRole('combobox', { name: 'Time zone' })).toBeInTheDocument();
    await userEvent.click(within(profile).getByRole('button', { name: 'Sign out' }));
    expect(auth.signOut).toHaveBeenCalled();
    expect(screen.getByRole('region', { name: 'Delete account' })).toBeInTheDocument();
  });
});

describe('the account menu', () => {
  it('opens from the name and goes to the profile, the review or settings, or signs out', async () => {
    const { router, auth } = app('/settings/tags');
    const button = screen.getByRole('button', { name: 'Account menu for alice' });
    expect(button).toHaveAttribute('aria-expanded', 'false');
    await userEvent.click(button);
    const menu = screen.getByRole('menu', { name: 'Account' });
    expect(within(menu).getByRole('menuitem', { name: 'Profile' })).toHaveFocus();
    await userEvent.keyboard('{ArrowDown}');
    expect(within(menu).getByRole('menuitem', { name: 'Review' })).toHaveFocus();
    await userEvent.keyboard('{ArrowDown}');
    expect(within(menu).getByRole('menuitem', { name: 'Settings' })).toHaveFocus();
    await userEvent.click(within(menu).getByRole('menuitem', { name: 'Profile' }));
    expect(router.state.location.pathname).toBe('/settings/profile');
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();

    await userEvent.click(button);
    await userEvent.keyboard('{Escape}');
    expect(screen.queryByRole('menu')).not.toBeInTheDocument();
    expect(button).toHaveFocus();

    await userEvent.click(button);
    await userEvent.click(screen.getByRole('menuitem', { name: 'Sign out' }));
    expect(auth.signOut).toHaveBeenCalled();
  });
});
