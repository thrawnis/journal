import { useEffect, useRef, useState } from 'react';
import { EditorContent, useEditor, useEditorState } from '@tiptap/react';
import type { Editor as TiptapEditor } from '@tiptap/core';
import { Selection } from '@tiptap/pm/state';
import { editorExtensions, richEditorKeeps } from './editorExtensions';
import { alertDialog, promptDialog } from '../utils/dialogs';
import { hasMarks, wrapInMarks } from '../utils/blurText';
import { joinDictated, type DictationMode } from '../utils/dictation';
import Dictate from './Dictate';
import Icon from './Icon';
import styles from './Editor.module.css';

export type EditorMode = 'rich' | 'markdown';

interface Props {
  initial: string;
  onChange: (markdown: string) => void;
  onBlur?: () => void;
  autoFocus?: boolean;
  placeholder?: string;
  mode: EditorMode;
  onModeChange: (m: EditorMode) => void;
  label: string;
  /** Blurred text is hidden: blurred parts stay blurred, and selecting one asks to show them (onReveal). */
  blurHidden?: boolean;
  onReveal?: () => void;
  /** Start on a new, empty paragraph after the text (after inserting a prompt, so writing doesn't continue inside it). */
  newLineAtEnd?: boolean;
  /** Offer dictation (the microphone in the toolbar), and how. */
  dictation?: DictationMode;
}

/**
 * The writing area. Rich mode is a WYSIWYG editor that reads and writes
 * Markdown; Markdown mode is the raw text. Either way, Markdown is what's saved.
 */
export default function Editor(props: Props) {
  const [forcedMarkdown, setForcedMarkdown] = useState(false);
  const [text, setText] = useState(props.initial);
  const mode = forcedMarkdown ? 'markdown' : props.mode;

  const switchTo = (m: EditorMode) => {
    if (m === 'rich' && forcedMarkdown) return;
    props.onModeChange(m);
  };

  return (
    <div className={styles.wrap} data-blur-hidden={props.blurHidden ? '' : undefined}
      onMouseDownCapture={e => {
        if (props.blurHidden && (e.target as HTMLElement).closest?.('[data-blur]')) { e.preventDefault(); props.onReveal?.(); }
      }}>
      {mode === 'rich'
        ? <RichEditor {...props} initial={text} onChange={md => { setText(md); props.onChange(md); }}
            onLossy={() => setForcedMarkdown(true)} onModeChange={switchTo} />
        : <MarkdownEditor {...props} initial={text} onChange={md => { setText(md); props.onChange(md); }}
            onModeChange={switchTo} richAllowed={!forcedMarkdown} />}
      {forcedMarkdown && (
        <p className={styles.note}>
          This day has formatting the rich editor can't keep, so it's open as plain Markdown. Your text is safe either way.
        </p>
      )}
    </div>
  );
}

function RichEditor({ initial, onChange, onBlur, autoFocus, placeholder, onModeChange, onLossy, label, blurHidden, onReveal, newLineAtEnd, dictation }: Props & { onLossy: () => void }) {
  const baseline = useRef<string | null>(null);
  const editor = useEditor({
    extensions: editorExtensions(placeholder ?? ''),
    content: initial,
    contentType: 'markdown',
    autofocus: false,
    editorProps: {
      attributes: { class: `prose ${styles.rich}`, 'aria-label': label, 'aria-multiline': 'true', role: 'textbox', spellcheck: 'true' },
    },
    onCreate: ({ editor: e }) => {
      const md = e.getMarkdown();
      baseline.current = md;
      if (initial.trim() && !richEditorKeeps(initial, md)) onLossy();
    },
    onUpdate: ({ editor: e }) => {
      const md = e.getMarkdown();
      // The editor's own re-spelling of the loaded text isn't a change by the person.
      if (md === baseline.current) return;
      baseline.current = null;
      onChange(md);
    },
    onBlur: () => onBlur?.(),
    immediatelyRender: true,
    shouldRerenderOnTransaction: false,
  });

  // Focus after the first frame, from the editor's current state. (TipTap's own autofocus can apply a
  // transaction made from an older state when node views like checklists update during mount.)
  useEffect(() => {
    if (!autoFocus || !editor) return;
    const id = requestAnimationFrame(() => {
      if (editor.isDestroyed) return;
      focusDom(editor);
      editor.commands.command(({ tr, state }) => {
        if (newLineAtEnd) tr.insert(tr.doc.content.size, state.schema.nodes.paragraph.create());
        tr.setSelection(Selection.atEnd(tr.doc));
        return true;
      });
    });
    return () => cancelAnimationFrame(id);
  }, [editor, autoFocus]); // eslint-disable-line react-hooks/exhaustive-deps

  return (
    <>
      {editor && <Toolbar editor={editor} onMarkdown={() => onModeChange('markdown')} blurHidden={!!blurHidden} onReveal={onReveal} dictation={dictation} />}
      <EditorContent editor={editor} />
    </>
  );
}

