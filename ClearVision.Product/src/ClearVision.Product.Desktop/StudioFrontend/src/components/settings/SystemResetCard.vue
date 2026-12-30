<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import {
  DialogClose,
  DialogContent,
  DialogDescription,
  DialogOverlay,
  DialogPortal,
  DialogRoot,
  DialogTitle,
} from 'reka-ui';
import { AlertTriangle, Loader2, RefreshCw, RotateCcw, X } from 'lucide-vue-next';
import { ApiError, describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { useAuthStore } from '@/stores/auth';
import { isCameraRuntimeConflictError, useGeneralSettingsStore } from '@/stores/generalSettings';
import UiButton from '@/components/ui/UiButton.vue';

const CAMERA_RUNTIME_CONFLICT_NOTICE =
  '当前存在活跃的相机采集或预览，请先停止相机采集后再恢复默认设置。';

const emit = defineEmits<{
  'reset-committed': [];
}>();

const auth = useAuthStore();
const generalStore = useGeneralSettingsStore();

const errorBanner = ref('');
const partialResetBanner = ref('');
const resetConfirmOpen = ref(false);

const canResetSettings = computed(() => auth.hasCapability(Capabilities.SETTINGS_RESET));
const partialResetPending = computed(() => Boolean(partialResetBanner.value));
const busy = computed(() => generalStore.loading || generalStore.resetting);
const canTriggerReset = computed(
  () =>
    canResetSettings.value &&
    !partialResetPending.value &&
    generalStore.loaded &&
    generalStore.revision !== null &&
    !busy.value
);

function formatPartialResetNotice(err: ApiError): string {
  const rawRev = err.payload?.appConfigRevision;
  const revNum = typeof rawRev === 'number' && Number.isFinite(rawRev) ? rawRev : null;
  const revText = revNum !== null ? `（已落盘至 rev #${revNum}）` : '';
  const detail =
    typeof err.payload?.publicMessage === 'string' && err.payload.publicMessage.trim()
      ? `：${err.payload.publicMessage.trim()}`
      : '';
  return `应用配置（常规设置、相机、通讯、运行保护、文件存储与安全策略）已重置落盘${revText}，仅 AI 模型配置重置失败${detail}，请先刷新最新配置再复核。`;
}

async function handleRefreshConfig(): Promise<void> {
  errorBanner.value = '';
  const isPartialReset = partialResetPending.value;
  try {
    await generalStore.load({ preserveDirtyFields: !isPartialReset });
    if (isPartialReset) {
      partialResetBanner.value = '';
    }
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorBanner.value = describeApiError(err, '刷新系统配置版本失败');
    pushToast(errorBanner.value, 'error');
  }
}

function handleResetDialogChange(next: boolean): void {
  if (generalStore.resetting && !next) return;
  resetConfirmOpen.value = next;
}

async function handleConfirmResetAll(): Promise<void> {
  errorBanner.value = '';
  try {
    const result = await generalStore.resetAll();
    resetConfirmOpen.value = false;
    emit('reset-committed');
    pushToast(result.message, 'success');
  } catch (err) {
    resetConfirmOpen.value = false;
    if (isStaleSessionError(err)) return;
    if (err instanceof ApiError && err.status === 503 && err.payload?.appConfigCommitted === true) {
      partialResetBanner.value = formatPartialResetNotice(err);
      emit('reset-committed');
      pushToast(partialResetBanner.value, 'warning', 6000);
      return;
    }
    if (isCameraRuntimeConflictError(err)) {
      errorBanner.value = CAMERA_RUNTIME_CONFLICT_NOTICE;
      pushToast(CAMERA_RUNTIME_CONFLICT_NOTICE, 'error');
      return;
    }
    if (isPersistenceConflictError(err)) {
      pushToast('系统配置存在版本冲突，请先刷新最新配置版本后再执行恢复默认。', 'warning', 5000);
      return;
    }
    const message = describeApiError(err, '恢复默认设置失败');
    errorBanner.value = message;
    pushToast(message, 'error');
  }
}

onMounted(() => {
  if (canResetSettings.value && (!generalStore.loaded || generalStore.revision === null)) {
    void handleRefreshConfig();
  }
});
</script>

<template>
  <section class="rounded-lg border border-ng/25 bg-surface p-5 ring-1 ring-ng/15 cv-shadow-card" data-testid="system-reset-card">
    <div class="flex flex-col gap-3 sm:flex-row sm:items-center sm:justify-between">
      <div class="min-w-0 flex-1 space-y-1">
        <div class="flex flex-wrap items-center gap-2">
          <RotateCcw class="size-4 shrink-0 text-ng" />
          <h3 class="text-[14px] font-semibold text-ng-soft-fg">危险操作 · 恢复默认设置</h3>
          <span class="rounded-full border border-transparent bg-toolbar px-2.5 py-0.5 font-mono text-[11.5px] tabular-nums text-fg-muted">
            rev #{{ generalStore.revision ?? '--' }}
          </span>
        </div>
        <p class="text-xs leading-relaxed text-fg-muted">
          将重置软件标题、相机绑定与触发、PLC / TCP / 串口通讯、生产运行保护、文件存储策略、安全策略与 AI 模型配置；不会重置本机外观主题偏好、用户账号与工站通讯。
        </p>
      </div>

      <UiButton
        variant="danger"
        size="sm"
        class="shrink-0"
        :disabled="!canTriggerReset"
        :title="canResetSettings ? '将系统设置与 AI 模型配置恢复默认值' : '当前账号缺少恢复默认设置权限（settings.reset）'"
        data-testid="btn-general-reset-all"
        @click="resetConfirmOpen = true"
      >
        <Loader2 v-if="generalStore.resetting" class="size-3.5 animate-spin" />
        <RotateCcw v-else class="size-3.5" />
        <span>{{ generalStore.resetting ? '恢复中...' : '恢复默认设置' }}</span>
      </UiButton>
    </div>

    <div
      v-if="generalStore.conflictRevision !== null"
      class="mt-3.5 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      role="alert"
      data-testid="general-conflict-banner"
    >
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-4 shrink-0 text-ng" />
        <span>系统配置已更新至 rev #{{ generalStore.conflictRevision }}，请先刷新最新版本号后再执行恢复默认。</span>
      </div>
      <UiButton variant="danger" size="xs" :disabled="busy" data-testid="btn-general-refresh-latest" @click="handleRefreshConfig">
        <RefreshCw class="size-3.5" :class="generalStore.loading && 'animate-spin'" />
        <span>刷新最新配置</span>
      </UiButton>
    </div>

    <div
      v-if="partialResetBanner"
      class="mt-3.5 flex flex-wrap items-center justify-between gap-3 rounded-xl border border-transparent bg-warn-soft px-3.5 py-2.5 text-xs text-warn-soft-fg"
      role="alert"
      data-testid="general-partial-reset-banner"
    >
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-4 shrink-0 text-warn" />
        <span>{{ partialResetBanner }}</span>
      </div>
      <UiButton variant="secondary" size="xs" :disabled="busy" data-testid="btn-general-partial-refresh" @click="handleRefreshConfig">
        <RefreshCw class="size-3.5" :class="generalStore.loading && 'animate-spin'" />
        <span>刷新最新配置</span>
      </UiButton>
    </div>

    <div
      v-if="errorBanner"
      class="mt-3.5 flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      role="alert"
      data-testid="general-error-banner"
    >
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <DialogRoot :open="resetConfirmOpen" @update:open="handleResetDialogChange">
      <DialogPortal>
        <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
        <DialogContent
          class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] w-[min(440px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-xl border p-5 focus:outline-none"
          data-testid="general-reset-confirm-dialog"
        >
          <div class="flex items-start justify-between gap-3">
            <div class="flex items-center gap-2.5">
              <span class="grid size-8 shrink-0 place-items-center rounded-full bg-ng-soft text-ng">
                <AlertTriangle class="size-4" />
              </span>
              <DialogTitle class="text-sm font-semibold text-fg">确认恢复默认设置</DialogTitle>
            </div>
            <DialogClose as-child>
              <button
                type="button"
                :disabled="generalStore.resetting"
                aria-label="关闭"
                class="cv-modal-close-btn inline-flex size-7 cursor-pointer items-center justify-center rounded-md text-fg-subtle hover:bg-surface-2 hover:text-fg disabled:opacity-40"
              >
                <X class="size-4" />
              </button>
            </DialogClose>
          </div>

          <DialogDescription as="div" class="mt-3 space-y-2 text-xs leading-relaxed text-fg-muted">
            <p>此操作将立即重置以下配置并写入本机配置文件，当前未保存的修改将会丢失：</p>
            <ul class="list-disc space-y-1 pl-4 text-xs text-fg">
              <li>软件标题、相机绑定与触发、PLC / TCP / 串口通讯</li>
              <li>生产运行保护、文件存储策略与 AI 模型配置</li>
              <li><strong>安全策略（密码最小长度恢复为 6 位、登录失败锁定阈值恢复为 5 次）</strong></li>
            </ul>
            <p class="rounded-xl bg-toolbar/60 px-3.5 py-2.5 text-xs text-fg-subtle">
              说明：不会重置本机界面主题偏好、用户账号与密码，也不会重置工站通讯及共享 Token。
            </p>
          </DialogDescription>

          <div class="mt-5 flex items-center justify-end gap-2">
            <UiButton variant="secondary" size="sm" :disabled="generalStore.resetting" data-testid="btn-general-reset-cancel" @click="resetConfirmOpen = false">
              取消
            </UiButton>
            <UiButton variant="danger" size="sm" :disabled="generalStore.resetting" data-testid="btn-general-reset-confirm" @click="handleConfirmResetAll">
              <Loader2 v-if="generalStore.resetting" class="size-3.5 animate-spin" />
              <span>{{ generalStore.resetting ? '恢复中...' : '确认恢复默认' }}</span>
            </UiButton>
          </div>
        </DialogContent>
      </DialogPortal>
    </DialogRoot>
  </section>
</template>
