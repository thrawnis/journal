import { templatesApi } from '../api/journal';
import type { Template } from '../api/types';

/** A template to start writing from: one of the app's (`id` is its name) or the person's own (`id` is a GUID). */
export interface TemplateChoice { id: string; name: string; content: string; builtIn: boolean }

/** The app's templates. Their ids are listed on the server too (TemplatesController.BuiltIns), so one can be the default. */
export const BUILT_IN_TEMPLATES: TemplateChoice[] = [
  { id: 'daily-review', name: 'Daily review', builtIn: true, content: '## What happened\n\n\n\n## How I felt\n\n\n\n## What I learned\n\n- ' },
  { id: 'gratitude', name: 'Gratitude', builtIn: true, content: "## Three things I'm grateful for\n\n1. \n2. \n3. " },
  { id: 'three-good-things', name: 'Three good things', builtIn: true, content: '## Three good things today, and why they went well\n\n1. \n2. \n3. ' },
  { id: 'morning-pages', name: 'Morning pages', builtIn: true, content: "## Today I'd like to\n\n- \n\n## On my mind\n\n" },
  { id: 'weekly-review', name: 'Weekly review', builtIn: true, content: '## Highlights of the week\n\n- \n\n## What was hard\n\n- \n\n## Next week\n\n- ' },
  { id: 'trip-day', name: 'Travel day', builtIn: true, content: "## Where we went\n\n\n\n## What we ate\n\n\n\n## Best moment\n\n" },
];

/** Prompts for when nothing comes to mind (the AI suggests its own for people who opted in). */
export const WRITING_PROMPTS = [
  'What made you smile today?',
  'What was the best part of your day, and why?',
  'What surprised you today?',
  'Who did you talk to today, and what stayed with you?',
  'What are you looking forward to?',
  'What took more energy than you expected?',
  'What is something you did well today?',
  'What would you like to remember about today a year from now?',
  "What's been on your mind lately?",
  'What did you learn today?',
  'Describe a small moment from today in detail.',
  'What would make tomorrow a good day?',
  "What's something you're grateful for that you usually overlook?",
  'How did your body feel today?',
  'What did you let go of today?',
];

/** The next prompt after `current` (a different one each time). */
export function nextPrompt(list: string[], current?: string | null): string {
  if (list.length === 0) return '';
  const i = current ? list.indexOf(current) : -1;
  return list[(i + 1 + (i < 0 ? Math.floor(Math.random() * list.length) : 0)) % list.length];
}

/** What a prompt looks like in the entry: a quote, with the writing after it. */
export const promptMarkdown = (prompt: string) => `> ${prompt.replace(/\s+/g, ' ').trim()}`;

/** The person's templates first, then the app's (leaving out any they've made with the same name). */
export function templateChoices(own: Template[]): TemplateChoice[] {
  const names = new Set(own.map(t => t.name.trim().toLowerCase()));
  return [
    ...own.map(t => ({ id: t.id, name: t.name, content: t.content, builtIn: false })),
    ...BUILT_IN_TEMPLATES.filter(t => !names.has(t.name.toLowerCase())),
  ];
}

// The person's templates, kept in memory (cleared on sign-out) so blank days don't each fetch them.
let own: Template[] | null = null;
let loading: Promise<Template[]> | null = null;
const listeners = new Set<() => void>();
const emit = () => listeners.forEach(l => l());

export const templateStore = {
  subscribe(l: () => void) { listeners.add(l); return () => { listeners.delete(l); }; },
  get: () => own,
  ensure(): Promise<Template[]> {
    if (own) return Promise.resolve(own);
    loading ??= Promise.resolve().then(() => templatesApi.list()).then(t => { own = t; emit(); return t; }).finally(() => { loading = null; });
    return loading;
  },
  set(list: Template[]) { own = list; emit(); },
  clear() { own = null; emit(); },
};

// AI prompts for today, fetched once per page load (they follow recent entries, not the card they're shown on).
let aiPrompts: { day: string; list: Promise<string[]> } | null = null;
export function aiPromptsFor(day: string, fetch: (day: string) => Promise<string[]>): Promise<string[]> {
  if (aiPrompts?.day !== day) aiPrompts = { day, list: fetch(day) };
  return aiPrompts.list;
}
export function forgetAiPrompts() { aiPrompts = null; }
