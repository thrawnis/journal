import { useState } from 'react';
import { settingsApi } from '../../api/journal';
import { errorMessage } from '../../api/client';
import type { Settings } from '../../api/types';
import { useAuth } from '../../contexts/auth';

/** Saves settings as they're changed (no Save button), showing the server's answer. */
export function useSettingsUpdate() {
  const { settings, setSettings } = useAuth();
  const [error, setError] = useState<string>();
  const [saving, setSaving] = useState(false);
  const update = async (patch: Parameters<typeof settingsApi.update>[0]): Promise<Settings | null> => {
    setSaving(true); setError(undefined);
    try {
      const s = await settingsApi.update(patch);
      setSettings(s);
      return s;
    } catch (err) {
      setError(errorMessage(err, "That setting couldn't be saved."));
      return null;
    } finally { setSaving(false); }
  };
  return { settings, update, error, saving };
}
