import { useEffect } from 'react';

/**
 * The tab title is always "Journal": page-specific titles (dates, search
 * words, tags) would leak into browser history, tab sync and screen shares.
 */
export function usePageTitle(_title: string) {
  void _title;
  useEffect(() => { document.title = 'Journal'; }, []);
}
