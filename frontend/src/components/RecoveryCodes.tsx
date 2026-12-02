import { useState } from 'react';
import { downloadBlob } from '../utils/download';

/** Shows new recovery codes once, with copy / download, and asks the person to confirm they kept them. */
export default function RecoveryCodes({ codes, onDone, doneLabel = 'Continue' }: { codes: string[]; onDone: () => void; doneLabel?: string }) {
  const [saved, setSaved] = useState(false);
  const [copied, setCopied] = useState(false);
  const text = `Journal recovery codes\n\nEach code signs you in once if you lose your passkey or authenticator.\n\n${codes.join('\n')}\n`;
  return (
    <div>
      <p>Keep these recovery codes somewhere safe, like a password manager. Each one works once, if you can't use your passkey or authenticator app. <strong>They won't be shown again.</strong></p>
      <ul aria-label="Recovery codes" style={{ columns: 2, fontFamily: 'var(--mono)', fontSize: '1rem', listStyle: 'none', padding: '12px 16px', background: 'var(--surface-2)', borderRadius: 8 }}>
        {codes.map(c => <li key={c} style={{ padding: '2px 0' }}>{c}</li>)}
      </ul>
      <div className="row">
        <button type="button" className="btn btn-small" onClick={async () => { try { await navigator.clipboard.writeText(text); setCopied(true); } catch { /* not allowed */ } }}>{copied ? 'Copied' : 'Copy'}</button>
        <button type="button" className="btn btn-small" onClick={() => downloadBlob(new Blob([text], { type: 'text/plain' }), 'journal-recovery-codes.txt')}>Download</button>
      </div>
      <label className="check" style={{ marginTop: 12 }}>
        <input type="checkbox" checked={saved} onChange={e => setSaved(e.target.checked)} />
        <span>I've saved these codes</span>
      </label>
      <button type="button" className="btn btn-primary btn-block" style={{ marginTop: 8 }} disabled={!saved} onClick={onDone}>{doneLabel}</button>
    </div>
  );
}
