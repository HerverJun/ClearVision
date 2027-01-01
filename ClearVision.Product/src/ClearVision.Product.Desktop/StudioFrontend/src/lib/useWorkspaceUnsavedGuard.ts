import { onUnmounted, ref, type ComputedRef } from 'vue';
import { onBeforeRouteLeave, onBeforeRouteUpdate } from 'vue-router';
import { isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';

export interface UseWorkspaceUnsavedGuardOptions {
  dirty: ComputedRef<boolean> | (() => boolean);
  isReadOnly: ComputedRef<boolean>;
  saveProject: () => Promise<{ revision?: number | null }>;
  discardUnsavedChanges: () => void;
  onSaveError: (err: unknown) => void;
}

/**
 * 封装工作台路由离开与同组件工程切换时的未保存确认守卫，避免在视图层堆叠状态机。
 */
export function useWorkspaceUnsavedGuard(options: UseWorkspaceUnsavedGuardOptions) {
  const unsavedGuardOpen = ref(false);
  const unsavedGuardAction = ref<'leave' | 'switch'>('leave');
  const unsavedGuardSaving = ref(false);
  let pendingNavigationResolve: ((allow: boolean) => void) | null = null;

  const isDirty = () => (typeof options.dirty === 'function' ? options.dirty() : options.dirty.value);

  function requestUnsavedDecision(action: 'leave' | 'switch'): Promise<boolean> {
    if (!isDirty() || options.isReadOnly.value) return Promise.resolve(true);
    if (pendingNavigationResolve) {
      pendingNavigationResolve(false);
      pendingNavigationResolve = null;
    }
    unsavedGuardAction.value = action;
    unsavedGuardSaving.value = false;
    unsavedGuardOpen.value = true;
    return new Promise<boolean>((resolve) => {
      pendingNavigationResolve = resolve;
    });
  }

  function resolveUnsavedGuard(allow: boolean): void {
    unsavedGuardOpen.value = false;
    unsavedGuardSaving.value = false;
    const resolver = pendingNavigationResolve;
    pendingNavigationResolve = null;
    resolver?.(allow);
  }

  function handleUnsavedGuardOpenChange(nextOpen: boolean): void {
    if (unsavedGuardSaving.value && !nextOpen) return;
    if (!nextOpen) resolveUnsavedGuard(false);
  }

  async function handleUnsavedSaveAndContinue(): Promise<void> {
    if (unsavedGuardSaving.value) return;
    unsavedGuardSaving.value = true;
    try {
      await options.saveProject();
      if (isDirty()) {
        pushToast('工程已保存，期间产生的新修改待再次保存', 'warning');
        resolveUnsavedGuard(false);
        return;
      }
      pushToast('工程已保存', 'success');
      resolveUnsavedGuard(true);
    } catch (err) {
      if (isStaleSessionError(err)) {
        resolveUnsavedGuard(true);
        return;
      }
      options.onSaveError(err);
      resolveUnsavedGuard(false);
    } finally {
      unsavedGuardSaving.value = false;
    }
  }

  function handleUnsavedDiscardAndContinue(): void {
    options.discardUnsavedChanges();
    resolveUnsavedGuard(true);
  }

  onBeforeRouteLeave((to, from) => {
    const currentId = String(from.params.id ?? '');
    if (to.name === 'inspection') {
      const targetId = typeof to.query.projectId === 'string' ? to.query.projectId : '';
      if (!targetId || targetId === currentId) {
        return true;
      }
    }
    return requestUnsavedDecision('leave');
  });
  onBeforeRouteUpdate((to, from) =>
    String(to.params.id ?? '') === String(from.params.id ?? '') ? true : requestUnsavedDecision('switch')
  );

  onUnmounted(() => {
    if (pendingNavigationResolve) {
      pendingNavigationResolve(false);
      pendingNavigationResolve = null;
    }
  });

  return {
    unsavedGuardOpen,
    unsavedGuardAction,
    unsavedGuardSaving,
    resolveUnsavedGuard,
    handleUnsavedGuardOpenChange,
    handleUnsavedSaveAndContinue,
    handleUnsavedDiscardAndContinue,
  };
}
