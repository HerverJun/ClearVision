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

function canUseThemeViewTransition(): boolean {
  if (typeof document === 'undefined' || typeof window === 'undefined') return false;
  const doc = document as Document & { startViewTransition?: (cb: () => void) => unknown };
  if (typeof doc.startViewTransition !== 'function') return false;
  if (typeof window.matchMedia === 'function' && window.matchMedia('(prefers-reduced-motion: reduce)').matches) {
    return false;
  }
  return true;
}

export function setStudioTheme(next: StudioTheme): StudioTheme {
  const normalized: StudioTheme = next === 'dark' ? 'dark' : 'light';
  if (normalized === getCurrentTheme()) {
    return applyStudioTheme(normalized, { persist: true });
  }
  if (canUseThemeViewTransition()) {
    const seq = ++themeTransitionSeq;
    pendingTheme = normalized;
    try {
      const doc = document as Document & { startViewTransition: (cb: () => void) => unknown };
      doc.startViewTransition(() => {
        if (seq !== themeTransitionSeq) return;
        applyStudioTheme(normalized, { persist: true });
      });
      return normalized;
    } catch {
      pendingTheme = null;
    }
  }
  return applyStudioTheme(normalized, { persist: true });
}

export function toggleStudioTheme(): StudioTheme {
  const next: StudioTheme = getCurrentTheme() === 'dark' ? 'light' : 'dark';
  return setStudioTheme(next);
}
