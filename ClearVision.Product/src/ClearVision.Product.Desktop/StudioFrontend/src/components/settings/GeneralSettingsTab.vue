<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue';
import {
  AlertTriangle,
  Loader2,
  Lock,
  Moon,
  RefreshCw,
  RotateCcw,
  Save,
  SlidersHorizontal,
  Sparkles,
  Sun,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { getCurrentTheme, setStudioTheme, type StudioTheme } from '@/lib/theme';
import { getCurrentUiStyle, setUiStyle, type StudioUiStyle } from '@/lib/uiStyle';
import { MAX_SOFTWARE_TITLE_LENGTH } from '@/types/generalSettings';
import UiButton from '@/components/ui/UiButton.vue';

const THEME_OPTIONS = [
  { value: 'light', label: '浅色', description: '高对比日间工业界面' },
  { value: 'dark', label: '深色', description: '低眩光暗室产线界面' },
] as const;

const auth = useAuthStore();
const generalStore = useGeneralSettingsStore();

const errorBanner = ref('');
const currentTheme = ref<StudioTheme>(getCurrentTheme());
const currentUiStyle = ref<StudioUiStyle>(getCurrentUiStyle());

const canUpdateSettings = computed(() => auth.hasCapability(Capabilities.SETTINGS_UPDATE));
const isReadOnly = computed(() => !canUpdateSettings.value || generalStore.safeSubset);
const busy = computed(() => generalStore.loading || generalStore.saving);
const formDisabled = computed(() => isReadOnly.value || generalStore.saving);
const canSave = computed(
  () =>
    !isReadOnly.value &&
    generalStore.loaded &&
    generalStore.revision !== null &&
    !busy.value
);
const titleLength = computed(() => generalStore.draft.softwareTitle.trim().length);

function syncLocalTheme(): void {
  currentTheme.value = getCurrentTheme();
  currentUiStyle.value = getCurrentUiStyle();
}

function handleThemeSelect(value: string): void {
  currentTheme.value = setStudioTheme(value === 'dark' ? 'dark' : 'light');
}

function handleUiStyleSelect(style: StudioUiStyle, event?: MouseEvent): void {
  currentUiStyle.value = setUiStyle(style, event);
  pushToast(
    style === 'macos' ? '已切换至 Apple macOS 原生风格' : '已回归经典稳定工作台风格',
    'info',
    2200
  );
}

async function handleLoadSettings(): Promise<void> {
  errorBanner.value = '';
  try {
    await generalStore.load({ preserveDirtyFields: true });
    if (generalStore.dirty) {
      pushToast('已同步最新服务端配置并保留您编辑过的软件标题，请复核后再保存。', 'info', 4500);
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
    if (isPersistenceConflictError(err)) {
      pushToast('常规设置存在版本冲突，当前输入已保留，请先刷新最新配置。', 'warning', 5000);
      return;
    }
    const message = describeApiError(err, '保存常规设置失败');
    errorBanner.value = message;
    pushToast(message, 'error');
  }
}

onMounted(() => {
  syncLocalTheme();
  window.addEventListener('cv:theme-changed', syncLocalTheme);
  window.addEventListener('cv:ui-style-changed', syncLocalTheme);
  void handleLoadSettings();
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', syncLocalTheme);
  window.removeEventListener('cv:ui-style-changed', syncLocalTheme);
});
</script>

<template>
  <div class="flex flex-1 flex-col gap-4" data-testid="general-settings-tab">
    <!-- 顶部概览与当前修订号（21st.dev B1 无卡片页眉） -->
    <section class="cv-settings-page-header rounded-lg border border-border bg-surface p-5 cv-shadow-card">
      <div class="flex flex-wrap items-start justify-between gap-3">
        <div class="min-w-0 space-y-1">
          <div class="flex flex-wrap items-center gap-2">
            <SlidersHorizontal class="size-4 shrink-0 text-action" />
            <h2 class="text-[18px] font-semibold tracking-[-0.02em] text-fg">常规设置</h2>
            <span class="rounded-full border border-transparent bg-toolbar px-2.5 py-0.5 font-mono text-[11.5px] tabular-nums text-fg-muted" data-testid="general-revision-badge">
              rev #{{ generalStore.revision ?? '--' }}
            </span>
            <span v-if="generalStore.dirty" class="rounded-full border border-transparent bg-warn-soft px-2.5 py-0.5 text-[11.5px] font-medium text-warn-soft-fg" data-testid="general-dirty-badge">
              未保存修改
            </span>
          </div>
          <p class="text-xs text-fg-muted">配置系统顶部展示的软件标题与当前终端的外观主题偏好。</p>
        </div>

        <UiButton variant="secondary" size="sm" :disabled="busy" data-testid="btn-general-reload" @click="handleLoadSettings()">
          <RefreshCw class="size-3.5" :class="generalStore.loading && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>
      </div>
    </section>

    <!-- 只读 / 非管理员安全子集提示 -->
    <div v-if="isReadOnly" class="flex items-start gap-2 rounded-xl border border-transparent bg-info-soft px-4 py-3 text-xs text-info-soft-fg" role="status" data-testid="general-readonly-banner">
      <Lock class="mt-0.5 size-3.5 shrink-0 text-info" />
      <div>
        <p class="font-semibold">{{ generalStore.safeSubset ? '非管理员安全子集（只读模式）' : '只读模式（需要管理员权限）' }}</p>
        <p class="mt-0.5 opacity-90">
          {{
            generalStore.safeSubset
              ? '软件标题需要管理员权限修改；下方本机外观主题偏好可随时自由切换。'
              : '当前账号缺少系统设置修改权限（settings.update），软件标题已禁用编辑。'
          }}
        </p>
      </div>
    </div>

    <!-- 409 版本冲突横幅（保留用户输入） -->
    <div v-if="generalStore.conflictRevision !== null" class="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg" role="alert" data-testid="general-conflict-banner">
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-4 shrink-0 text-ng" />
        <div>
          <p class="font-semibold">常规设置存在版本冲突（服务端已更新至 rev #{{ generalStore.conflictRevision }}）</p>
          <p class="mt-0.5 opacity-90">您的当前输入已保留，尚未覆盖服务端内容。点击「刷新最新配置」同步基线后再保存。</p>
        </div>
      </div>
      <UiButton variant="danger" size="xs" :disabled="busy" data-testid="btn-general-refresh-latest" @click="handleLoadSettings()">
        <RefreshCw class="size-3.5" :class="generalStore.loading && 'animate-spin'" />
        <span>刷新最新配置</span>
      </UiButton>
    </div>

    <!-- 统一错误提示横幅 -->
    <div v-if="errorBanner" class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg" role="alert" data-testid="general-error-banner">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <!-- 基础配置：软件标题（服务端持久化） -->
    <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card">
      <h3 class="mb-3.5 text-[14px] font-semibold text-fg">站点标识</h3>

      <div class="grid max-w-2xl gap-1.5">
        <div class="flex items-baseline justify-between gap-2">
          <label for="general-software-title" class="text-xs font-medium text-fg-muted">软件标题</label>
          <span class="font-mono text-xs tabular-nums text-fg-subtle">{{ titleLength }} / {{ MAX_SOFTWARE_TITLE_LENGTH }}</span>
        </div>
        <input
          id="general-software-title"
          type="text"
          :maxlength="MAX_SOFTWARE_TITLE_LENGTH"
          :value="generalStore.draft.softwareTitle"
          :disabled="formDisabled"
          placeholder="ClearVision 检测站"
          data-testid="general-software-title-input"
          class="h-9 rounded-md border border-border bg-surface px-3 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
          @input="generalStore.updateDraft({ softwareTitle: ($event.target as HTMLInputElement).value })"
        />
        <p class="text-xs text-fg-subtle">允许 1 - {{ MAX_SOFTWARE_TITLE_LENGTH }} 个字符，将显示在系统顶部全局标题栏与浏览器标签页。</p>
      </div>

      <div class="mt-5 flex flex-wrap items-center justify-between gap-3 border-t border-[var(--cv-hairline)] pt-3.5">
        <p class="text-xs text-fg-subtle">仅保存常规设置，不会覆盖其他系统配置。</p>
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

    <!-- 外观偏好（本机前端单一真相源，实时生效，全角色可用） -->
    <section class="cv-mac-card rounded-lg border border-border bg-surface p-5 cv-shadow-card" data-testid="general-appearance-section">
      <div class="mb-4 flex items-center gap-2">
        <Sun v-if="currentTheme === 'light'" class="size-4 text-action" />
        <Moon v-else class="size-4 text-action" />
        <h3 class="text-[14px] font-semibold text-fg">本机外观与界面风格</h3>
        <span class="rounded-full border border-transparent bg-toolbar px-2.5 py-0.5 text-[11.5px] font-medium text-fg-muted">即时生效</span>
      </div>

      <div class="grid max-w-2xl gap-5">
        <!-- 界面风格一键切换（macOS 原生美学 / 回归稳定经典 UI） -->
        <div class="grid gap-2">
          <div class="flex flex-wrap items-center justify-between gap-2">
            <span class="text-xs font-medium text-fg-muted">界面风格</span>
            <span class="text-[11.5px] text-fg-subtle">支持随时一键回归稳定经典工作台</span>
          </div>
          <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
            <button
              type="button"
              data-testid="btn-ui-style-macos"
              :aria-pressed="currentUiStyle === 'macos'"
              class="cv-mac-tactile flex cursor-pointer items-start gap-3 rounded-xl p-3.5 text-left transition-all"
              :class="
                currentUiStyle === 'macos'
                  ? 'bg-surface text-fg ring-2 ring-action/75 shadow-sm'
                  : 'bg-toolbar/75 text-fg-muted hover:bg-surface-2 hover:text-fg'
              "
              @click="handleUiStyleSelect('macos', $event)"
            >
              <span
                class="mt-0.5 grid size-8 shrink-0 place-items-center rounded-lg transition-colors"
                :class="currentUiStyle === 'macos' ? 'bg-action text-action-fg' : 'bg-surface text-fg-muted shadow-xs'"
              >
                <Sparkles class="size-4" />
              </span>
              <span class="min-w-0">
                <span class="block text-[13px] font-semibold">Apple macOS 风格</span>
                <span class="mt-0.5 block text-[11.5px] leading-snug text-fg-muted">悬浮玻璃侧栏、分组胶囊顶栏与 Pro 石墨灰暗房</span>
              </span>
            </button>

            <button
              type="button"
              data-testid="btn-ui-style-classic"
              :aria-pressed="currentUiStyle === 'classic'"
              class="cv-mac-tactile flex cursor-pointer items-start gap-3 rounded-xl p-3.5 text-left transition-all"
              :class="
                currentUiStyle === 'classic'
                  ? 'bg-surface text-fg ring-2 ring-action/75 shadow-sm'
                  : 'bg-toolbar/75 text-fg-muted hover:bg-surface-2 hover:text-fg'
              "
              @click="handleUiStyleSelect('classic', $event)"
            >
              <span
                class="mt-0.5 grid size-8 shrink-0 place-items-center rounded-lg transition-colors"
                :class="currentUiStyle === 'classic' ? 'bg-action text-action-fg' : 'bg-surface text-fg-muted shadow-xs'"
              >
                <SlidersHorizontal class="size-4" />
              </span>
              <span class="min-w-0">
                <span class="block text-[13px] font-semibold">经典工作台（稳定回归）</span>
                <span class="mt-0.5 block text-[11.5px] leading-snug text-fg-muted">保留原双层顶栏与朱砂工业界面布局</span>
              </span>
            </button>
          </div>
        </div>

        <div class="flex flex-wrap items-center justify-between gap-4 border-t border-[var(--cv-hairline)] pt-4">
          <div class="min-w-0">
            <div class="text-[13px] font-medium text-fg">明暗主题</div>
            <p class="mt-0.5 text-xs text-fg-subtle">仅保存在当前浏览器本地偏好中，与全局明暗按钮及命令面板实时同步。</p>
          </div>
          <div
            class="cv-mac-segment-track inline-flex h-8.5 shrink-0 items-center rounded-full bg-toolbar p-0.5"
            role="group"
            aria-label="界面主题"
            data-testid="general-theme-select"
          >
            <button
              v-for="opt in THEME_OPTIONS"
              :key="opt.value"
              type="button"
              :aria-pressed="currentTheme === opt.value"
              :title="opt.description"
              class="inline-flex h-7 items-center gap-1.5 rounded-full px-3 text-xs font-medium transition-all cursor-pointer"
              :class="
                currentTheme === opt.value
                  ? 'cv-mac-segment-thumb bg-surface text-fg shadow-2xs'
                  : 'text-fg-muted hover:text-fg'
              "
              @click="handleThemeSelect(opt.value)"
            >
              <Sun v-if="opt.value === 'light'" class="size-3.5" />
              <Moon v-else class="size-3.5" />
              <span>{{ opt.label }}</span>
            </button>
          </div>
        </div>
      </div>
    </section>
  </div>
</template>
