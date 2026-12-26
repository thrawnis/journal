import { useEffect, useRef, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import Icon from './Icon';
import styles from './Modal.module.css';

/**
 * A dialog panel: full screen on phones, centered on larger screens. Escape or the × closes it.
 * It's drawn in the app's #dialogs element (in App's Root), not where it's used: an ancestor with a transform or
 * backdrop-filter, like the top bar, would otherwise place it against itself instead of the screen.
 */
export default function Modal({ title, onClose, children, footer, wide }: {
  title: string; onClose: () => void; children: ReactNode; footer?: ReactNode; wide?: boolean;
}) {
  const ref = useRef<HTMLDivElement>(null);
  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    ref.current?.focus();
    const prev = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => { document.body.style.overflow = prev; before?.focus?.(); };
  }, []);
  const dialog = (
    <div className={styles.overlay} onMouseDown={e => { if (e.target === e.currentTarget) onClose(); }}
      onKeyDown={e => { if (e.key === 'Escape') { e.stopPropagation(); onClose(); } }}>
      <div ref={ref} className={`${styles.panel} ${wide ? styles.wide : ''}`} role="dialog" aria-modal="true" aria-label={title} tabIndex={-1}>
        <header className={styles.head}>
          <h2 className={styles.title}>{title}</h2>
          <button type="button" className={styles.close} onClick={onClose} aria-label="Close"><Icon name="close" /></button>
        </header>
        <div className={styles.body}>{children}</div>
        {footer && <footer className={styles.foot}>{footer}</footer>}
      </div>
    </div>
  );
  const host = document.getElementById('dialogs');
  return host ? createPortal(dialog, host) : dialog;
}
