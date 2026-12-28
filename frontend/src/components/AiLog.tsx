import { useCallback, useEffect, useState } from 'react';
import { adminApi } from '../api/journal';
import { errorMessage } from '../api/client';
import type { AiLog as Log, AiLogEntry } from '../api/types';
import { dateTime, timeAgo } from '../utils/dates';
import Icon from './Icon';
import styles from './AiLog.module.css';

const KINDS: Record<AiLogEntry['kind'], string> = { text: 'Text', embedding: 'Meaning search', speech: 'Speech to text' };
const STATES: Record<AiLogEntry['state'], string> = { running: 'Running', ok: 'Worked', failed: 'Failed', retried: 'Sent again', stopped: 'Stopped' };
const FEW = 10;

const seconds = (ms: number) => (ms < 1000 ? `${ms} ms` : ms < 60_000 ? `${(ms / 1000).toFixed(1)} s` : `${Math.floor(ms / 60_000)} min ${Math.round((ms % 60_000) / 1000)} s`);

/** The admin page's list of the last AI requests: whether the AI server works, with nothing about anyone's writing. `version`: read again when it changes. */
export default function AiLog({ version }: { version: number }) {
  const [log, setLog] = useState<Log | null>(null);
  const [error, setError] = useState<string>();
  const [all, setAll] = useState(false);
  const [onlyFailed, setOnlyFailed] = useState(false);

  const load = useCallback(() => {
    adminApi.aiLog().then(l => { setLog(l); setError(undefined); }).catch(err => setError(errorMessage(err, "The AI requests couldn't be loaded.")));
  }, []);
  useEffect(load, [load, version]);

  const entries = (log?.entries ?? []).filter(e => !onlyFailed || e.state === 'failed');
  const shown = all ? entries : entries.slice(0, FEW);
  const worked = log?.entries.filter(e => e.state === 'ok') ?? [];
  return (
    <section className={`card ${styles.card}`} aria-labelledby="ad-ai">
      <div className={styles.head}>
        <h2 id="ad-ai">AI requests</h2>
        <button type="button" className="btn btn-small" onClick={load}>Refresh</button>
      </div>
      <p className="hint">The last requests this app sent to the AI server. No names, and none of what was sent or answered.</p>
      {error && <p className="error-text" role="alert">{error}</p>}
      {log && (
        <>
          <p className={styles.sum}>
            {log.ok + log.failed === 0 ? 'Nothing has finished' : <><strong>{log.ok.toLocaleString()} worked, {log.failed.toLocaleString()} failed</strong></>} since the app started ({dateTime(log.since)}).
            {worked.length > 0 && <> The last one that worked was {timeAgo(worked[0].at)}; they take {seconds(Math.round(worked.reduce((n, e) => n + e.ms, 0) / worked.length))} on average.</>}
          </p>
          {log.entries.length > 0 && (
            <label className={styles.only}><input type="checkbox" checked={onlyFailed} onChange={e => setOnlyFailed(e.target.checked)} /> Only show failed ones</label>
          )}
          {onlyFailed && entries.length === 0 && <p className="muted">None of the last {log.entries.length} failed.</p>}
          {shown.length > 0 && (
            <ul className={styles.list}>
              {shown.map(e => (
                <li key={e.id} data-state={e.state}>
                  <span className={styles.state}><Icon name={e.state === 'ok' ? 'check' : e.state === 'failed' ? 'warn' : 'clock'} size={15} /> {STATES[e.state]}</span>
                  <span className={styles.what}>
                    {KINDS[e.kind]} <span className="muted">{e.model}</span>
                    {e.problem && <span className={styles.problem}>{e.problem}</span>}
                  </span>
                  <span className={styles.facts}>
                    {seconds(e.ms)}
                    {e.tokensIn !== null && <> · {e.tokensIn.toLocaleString()} tokens in{e.tokensOut !== null && `, ${e.tokensOut.toLocaleString()} out`}</>}
                    {' · '}<time dateTime={e.at} title={dateTime(e.at)}>{timeAgo(e.at)}</time>
                  </span>
                </li>
              ))}
            </ul>
          )}
          {entries.length > FEW && (
            <button type="button" className="btn btn-small btn-ghost" onClick={() => setAll(a => !a)}>{all ? 'Show fewer' : `Show all ${entries.length}`}</button>
          )}
        </>
      )}
    </section>
  );
}
