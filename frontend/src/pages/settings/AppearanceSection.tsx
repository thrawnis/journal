import { useMemo, useState } from 'react';
import { detectTimeZone, timeZones } from '../../utils/dates';
import { getEditorMode, setEditorMode } from '../../utils/preferences';
import { useSettingsUpdate } from './useSettingsUpdate';
import Toggle from './Toggle';
import styles from './Settings.module.css';

export default function AppearanceSection() {
  const { settings, update, error } = useSettingsUpdate();
  const [mode, setMode] = useState(getEditorMode);
  const zones = useMemo(() => timeZones(), []);
  const detected = detectTimeZone();
  if (!settings) return null;
  const tz = settings.timeZoneId ?? '';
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
          <label className="label" htmlFor="week">Weeks start on</label>
          <select id="week" className="select" value={settings.weekStartsOn} onChange={e => void update({ weekStartsOn: Number(e.target.value) })}>
            <option value={0}>Sunday</option>
            <option value={1}>Monday</option>
          </select>
        </div>
        <div>
          <label className="label" htmlFor="tz">Time zone</label>
          <select id="tz" className="select" value={tz} onChange={e => void update({ timeZoneId: e.target.value })}>
            {!tz && <option value="">This device's ({detected})</option>}
            {zones.map(z => <option key={z} value={z}>{z}{z === detected ? ' (this device)' : ''}</option>)}
          </select>
          <p className="hint">Decides when "today" starts.</p>
        </div>
        <div>
          <label className="label" htmlFor="mode">Editor on this device</label>
          <select id="mode" className="select" value={mode} onChange={e => { const m = e.target.value === 'markdown' ? 'markdown' : 'rich'; setMode(m); setEditorMode(m); }}>
            <option value="rich">Formatted (bold, lists… as you type)</option>
            <option value="markdown">Markdown text</option>
          </select>
        </div>
      </div>
      <Toggle id="mood" label="Rate each day" checked={settings.moodEnabled}
        help="Give each day a score from 1 (awful) to 5 (great). Ratings are encrypted, colour the calendar, and can be searched."
        onChange={v => void update({ moodEnabled: v })} />
      {error && <p className="error-text" role="alert">{error}</p>}
    </section>
  );
}
