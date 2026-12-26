/**
 * Ultra-lightweight GPU specular pointer sheen for Apple macOS gallery & scenario cards.
 * Guarded to macOS style only; paired with non-inheriting @property --cv-px/--cv-py
 * so updating coordinates never triggers subtree style recalculation.
 */
const lastCoords = new WeakMap<HTMLElement, { x: number; y: number }>();

export function handleCardPointerMove(event: PointerEvent): void {
  if (typeof document !== 'undefined' && document.documentElement.dataset.uiStyle !== 'macos') {
    return;
  }
  const el = event.currentTarget as HTMLElement | null;
  if (!el) return;
  const rect = el.getBoundingClientRect();
  if (rect.width <= 0 || rect.height <= 0) return;
  const x = event.clientX - rect.left;
  const y = event.clientY - rect.top;
  const prev = lastCoords.get(el);
  if (prev && Math.abs(prev.x - x) < 2 && Math.abs(prev.y - y) < 2) return;
  lastCoords.set(el, { x, y });
  el.style.setProperty('--cv-px', `${x.toFixed(1)}px`);
  el.style.setProperty('--cv-py', `${y.toFixed(1)}px`);
}

export function handleCardPointerLeave(event: PointerEvent): void {
  const el = event.currentTarget as HTMLElement | null;
  if (!el) return;
  lastCoords.delete(el);
  el.style.removeProperty('--cv-px');
  el.style.removeProperty('--cv-py');
}
