import { useCallback, useSyncExternalStore } from 'react';

/** Whether a CSS media query matches, kept up to date (false where matchMedia isn't available). */
export function useMediaQuery(query: string): boolean {
  const subscribe = useCallback((onChange: () => void) => {
    const m = typeof window.matchMedia === 'function' ? window.matchMedia(query) : null;
    m?.addEventListener?.('change', onChange);
    return () => m?.removeEventListener?.('change', onChange);
  }, [query]);
  return useSyncExternalStore(subscribe, () => typeof window.matchMedia === 'function' && window.matchMedia(query).matches, () => false);
}
