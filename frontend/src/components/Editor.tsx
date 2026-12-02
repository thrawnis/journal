import { useEffect, useRef, useState } from 'react';
import { EditorContent, useEditor, useEditorState } from '@tiptap/react';
import type { Editor as TiptapEditor } from '@tiptap/core';
import { Selection } from '@tiptap/pm/state';
import { editorExtensions, richEditorKeeps } from './editorExtensions';
import { promptDialog } from '../utils/dialogs';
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
    <div className={styles.wrap}>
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

function RichEditor({ initial, onChange, onBlur, autoFocus, placeholder, onModeChange, onLossy, label }: Props & { onLossy: () => void }) {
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
      editor.commands.command(({ tr }) => { tr.setSelection(Selection.atEnd(tr.doc)); return true; });
    });
    return () => cancelAnimationFrame(id);
  }, [editor, autoFocus]);

  return (
    <>
      {editor && <Toolbar editor={editor} onMarkdown={() => onModeChange('markdown')} />}
      <EditorContent editor={editor} />
    </>
  );
}

function MarkdownEditor({ initial, onChange, onBlur, autoFocus, placeholder, onModeChange, richAllowed, label }: Props & { richAllowed: boolean }) {
  const ref = useRef<HTMLTextAreaElement>(null);
  const [value, setValue] = useState(initial);
  useEffect(() => {
    if (autoFocus && ref.current) { ref.current.focus(); ref.current.setSelectionRange(value.length, value.length); }
  }, []); // eslint-disable-line react-hooks/exhaustive-deps
  const grow = () => { const t = ref.current; if (t) { t.style.height = 'auto'; t.style.height = `${t.scrollHeight + 2}px`; } };
  useEffect(grow, [value]);

  return (
    <>
      <div className={styles.toolbar} role="toolbar" aria-label="Formatting">
        <span className={styles.modeLabel}>Markdown</span>
        <span className="spacer" />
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

function Toolbar({ editor, onMarkdown }: { editor: TiptapEditor; onMarkdown: () => void }) {
  const s = useEditorState({
    editor,
    selector: ({ editor: e }) => ({
      bold: e.isActive('bold'), italic: e.isActive('italic'), underline: e.isActive('underline'), strike: e.isActive('strike'),
      heading: e.isActive('heading'), bullet: e.isActive('bulletList'), ordered: e.isActive('orderedList'),
      tasks: e.isActive('taskList'), quote: e.isActive('blockquote'), link: e.isActive('link'),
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
      <button type="button" className={styles.tool} aria-label="Edit as Markdown" title="Edit as Markdown" onClick={onMarkdown}>
        <Icon name="markdown" size={18} />
      </button>
    </div>
  );
}
