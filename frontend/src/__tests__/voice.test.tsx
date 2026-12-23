import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import VoiceNotes, { RecordVoice } from '../components/VoiceNotes';
import Dictate from '../components/Dictate';
import Editor from '../components/Editor';
import { voiceApi } from '../api/journal';
import type { Entry } from '../api/types';
import { dictationMode, joinDictated } from '../utils/dictation';
import { clock } from '../utils/recorder';
import { fakeAuth, renderApp } from '../test/render';

vi.mock('../api/journal', () => ({ voiceApi: { add: vi.fn(), get: vi.fn(), remove: vi.fn(), transcribe: vi.fn(), dictate: vi.fn() } }));

class FakeRecorder {
  static isTypeSupported = (t: string) => t.startsWith('audio/webm');
  state = 'inactive';
  mimeType = 'audio/webm;codecs=opus';
  ondataavailable: ((e: { data: Blob }) => void) | null = null;
  onstop: (() => void) | null = null;
  start() { this.state = 'recording'; }
  stop() { this.state = 'inactive'; this.ondataavailable?.({ data: new Blob(['sound'], { type: 'audio/webm' }) }); this.onstop?.(); }
}
const stopTrack = vi.fn();

class FakeSpeech {
  static last: FakeSpeech | null = null;
  continuous = false; interimResults = true; lang = '';
  onresult: ((e: unknown) => void) | null = null; onend: (() => void) | null = null; onerror: ((e: unknown) => void) | null = null;
  constructor() { FakeSpeech.last = this; }
  start() {}
  stop() { this.onend?.(); }
  say(text: string) { this.onresult?.({ resultIndex: 0, results: [{ isFinal: true, 0: { transcript: text } }] }); }
}

const entry = (patch: Partial<Entry> = {}) => ({
  id: 'e1', date: '2026-12-01', content: 'Hi', version: 1, wordCount: 1, createdAt: '', updatedAt: '', tags: [], summary: null, aiStale: false,
  aiProcessedAt: null, aiError: null, starred: false, precision: 'day', period: '2026-12-01', title: null, ...patch,
}) as Entry;

beforeEach(() => {
  vi.clearAllMocks();
  localStorage.clear();
  vi.stubGlobal('MediaRecorder', FakeRecorder);
  Object.defineProperty(navigator, 'mediaDevices', {
    configurable: true, value: { getUserMedia: vi.fn(async () => ({ getTracks: () => [{ stop: stopTrack }] })) },
  });
  URL.createObjectURL = vi.fn(() => 'blob:voice');
  URL.revokeObjectURL = vi.fn();
});
afterEach(() => { vi.unstubAllGlobals(); delete (window as { webkitSpeechRecognition?: unknown }).webkitSpeechRecognition; });

describe('dictation helpers', () => {
  it('joins words with a space only where needed', () => {
    expect(joinDictated('', ' hello ')).toBe('hello');
    expect(joinDictated('I said', 'hello')).toBe(' hello');
    expect(joinDictated('Line\n', 'hello')).toBe('hello');
    expect(joinDictated('x', '  ')).toBe('');
    expect(clock(65)).toBe('1:05');
  });

  it('uses the server only for people with AI on, else the browser where it can', () => {
    const s = fakeAuth().settings!;
    expect(dictationMode({ ...s, aiEnabled: true, transcribeConfigured: true })).toBe('server');
    expect(dictationMode({ ...s, aiEnabled: false, transcribeConfigured: true })).toBeNull();
    (window as { webkitSpeechRecognition?: unknown }).webkitSpeechRecognition = FakeSpeech;
    expect(dictationMode({ ...s, aiEnabled: false, transcribeConfigured: true })).toBe('browser');
  });
});

