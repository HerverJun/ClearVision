import { reactive } from 'vue';

export type ToastTone = 'info' | 'success' | 'warning' | 'error';

export interface ToastItem {
  id: number;
  message: string;
  tone: ToastTone;
}

let nextId = 1;
const items = reactive<ToastItem[]>([]);

export function pushToast(message: string, tone: ToastTone = 'info', durationMs = 3600): void {
  const id = nextId++;
  items.push({ id, message, tone });
  if (items.length > 5) {
    items.shift();
  }
  if (durationMs > 0) {
    window.setTimeout(() => {
      dismissToast(id);
    }, durationMs);
  }
}

export function dismissToast(id: number): void {
  const idx = items.findIndex((item) => item.id === id);
  if (idx >= 0) {
    items.splice(idx, 1);
  }
}

export function clearToasts(): void {
  items.splice(0, items.length);
}

export function useToasts() {
  return { items, pushToast, dismissToast, clearToasts };
}
