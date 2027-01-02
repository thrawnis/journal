import { useEffect, useRef, useSyncExternalStore } from 'react';
import { Link, useLocation } from 'react-router-dom';
import type { Entry } from '../api/types';
import { entryName, feedPath } from '../utils/period';
import { privateJournalOf } from '../utils/privateEntry';
import { privateJournals } from '../utils/privateJournals';
import MarkdownView from './MarkdownView';
import Modal from './Modal';
import PhotoGallery from './PhotoGallery';

/**
 * A past entry to read without leaving the page ("On this day"): its text and photos, and a button that opens the journal
 * at that day. Only for reading. Blurred writing stays blurred until the person confirms it's them, as everywhere.
 */
export default function EntryPreview({ entry, onClose }: { entry: Entry; onClose: () => void }) {
  // The button, or a [[link]] in the text, may lead somewhere on the same page: the dialog goes either way.
  const { key } = useLocation();
  const openedAt = useRef(key);
  useEffect(() => { if (key !== openedAt.current) onClose(); }, [key, onClose]);
  // Private journals were hidden again: so is this.
  const privacy = useSyncExternalStore(privateJournals.subscribe, privateJournals.version);
  const openedUnder = useRef(privacy);
  const secret = !!privateJournalOf(entry);
  useEffect(() => { if (secret && privacy !== openedUnder.current) onClose(); }, [secret, privacy, onClose]);

  return (
    <Modal title={entryName(entry)} onClose={onClose} wide
      footer={<Link to={feedPath(entry)} className="btn btn-primary">Go to this day</Link>}>
      <MarkdownView markdown={entry.content} blurred={entry.blurred} />
      <PhotoGallery entry={entry} blurred={entry.blurred} />
    </Modal>
  );
}
