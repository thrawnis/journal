import { useState, useSyncExternalStore } from 'react';
import { useLocation, useNavigate, useSearchParams } from 'react-router-dom';
import { useToday } from '../hooks/useToday';
import { tagStore } from '../utils/tagStore';
import { isJournal } from '../utils/journals';
import { parseFilter } from '../utils/feedFilter';
import { entryPath } from '../utils/period';
import PeriodDialog from './PeriodDialog';
import Icon from './Icon';

/**
 * The top bar's "+": makes a new entry from any page, then opens it ready to
 * write. A day that's already written opens instead. On the journal, a new entry goes in the journal being viewed (in a
 * day already written, as a new part under its hashtag).
 */
export default function NewEntryButton({ className }: { className?: string }) {
  const [open, setOpen] = useState(false);
  const today = useToday();
  const navigate = useNavigate();
  const { pathname } = useLocation();
  const [params] = useSearchParams();
  const tags = useSyncExternalStore(tagStore.subscribe, tagStore.get);
  const viewing = pathname === '/' ? parseFilter(params).journal : undefined;
  const journal = viewing === undefined ? undefined : tags.find(t => t.id === viewing && isJournal(t));

  return (
    <>
      <button type="button" className={className} onClick={() => setOpen(true)} aria-label="New entry" title="New entry">
        <Icon name="plus" size={20} />
      </button>
      {open && (
        <PeriodDialog defaultDate={today} journal={journal} onClose={() => setOpen(false)}
          onSaved={(e, start) => {
            setOpen(false);
            const part = start?.journal && !start.journal.private ? `&part=${start.journal.id}` : '';
            navigate(`${e.precision === 'day' ? `/day/${e.date}?edit=${e.id}` : `${entryPath(e)}?edit=1`}${part}`);
          }} />
      )}
    </>
  );
}
