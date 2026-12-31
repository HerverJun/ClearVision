import { onBeforeUnmount, onMounted, ref, type InjectionKey, type Ref } from 'vue';

export const STUDIO_TOPBAR_ACTIONS_SELECTOR = '#studio-topbar-actions';
export const STUDIO_TOPBAR_READY_KEY: InjectionKey<Ref<boolean>> = Symbol('studioTopbarActionsReady');

export function useViewportWidth(fallback = 1440): Ref<number> {
  const width = ref(typeof window === 'undefined' ? fallback : window.innerWidth);
  const sync = () => {
    if (typeof window !== 'undefined') width.value = window.innerWidth;
  };
  onMounted(() => {
    sync();
    window.addEventListener('resize', sync);
  });
  onBeforeUnmount(() => {
    window.removeEventListener('resize', sync);
  });
  return width;
}
