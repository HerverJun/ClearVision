import { resolveTransitionOrigin, runCircularViewTransition, type TransitionOrigin } from '@/lib/viewTransition';

export type StudioTheme = 'light' | 'dark';

export const DEFAULT_STUDIO_THEME: StudioTheme = 'light';
const THEME_STORAGE_KEY = 'cv_theme';
let pendingTheme: StudioTheme | null = null;
let themeTransitionSeq = 0;

export function getCurrentTheme(): StudioTheme {
  return pendingTheme ?? (document.documentElement.dataset.theme === 'dark' ? 'dark' : 'light');
}

export function applyStudioTheme(next: StudioTheme, options: { persist?: boolean } = {}): StudioTheme {
  themeTransitionSeq += 1;
  pendingTheme = null;
  const normalized: StudioTheme = next === 'dark' ? 'dark' : 'light';
  document.documentElement.dataset.theme = normalized;
  document.documentElement.style.colorScheme = normalized;
  document.documentElement.classList.toggle('dark', normalized === 'dark');

  if (options.persist !== false) {
    try {
      window.localStorage.setItem(THEME_STORAGE_KEY, normalized);
    } catch {
      // ignore storage failure
    }
  }

  window.dispatchEvent(new CustomEvent('cv:theme-changed', { detail: { theme: normalized } }));
  return normalized;
}

export function setStudioTheme(next: StudioTheme, origin?: TransitionOrigin | MouseEvent | Event | null): StudioTheme {
  const normalized: StudioTheme = next === 'dark' ? 'dark' : 'light';
  if (normalized === getCurrentTheme()) {
    return applyStudioTheme(normalized, { persist: true });
  }
  const resolvedOrigin =
    origin && 'x' in origin && 'y' in origin ? origin : resolveTransitionOrigin(origin as Event | null | undefined);
  const seq = ++themeTransitionSeq;
  pendingTheme = normalized;
  const started = runCircularViewTransition(() => {
    if (seq !== themeTransitionSeq) return;
    applyStudioTheme(normalized, { persist: true });
  }, resolvedOrigin);
  if (!started) {
    pendingTheme = null;
  }
  return normalized;
}

export function toggleStudioTheme(origin?: TransitionOrigin | MouseEvent | Event | null): StudioTheme {
  const next: StudioTheme = getCurrentTheme() === 'dark' ? 'light' : 'dark';
  return setStudioTheme(next, origin);
}
