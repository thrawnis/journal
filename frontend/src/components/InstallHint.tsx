import { useState } from 'react';
import { dismissInstallHint, shouldShowInstallHint } from '../utils/pwa';
import Icon from './Icon';
import styles from './Pwa.module.css';

/** In Safari on an iPhone or iPad: how to add the journal to the home screen, until dismissed. */
export default function InstallHint() {
  const [show, setShow] = useState(shouldShowInstallHint);
  if (!show) return null;
  return (
    <aside className={styles.hint} aria-label="Add to Home Screen">
      <p>
        <strong>Use Journal like an app:</strong> tap <ShareGlyph /> Share, then <strong>Add to Home Screen</strong>.
      </p>
      <button type="button" className={styles.dismiss} aria-label="Don't show this again" onClick={() => { dismissInstallHint(); setShow(false); }}>
        <Icon name="close" size={18} />
      </button>
    </aside>
  );
}

function ShareGlyph() {
  return (
    <svg className={styles.glyph} viewBox="0 0 24 24" width="16" height="16" aria-hidden="true" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
      <path d="M12 15V3M8 7l4-4 4 4" /><path d="M6 11H5a1 1 0 0 0-1 1v8a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-8a1 1 0 0 0-1-1h-1" />
    </svg>
  );
}
