export type StudioTheme = 'light' | 'dark';

const THEME_STORAGE_KEY = 'cv_theme';

export function getCurrentTheme(): StudioTheme {
  return document.documentElement.dataset.theme === 'dark' ? 'dark' : 'light';
}

export function applyStudioTheme(next: StudioTheme, options: { persist?: boolean } = {}): StudioTheme {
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

export function toggleStudioTheme(): StudioTheme {
  const next: StudioTheme = getCurrentTheme() === 'dark' ? 'light' : 'dark';
  return applyStudioTheme(next, { persist: true });
}
