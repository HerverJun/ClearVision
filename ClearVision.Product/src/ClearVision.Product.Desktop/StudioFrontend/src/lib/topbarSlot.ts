import type { InjectionKey, Ref } from 'vue';

export const STUDIO_TOPBAR_ACTIONS_SELECTOR = '#studio-topbar-actions';
export const STUDIO_TOPBAR_READY_KEY: InjectionKey<Ref<boolean>> = Symbol('studioTopbarActionsReady');
