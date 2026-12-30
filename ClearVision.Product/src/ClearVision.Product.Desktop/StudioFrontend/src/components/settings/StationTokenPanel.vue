<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from 'vue';
import {
  DialogContent,
  DialogDescription,
  DialogOverlay,
  DialogPortal,
  DialogRoot,
  DialogTitle,
} from 'reka-ui';
import {
  AlertTriangle,
  Copy,
  Eye,
  EyeOff,
  KeyRound,
  Loader2,
  RefreshCw,
  ShieldAlert,
  X,
} from 'lucide-vue-next';
import { ApiError, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import { useStationCommunicationStore } from '@/stores/stationCommunication';
import UiButton from '@/components/ui/UiButton.vue';

defineProps<{
  canManageToken: boolean;
}>();

const emit = defineEmits<{
  error: [message: string];
}>();

const store = useStationCommunicationStore();
const regenerateDialogOpen = ref(false);
const regenerateError = ref('');

const tokenDisplayValue = computed(() => {
  if (store.revealedToken) return store.revealedToken;
  return store.settings.token.hasToken ? store.settings.token.mask : '未生成';
});

function formatError(err: unknown, fallback: string): string {
  if (err instanceof ApiError && typeof err.payload?.publicMessage === 'string' && err.payload.publicMessage.trim()) {
    return err.payload.publicMessage.trim();
  }
  return describeApiError(err, fallback);
}

async function copyText(text: string): Promise<void> {
  if (navigator.clipboard?.writeText) {
    await navigator.clipboard.writeText(text);
    return;
  }
  const textarea = document.createElement('textarea');
  textarea.value = text;
  textarea.setAttribute('readonly', 'readonly');
  textarea.style.position = 'fixed';
  textarea.style.left = '-9999px';
  document.body.appendChild(textarea);
  textarea.select();
  document.execCommand('copy');
  document.body.removeChild(textarea);
}

async function handleToggleRevealToken(): Promise<void> {
  emit('error', '');
  if (store.hasRevealedToken) {
    store.hideRevealedToken();
    return;
  }
  try {
    const token = await store.revealToken();
    pushToast(
      token ? '已显示共享 Token 明文，60 秒后自动隐藏。' : '当前尚未生成共享 Token。',
      token ? 'info' : 'warning'
    );
  } catch (err) {
    if (isStaleSessionError(err)) return;
    const msg = formatError(err, '显示共享 Token 失败');
    emit('error', msg);
    pushToast(msg, 'error');
  }
}

async function handleCopyToken(): Promise<void> {
  emit('error', '');
  try {
    const token = store.revealedToken || (await store.revealToken());
    if (!token) {
      pushToast('当前没有可复制的共享 Token。', 'warning');
      return;
    }
    await copyText(token);
    pushToast('共享 Token 已复制到剪贴板（60 秒后自动隐藏明文）。', 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    const msg = formatError(err, '复制共享 Token 失败');
    emit('error', msg);
    pushToast(msg, 'error');
  }
}

async function handleConfirmRegenerateToken(): Promise<void> {
  regenerateError.value = '';
  try {
    await store.regenerateToken();
    regenerateDialogOpen.value = false;
    pushToast('共享 Token 已重新生成（60 秒后自动隐藏明文），请按提示重启进程并同步远端工站。', 'success', 5000);
  } catch (err) {
    if (isStaleSessionError(err)) return;
    regenerateError.value = formatError(err, '重新生成共享 Token 失败');
    pushToast(regenerateError.value, 'error');
  }
}

onBeforeUnmount(() => {
  store.hideRevealedToken();
});
</script>

<template>
  <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card" data-testid="station-token-section">
    <div class="mb-3.5 flex flex-wrap items-center justify-between gap-2">
      <div class="flex items-center gap-2">
        <KeyRound class="size-4 text-action" />
        <h3 class="text-[14px] font-semibold text-fg">共享 Token 分发</h3>
        <span
          class="rounded-full border border-transparent px-2.5 py-0.5 text-[11.5px] font-medium"
          :class="
            store.hasRevealedToken
              ? 'bg-warn-soft text-warn-soft-fg'
              : store.settings.token.hasToken
                ? 'bg-ok-soft text-ok-soft-fg'
                : 'bg-toolbar text-fg-subtle'
          "
        >
          {{ store.hasRevealedToken ? '明文可见（60s 后自动隐藏）' : store.settings.token.hasToken ? '已生成（默认掩码）' : '未生成' }}
        </span>
      </div>
      <span class="text-xs text-fg-subtle">明文仅暂存内存，切换页面或保存后立即清空。</span>
    </div>

    <div class="flex flex-wrap items-center gap-2">
      <input
        type="text"
        readonly
        :value="tokenDisplayValue"
        data-testid="station-token-display"
        class="h-9 min-w-[220px] flex-1 rounded-md border border-border bg-toolbar px-3 font-mono text-[13px] text-fg"
      />
      <UiButton
        variant="secondary"
        size="sm"
        class="h-9"
        :disabled="!canManageToken || store.tokenLoading || !store.loaded"
        :title="canManageToken ? '显示或隐藏共享 Token 明文' : '当前账号缺少 Token 管理权限（需要管理员）'"
        data-testid="btn-toggle-station-token"
        @click="handleToggleRevealToken"
      >
        <EyeOff v-if="store.hasRevealedToken" class="size-3.5" />
        <Eye v-else class="size-3.5" />
        <span>{{ store.hasRevealedToken ? '隐藏明文' : '显示明文（60s 自动隐藏）' }}</span>
      </UiButton>
      <UiButton
        variant="secondary"
        size="sm"
        class="h-9"
        :disabled="!canManageToken || store.tokenLoading || !store.loaded"
        data-testid="btn-copy-station-token"
        @click="handleCopyToken"
      >
        <Copy class="size-3.5" />
        <span>复制 Token</span>
      </UiButton>
      <UiButton
        variant="danger"
        size="sm"
        class="h-9"
        :disabled="!canManageToken || store.tokenLoading || !store.loaded"
        data-testid="btn-regenerate-station-token"
        @click="regenerateError = ''; regenerateDialogOpen = true"
      >
        <RefreshCw class="size-3.5" :class="store.tokenLoading && 'animate-spin'" />
        <span>重新生成 Token</span>
      </UiButton>
    </div>

    <DialogRoot
      :open="regenerateDialogOpen"
      @update:open="(v) => { if (!store.tokenLoading || v) regenerateDialogOpen = v; }"
    >
      <DialogPortal>
        <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
        <DialogContent
          class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] w-[min(440px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-xl border p-5 focus:outline-none"
          data-testid="station-regenerate-token-dialog"
        >
          <div class="flex items-start justify-between gap-3">
            <div class="flex items-center gap-2.5">
              <div class="grid size-8 place-items-center rounded-full bg-ng-soft text-ng">
                <ShieldAlert class="size-4" />
              </div>
              <div>
                <DialogTitle class="text-sm font-semibold text-fg">确认重新生成共享 Token</DialogTitle>
                <DialogDescription class="text-xs text-fg-subtle">高风险凭据轮换操作</DialogDescription>
              </div>
            </div>
            <button
              type="button"
              aria-label="关闭"
              :disabled="store.tokenLoading"
              class="cv-modal-close-btn grid size-7 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg cursor-pointer disabled:opacity-40"
              @click="regenerateDialogOpen = false"
            >
              <X class="size-4" />
            </button>
          </div>

          <div class="mt-4 flex items-start gap-2 rounded-xl bg-warn-soft/85 px-3.5 py-2.5 text-xs leading-relaxed text-warn-soft-fg">
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
            <span>重新生成后当前共享 Token 将立即失效，远端 Station 需同步更新新 Token 并重启，本机 Studio 也需重启生效。</span>
          </div>

          <div
            v-if="regenerateError"
            class="mt-3 flex items-start gap-2 rounded-xl bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
            role="alert"
          >
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
            <span>{{ regenerateError }}</span>
          </div>

          <div class="mt-4 flex items-center justify-end gap-2">
            <UiButton
              variant="secondary"
              size="sm"
              :disabled="store.tokenLoading"
              data-testid="btn-cancel-regenerate-token"
              @click="regenerateDialogOpen = false"
            >
              取消
            </UiButton>
            <UiButton
              variant="danger"
              size="sm"
              :disabled="store.tokenLoading"
              data-testid="btn-confirm-regenerate-token"
              @click="handleConfirmRegenerateToken"
            >
              <Loader2 v-if="store.tokenLoading" class="size-3.5 animate-spin" />
              <span>{{ store.tokenLoading ? '生成中...' : '确认重新生成' }}</span>
            </UiButton>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
  </section>
</template>
