export interface TransitionOrigin {
  x: number;
  y: number;
}

/**
 * Extract viewport click origin from a MouseEvent/PointerEvent (or target element center)
 * for GPU-composited circular View Transition reveals.
 */
export function resolveTransitionOrigin(event?: MouseEvent | PointerEvent | Event | null): TransitionOrigin | null {
  if (typeof window === 'undefined') return null;
  if (event && 'clientX' in event && 'clientY' in event) {
    const { clientX, clientY } = event;
    if (Number.isFinite(clientX) && Number.isFinite(clientY) && (clientX > 0 || clientY > 0)) {
      return { x: clientX, y: clientY };
    }
  }
  const target = event?.currentTarget instanceof HTMLElement
    ? event.currentTarget
    : event?.target instanceof HTMLElement
      ? event.target
      : null;
  if (target) {
    const rect = target.getBoundingClientRect();
    if (rect.width > 0 || rect.height > 0) {
      return { x: rect.left + rect.width / 2, y: rect.top + rect.height / 2 };
    }
  }
  return null;
}

/**
 * Run a smooth GPU-composited circular View Transition from an optional click origin.
 * Falls back cleanly to standard crossfade or synchronous callback when unsupported
 * or when prefers-reduced-motion is enabled.
 */
export function runCircularViewTransition(
  mutate: () => void,
  origin?: TransitionOrigin | null
): boolean {
  if (typeof document === 'undefined' || typeof window === 'undefined') {
    mutate();
    return false;
  }
  const doc = document as Document & {
    startViewTransition?: (cb: () => void) => { ready?: Promise<void>; finished?: Promise<void> };
  };
  if (typeof doc.startViewTransition !== 'function') {
    mutate();
    return false;
  }
  if (typeof window.matchMedia === 'function' && window.matchMedia('(prefers-reduced-motion: reduce)').matches) {
    mutate();
    return false;
  }

  const root = document.documentElement;
  const useCircle = Boolean(origin && root.dataset.uiStyle === 'macos');
  if (useCircle && origin) {
    const maxRadius = Math.hypot(
      Math.max(origin.x, window.innerWidth - origin.x),
      Math.max(origin.y, window.innerHeight - origin.y)
    );
    root.style.setProperty('--cv-vt-x', `${Math.round(origin.x)}px`);
    root.style.setProperty('--cv-vt-y', `${Math.round(origin.y)}px`);
    root.style.setProperty('--cv-vt-r', `${Math.ceil(maxRadius)}px`);
    root.dataset.vtMode = 'circle';
  } else {
    delete root.dataset.vtMode;
  }

  try {
    const transition = doc.startViewTransition(mutate);
    void transition?.finished?.finally(() => {
      delete root.dataset.vtMode;
    });
    return true;
  } catch {
    delete root.dataset.vtMode;
    mutate();
    return false;
  }
}
