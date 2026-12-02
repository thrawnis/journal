import type { ReactNode } from 'react';
import styles from './Auth.module.css';

export default function AuthShell({ title, subtitle, children }: { title: string; subtitle?: string; children: ReactNode }) {
  return (
    <div className={styles.page}>
      <main className={`card ${styles.panel}`}>
        <div className={styles.brand}>
          <img src="/icon.svg" alt="" width={36} height={36} />
          <h1>{title}</h1>
        </div>
        {subtitle && <p className={styles.sub}>{subtitle}</p>}
        {children}
      </main>
    </div>
  );
}
