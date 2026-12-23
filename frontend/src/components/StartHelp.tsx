import { useEffect, useRef, useState, useSyncExternalStore } from 'react';
import { aiApi } from '../api/journal';
import { useAuth } from '../contexts/auth';
import { todayIn } from '../utils/dates';
import { aiPromptsFor, forgetAiPrompts, nextPrompt, promptMarkdown, templateChoices, templateStore, WRITING_PROMPTS, type TemplateChoice } from '../utils/templates';
import Icon from './Icon';
import styles from './StartHelp.module.css';

/**
 * Help to start a blank entry: a template (the person's default first, for days) or a prompt to write about.
 * Inserting makes the text an ordinary edit, saved like typing.
 */
export default function StartHelp({ onInsert, isDay }: { onInsert: (markdown: string, prompt: boolean) => void; isDay: boolean }) {
  const { settings } = useAuth();
  const own = useSyncExternalStore(templateStore.subscribe, templateStore.get);
  useEffect(() => { void templateStore.ensure().catch(() => undefined); }, []);
  const choices = templateChoices(own ?? []);
  const fallback = settings?.defaultTemplate ? choices.find(c => c.id === settings.defaultTemplate) : undefined;
  const preferred = isDay ? fallback : undefined;
  const [menu, setMenu] = useState(false);
  const [prompt, setPrompt] = useState<string | null>(null);
  const [prompts, setPrompts] = useState<string[]>(WRITING_PROMPTS);
  const [loadingPrompts, setLoadingPrompts] = useState(false);
  const wrap = useRef<HTMLDivElement>(null);
  const aiOn = !!settings?.aiEnabled && !!settings.aiServerConfigured;

  useEffect(() => {
    if (!menu) return;
    const close = (e: MouseEvent) => { if (!wrap.current?.contains(e.target as Node)) setMenu(false); };
    const esc = (e: KeyboardEvent) => { if (e.key === 'Escape') setMenu(false); };
    document.addEventListener('mousedown', close);
    document.addEventListener('keydown', esc);
    return () => { document.removeEventListener('mousedown', close); document.removeEventListener('keydown', esc); };
  }, [menu]);

  const use = (t: TemplateChoice) => { setMenu(false); onInsert(t.content, false); };

  const idea = async () => {
    if (!aiOn) { setPrompt(p => nextPrompt(prompts, p)); return; }
    if (prompt) { setPrompt(p => nextPrompt(prompts, p)); return; }
    setLoadingPrompts(true);
    try {
      const list = await aiPromptsFor(todayIn(settings?.timeZoneId), aiApi.prompts);
      setPrompts(list);
      setPrompt(list[0]);
    } catch {
      forgetAiPrompts();   // try the AI again next time; meanwhile, the app's own prompts
      setPrompt(nextPrompt(WRITING_PROMPTS));
    } finally { setLoadingPrompts(false); }
  };

  return (
    <div className={styles.wrap} ref={wrap}>
      <div className={styles.row}>
        {preferred && <button type="button" className="btn btn-small" onClick={() => use(preferred)}><Icon name="list" size={15} /> Start with {preferred.name}</button>}
        <div className={styles.menuWrap}>
          <button type="button" className="btn btn-small btn-ghost" aria-haspopup="menu" aria-expanded={menu} onClick={() => setMenu(m => !m)}>
            <Icon name="list" size={15} /> {preferred ? 'Other templates' : 'Use a template'}
          </button>
          {menu && (
            <div className={styles.menu} role="menu" aria-label="Templates">
              {choices.map(c => <button key={c.id} type="button" role="menuitem" onClick={() => use(c)}>{c.name}</button>)}
            </div>
          )}
        </div>
        <button type="button" className="btn btn-small btn-ghost" onClick={() => void idea()} disabled={loadingPrompts}>
          {loadingPrompts ? <span className="spinner" /> : <Icon name={aiOn ? 'sparkle' : 'edit'} size={15} />} {prompt ? 'Another idea' : 'Need an idea?'}
        </button>
      </div>
      {prompt && (
        <p className={styles.prompt}>
          <span>{prompt}</span>
          <button type="button" className="btn btn-small" onClick={() => onInsert(promptMarkdown(prompt), true)}>Write about this</button>
        </p>
      )}
    </div>
  );
}
