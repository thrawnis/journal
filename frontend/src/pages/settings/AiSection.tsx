import { useEffect, useState } from 'react';
import { aiApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import type { AiStatus } from '../../api/types';
import { alertDialog, confirmDialog } from '../../utils/dialogs';
import { useSettingsUpdate } from './useSettingsUpdate';
import styles from './Settings.module.css';

function Toggle({ id, label, help, checked, disabled, onChange }: { id: string; label: string; help: string; checked: boolean; disabled?: boolean; onChange: (v: boolean) => void }) {
  return (
    <div className={styles.toggle}>
      <div className={styles.toggleText}>
        <label htmlFor={id}><strong>{label}</strong></label>
        <span id={`${id}-help`}>{help}</span>
      </div>
      <label className="switch">
        <input id={id} type="checkbox" role="switch" checked={checked} disabled={disabled} aria-describedby={`${id}-help`} onChange={e => onChange(e.target.checked)} />
        <span />
      </label>
    </div>
  );
}

export default function AiSection() {
  const { settings, update, error, saving } = useSettingsUpdate();
  const [status, setStatus] = useState<AiStatus | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => { aiApi.status().then(setStatus).catch(() => undefined); }, [settings?.aiEnabled]);
  if (!settings) return null;

  const turn = async (on: boolean) => {
    if (on && !(await confirmDialog(
      'Turn on AI for your journal?\n\nYour entries will be sent to the AI service this server is connected to, to write summaries, suggest tags and answer your questions. Turn it off any time and nothing more is sent.',
      { confirmLabel: 'Turn on AI', title: 'AI features' }))) return;
    await update({ aiEnabled: on });
  };

  const deleteData = async () => {
    if (!(await confirmDialog('Delete all AI summaries, AI-added tags and search data?\n\nYour own writing and tags are not touched.'))) return;
    setBusy(true);
    try {
      const r = await aiApi.deleteData();
      setStatus(await aiApi.status());
      await alertDialog(`AI data was removed from ${r.entries} ${r.entries === 1 ? 'day' : 'days'}.`, { title: 'Done' });
    } catch (err) { await alertDialog(errorMessage(err)); } finally { setBusy(false); }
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
          <Toggle id="ai-tags" label="Suggest tags automatically" checked={settings.aiAutoTags} disabled={!on || saving} onChange={v => void update({ aiAutoTags: v })}
            help="Adds up to a few tags per day (marked ✦). Remove one and it won't be added again." />
          <Toggle id="ai-ask" label="Answer questions about my journal" checked={settings.aiSearch} disabled={!on || saving} onChange={v => void update({ aiSearch: v })}
            help={`Enables the Ask AI page.${settings.aiSemanticSearch ? ' Also stores a search fingerprint of each day so questions find the right days.' : ''}`} />
          {status && on && (
            <div className={styles.stat}>
              <div><b>{status.processed.toLocaleString()}</b> of {status.entries.toLocaleString()} days processed</div>
              {status.failed > 0 && <div><b>{status.failed}</b> couldn't be processed yet</div>}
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
