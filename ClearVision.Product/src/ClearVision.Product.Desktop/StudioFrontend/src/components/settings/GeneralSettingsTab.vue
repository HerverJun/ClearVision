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
  Sun,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useGeneralSettingsStore } from '@/stores/generalSettings';
import { describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import { getCurrentTheme, setStudioTheme, type StudioTheme } from '@/lib/theme';
import { MAX_SOFTWARE_TITLE_LENGTH } from '@/types/generalSettings';
import MacSettingsGroup from '@/components/ui/MacSettingsGroup.vue';
import MacSettingsRow from '@/components/ui/MacSettingsRow.vue';
import UiButton from '@/components/ui/UiButton.vue';

const THEME_OPTIONS = [
  { value: 'light', label: '浅色', description: '纯白文档画布与发丝线层次' },
  { value: 'dark', label: '深色', description: '低眩光石墨暗房工作环境' },
] as const;

const auth = useAuthStore();
const generalStore = useGeneralSettingsStore();

const errorBanner = ref('');
const currentTheme = ref<StudioTheme>(getCurrentTheme());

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
}

function handleThemeSelect(value: string, event?: MouseEvent): void {
  currentTheme.value = setStudioTheme(value === 'dark' ? 'dark' : 'light', event);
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
  void handleLoadSettings();
});

onBeforeUnmount(() => {
  window.removeEventListener('cv:theme-changed', syncLocalTheme);
});
</script>

<template>
  <div class="flex flex-1 flex-col gap-5" data-testid="general-settings-tab">
    <!-- Native Hairline Section Header -->
    <header class="cv-settings-page-header flex flex-wrap items-center justify-between gap-3">
      <div class="min-w-0 space-y-0.5">
        <div class="flex flex-wrap items-center gap-2">
          <SlidersHorizontal class="size-4 shrink-0 text-action" />
          <h2 class="text-[17px] font-semibold tracking-[-0.02em] text-fg">常规设置</h2>
          <span
            class="rounded-full bg-toolbar px-2 py-0.5 font-mono text-[11px] tabular-nums text-fg-muted"
            data-testid="general-revision-badge"
          >
            rev #{{ generalStore.revision ?? '--' }}
          </span>
          <span
            v-if="generalStore.dirty"
            class="rounded-full bg-warn-soft px-2 py-0.5 text-[11px] font-medium text-warn-soft-fg"
            data-testid="general-dirty-badge"
          >
            未保存修改
          </span>
        </div>
        <p class="text-xs text-fg-muted">配置系统顶部展示的软件标题与当前终端的外观主题偏好。</p>
      </div>

      <div class="flex items-center gap-2">
        <UiButton variant="secondary" size="sm" :disabled="busy" data-testid="btn-general-reload" @click="handleLoadSettings()">
          <RefreshCw class="size-3.5" :class="generalStore.loading && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>
        <UiButton
          v-if="generalStore.dirty && !formDisabled"
          variant="secondary"
          size="sm"
          data-testid="btn-general-discard"
          @click="generalStore.discardChanges()"
        >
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
    </header>

    <!-- Status / Conflict / Error Banners -->
    <div
      v-if="isReadOnly"
      class="flex items-start gap-2.5 rounded-[10px] bg-info-soft px-3.5 py-2.5 text-xs text-info-soft-fg"
      role="status"
      data-testid="general-readonly-banner"
    >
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

    <div
      v-if="generalStore.conflictRevision !== null"
      class="flex flex-wrap items-center justify-between gap-3 rounded-[10px] bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      role="alert"
      data-testid="general-conflict-banner"
    >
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

    <div
      v-if="errorBanner"
      class="flex items-start gap-2 rounded-[10px] bg-ng-soft px-3.5 py-2.5 text-xs text-ng-soft-fg"
      role="alert"
      data-testid="general-error-banner"
    >
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <!-- Group 1: Site Identity (macOS System Settings Grouped Inset Row) -->
    <MacSettingsGroup
      title="站点标识"
      footer="允许 1 - 80 个字符，将显示在系统顶部全局标题栏与浏览器标签页；仅保存常规设置，不会覆盖其他系统配置。"
    >
      <MacSettingsRow
        label="软件标题"
        description="全局窗口品牌名称"
        html-for="general-software-title"
      >
        <div class="flex items-center gap-2">
          <input
            id="general-software-title"
            type="text"
            :maxlength="MAX_SOFTWARE_TITLE_LENGTH"
            :value="generalStore.draft.softwareTitle"
            :disabled="formDisabled"
            placeholder="ClearVision 检测站"
            data-testid="general-software-title-input"
            class="h-8 w-64 sm:w-80 rounded-[7px] border border-border-strong bg-surface px-2.5 text-[13px] text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 disabled:bg-toolbar disabled:opacity-60"
            @input="generalStore.updateDraft({ softwareTitle: ($event.target as HTMLInputElement).value })"
          />
          <span class="w-12 text-right font-mono text-[11px] tabular-nums text-fg-subtle">
            {{ titleLength }} / {{ MAX_SOFTWARE_TITLE_LENGTH }}
          </span>
        </div>
      </MacSettingsRow>
    </MacSettingsGroup>

    <!-- Group 2: Local Appearance (macOS System Settings Grouped Inset Row) -->
    <MacSettingsGroup title="本机外观" data-testid="general-appearance-section">
      <MacSettingsRow
        label="明暗主题"
        description="仅保存在当前终端本地偏好中，与侧栏开关及命令面板即时同步。"
      >
        <div
          class="cv-mac-segment-track inline-flex h-8 shrink-0 items-center p-0.5"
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
            class="inline-flex h-full items-center gap-1.5 rounded-[6px] px-3 text-xs font-medium transition-all cursor-pointer"
            :class="
              currentTheme === opt.value
                ? 'cv-mac-segment-thumb text-fg'
                : 'text-fg-muted hover:text-fg'
            "
            @click="handleThemeSelect(opt.value, $event)"
          >
            <Sun v-if="opt.value === 'light'" class="size-3.5" />
            <Moon v-else class="size-3.5" />
            <span>{{ opt.label }}</span>
          </button>
        </div>
      </MacSettingsRow>
    </MacSettingsGroup>
  </div>
</template>
