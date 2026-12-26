import { resolveTransitionOrigin, runCircularViewTransition, type TransitionOrigin } from '@/lib/viewTransition';

export type StudioUiStyle = 'macos' | 'classic';

export const DEFAULT_UI_STYLE: StudioUiStyle = 'macos';
const UI_STYLE_STORAGE_KEY = 'cv_ui_style';
let pendingStyle: StudioUiStyle | null = null;
let styleTransitionSeq = 0;

function readStoredUiStyle(): StudioUiStyle {
  try {
    const raw = window.localStorage.getItem(UI_STYLE_STORAGE_KEY);
    if (raw === 'classic' || raw === 'macos') return raw;
  } catch {
    // ignore storage access errors
  }
  return DEFAULT_UI_STYLE;
}

export function getCurrentUiStyle(): StudioUiStyle {
  if (pendingStyle) return pendingStyle;
  if (typeof document !== 'undefined') {
    const attr = document.documentElement.dataset.uiStyle;
    if (attr === 'classic' || attr === 'macos') return attr;
  }
  if (typeof window !== 'undefined') {
    return readStoredUiStyle();
  }
  return DEFAULT_UI_STYLE;
}

export function applyUiStyle(next: StudioUiStyle, options: { persist?: boolean } = {}): StudioUiStyle {
  styleTransitionSeq += 1;
  pendingStyle = null;
  const normalized: StudioUiStyle = next === 'classic' ? 'classic' : 'macos';
  if (typeof document !== 'undefined') {
    document.documentElement.dataset.uiStyle = normalized;
  }
  if (options.persist !== false && typeof window !== 'undefined') {
    try {
      window.localStorage.setItem(UI_STYLE_STORAGE_KEY, normalized);
    } catch {
      // ignore storage failure
    }
  }
  if (typeof window !== 'undefined') {
    window.dispatchEvent(new CustomEvent('cv:ui-style-changed', { detail: { uiStyle: normalized } }));
  }
  return normalized;
}

export function initUiStyle(): StudioUiStyle {
  const initial = getCurrentUiStyle();
  return applyUiStyle(initial, { persist: false });
}

export function setUiStyle(next: StudioUiStyle, origin?: TransitionOrigin | MouseEvent | Event | null): StudioUiStyle {
  const normalized: StudioUiStyle = next === 'classic' ? 'classic' : 'macos';
  if (normalized === getCurrentUiStyle()) {
    return applyUiStyle(normalized, { persist: true });
  }
  const resolvedOrigin =
    origin && 'x' in origin && 'y' in origin ? origin : resolveTransitionOrigin(origin as Event | null | undefined);
  const seq = ++styleTransitionSeq;
  pendingStyle = normalized;
  const started = runCircularViewTransition(() => {
    if (seq !== styleTransitionSeq) return;
    applyUiStyle(normalized, { persist: true });
  }, resolvedOrigin);
  if (!started) {
    pendingStyle = null;
  }
  return normalized;
}

export function toggleUiStyle(origin?: TransitionOrigin | MouseEvent | Event | null): StudioUiStyle {
  return setUiStyle(getCurrentUiStyle() === 'macos' ? 'classic' : 'macos', origin);
}
