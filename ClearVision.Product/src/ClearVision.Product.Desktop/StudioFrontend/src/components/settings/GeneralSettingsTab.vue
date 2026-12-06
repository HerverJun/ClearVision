<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import {
  DialogClose, DialogContent, DialogDescription, DialogOverlay, DialogPortal, DialogRoot, DialogTitle,
} from 'reka-ui';
import {
  AlertTriangle, KeyRound, Loader2, Lock, RefreshCw, RotateCcw, Save, SlidersHorizontal, X,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import {
  isAppConfigRevisionConflictError,
  isCameraRuntimeConflictError,
  useGeneralSettingsStore,
} from '@/stores/generalSettings';
import { ApiError, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { applyStudioTheme, type StudioTheme } from '@/lib/theme';
import { MAX_SOFTWARE_TITLE_LENGTH } from '@/types/generalSettings';
import ChangePasswordDialog from '@/components/shell/ChangePasswordDialog.vue';
import UiButton from '@/components/ui/UiButton.vue';

const auth = useAuthStore();
const generalStore = useGeneralSettingsStore();

const errorBanner = ref('');
const partialResetBanner = ref('');
const changePasswordOpen = ref(false);
const resetConfirmOpen = ref(false);

const CAMERA_RUNTIME_CONFLICT_NOTICE =
  '当前存在活跃的相机采集或预览，请先停止相机采集后再恢复默认设置。';

const canUpdateSettings = computed(() => auth.hasCapability(Capabilities.SETTINGS_UPDATE));
const canResetSettings = computed(() => auth.hasCapability(Capabilities.SETTINGS_RESET));
const isReadOnly = computed(() => !canUpdateSettings.value || generalStore.safeSubset);
const partialResetPending = computed(() => Boolean(partialResetBanner.value));
const busy = computed(() => generalStore.loading || generalStore.saving || generalStore.resetting);
const formDisabled = computed(
  () => isReadOnly.value || partialResetPending.value || generalStore.saving || generalStore.resetting
);
const canSave = computed(
  () =>
    !isReadOnly.value &&
    !partialResetPending.value &&
    generalStore.loaded &&
    generalStore.revision !== null &&
    !busy.value
);
const canTriggerReset = computed(
  () =>
    canResetSettings.value &&
    !partialResetPending.value &&
    generalStore.loaded &&
    generalStore.revision !== null &&
    !busy.value
);
const titleLength = computed(() => generalStore.draft.softwareTitle.trim().length);
const minimumPasswordLength = computed(() => auth.passwordPolicy.minimumLength);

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

async function handleLoadSettings(): Promise<void> {
  errorBanner.value = '';
  const isPartialReset = partialResetPending.value;
  try {
    const refreshed = await generalStore.load({ preserveDirtyFields: !isPartialReset });
    if (isPartialReset) {
      applyStudioTheme(refreshed.theme);
      partialResetBanner.value = '';
    } else {
      try {
        if (window.localStorage.getItem('cv_theme') === null) {
          applyStudioTheme(refreshed.theme, { persist: false });
        }
      } catch {
        // ignore storage access failure
      }
      if (generalStore.dirty) {
        pushToast('已同步最新服务端配置并仅保留您编辑过的字段，请复核后再保存。', 'info', 4500);
      }
    }
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorBanner.value = describeApiError(err, '加载常规设置失败');
    pushToast(errorBanner.value, 'error');
  }
}

async function handleSaveSettings(): Promise<void> {
  errorBanner.value = '';
  const trimmedTitle = generalStore.draft.softwareTitle.trim();
  if (!trimmedTitle) {
    errorBanner.value = '软件标题不能为空（1 - 80 个字符）。';
    return;
  }
  if (trimmedTitle.length > MAX_SOFTWARE_TITLE_LENGTH) {
    errorBanner.value = `软件标题不能超过 ${MAX_SOFTWARE_TITLE_LENGTH} 个字符。`;
    return;
  }

  try {
    const result = await generalStore.save();
    pushToast(result.message, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    if (isAppConfigRevisionConflictError(err)) {
      pushToast('常规设置存在版本冲突，当前输入已保留，请先刷新最新配置。', 'warning', 5000);
      return;
    }
    const message = describeApiError(err, '保存常规设置失败');
    errorBanner.value = message;
    pushToast(message, 'error');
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
    pushToast(result.message, 'success');
  } catch (err) {
    resetConfirmOpen.value = false;
    if (isStaleSessionError(err)) return;
    if (err instanceof ApiError && err.status === 503 && err.payload?.appConfigCommitted === true) {
      partialResetBanner.value = formatPartialResetNotice(err);
      pushToast(partialResetBanner.value, 'warning', 6000);
      return;
    }
    if (isCameraRuntimeConflictError(err)) {
      errorBanner.value = CAMERA_RUNTIME_CONFLICT_NOTICE;
      pushToast(CAMERA_RUNTIME_CONFLICT_NOTICE, 'error');
      return;
    }
    if (isAppConfigRevisionConflictError(err)) {
      pushToast('常规设置存在版本冲突，当前输入已保留，请先刷新最新配置。', 'warning', 5000);
      return;
    }
    const message = describeApiError(err, '恢复默认设置失败');
    errorBanner.value = message;
    pushToast(message, 'error');
  }
}

onMounted(() => {
  void handleLoadSettings();
});
</script>

<template>
  <div class="flex h-full flex-col gap-4 overflow-y-auto bg-bg p-4" data-testid="general-settings-tab">
    <!-- 顶部概览与当前修订号 -->
    <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card">
      <div class="flex flex-wrap items-start justify-between gap-3">
        <div class="min-w-0 space-y-1">
          <div class="flex flex-wrap items-center gap-2">
            <SlidersHorizontal class="size-4 shrink-0 text-action" />
            <h2 class="text-sm font-semibold text-fg">常规设置</h2>
            <span class="rounded border border-border bg-toolbar px-1.5 py-0.5 font-mono text-[11px] tabular-nums text-fg-muted" data-testid="general-revision-badge">
              rev #{{ generalStore.revision ?? '--' }}
            </span>
            <span v-if="generalStore.dirty" class="rounded border border-warn/35 bg-warn-soft px-1.5 py-0.5 text-[11px] font-medium text-warn-soft-fg" data-testid="general-dirty-badge">
              未保存修改
            </span>
          </div>
          <p class="text-xs text-fg-muted">配置软件全局标题、界面主题与启动兼容项，并管理当前账号密码或重置默认配置。</p>
        </div>

        <UiButton variant="ghost" size="xs" :disabled="busy" data-testid="btn-general-reload" @click="handleLoadSettings()">
          <RefreshCw class="size-3.5" :class="generalStore.loading && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>
      </div>
    </section>

    <!-- 只读 / 非管理员安全子集提示 -->
    <div v-if="isReadOnly" class="flex items-start gap-2 rounded-lg border border-info/30 bg-info-soft px-3.5 py-2.5 text-xs text-info-soft-fg" role="status" data-testid="general-readonly-banner">
      <Lock class="mt-0.5 size-3.5 shrink-0 text-info" />
      <div>
        <p class="font-semibold">{{ generalStore.safeSubset ? '非管理员安全子集（只读模式）' : '只读模式（需要管理员权限）' }}</p>
        <p class="mt-0.5 opacity-90">
          {{
            generalStore.safeSubset
              ? '当前接口仅返回安全配置子集，常规设置项仅供只读查看；修改与恢复默认需要管理员权限。'
              : '当前账号缺少系统设置修改权限（settings.update），常规设置项已禁用编辑。'
          }}
        </p>
      </div>
    </div>

    <!-- 409 版本冲突横幅（保留用户输入） -->
    <div v-if="generalStore.conflictRevision !== null" class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-ng/35 bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg" role="alert" data-testid="general-conflict-banner">
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-4 shrink-0 text-ng" />
        <div>
          <p class="font-semibold">常规设置存在版本冲突（服务端已更新至 rev #{{ generalStore.conflictRevision }}）</p>
          <p class="mt-0.5 opacity-90">您的当前输入已保留，尚未覆盖服务端内容。点击「刷新最新配置」将同步服务端最新基线并仅保留您编辑过的字段，请复核后再保存。</p>
        </div>
      </div>
      <UiButton variant="danger" size="xs" :disabled="busy" data-testid="btn-general-refresh-latest" @click="handleLoadSettings()">
        <RefreshCw class="size-3.5" :class="generalStore.loading && 'animate-spin'" />
        <span>刷新最新配置</span>
      </UiButton>
    </div>

    <!-- 503 部分重置成功提示横幅 -->
    <div v-if="partialResetBanner" class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-warn/35 bg-warn-soft px-4 py-3 text-xs text-warn-soft-fg" role="alert" data-testid="general-partial-reset-banner">
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-4 shrink-0 text-warn" />
        <span>{{ partialResetBanner }}</span>
      </div>
      <UiButton variant="secondary" size="xs" :disabled="busy" data-testid="btn-general-partial-refresh" @click="handleLoadSettings()">
        <RefreshCw class="size-3.5" :class="generalStore.loading && 'animate-spin'" />
        <span>刷新最新配置</span>
      </UiButton>
    </div>

    <!-- 统一错误提示横幅 -->
    <div v-if="errorBanner" class="flex items-start gap-2 rounded-lg border border-ng/30 bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg" role="alert" data-testid="general-error-banner">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <!-- 基础配置表单 -->
    <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card">
      <h3 class="mb-3 text-[13px] font-semibold text-fg">基础配置</h3>

      <div class="grid grid-cols-1 gap-4 md:grid-cols-2">
        <div class="grid gap-1">
          <div class="flex items-baseline justify-between gap-2">
            <label for="general-software-title" class="text-xs font-medium text-fg-muted">软件标题</label>
            <span class="font-mono text-[11px] tabular-nums text-fg-subtle">{{ titleLength }} / {{ MAX_SOFTWARE_TITLE_LENGTH }}</span>
          </div>
          <input
            id="general-software-title"
            type="text"
            :maxlength="MAX_SOFTWARE_TITLE_LENGTH"
            :value="generalStore.draft.softwareTitle"
            :disabled="formDisabled"
            placeholder="ClearVision 检测站"
            data-testid="general-software-title-input"
            class="h-8 rounded-md border border-border bg-surface px-2.5 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            @input="generalStore.updateDraft({ softwareTitle: ($event.target as HTMLInputElement).value })"
          />
          <p class="text-[11px] text-fg-subtle">允许 1 - {{ MAX_SOFTWARE_TITLE_LENGTH }} 个字符，将显示在系统顶部全局标题栏上。</p>
        </div>

        <div class="grid gap-1">
          <label for="general-theme-select" class="text-xs font-medium text-fg-muted">界面主题</label>
          <select
            id="general-theme-select"
            :value="generalStore.draft.theme"
            :disabled="formDisabled"
            data-testid="general-theme-select"
            class="h-8 rounded-md border border-border bg-surface px-2.5 text-xs text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            @change="generalStore.updateDraft({ theme: ($event.target as HTMLSelectElement).value as StudioTheme })"
          >
            <option value="light">浅色主题（Light）</option>
            <option value="dark">深色主题（Dark）</option>
          </select>
          <p class="text-[11px] text-fg-subtle">保存成功后立即应用并同步当前窗口主题。</p>
        </div>
      </div>

      <!-- 开机自启（只读禁用兼容项） -->
      <div class="mt-4 border-t border-border/70 pt-3">
        <label class="flex items-start gap-2.5 text-xs text-fg-muted">
          <input
            id="general-auto-start"
            type="checkbox"
            :checked="generalStore.config.autoStart"
            disabled
            data-testid="general-auto-start-checkbox"
            class="mt-0.5 size-3.5 accent-action opacity-60"
          />
          <span class="space-y-0.5">
            <span class="flex flex-wrap items-center gap-1.5 font-medium text-fg">
              <span>开机自动启动软件</span>
              <span class="rounded border border-border bg-toolbar px-1.5 py-0.25 text-[10px] font-normal text-fg-subtle">只读兼容项</span>
            </span>
            <span class="block text-[11px] text-fg-subtle">暂未启用，需安装器支持，不写 Windows 启动项；旧配置值仅作只读展示，保存时不提交此字段。</span>
          </span>
        </label>
      </div>

      <!-- 单一保存操作栏 -->
      <div class="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-border/70 pt-3">
        <p class="text-[11px] text-fg-subtle">仅提交常规设置域（saveScope = general），不覆盖其他系统设置（乐观锁版本控制）。</p>
        <div class="flex flex-wrap items-center gap-2">
          <UiButton variant="secondary" size="sm" :disabled="formDisabled || !generalStore.dirty" data-testid="btn-general-discard" @click="generalStore.discardChanges()">
            <RotateCcw class="size-3.5" />
            <span>还原修改</span>
          </UiButton>
          <UiButton
            variant="primary"
            size="sm"
            :disabled="!canSave"
            :title="isReadOnly ? '当前账号没有修改常规设置的权限（需要管理员）' : '保存常规设置'"
            data-testid="btn-general-save"
            @click="handleSaveSettings"
          >
            <Loader2 v-if="generalStore.saving" class="size-3.5 animate-spin" />
            <Save v-else class="size-3.5" />
            <span>{{ generalStore.saving ? '保存中...' : '保存常规设置' }}</span>
          </UiButton>
        </div>
      </div>
    </section>

    <!-- 独立操作区：账号密码与恢复默认设置 -->
    <section class="rounded-lg border border-border bg-surface p-4 cv-shadow-card">
      <h3 class="mb-3 text-[13px] font-semibold text-fg">账号安全与配置重置</h3>

      <div class="divide-y divide-border/70">
        <div class="flex flex-wrap items-center justify-between gap-3 pb-3.5">
          <div class="min-w-0 space-y-0.5">
            <p class="text-xs font-medium text-fg">修改当前账号密码</p>
            <p class="text-[11px] text-fg-subtle">
              当前账号：{{ auth.user?.username || '--' }}（{{ auth.roleLabel }}）
              <span v-if="minimumPasswordLength">· 密码最小长度 {{ minimumPasswordLength }} 位</span>
              ；修改成功后当前会话会立即失效并需重新登录。
            </p>
          </div>
          <UiButton variant="secondary" size="sm" data-testid="btn-general-change-password" @click="changePasswordOpen = true">
            <KeyRound class="size-3.5" />
            <span>修改当前账号密码</span>
          </UiButton>
        </div>

        <div class="flex flex-wrap items-center justify-between gap-3 pt-3.5">
          <div class="min-w-0 space-y-0.5">
            <p class="text-xs font-medium text-ng-soft-fg">恢复默认设置</p>
            <p class="text-[11px] text-fg-subtle">将重置软件标题与界面主题、相机绑定与触发、PLC/TCP 通讯、生产运行保护、文件存储策略、安全策略与 AI 模型配置；不会重置用户账号与工站通讯。</p>
          </div>
          <UiButton
            variant="danger"
            size="sm"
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
      </div>
    </section>

    <!-- 复用全局改密弹窗 -->
    <ChangePasswordDialog v-model:open="changePasswordOpen" />

    <!-- 恢复默认设置二次确认弹窗 -->
    <DialogRoot :open="resetConfirmOpen" @update:open="handleResetDialogChange">
      <DialogPortal>
        <DialogOverlay class="fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
        <DialogContent
          class="fixed top-1/2 left-1/2 z-[160] w-[min(440px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 rounded-[10px] border border-border bg-surface p-5 cv-shadow-float focus:outline-none"
          data-testid="general-reset-confirm-dialog"
        >
          <div class="flex items-start justify-between gap-3">
            <div class="flex items-center gap-2.5">
              <span class="grid size-8 shrink-0 place-items-center rounded-lg border border-ng/30 bg-ng-soft text-ng">
                <AlertTriangle class="size-4" />
              </span>
              <DialogTitle class="text-sm font-semibold text-fg">确认恢复默认设置</DialogTitle>
            </div>
            <DialogClose as-child>
              <button
                type="button"
                :disabled="generalStore.resetting"
                aria-label="关闭"
                class="inline-flex size-7 cursor-pointer items-center justify-center rounded-md text-fg-subtle hover:bg-surface-2 hover:text-fg disabled:opacity-40"
              >
                <X class="size-4" />
              </button>
            </DialogClose>
          </div>

          <DialogDescription as="div" class="mt-3 space-y-2 text-xs leading-relaxed text-fg-muted">
            <p>此操作将立即重置以下配置并写入本机配置文件，当前未保存的修改将会丢失：</p>
            <ul class="list-disc space-y-1 pl-4 text-[11px] text-fg">
              <li>软件标题与界面主题、相机绑定与触发、PLC/TCP 通讯</li>
              <li>生产运行保护、文件存储策略与 AI 模型配置</li>
              <li><strong>安全策略（密码最小长度恢复为 6 位、登录失败锁定阈值恢复为 5 次）</strong></li>
            </ul>
            <p class="rounded-md border border-border bg-toolbar px-3 py-2 text-[11px] text-fg-subtle">
              说明：不会重置用户账号与密码，也不会重置工站通讯及共享 Token（Station 专用配置）。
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
  </div>
</template>