function MarkdownEditor({ initial, onChange, onBlur, autoFocus, placeholder, onModeChange, richAllowed, label, blurHidden, onReveal, newLineAtEnd, dictation }: Props & { richAllowed: boolean }) {
  const ref = useRef<HTMLTextAreaElement>(null);
  const [value, setValue] = useState(newLineAtEnd && initial.trim() ? `${initial.trimEnd()}\n\n` : initial);
  // Markdown shows blurred parts as plain text, so they must be shown first.
  const covered = !!blurHidden && hasMarks(value);
  useEffect(() => {
    if (autoFocus && ref.current) { ref.current.focus(); ref.current.setSelectionRange(value.length, value.length); }
  }, []); // eslint-disable-line react-hooks/exhaustive-deps
  const grow = () => { const t = ref.current; if (t) { t.style.height = 'auto'; t.style.height = `${t.scrollHeight + 2}px`; } };
  useEffect(grow, [value, covered]);

  // Blur: the selection goes between || marks.
  const blur = () => {
    const t = ref.current;
    if (!t) return;
    const r = wrapInMarks(value, t.selectionStart, t.selectionEnd);
    if (r.text === value) { void alertDialog('Select the words to blur first (within one paragraph).', { title: 'Blur' }); return; }
    setValue(r.text);
    onChange(r.text);
    requestAnimationFrame(() => { t.focus(); t.setSelectionRange(r.start, r.end); });
  };

  // Dictated words go where the cursor is.
  const dictated = (words: string) => {
    const t = ref.current;
    const at = t ? t.selectionStart : value.length, end = t ? t.selectionEnd : value.length;
    const add = joinDictated(value.slice(0, at), words);
    if (!add) return;
    const next = value.slice(0, at) + add + value.slice(end);
    setValue(next);
    onChange(next);
    requestAnimationFrame(() => { t?.focus(); t?.setSelectionRange(at + add.length, at + add.length); });
  };

  if (covered) {
    return (
      <div className={styles.covered}>
        <p>This entry has blurred parts, which Markdown would show as they are.</p>
        <button type="button" className="btn btn-small" onClick={() => onReveal?.()}>Show blurred text to edit</button>
        {richAllowed && <button type="button" className="btn btn-small btn-ghost" onClick={() => onModeChange('rich')}>Use the formatted editor</button>}
      </div>
    );
  }

  return (
    <>
      <div className={styles.toolbar} role="toolbar" aria-label="Formatting">
        <span className={styles.modeLabel}>Markdown</span>
        <span className="spacer" />
        {dictation && <span onMouseDown={e => e.preventDefault()}><Dictate mode={dictation} onText={dictated} /></span>}
        <button type="button" className={styles.tool} aria-label="Blur" title="Blur the selection (hidden until you confirm it's you)"
          onMouseDown={e => e.preventDefault()} onClick={blur}>
          <Icon name="blur" size={18} />
        </button>
        {richAllowed && (
          <button type="button" className={styles.tool} onClick={() => onModeChange('rich')} title="Switch to the formatted editor">
            <Icon name="edit" size={18} /><span className={styles.toolText}>Formatted</span>
          </button>
        )}
      </div>
      <textarea
        ref={ref} className={styles.source} value={value} placeholder={placeholder} aria-label={label} spellCheck
        onChange={e => { setValue(e.target.value); onChange(e.target.value); }} onBlur={() => onBlur?.()}
      />
    </>
  );
}

/**
 * Focus the editor's DOM first, so the transaction that focusing causes is
 * applied before any command is built. (TipTap's focus() focuses the DOM in
 * the middle of a command on iOS/Android and then applies a stale transaction.)
 */
function focusDom(editor: TiptapEditor) {
  if (!editor.view.hasFocus()) editor.view.dom.focus({ preventScroll: true });
}

