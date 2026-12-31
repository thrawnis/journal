import { Link } from 'react-router-dom';
import { WHATS_NEW } from '../whatsNew';
import { longDate } from '../utils/dates';
import { usePageTitle } from '../hooks/usePageTitle';

export default function WhatsNew() {
  usePageTitle('Journal');
  return (
    <div style={{ maxWidth: 'var(--content-width)', margin: '0 auto' }}>
      <Link to="/settings" className="back-link">← Settings</Link>
      <h1 style={{ fontSize: '1.375rem' }}>What's new</h1>
      {WHATS_NEW.map(e => (
        <section key={e.date} className="card" style={{ padding: '16px 20px', marginBottom: 16 }}>
          <h2 style={{ fontSize: '1rem', margin: '0 0 8px' }}>{longDate(e.date)}</h2>
          <ul style={{ margin: 0, paddingLeft: '1.2em', display: 'flex', flexDirection: 'column', gap: 8 }}>
            {e.items.map((it, i) => <li key={i}>{it}</li>)}
          </ul>
        </section>
      ))}
    </div>
  );
}
