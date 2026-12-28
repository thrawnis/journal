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

const DEFAULT_SCREEN = 'appearance';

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

/** `/settings` opens the first screen after the profile (which has its own place in the account menu). Old `/settings#ai`-style links go to their screen. */
export function SettingsHome() {
  const hash = useLocation().hash.slice(1);
  const old = hash ? SETTINGS_SCREENS.find(s => s.hash === hash || s.id === hash) : undefined;
  return <Navigate to={`/settings/${old?.id ?? DEFAULT_SCREEN}`} replace />;
}

/** `/settings/:screen`: one screen, with the others beside it (wide windows) or in a picker above it (narrow ones). */
export function SettingsScreen() {
  usePageTitle('Journal');
  const { screen = '' } = useParams();
  const navigate = useNavigate();
  const info = SETTINGS_SCREENS.find(s => s.id === screen);
  const render = SCREENS[screen];
  if (!info || !render) return <Navigate to="/settings" replace />;
  return (
    <div className={styles.layout}>
      <nav className={styles.side} aria-label="Settings">
        <span className={styles.sideTitle}>Settings</span>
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
        <label className={styles.picker}>
          <span>Settings</span>
          <select className="input" value={`/settings/${screen}`} onChange={e => navigate(e.target.value)}>
            {SETTINGS_SCREENS.map(s => <option key={s.id} value={`/settings/${s.id}`}>{s.title}</option>)}
            <optgroup label="More">
              {SETTINGS_LINKS.map(l => <option key={l.to} value={l.to}>{l.title}</option>)}
            </optgroup>
          </select>
        </label>
        <h1 className="sr-only">{info.title}</h1>
        {render()}
      </div>
    </div>
  );
}
