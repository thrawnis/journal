import { appUpdate, useUpdateAvailable } from '../utils/pwa';
import { alertDialog } from '../utils/dialogs';
import styles from './Pwa.module.css';

/** A new version was deployed and is ready: reload when the person chooses (never on its own, so nothing is lost). */
export default function UpdatePrompt() {
  const available = useUpdateAvailable();
  if (!available) return null;
  const reload = async () => {
    if (!(await appUpdate.apply())) await alertDialog("Your latest changes couldn't be saved yet, so the app wasn't reloaded. Try again in a moment.");
  };
  return (
    <div className={styles.update} role="status">
      <span>A new version is ready.</span>
      <button type="button" className="btn btn-small btn-primary" onClick={() => void reload()}>Reload</button>
    </div>
  );
}
