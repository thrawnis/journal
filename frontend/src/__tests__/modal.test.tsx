import { expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import Modal from '../components/Modal';

it('draws dialogs in #dialogs, outside whatever opened them, and still closes on Escape', async () => {
  const onClose = vi.fn();
  const page = (open: boolean) => (
    <>
      <header data-testid="bar" style={{ transform: 'translateY(-50%)' }}>{open && <Modal title="New entry" onClose={onClose}>Hello</Modal>}</header>
      <div id="dialogs" />
    </>
  );
  const { rerender } = render(page(false));
  rerender(page(true));
  const dialog = screen.getByRole('dialog', { name: 'New entry' });
  expect(screen.getByTestId('bar')).not.toContainElement(dialog);
  expect(document.getElementById('dialogs')).toContainElement(dialog);
  await userEvent.keyboard('{Escape}');
  expect(onClose).toHaveBeenCalled();
});
