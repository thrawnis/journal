import { useEffect, useState } from 'react';
import { aiApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import type { AiStatus, BlurTopic } from '../../api/types';
import { alertDialog, confirmDialog } from '../../utils/dialogs';
import { tagStore } from '../../utils/tagStore';
import { useSettingsUpdate } from './useSettingsUpdate';
import Toggle from './Toggle';
import styles from './Settings.module.css';

const BLUR_TOPICS: { id: BlurTopic; label: string }[] = [
  { id: 'health', label: 'Health and medical' },
  { id: 'sexual', label: 'Sex and intimacy' },
  { id: 'mental', label: 'Mental health' },
  { id: 'other', label: 'Money, legal matters, drinking or drugs, other people\'s secrets' },
];

export default function AiSection() {
  const { settings, update, error, saving } = useSettingsUpdate();
  const [status, setStatus] = useState<AiStatus | null>(null);
  const [busy, setBusy] = useState(false);
  const [tidying, setTidying] = useState<string | null>(null);

  useEffect(() => { aiApi.status().then(setStatus).catch(() => undefined); }, [settings?.aiEnabled]);
  if (!settings) return null;

  const turn = async (on: boolean) => {
    if (on && !(await confirmDialog(
      'Turn on AI for your journal?\n\nYour entries will be sent to the AI service this server is connected to, to write summaries, suggest tags and answer your questions. Turn it off any time and nothing more is sent.',
      { confirmLabel: 'Turn on AI', title: 'AI features' }))) return;
    await update({ aiEnabled: on });
  };

  const turnTags = async (on: boolean) => {
    if (!(await update({ aiAutoTags: on })) || on) return;
    if (!(await confirmDialog('Also remove the tags AI has already added?\n\nThat includes the people and places it noted. Your own tags stay.',
      { title: 'Theme tags are off', confirmLabel: 'Remove AI tags', cancelLabel: 'Keep them' }))) return;
    setBusy(true);
    try {
      await aiApi.deleteTags();
      void tagStore.refresh().catch(() => undefined);
    } catch (err) { await alertDialog(errorMessage(err, "The tags couldn't be removed.")); } finally { setBusy(false); }
  };

  const tidy = async () => {
    if (!(await confirmDialog('Sort the AI\'s older tags into broad themes?\n\nNarrow tags like “trail snacks” are replaced by a theme like “outdoors”, or removed when none fits. Only tags AI added are changed, never your own, and only the tag names are sent to the AI. This can\'t be undone.',
      { title: 'Tidy up AI tags', confirmLabel: 'Tidy up' }))) return;
    setBusy(true);
    setTidying('Sorting tags…');
    try {
      const r = await aiApi.tidyTags(n => setTidying(`Sorting tags… ${n} to go`));
      await alertDialog(r.sorted + r.left === 0 ? 'There was nothing to tidy up.'
        : `${r.sorted} ${r.sorted === 1 ? 'tag was' : 'tags were'} sorted.${r.left > 0 ? ` ${r.left} ${r.left === 1 ? 'was' : 'were'} left as ${r.left === 1 ? 'it was' : 'they were'}, because the AI wasn't sure.` : ''}`, { title: 'Done' });
    } catch (err) { await alertDialog(errorMessage(err, "The tags couldn't all be sorted. What was done so far is kept; try again to go on.")); } finally {
      setBusy(false);
      setTidying(null);
      void tagStore.refresh().catch(() => undefined);
    }
  };

  const deleteData = async () => {
    if (!(await confirmDialog(`Delete all AI summaries, AI-added tags and search data?\n\nYour own writing and tags are not touched.${settings.aiEnabled ? ' AI is still on, so new summaries and tags will be made again over the next few minutes. Turn AI off first to stop that.' : ''}`))) return;
    setBusy(true);
    try {
      const r = await aiApi.deleteData();
      setStatus(await aiApi.status());
      await alertDialog(`AI data was removed from ${r.entries} ${r.entries === 1 ? 'day' : 'days'}.`, { title: 'Done' });
    } catch (err) { await alertDialog(errorMessage(err)); } finally { setBusy(false); }
  };

  const retry = async () => {
    setBusy(true);
    try {
      const r = await aiApi.retry();
      await alertDialog(r.queued === 0 ? 'Nothing is waiting to be tried again.'
        : `${r.queued} ${r.queued === 1 ? 'entry' : 'entries'} will be tried again in the next minute or two. This page shows the progress.`, { title: 'Trying again' });
      setStatus(await aiApi.status());
    } catch (err) { await alertDialog(errorMessage(err, "That couldn't be started.")); } finally { setBusy(false); }
  };

  const on = settings.aiEnabled;
  return (
    <section id="ai" className={`card ${styles.section}`}>
      <h2>AI</h2>
      {!settings.aiServerConfigured ? (
        <p className="notice">AI isn't set up on this server. Nothing you write is sent anywhere. The server's owner can connect an AI service (such as a local Ollama) in its settings.</p>
      ) : (
        <>
          <p className={styles.lead}>Optional and off unless you turn it on. While it's off, nothing you write is sent to the AI.</p>
          <Toggle id="ai-on" label="Use AI with my journal" checked={on} disabled={saving} onChange={v => void turn(v)}
            help="Lets the AI service this server uses read your entries for the features below." />
          <Toggle id="ai-sum" label="Summarize each day" checked={settings.aiAutoSummary} disabled={!on || saving} onChange={v => void update({ aiAutoSummary: v })}
            help="A short summary is saved with each day, a couple of minutes after you stop writing." />
          <Toggle id="ai-tags" label="Tag entries by theme" checked={settings.aiAutoTags} disabled={!on || saving} onChange={v => void turnTags(v)}
            help="Adds one or two broad themes (family, work, health…) or tags you already use, marked ✦, and notes the people and places you mention. Remove one and it won't be added again." />
          {on && settings.aiAutoTags && (
            <div className={styles.stat}>
              <div>Have a lot of narrow AI tags from before? Sort them into the broad themes.</div>
              <div><button type="button" className="btn btn-small" disabled={busy} onClick={() => void tidy()}>
                {tidying ? <><span className="spinner" /> {tidying}</> : 'Tidy up AI tags'}
              </button></div>
            </div>
          )}
          <Toggle id="ai-ask" label="Answer questions about my journal" checked={settings.aiSearch} disabled={!on || saving} onChange={v => void update({ aiSearch: v })}
            help={`Enables the Ask AI page.${settings.aiSemanticSearch ? ' Also stores a search fingerprint of each day so questions find the right days.' : ''}`} />
          <Toggle id="ai-blur" label="Suggest parts to blur" checked={settings.aiBlurSuggest} disabled={!on || saving} onChange={v => void update({ aiBlurSuggest: v })}
            help="When an entry touches on the topics below, asks whether to blur those parts, so they're hidden until you confirm it's you. Nothing is blurred unless you say yes." />
          <fieldset className={styles.topics} disabled={!on || saving || !settings.aiBlurSuggest}>
            <legend className="sr-only">Topics to suggest blurring</legend>
            {BLUR_TOPICS.map(t => (
              <label key={t.id} className="check">
                <input type="checkbox" checked={settings.aiBlurTopics.includes(t.id)}
                  onChange={e => void update({ aiBlurTopics: e.target.checked ? [...settings.aiBlurTopics, t.id] : settings.aiBlurTopics.filter(x => x !== t.id) })} />
                <span>{t.label}</span>
              </label>
            ))}
          </fieldset>
          {status && on && (
            <div className={styles.stat}>
              <div><b>{status.processed.toLocaleString()}</b> of {status.entries.toLocaleString()} days processed</div>
              {status.failed > 0 && <div><b>{status.failed}</b> couldn't be processed yet</div>}
              {status.failed > 0 && status.lastError && <div className="muted">Latest problem: {status.lastError}</div>}
              {status.failed > 0 && (
                <div><button type="button" className="btn btn-small" disabled={busy} onClick={() => void retry()}>Retry failed entries now</button></div>
              )}
            </div>
          )}
        </>
      )}
      {error && <p className="error-text" role="alert">{error}</p>}
      <h3>AI data</h3>
      <p className="hint">Summaries, AI-added tags and search fingerprints are encrypted like everything else. You can delete them any time.</p>
      <button type="button" className="btn btn-small" style={{ marginTop: 8 }} disabled={busy} onClick={() => void deleteData()}>Delete all AI data</button>
    </section>
  );
}