describe('voice notes', () => {
  it('records one and keeps it with the entry', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    vi.mocked(voiceApi.add).mockResolvedValue(entry({ voiceNotes: [{ id: 'v1', seconds: 3, contentType: 'audio/webm' }] }));
    renderApp(<RecordVoice entryKey="2026-12-01" count={0} onChange={onChange} />);
    await user.click(screen.getByRole('button', { name: /Voice note/ }));
    expect(await screen.findByRole('group', { name: 'Recording a voice note' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Stop and keep/ }));
    await waitFor(() => expect(onChange).toHaveBeenCalled());
    const [key, blob] = vi.mocked(voiceApi.add).mock.calls[0];
    expect(key).toBe('2026-12-01');
    expect((blob as Blob).type).toBe('audio/webm');
    expect(stopTrack).toHaveBeenCalled();   // the microphone is let go
  });

  it('can be canceled, and says so when the microphone is blocked', async () => {
    const user = userEvent.setup();
    renderApp(<RecordVoice entryKey="e1" count={0} onChange={vi.fn()} />);
    await user.click(screen.getByRole('button', { name: /Voice note/ }));
    await user.click(await screen.findByRole('button', { name: 'Cancel' }));
    expect(voiceApi.add).not.toHaveBeenCalled();
    vi.mocked(navigator.mediaDevices.getUserMedia).mockRejectedValueOnce(Object.assign(new Error('no'), { name: 'NotAllowedError' }));
    await user.click(screen.getByRole('button', { name: /Voice note/ }));
    expect(await screen.findByText(/The microphone is blocked for this site/)).toBeInTheDocument();
  });

  it('plays, turns into text to add, and removes', async () => {
    const user = userEvent.setup();
    const onAddText = vi.fn();
    const onChange = vi.fn();
    vi.mocked(voiceApi.get).mockResolvedValue(new Blob(['x'], { type: 'audio/webm' }));
    vi.mocked(voiceApi.transcribe).mockResolvedValue('I walked to the lake.');
    vi.mocked(voiceApi.remove).mockResolvedValue(entry({ voiceNotes: [] }));
    const e = entry({ voiceNotes: [{ id: 'v1', seconds: 65, contentType: 'audio/webm' }] });
    renderApp(<VoiceNotes entry={e} onChange={onChange} onAddText={onAddText} />, { auth: fakeAuth({}, { aiEnabled: true, transcribeConfigured: true }) });
    await user.click(screen.getByRole('button', { name: 'Play Voice note 1, 1:05' }));
    expect(await screen.findByLabelText('Voice note 1, 1:05')).toHaveAttribute('src', 'blob:voice');

    await user.click(screen.getByRole('button', { name: 'Turn into text' }));
    expect(await screen.findByText('I walked to the lake.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Add to the entry' }));
    expect(onAddText).toHaveBeenCalledWith('I walked to the lake.');

    await user.click(screen.getByRole('button', { name: 'Remove Voice note 1, 1:05' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Remove' }));
    await waitFor(() => expect(onChange).toHaveBeenCalled());
    expect(URL.revokeObjectURL).toHaveBeenCalledWith('blob:voice');
  });

  it('offers no text without AI, and hides a blurred entry\'s notes', () => {
    const e = entry({ voiceNotes: [{ id: 'v2', seconds: 0, contentType: 'audio/webm' }] });
    const { unmount } = renderApp(<VoiceNotes entry={e} onChange={vi.fn()} onAddText={vi.fn()} />);
    expect(screen.queryByRole('button', { name: 'Turn into text' })).not.toBeInTheDocument();
    unmount();
    renderApp(<VoiceNotes entry={e} onChange={vi.fn()} onAddText={vi.fn()} blurred />);
    expect(screen.getByRole('button', { name: /1 voice note \(blurred\)/ })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Play/ })).not.toBeInTheDocument();
  });
});

describe('dictation', () => {
  it('records, then puts the server\'s words in', async () => {
    const user = userEvent.setup();
    const onText = vi.fn();
    vi.mocked(voiceApi.dictate).mockResolvedValue('Hello there');
    renderApp(<Dictate mode="server" onText={onText} />);
    await user.click(screen.getByRole('button', { name: 'Dictate' }));
    await user.click(await screen.findByRole('button', { name: 'Stop dictating' }));
    await waitFor(() => expect(onText).toHaveBeenCalledWith('Hello there'));
    expect(vi.mocked(voiceApi.dictate).mock.calls[0][0]).toBeInstanceOf(Blob);
  });

  it('tells the person once before using the browser\'s speech recognition', async () => {
    const user = userEvent.setup();
    (window as { webkitSpeechRecognition?: unknown }).webkitSpeechRecognition = FakeSpeech;
    const onText = vi.fn();
    renderApp(<Dictate mode="browser" onText={onText} />);
    await user.click(screen.getByRole('button', { name: 'Dictate' }));
    const dialog = await screen.findByRole('alertdialog');
    expect(dialog).toHaveTextContent(/may send what you say to its maker/);
    await user.click(within(dialog).getByRole('button', { name: 'Use dictation' }));
    await waitFor(() => expect(FakeSpeech.last).not.toBeNull());
    FakeSpeech.last!.say('good morning');
    expect(onText).toHaveBeenCalledWith('good morning');
    await user.click(screen.getByRole('button', { name: 'Stop dictating' }));
    // Next time, no question.
    FakeSpeech.last = null;
    await user.click(screen.getByRole('button', { name: 'Dictate' }));
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(FakeSpeech.last).not.toBeNull();
  });

  it('puts dictated words where the cursor is in Markdown', async () => {
    const user = userEvent.setup();
    vi.mocked(voiceApi.dictate).mockResolvedValue('and then rain');
    const onChange = vi.fn();
    renderApp(<Editor initial="Sun" onChange={onChange} mode="markdown" onModeChange={vi.fn()} label="Entry" dictation="server" />);
    const box = screen.getByLabelText('Entry') as HTMLTextAreaElement;
    box.setSelectionRange(3, 3);
    await user.click(screen.getByRole('button', { name: 'Dictate' }));
    await user.click(await screen.findByRole('button', { name: 'Stop dictating' }));
    await waitFor(() => expect(onChange).toHaveBeenCalledWith('Sun and then rain'));
  });
});
