import styles from './Settings.module.css';

/** A labelled on/off switch with help text. */
export default function Toggle({ id, label, help, checked, disabled, onChange }: { id: string; label: string; help: string; checked: boolean; disabled?: boolean; onChange: (v: boolean) => void }) {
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
