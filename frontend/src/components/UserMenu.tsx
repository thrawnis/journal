import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useAuth } from '../contexts/auth';
import Icon from './Icon';
import styles from './UserMenu.module.css';

/** The signed-in name in the top bar: opens a menu with the profile, settings and signing out. */
export default function UserMenu() {
  const { userName, role, signOut } = useAuth();
  const navigate = useNavigate();
  const [open, setOpen] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    if (!open) return;
    wrap.current?.querySelector<HTMLElement>('[role=menuitem]')?.focus();
    const outside = (e: MouseEvent) => { if (!wrap.current?.contains(e.target as Node)) setOpen(false); };
    const keys = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { setOpen(false); button.current?.focus(); return; }
      if (e.key !== 'ArrowDown' && e.key !== 'ArrowUp') return;
      const items = [...(wrap.current?.querySelectorAll<HTMLElement>('[role=menuitem]') ?? [])];
      const at = items.indexOf(document.activeElement as HTMLElement);
      items[(at + (e.key === 'ArrowDown' ? 1 : items.length - 1)) % items.length]?.focus();
      e.preventDefault();
    };
    document.addEventListener('mousedown', outside);
    document.addEventListener('keydown', keys);
    return () => { document.removeEventListener('mousedown', outside); document.removeEventListener('keydown', keys); };
  }, [open]);

  const go = (to: string) => { setOpen(false); navigate(to); };
  const initial = (userName ?? '?').trim().charAt(0).toUpperCase() || '?';

  return (
    <div className={styles.wrap} ref={wrap}>
      <button ref={button} type="button" className={styles.button} aria-haspopup="menu" aria-expanded={open}
        aria-label={`Account menu for ${userName ?? 'you'}`} onClick={() => setOpen(o => !o)}>
        <span className={styles.avatar} aria-hidden="true">{initial}</span>
        <span className={styles.name}>{userName}</span>
      </button>
      {open && (
        <div className={styles.menu} role="menu" aria-label="Account">
          <p className={styles.who}>Signed in as <strong>{userName}</strong></p>
          <button role="menuitem" type="button" onClick={() => go('/settings/profile')}><Icon name="user" size={18} /> Profile</button>
          <button role="menuitem" type="button" onClick={() => go('/review')}><Icon name="chart" size={18} /> Review</button>
          <button role="menuitem" type="button" onClick={() => go('/settings')}><Icon name="settings" size={18} /> Settings</button>
          {role === 'Admin' && <button role="menuitem" type="button" onClick={() => go('/admin')}><Icon name="shield" size={18} /> Admin</button>}
          <button role="menuitem" type="button" onClick={() => { setOpen(false); void signOut(); }}><Icon name="logout" size={18} /> Sign out</button>
        </div>
      )}
    </div>
  );
}
