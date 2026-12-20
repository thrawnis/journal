import { NavLink, Outlet, useLocation } from 'react-router-dom';
import { Suspense, useEffect } from 'react';
import InstallHint from './InstallHint';
import { installPrivacyCover } from '../utils/pwa';
import Icon from './Icon';
import UserMenu from './UserMenu';
import BlurAgain from './BlurAgain';
import NewEntryButton from './NewEntryButton';
import styles from './Layout.module.css';

// Phones: a bottom tab bar (thumb reach), with Journal and Search in it.
const tabs = [
  { to: '/', label: 'Journal', icon: 'journal', end: true },
  { to: '/search', label: 'Search', icon: 'search' },
  { to: '/ask', label: 'Ask AI', icon: 'ask' },
  { to: '/settings', label: 'Settings', icon: 'settings' },
];
// Wider screens: the name of the app leads home, and the rest are icons at the right (Settings is in the account menu).
const icons = [
  { to: '/ask', label: 'Ask AI', icon: 'ask' },
  { to: '/search', label: 'Search', icon: 'search' },
];

/** App frame: a top bar of icons on wide screens; on phones, the account menu and "+" up top and a bottom tab bar (thumb reach). */
export default function Layout() {
  const { pathname } = useLocation();
  useEffect(() => { if (!pathname.startsWith('/day/')) window.scrollTo({ top: 0 }); }, [pathname]);
  useEffect(installPrivacyCover, []);

  return (
    <div className={styles.shell}>
      <a href="#main" className={styles.skip}>Skip to content</a>
      <header className={styles.top}>
        <div className={styles.topInner}>
          <NavLink to="/" className={styles.brand} aria-label="Journal home">
            <img src="/icon.svg" alt="" width={28} height={28} />
            <span>Journal</span>
          </NavLink>
          <div className={styles.actions}>
            <BlurAgain />
            {icons.map(i => (
              <NavLink key={i.to} to={i.to} className={({ isActive }) => `${styles.iconBtn} ${styles.wideOnly} ${isActive ? styles.active : ''}`} aria-label={i.label} title={i.label}>
                <Icon name={i.icon} size={20} />
              </NavLink>
            ))}
            <NewEntryButton className={styles.iconBtn} />
          </div>
          <div className={styles.account}><UserMenu /></div>
        </div>
      </header>
      <main id="main" className={styles.main} tabIndex={-1}>
        <InstallHint />
        <Suspense fallback={<p className="muted" style={{ textAlign: 'center' }}><span className="spinner" /></p>}><Outlet /></Suspense>
      </main>
      <nav className={styles.tabbar} aria-label="Main">
        {tabs.map(i => (
          <NavLink key={i.to} to={i.to} end={i.end} className={({ isActive }) => `${styles.tab} ${isActive ? styles.active : ''}`}>
            <Icon name={i.icon} size={22} />
            <span>{i.label}</span>
          </NavLink>
        ))}
      </nav>
    </div>
  );
}
