import { useEffect } from 'react';
import { useBlocker } from 'react-router-dom';
import { confirmDialog } from '../utils/dialogs';

const MSG = 'You have unsaved changes. Leave anyway?';

let dirtyForms = 0;
/** Whether any form on the page has changes that would be lost by a reload. */
export const anyDirtyForm = () => dirtyForms > 0;

export function useUnsavedChanges(isDirty: boolean) {
  useEffect(() => {
    if (!isDirty) return;
    dirtyForms++;
    return () => { dirtyForms--; };
  }, [isDirty]);

  // Block in-app navigation (sidebar links, back button, navigate() calls)
  const blocker = useBlocker(isDirty);

  useEffect(() => {
    if (blocker.state !== 'blocked') return;
    void confirmDialog(MSG, { confirmLabel: 'Leave', cancelLabel: 'Stay', danger: true })
      .then(ok => { if (ok) blocker.proceed?.(); else blocker.reset?.(); });
  }, [blocker]);

  // Block browser refresh / tab close (browsers only allow their own dialog here)
  useEffect(() => {
    if (!isDirty) return;
    const handler = (e: BeforeUnloadEvent) => { e.preventDefault(); };
    window.addEventListener('beforeunload', handler);
    return () => window.removeEventListener('beforeunload', handler);
  }, [isDirty]);
}
