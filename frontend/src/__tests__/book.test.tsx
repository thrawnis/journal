import { beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import Book from '../pages/Book';
import { tagsApi, transferApi } from '../api/journal';
import { bookDates, bookEntries, bookYears, readBookExport, readPeriod } from '../utils/book';
import { markForPrint } from '../utils/printBook';
import { blurReveal } from '../utils/blur';
import { renderApp } from '../test/render';

vi.mock('../api/journal', () => ({ tagsApi: { list: vi.fn() }, transferApi: { export: vi.fn() } }));

const exported = {
  format: 'journal-export', version: 1, entries: [
    { date: '2025', content: 'The year I moved.', title: 'Moving year' },
    { date: '2025-03-02', content: 'Spring ||secret thing|| came.', tags: ['spring'], mood: 4, starred: true, summary: 'Spring came.' },
    { date: '2025-03-04', content: 'All of this is hidden.', blurred: true },
    { date: '2025-06-01/2025-06-05', content: 'The trip.', title: 'Coast', journals: [{ name: 'Travel', color: 'green' }], photos: [{ image: 'data:image/jpeg;base64,AAAA' }, { image: 'https://example.com/x.jpg' }] },
    { date: '2025-06-09', content: '', mood: 2 },
    { date: '2026-01-10', content: 'New year.' },
  ],
};
const blob = () => new Blob([JSON.stringify(exported)], { type: 'application/json' });

beforeEach(() => {
  vi.clearAllMocks();
  vi.mocked(tagsApi.list).mockResolvedValue([{ id: 7, name: 'Travel', count: 1, aiCount: 0, kind: 'journal', color: 'green' }]);
  vi.mocked(transferApi.export).mockImplementation(async () => ({ blob: blob(), fileName: 'journal.json' }));
  blurReveal.hide();
});

describe('the book data', () => {
  it('reads every kind of entry from the export', () => {
    expect(readPeriod('2025-06')).toEqual({ precision: 'month', date: '2025-06-01' });
    expect(readPeriod('2025-06-01/2025-06-05')).toEqual({ precision: 'range', date: '2025-06-01', end: '2025-06-05' });
    expect(readPeriod('June')).toBeNull();
    const list = readBookExport(exported);
    expect(list).toHaveLength(6);
    expect(list[3].photos).toEqual(['data:image/jpeg;base64,AAAA']);   // never a remote picture
    expect(readBookExport({ nope: 1 })).toEqual([]);
  });

  it('leaves out blurred writing and empty days, and groups by year and month', () => {
    const list = bookEntries(readBookExport(exported), { leaveOutBlurred: true, photos: true });
    expect(list.map(e => e.date)).toEqual(['2025-01-01', '2025-03-02', '2025-06-01', '2026-01-10']);
    expect(list[1].content).toBe('Spring … came.');
    expect(bookEntries(readBookExport(exported), { leaveOutBlurred: false, photos: false }).find(e => e.precision === 'range')!.photos).toEqual([]);
    const years = bookYears(list);
    expect(years.map(y => y.year)).toEqual(['2025', '2026']);
    expect(years[0].entries.map(e => e.title)).toEqual(['Moving year']);
    expect(years[0].months.map(m => m.key)).toEqual(['2025-03', '2025-06']);
    expect(bookDates(list)).toBe('January 1, 2025 – January 10, 2026');
  });

  it('marks only the book for printing, and undoes it', () => {
    document.body.innerHTML = '<main><aside></aside><div><p id="book"></p><p></p></div></main>';
    const undo = markForPrint(document.getElementById('book')!);
    expect(document.documentElement).toHaveAttribute('data-book');
    expect(document.querySelectorAll('[data-print-path]')).toHaveLength(4);   // div, main, body, html
    undo();
    expect(document.querySelectorAll('[data-print-path], [data-print-book]')).toHaveLength(0);
    expect(document.documentElement).not.toHaveAttribute('data-book');
  });
});

describe('the book page', () => {
  it('makes a book of the chosen journal and dates, and prints it', async () => {
    const user = userEvent.setup();
    const print = vi.spyOn(window, 'print').mockImplementation(() => undefined);
    renderApp(<Book />);
    await user.type(screen.getByLabelText('From'), '2025-01-01');
    await user.selectOptions(await screen.findByLabelText('Journal'), 'Travel');
    await user.click(screen.getByRole('button', { name: 'Make the book' }));
    await waitFor(() => expect(transferApi.export).toHaveBeenCalledWith(expect.objectContaining({ format: 'json', from: '2025-01-01', journal: 7 })));
    const book = await screen.findByLabelText('The book');
    expect(within(book).getByRole('heading', { level: 1, name: 'Travel' })).toBeInTheDocument();   // the journal's name as the title
    expect(within(book).getByText('January 1, 2025 – January 10, 2026')).toBeInTheDocument();
    expect(within(book).getByRole('heading', { name: /2025 — Moving year/ })).toBeInTheDocument();
    expect(book).toHaveTextContent('Spring … came.');
    expect(book).not.toHaveTextContent('secret thing');
    expect(book).not.toHaveTextContent('All of this is hidden');
    expect(within(book).getByLabelText('Contents')).toHaveTextContent('2025');
    expect(book.querySelectorAll('img')).toHaveLength(1);
    expect(book).toHaveAttribute('data-print-book');

    await user.click(screen.getByLabelText('Photos'));
    expect(book.querySelectorAll('img')).toHaveLength(0);
    await user.click(screen.getByLabelText('AI summaries'));
    expect(within(book).getByText('Spring came.')).toBeInTheDocument();
    await user.click(screen.getByLabelText('Day ratings'));
    expect(book).toHaveTextContent('Day: 4 · Good');
    await user.clear(screen.getByLabelText('Title'));
    await user.type(screen.getByLabelText('Title'), 'Our year');
    expect(within(book).getByRole('heading', { level: 1, name: 'Our year' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: /Print or save as PDF/ }));
    expect(print).toHaveBeenCalled();
  });

  it('says so when there is nothing to print', async () => {
    const user = userEvent.setup();
    vi.mocked(transferApi.export).mockImplementation(async () => ({ blob: new Blob([JSON.stringify({ entries: [] })]), fileName: 'j.json' }));
    renderApp(<Book />);
    await user.click(screen.getByRole('button', { name: 'Make the book' }));
    expect(await screen.findByText('Nothing to print in those dates.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /Print or save as PDF/ })).toBeDisabled();
  });
});
