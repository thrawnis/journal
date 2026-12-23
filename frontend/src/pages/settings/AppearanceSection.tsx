import { useState } from 'react';
import { getEditorMode, setEditorMode } from '../../utils/preferences';
import { useSettingsUpdate } from './useSettingsUpdate';
import Toggle from './Toggle';
import { DAYS_PER_WEEK, WORDS_PER_DAY } from '../../utils/goals';
import styles from './Settings.module.css';

export default function AppearanceSection() {
  const { settings, update, error } = useSettingsUpdate();
  const [mode, setMode] = useState(getEditorMode);
  if (!settings) return null;
  return (
    <section id="appearance" className={`card ${styles.section}`}>
      <h2>Appearance & writing</h2>
      <p className={styles.lead}>Saved to your account, so every device you use looks the same.</p>
      <div className={styles.grid}>
        <div>
          <label className="label" htmlFor="theme">Theme</label>
          <select id="theme" className="select" value={settings.theme} onChange={e => void update({ theme: e.target.value as typeof settings.theme })}>
            <option value="system">Match this device</option>
            <option value="light">Light</option>
            <option value="dark">Dark</option>
          </select>
        </div>
        <div>
          <label className="label" htmlFor="font">Text size</label>
          <select id="font" className="select" value={settings.fontSize} onChange={e => void update({ fontSize: e.target.value as typeof settings.fontSize })}>
            <option value="small">Small</option>
            <option value="medium">Medium</option>
            <option value="large">Large</option>
            <option value="xlarge">Extra large</option>
          </select>
        </div>
        <div>
          <label className="label" htmlFor="width">Page width</label>
          <select id="width" className="select" value={settings.pageWidth ?? 'normal'} onChange={e => void update({ pageWidth: e.target.value as typeof settings.pageWidth })}>
            <option value="normal">Normal</option>
            <option value="wide">Wide</option>
            <option value="wider">Extra wide</option>
            <option value="full">Full width</option>
          </select>
          <p className="hint">How wide your journal can grow on a large screen. Phones and small windows always use the whole width.</p>
        </div>
        <div>
          <label className="label" htmlFor="mode">Editor on this device</label>
          <select id="mode" className="select" value={mode} onChange={e => { const m = e.target.value === 'markdown' ? 'markdown' : 'rich'; setMode(m); setEditorMode(m); }}>
            <option value="rich">Formatted (bold, lists… as you type)</option>
            <option value="markdown">Markdown text</option>
          </select>
        </div>
      </div>
      <h3>Writing goals</h3>
      <p className="hint" style={{ marginTop: 0 }}>Optional. Your progress shows at the top of your journal, and in a row of weeks or days when you keep it up.</p>
      <div className={styles.grid}>
        <div>
          <label className="label" htmlFor="goal-days">Days a week</label>
          <select id="goal-days" className="select" value={settings.goalDaysPerWeek ?? 0} onChange={e => void update({ goalDaysPerWeek: Number(e.target.value) })}>
            {DAYS_PER_WEEK.map(n => <option key={n} value={n}>{n === 0 ? 'No goal' : n === 7 ? 'Every day' : `${n} ${n === 1 ? 'day' : 'days'} a week`}</option>)}
          </select>
        </div>
        <div>
          <label className="label" htmlFor="goal-words">Words a day</label>
          <select id="goal-words" className="select" value={settings.goalWordsPerDay ?? 0} onChange={e => void update({ goalWordsPerDay: Number(e.target.value) })}>
            {[...new Set([...WORDS_PER_DAY, settings.goalWordsPerDay ?? 0])].sort((a, b) => a - b).map(n => <option key={n} value={n}>{n === 0 ? 'No goal' : `${n.toLocaleString()} words`}</option>)}
          </select>
        </div>
      </div>
      <Toggle id="mood" label="Rate each day" checked={settings.moodEnabled}
        help="Give each day a score from 1 (awful) to 5 (great). Ratings are encrypted, color the calendar, and can be searched."
        onChange={v => void update({ moodEnabled: v })} />
      {error && <p className="error-text" role="alert">{error}</p>}
    </section>
  );
}
