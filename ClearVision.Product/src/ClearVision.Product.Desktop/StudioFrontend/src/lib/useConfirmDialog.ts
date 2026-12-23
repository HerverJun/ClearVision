import { onBeforeUnmount, ref } from 'vue';

export type ConfirmDialogTone = 'default' | 'warning' | 'danger';

export interface ConfirmDialogOptions {
  title: string;
  message: string;
  detail?: string;
  tone?: ConfirmDialogTone;
  confirmLabel?: string;
  cancelLabel?: string;
}

export interface ConfirmDialogState {
  open: boolean;
  title: string;
  message: string;
  detail: string;
  tone: ConfirmDialogTone;
  confirmLabel: string;
  cancelLabel: string;
}

export function useConfirmDialog() {
  const state = ref<ConfirmDialogState>({
    open: false,
    title: '',
    message: '',
    detail: '',
    tone: 'default',
    confirmLabel: '确认',
    cancelLabel: '取消',
  });

  let pendingResolve: ((confirmed: boolean) => void) | null = null;

  function resolve(confirmed: boolean): void {
    const fn = pendingResolve;
    pendingResolve = null;
    state.value.open = false;
    fn?.(confirmed);
  }

  function requestConfirm(options: ConfirmDialogOptions): Promise<boolean> {
    resolve(false);
    state.value = {
      open: true,
      title: options.title,
      message: options.message,
      detail: options.detail ?? '',
      tone: options.tone ?? 'warning',
      confirmLabel: options.confirmLabel ?? '继续',
      cancelLabel: options.cancelLabel ?? '取消',
    };
    return new Promise<boolean>((res) => {
      pendingResolve = res;
    });
  }

  onBeforeUnmount(() => resolve(false));

  return { state, requestConfirm, resolve };
}
