import { useEffect } from 'react';
import { Link, NavLink, Navigate, useLocation, useNavigate, useParams } from 'react-router-dom';
import { usePageTitle } from '../../hooks/usePageTitle';
import Icon from '../../components/Icon';
import AppearanceSection from './AppearanceSection';
import AiSection from './AiSection';
import RemindersSection from './RemindersSection';
import TransferSection from './TransferSection';
import TagsSection from './TagsSection';
import JournalsSection from './JournalsSection';
import TemplatesSection from './TemplatesSection';
import SecuritySection from './SecuritySection';
import ProfileSection from './ProfileSection';
import { SETTINGS_LINKS, SETTINGS_SCREENS } from './screens';
import styles from './Settings.module.css';

const SCREENS: Record<string, () => React.ReactElement> = {
  profile: () => <ProfileSection />,
  appearance: () => <AppearanceSection />,
  reminders: () => <RemindersSection />,
  ai: () => <AiSection />,
  transfer: () => <TransferSection />,
  templates: () => <TemplatesSection />,
  journals: () => <JournalsSection />,
  tags: () => <TagsSection />,
  security: () => <SecuritySection />,
};

/** `/settings`: the list of settings screens. Old `/settings#ai`-style links go to their screen. */
export function SettingsHome() {
  usePageTitle('Journal');
  const { hash } = useLocation();
  const navigate = useNavigate();
  const old = hash ? SETTINGS_SCREENS.find(s => s.hash === hash.slice(1) || s.id === hash.slice(1)) : undefined;
  useEffect(() => { if (old) navigate(`/settings/${old.id}`, { replace: true }); }, [old, navigate]);
  if (old) return null;
  return (
    <div className={styles.home}>
      <h1 className={styles.title}>Settings</h1>
      <ul className={styles.menu}>
        {SETTINGS_SCREENS.map(s => (
          <li key={s.id}>
            <Link to={`/settings/${s.id}`} className={`card ${styles.menuItem}`}>
              <Icon name={s.icon} size={22} />
              <span className={styles.menuText}><strong>{s.title}</strong><span>{s.blurb}</span></span>
              <Icon name="forward" size={18} />
            </Link>
          </li>
        ))}
      </ul>
      <ul className={styles.menu}>
        {SETTINGS_LINKS.map(l => (
          <li key={l.to}>
            <Link to={l.to} className={`card ${styles.menuItem}`}>
              <Icon name={l.icon} size={22} />
              <span className={styles.menuText}><strong>{l.title}</strong><span>{l.blurb}</span></span>
              <Icon name="forward" size={18} />
            </Link>
          </li>
        ))}
      </ul>
    </div>
  );
}

/** `/settings/:screen`: one screen, with the other screens beside it on wide windows. */
export function SettingsScreen() {
  usePageTitle('Journal');
  const { screen = '' } = useParams();
  const info = SETTINGS_SCREENS.find(s => s.id === screen);
  const render = SCREENS[screen];
  if (!info || !render) return <Navigate to="/settings" replace />;
  return (
    <div className={styles.layout}>
      <nav className={styles.side} aria-label="Settings">
        <Link to="/settings" className={styles.sideTitle}>Settings</Link>
        {SETTINGS_SCREENS.map(s => (
          <NavLink key={s.id} to={`/settings/${s.id}`} className={({ isActive }) => `${styles.sideLink} ${isActive ? styles.sideActive : ''}`}>
            <Icon name={s.icon} size={18} /> {s.title}
          </NavLink>
        ))}
        <hr className={styles.sideRule} />
        {SETTINGS_LINKS.map(l => (
          <Link key={l.to} to={l.to} className={styles.sideLink}><Icon name={l.icon} size={18} /> {l.title}</Link>
        ))}
      </nav>
      <div className={styles.content}>
        <p className={styles.back}><Link to="/settings"><Icon name="back" size={16} /> Settings</Link></p>
        <h1 className="sr-only">{info.title}</h1>
        {render()}
      </div>
    </div>
  );
}
