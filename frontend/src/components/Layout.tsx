import { NavLink, Outlet, useLocation } from 'react-router-dom';
import { Suspense, useEffect } from 'react';
import InstallHint from './InstallHint';
import { installPrivacyCover } from '../utils/pwa';
import Icon from './Icon';
import UserMenu from './UserMenu';
import BlurAgain from './BlurAgain';
import styles from './Layout.module.css';

const items = [
  { to: '/', label: 'Journal', icon: 'journal', end: true },
  { to: '/search', label: 'Search', icon: 'search' },
  { to: '/ask', label: 'Ask AI', icon: 'ask' },
  { to: '/settings', label: 'Settings', icon: 'settings' },
];

/** App frame: a top bar on wide screens, a bottom tab bar (thumb reach) on phones. */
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
          <nav className={styles.topNav} aria-label="Main">
            {items.map(i => (
              <NavLink key={i.to} to={i.to} end={i.end} className={({ isActive }) => `${styles.topLink} ${isActive ? styles.active : ''}`}>
                <Icon name={i.icon} size={18} /> {i.label}
              </NavLink>
            ))}
          </nav>
          <BlurAgain />
          <UserMenu />
        </div>
      </header>
      <main id="main" className={styles.main} tabIndex={-1}>
        <InstallHint />
        <Suspense fallback={<p className="muted" style={{ textAlign: 'center' }}><span className="spinner" /></p>}><Outlet /></Suspense>
      </main>
      <nav className={styles.tabbar} aria-label="Main">
        {items.map(i => (
          <NavLink key={i.to} to={i.to} end={i.end} className={({ isActive }) => `${styles.tab} ${isActive ? styles.active : ''}`}>
            <Icon name={i.icon} size={22} />
            <span>{i.label}</span>
          </NavLink>
        ))}
      </nav>
    </div>
  );
}
