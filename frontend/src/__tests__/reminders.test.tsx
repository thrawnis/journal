import { beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import RemindersSection from '../pages/settings/RemindersSection';
import RemindersOff from '../pages/RemindersOff';
import { remindersApi } from '../api/journal';
import type { ReminderStatus } from '../api/types';
import { httpError, renderApp } from '../test/render';
import { parseTime } from '../utils/dates';

vi.mock('../api/journal', () => ({
  remindersApi: {
    get: vi.fn(), update: vi.fn(), setEmail: vi.fn(), verify: vi.fn(), removeEmail: vi.fn(), test: vi.fn(), unsubscribe: vi.fn(),
  },
}));

const api = vi.mocked(remindersApi);
const status = (patch: Partial<ReminderStatus> = {}): ReminderStatus => ({
  serverConfigured: true, email: null, emailVerified: false, codePending: false, enabled: false, hour: 9, minute: 0,
  timeZoneId: 'America/Los_Angeles', lastSentAt: null, lastError: null, daily: true, ...patch,
});

beforeEach(() => { vi.clearAllMocks(); });

describe('Reminders settings', () => {
  it('explains when the server has no email set up', async () => {
    api.get.mockResolvedValue(status({ serverConfigured: false }));
    renderApp(<RemindersSection />);
    expect(await screen.findByText(/Email isn't set up on this server/)).toBeInTheDocument();
    expect(screen.queryByLabelText('Email address')).not.toBeInTheDocument();
  });

  it('adds an address, confirms it with the emailed code and turns reminders on', async () => {
    const user = userEvent.setup();
    api.get.mockResolvedValue(status());
    api.setEmail.mockResolvedValue(status({ email: 'me@example.com', codePending: true }));
    api.verify.mockResolvedValue(status({ email: 'me@example.com', emailVerified: true, enabled: true }));
    renderApp(<RemindersSection />);

    await user.type(await screen.findByLabelText('Email address'), ' me@example.com ');
    await user.click(screen.getByRole('button', { name: 'Send code' }));
    expect(api.setEmail).toHaveBeenCalledWith('me@example.com');
    expect(await screen.findByText(/We sent a 6-digit code to me@example.com/)).toBeInTheDocument();

    await user.type(screen.getByLabelText('Confirmation code'), '12345');
    await user.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('6-digit code');
    expect(api.verify).not.toHaveBeenCalled();

    await user.type(screen.getByLabelText('Confirmation code'), '6');
    await user.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(api.verify).toHaveBeenCalledWith('123456');
    expect(await screen.findByRole('switch', { name: 'Email me reminders' })).toBeChecked();
    expect(screen.getByText('Confirmed')).toBeInTheDocument();
  });

  it('shows the server message when a code is wrong', async () => {
    const user = userEvent.setup();
    api.get.mockResolvedValue(status({ email: 'me@example.com', codePending: true }));
    api.verify.mockRejectedValue(httpError(400, { message: "That code isn't right." }));
    renderApp(<RemindersSection />);
    await user.type(await screen.findByLabelText('Confirmation code'), '000000');
    await user.click(screen.getByRole('button', { name: 'Confirm' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("That code isn't right.");
  });

  it('can remind about the same day instead of the day before', async () => {
    const user = userEvent.setup();
    api.get.mockResolvedValue(status({ email: 'me@example.com', emailVerified: true, enabled: true }));
    api.update.mockImplementation(async p => status({ email: 'me@example.com', emailVerified: true, enabled: true, sameDay: p.sameDay }));
    renderApp(<RemindersSection />);
    const which = await screen.findByLabelText('Remind me about');
    expect(which).toHaveValue('yesterday');
    expect(screen.getByText(/only if yesterday has no entry/)).toBeInTheDocument();
    await user.selectOptions(which, 'today');
    expect(api.update).toHaveBeenCalledWith({ sameDay: true });
    expect(await screen.findByText(/only if today has no entry yet/)).toBeInTheDocument();
    expect(screen.getByLabelText('Remind me about')).toHaveValue('today');
  });

  it('turns the day choice off with the daily reminder', async () => {
    api.get.mockResolvedValue(status({ email: 'me@example.com', emailVerified: true, enabled: true, daily: false }));
    renderApp(<RemindersSection />);
    expect(await screen.findByLabelText('Remind me about')).toBeDisabled();
  });

  it('changes the time and turns reminders off', async () => {
    const user = userEvent.setup();
    api.get.mockResolvedValue(status({ email: 'me@example.com', emailVerified: true, enabled: true }));
    api.update.mockImplementation(async p => status({ email: 'me@example.com', emailVerified: true, enabled: p.enabled ?? true, hour: p.hour ?? 9, minute: p.minute ?? 0 }));
    renderApp(<RemindersSection />);

    const time = await screen.findByLabelText('Send it at');
    expect(time).toHaveValue('09:00');
    expect(screen.getByText(/America\/Los Angeles/)).toBeInTheDocument();
    // Nothing is saved while the time is being changed, only when the field is left.
    fireEvent.change(time, { target: { value: '20:45' } });
    expect(api.update).not.toHaveBeenCalled();
    fireEvent.blur(time);
    expect(api.update).toHaveBeenCalledWith({ hour: 20, minute: 45 });
    await waitFor(() => expect(screen.getByLabelText('Send it at')).toHaveValue('20:45'));
    // Leaving it unchanged, or half-typed, saves nothing and puts the saved time back.
    fireEvent.blur(time);
    fireEvent.change(time, { target: { value: '' } });
    fireEvent.blur(time);
    expect(api.update).toHaveBeenCalledTimes(1);
    expect(time).toHaveValue('20:45');

    // Only journal reminders: the one about yesterday can be turned off on its own.
    await user.click(screen.getByRole('switch', { name: /haven't written for the day/ }));
    expect(api.update).toHaveBeenCalledWith({ daily: false });

    await user.click(screen.getByRole('switch', { name: 'Email me reminders' }));
    expect(api.update).toHaveBeenCalledWith({ enabled: false });
    await waitFor(() => expect(screen.getByRole('switch', { name: 'Email me reminders' })).not.toBeChecked());
    expect(screen.getByLabelText('Send it at')).toBeDisabled();
    expect(screen.getByRole('switch', { name: /haven't written for the day/ })).toBeDisabled();
  });

  it('confirms before removing the address', async () => {
    const user = userEvent.setup();
    api.get.mockResolvedValue(status({ email: 'me@example.com', emailVerified: true, enabled: true }));
    api.removeEmail.mockResolvedValue(status());
    renderApp(<RemindersSection />);
    await user.click(await screen.findByRole('button', { name: 'Remove' }));
    await user.click(await screen.findByRole('button', { name: 'Cancel' }));
    expect(api.removeEmail).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Remove' }));
    const dialog = await screen.findByRole('alertdialog');
    expect(dialog).toHaveTextContent('Remove me@example.com');
    await user.click(within(dialog).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(api.removeEmail).toHaveBeenCalled());
    expect(await screen.findByLabelText('Email address')).toBeInTheDocument();
  });

  it('sends a test email and shows sending problems', async () => {
    const user = userEvent.setup();
    api.get.mockResolvedValue(status({ email: 'me@example.com', emailVerified: true, enabled: true, lastError: 'The last reminder couldn\'t be sent.' }));
    api.test.mockResolvedValue({ sentTo: 'me@example.com' });
    renderApp(<RemindersSection />);
    expect(await screen.findByText("The last reminder couldn't be sent.")).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Send a test email' }));
    expect(await screen.findByText(/A test email was sent to me@example.com/)).toBeInTheDocument();
  });
});

describe('Turning reminders off from an email', () => {
  it('needs a click, so opening the link alone changes nothing', async () => {
    const user = userEvent.setup();
    api.unsubscribe.mockResolvedValue({ message: 'Reminder emails are off.' });
    renderApp(<RemindersOff />, { path: '/reminders/off?u=user-1&t=token-1' });
    expect(api.unsubscribe).not.toHaveBeenCalled();
    await user.click(await screen.findByRole('button', { name: 'Turn reminders off' }));
    expect(api.unsubscribe).toHaveBeenCalledWith('user-1', 'token-1');
    expect(await screen.findByRole('status')).toHaveTextContent('Reminder emails are off');
  });

  it('explains a link that no longer works', async () => {
    const user = userEvent.setup();
    api.unsubscribe.mockRejectedValue(httpError(400, { message: "This link isn't valid any more. You can turn reminders off in Settings." }));
    renderApp(<RemindersOff />, { path: '/reminders/off?u=user-1&t=old' });
    await user.click(await screen.findByRole('button', { name: 'Turn reminders off' }));
    expect(await screen.findByRole('alert')).toHaveTextContent("isn't valid any more");
  });

  it('handles an incomplete link', async () => {
    renderApp(<RemindersOff />, { path: '/reminders/off?u=user-1' });
    expect(await screen.findByText(/This link is incomplete/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Turn reminders off' })).not.toBeInTheDocument();
  });
});

describe('parseTime', () => {
  it('reads whole times from a time field', () => {
    expect(parseTime('09:30')).toEqual({ hour: 9, minute: 30 });
    expect(parseTime('23:59:00')).toEqual({ hour: 23, minute: 59 });
    expect(parseTime('')).toBeNull();
    expect(parseTime('9:3')).toBeNull();
    expect(parseTime('24:00')).toBeNull();
  });
});
