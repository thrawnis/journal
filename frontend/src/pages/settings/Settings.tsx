import { useEffect } from 'react';
import { Link, useLocation } from 'react-router-dom';
import { usePageTitle } from '../../hooks/usePageTitle';
import AppearanceSection from './AppearanceSection';
import AiSection from './AiSection';
import RemindersSection from './RemindersSection';
import TransferSection from './TransferSection';
import TagsSection from './TagsSection';
import SecuritySection from './SecuritySection';
import AccountSection from './AccountSection';
import styles from './Settings.module.css';

const sections = [
  ['appearance', 'Appearance'], ['reminders', 'Reminders'], ['ai', 'AI'], ['transfer', 'Import & export'], ['tags', 'Tags'], ['security', 'Security'], ['account', 'Account'],
] as const;

export default function Settings() {
  usePageTitle('Journal');
  const { hash } = useLocation();
  useEffect(() => {
    if (hash) setTimeout(() => document.getElementById(hash.slice(1))?.scrollIntoView({ block: 'start' }), 50);
  }, [hash]);
  return (
    <div className={styles.page}>
      <h1 className={styles.title}>Settings</h1>
      <nav className={styles.jump} aria-label="Settings sections">
        {sections.map(([id, label]) => <a key={id} href={`#${id}`}>{label}</a>)}
        <Link to="/trash">Trash</Link>
        <Link to="/whats-new">What's new</Link>
      </nav>
      <AppearanceSection />
      <RemindersSection />
      <AiSection />
      <TransferSection />
      <TagsSection />
      <SecuritySection />
      <AccountSection />
    </div>
  );
}
