import { useEffect, useState } from 'react';
import { useAuth } from '../contexts/auth';
import { todayIn } from '../utils/dates';

/** Today's date in the user's time zone; rolls over at midnight while the page is open. */
export function useToday(): string {
  const { settings } = useAuth();
  const [, setTick] = useState(0);
  useEffect(() => {
    const id = setInterval(() => setTick(t => t + 1), 60_000);
    return () => clearInterval(id);
  }, []);
  return todayIn(settings?.timeZoneId);
}