function Toolbar({ editor, onMarkdown, blurHidden, onReveal, dictation }: { editor: TiptapEditor; onMarkdown: () => void; blurHidden: boolean; onReveal?: () => void; dictation?: DictationMode }) {
  const s = useEditorState({
    editor,
    selector: ({ editor: e }) => ({
      bold: e.isActive('bold'), italic: e.isActive('italic'), underline: e.isActive('underline'), strike: e.isActive('strike'),
      heading: e.isActive('heading'), bullet: e.isActive('bulletList'), ordered: e.isActive('orderedList'),
      tasks: e.isActive('taskList'), quote: e.isActive('blockquote'), link: e.isActive('link'), blur: e.isActive('blurMark'),
      canUndo: e.can().undo(), canRedo: e.can().redo(),
    }),
  });
  const chain = () => { focusDom(editor); return editor.chain().focus(); };
  const setLink = async () => {
    if (s.link) { chain().extendMarkRange('link').unsetLink().run(); return; }
    const url = await promptDialog('Link to:', { title: 'Add a link', placeholder: 'https://…', confirmLabel: 'Add link' });
    if (!url) { focusDom(editor); return; }
    const href = /^(https?:|mailto:)/i.test(url.trim()) ? url.trim() : `https://${url.trim()}`;
    if (editor.state.selection.empty) chain().insertContent({ type: 'text', text: url.trim(), marks: [{ type: 'link', attrs: { href } }] }).run();
    else chain().extendMarkRange('link').setLink({ href }).run();
  };
  const tools: [string, string, boolean, () => void, string?][] = [
    ['bold', 'Bold', s.bold, () => chain().toggleBold().run(), 'Ctrl+B'],
    ['italic', 'Italic', s.italic, () => chain().toggleItalic().run(), 'Ctrl+I'],
    ['underline', 'Underline', s.underline, () => chain().toggleUnderline().run(), 'Ctrl+U'],
    ['strike', 'Strikethrough', s.strike, () => chain().toggleStrike().run()],
    ['heading', 'Heading', s.heading, () => chain().toggleHeading({ level: 2 }).run()],
    ['list', 'Bulleted list', s.bullet, () => chain().toggleBulletList().run()],
    ['numbered', 'Numbered list', s.ordered, () => chain().toggleOrderedList().run()],
    ['tasks', 'Checklist', s.tasks, () => chain().toggleTaskList().run()],
    ['quote', 'Quote', s.quote, () => chain().toggleBlockquote().run()],
    ['link', s.link ? 'Remove link' : 'Link', s.link, () => { void setLink(); }],
    // Taking blurring off hidden text would show it, so that waits until it's shown.
    ['blur', s.blur ? 'Stop blurring' : 'Blur', s.blur, () => { if (s.blur && blurHidden) onReveal?.(); else chain().toggleMark('blurMark').run(); }],
  ];
  return (
    <div className={styles.toolbar} role="toolbar" aria-label="Formatting" onMouseDown={e => e.preventDefault()} onPointerDown={e => { if (e.pointerType !== 'mouse') e.preventDefault(); }}>
      {tools.map(([icon, label, active, run, keys]) => (
        <button key={icon} type="button" className={`${styles.tool} ${active ? styles.on : ''}`} aria-pressed={active}
          aria-label={label} title={keys ? `${label} (${keys})` : label} onClick={run}>
          <Icon name={icon} size={18} />
        </button>
      ))}
      <span className={styles.sep} />
      <button type="button" className={styles.tool} aria-label="Undo" title="Undo" disabled={!s.canUndo} onClick={() => chain().undo().run()}><Icon name="undo" size={18} /></button>
      <button type="button" className={styles.tool} aria-label="Redo" title="Redo" disabled={!s.canRedo} onClick={() => chain().redo().run()}><Icon name="redo" size={18} /></button>
      <span className="spacer" />
      {dictation && <Dictate mode={dictation} onText={words => {
        if (editor.isDestroyed) return;
        const { from } = editor.state.selection;
        const add = joinDictated(editor.state.doc.textBetween(Math.max(0, from - 1), from, '\n'), words);
        if (add) chain().insertContent({ type: 'text', text: add }).run();
      }} />}
      <button type="button" className={styles.tool} aria-label="Edit as Markdown" title="Edit as Markdown" onClick={onMarkdown}>
        <Icon name="markdown" size={18} />
      </button>
    </div>
  );
}
