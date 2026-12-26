/**
 * Ultra-lightweight GPU specular pointer sheen for Apple macOS gallery & scenario cards.
 * Only writes two CSS custom properties on pointermove via rAF (zero idle overhead).
 */
export function handleCardPointerMove(event: PointerEvent): void {
  const el = event.currentTarget as HTMLElement | null;
  if (!el) return;
  const rect = el.getBoundingClientRect();
  if (rect.width <= 0 || rect.height <= 0) return;
  const x = event.clientX - rect.left;
  const y = event.clientY - rect.top;
  el.style.setProperty('--cv-px', `${x.toFixed(1)}px`);
  el.style.setProperty('--cv-py', `${y.toFixed(1)}px`);
}

export function handleCardPointerLeave(event: PointerEvent): void {
  const el = event.currentTarget as HTMLElement | null;
  if (!el) return;
  el.style.removeProperty('--cv-px');
  el.style.removeProperty('--cv-py');
}
