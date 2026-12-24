import { onBeforeUnmount, ref, watch, type Ref } from 'vue';

function prefersReducedMotion(): boolean {
  return (
    typeof window !== 'undefined' &&
    typeof window.matchMedia === 'function' &&
    window.matchMedia('(prefers-reduced-motion: reduce)').matches
  );
}

/** Smoothly eases a reactive numeric KPI toward its target using easeOutExpo (zero jitter with tabular-nums). */
export function useAnimatedNumber(source: () => number, durationMs = 460): Ref<number> {
  const initial = source();
  const display = ref(Number.isFinite(initial) ? initial : 0);
  let rafId: number | null = null;

  function cancel(): void {
    if (rafId !== null && typeof cancelAnimationFrame === 'function') {
      cancelAnimationFrame(rafId);
      rafId = null;
    }
  }

  watch(
    source,
    (target) => {
      cancel();
      const next = Number.isFinite(target) ? target : 0;
      if (prefersReducedMotion() || typeof requestAnimationFrame !== 'function') {
        display.value = next;
        return;
      }
      const from = display.value;
      const delta = next - from;
      if (Math.abs(delta) < 1e-4) {
        display.value = next;
        return;
      }
      const startAt = typeof performance !== 'undefined' ? performance.now() : Date.now();
      const step = (now: number) => {
        const elapsed = Math.max(0, now - startAt);
        const progress = Math.min(1, elapsed / durationMs);
        const eased = progress === 1 ? 1 : 1 - Math.pow(2, -10 * progress);
        display.value = from + delta * eased;
        if (progress < 1) {
          rafId = requestAnimationFrame(step);
        } else {
          display.value = next;
          rafId = null;
        }
      };
      rafId = requestAnimationFrame(step);
    }
  );

  onBeforeUnmount(cancel);
  return display;
}
