<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import {
  AlertTriangle, Info, Loader2, Lock, RefreshCw, RotateCcw, Save, ShieldAlert, ShieldCheck,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useRuntimeSettingsStore } from '@/stores/runtimeSettings';
import { describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import {
  DEFAULT_MISSING_MATERIAL_TIMEOUT_SECONDS,
  LEGACY_MISSING_MATERIAL_TIMEOUT_SECONDS,
  MAX_MISSING_MATERIAL_TIMEOUT_SECONDS,
  MAX_STOP_ON_CONSECUTIVE_NG,
} from '@/types/runtimeSettings';

const auth = useAuthStore();
const runtimeStore = useRuntimeSettingsStore();
const errorBanner = ref('');

const canUpdateSettings = computed(() => auth.hasCapability(Capabilities.SETTINGS_UPDATE));
const isReadOnly = computed(() => !canUpdateSettings.value || runtimeStore.safeSubset);
const formDisabled = computed(() => isReadOnly.value || (!runtimeStore.loaded && runtimeStore.degraded));
const canSave = computed(
  () =>
    !isReadOnly.value &&
    runtimeStore.loaded &&
    runtimeStore.revision !== null &&
    !runtimeStore.saving &&
    !runtimeStore.loading
);

const protectionStatusBadge = computed(() => {
  if (runtimeStore.degraded) return { text: '配置降级', classes: 'bg-ng-soft text-ng-soft-fg', dot: 'bg-ng' };
  if (runtimeStore.safeSubset) return { text: '受限只读', classes: 'bg-toolbar text-fg-muted', dot: 'bg-fg-subtle' };
  if (!runtimeStore.savedConfig) return { text: '未加载', classes: 'bg-toolbar text-fg-muted', dot: 'bg-fg-subtle' };
  return runtimeStore.savedConfig.applyProtectionRules
    ? { text: '保护规则已启用', classes: 'bg-ok-soft text-ok-soft-fg', dot: 'bg-ok' }
    : { text: '保护规则已停用', classes: 'bg-warn-soft text-warn-soft-fg', dot: 'bg-warn' };
});

const summaryCards = computed(() => {
  const src = runtimeStore.savedConfig;
  if (!src) return [];
  return [
    { key: 'apply', label: '保护规则开关', value: src.applyProtectionRules ? '已启用' : '已停用', tone: src.applyProtectionRules ? 'text-ok-soft-fg' : 'text-warn-soft-fg' },
    { key: 'ng', label: '连续 NG 停机阈值', value: src.stopOnConsecutiveNg > 0 ? `${src.stopOnConsecutiveNg} 件/次` : '已关闭（0）', tone: 'text-fg' },
    { key: 'timeout', label: '缺料等待超时', value: src.missingMaterialTimeoutSeconds > 0 ? `${src.missingMaterialTimeoutSeconds} 秒` : '已关闭（0 秒）', tone: 'text-fg' },
    { key: 'autoRun', label: '软件就绪自动运行', value: src.autoRun ? '已开启' : '手动启动', tone: src.autoRun ? 'text-warn-soft-fg' : 'text-fg' },
  ];
});

function getFieldErrors(field: string): string[] {
  const target = field.toLowerCase();
  return runtimeStore.validationErrors
    .filter((issue) => issue.field.toLowerCase() === target)
    .map((issue) => issue.message);
}

function parseIntField(event: Event, fallback: number): number {
  const raw = (event.target as HTMLInputElement).value.trim();
  if (!raw) return 0;
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) ? parsed : fallback;
}

async function handleLoadSettings(): Promise<void> {
  errorBanner.value = '';
  try {
    await runtimeStore.loadSettings();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorBanner.value = describeApiError(err, '加载生产运行保护配置失败');
    pushToast(errorBanner.value, 'error');
  }
}

async function handleSaveSettings(): Promise<void> {
  errorBanner.value = '';
  const requestedTimeout = runtimeStore.config.missingMaterialTimeoutSeconds;
  try {
    const result = await runtimeStore.saveSettings();
    const normalizedFromLegacy =
      requestedTimeout === LEGACY_MISSING_MATERIAL_TIMEOUT_SECONDS &&
      result.settings.missingMaterialTimeoutSeconds === DEFAULT_MISSING_MATERIAL_TIMEOUT_SECONDS;
    pushToast(
      normalizedFromLegacy ? `${result.message}（缺料超时 30 秒已由后端规范为 120 秒）` : result.message,
      'success'
    );
  } catch (err) {
    if (isStaleSessionError(err)) return;
    if (isPersistenceConflictError(err)) {
      pushToast('运行保护配置存在版本冲突，当前未保存输入已保留，请先刷新最新配置。', 'warning', 5000);
      return;
    }
    errorBanner.value = describeApiError(err, '保存生产运行保护配置失败');
    pushToast(errorBanner.value, 'error');
  }
}

onMounted(() => {
  void handleLoadSettings();
});
</script>

<template>
  <div class="flex flex-1 flex-col gap-4" data-testid="runtime-settings-tab">
    <!-- 顶部当前运行保护生效摘要 -->
    <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card">
      <div class="flex flex-wrap items-start justify-between gap-3">
        <div class="min-w-0 space-y-1">
          <div class="flex flex-wrap items-center gap-2">
            <ShieldCheck class="size-4 shrink-0 text-action" />
            <h2 class="text-[16px] font-semibold tracking-[-0.015em] text-fg">生产运行保护</h2>
            <span class="rounded-full border border-transparent bg-toolbar px-2.5 py-0.5 font-mono text-[11.5px] tabular-nums text-fg-muted" data-testid="runtime-revision-badge">
              rev #{{ runtimeStore.revision ?? '--' }}
            </span>
            <span v-if="runtimeStore.dirty" class="rounded-full border border-transparent bg-warn-soft px-2.5 py-0.5 text-[11.5px] font-medium text-warn-soft-fg" data-testid="runtime-dirty-badge">
              未保存修改
            </span>
          </div>
          <p class="text-xs text-fg-muted">配置连续检测自动运行逻辑、连续 NG 停机阈值与缺料等待超时保护规则。</p>
        </div>

        <div class="flex flex-wrap items-center gap-2">
          <span class="inline-flex items-center gap-1.5 rounded-full border border-transparent px-2.5 py-1 text-[11.5px] font-medium" :class="protectionStatusBadge.classes" data-testid="runtime-protection-status-badge">
            <span class="size-1.5 rounded-full" :class="protectionStatusBadge.dot" />
            <span>{{ protectionStatusBadge.text }}</span>
          </span>
          <UiButton variant="secondary" size="sm" :disabled="runtimeStore.loading || runtimeStore.saving" data-testid="btn-runtime-reload" @click="handleLoadSettings">
            <RefreshCw class="size-3.5" :class="runtimeStore.loading && 'animate-spin'" />
            <span>刷新</span>
          </UiButton>
        </div>
      </div>

      <div v-if="summaryCards.length > 0" class="mt-4 grid grid-cols-2 gap-3 lg:grid-cols-4" data-testid="runtime-effective-summary">
        <div v-for="item in summaryCards" :key="item.key" class="rounded-xl bg-toolbar/55 px-3.5 py-2.5">
          <div class="text-xs text-fg-subtle">{{ item.label }}</div>
          <div class="mt-1 font-mono text-[13px] font-semibold tabular-nums" :class="item.tone">{{ item.value }}</div>
        </div>
      </div>
      <p v-else-if="runtimeStore.loading" class="mt-3 text-xs text-fg-subtle" data-testid="runtime-summary-loading">
        正在读取当前生效的运行保护配置...
      </p>
      <p v-else-if="runtimeStore.safeSubset" class="mt-3 text-xs text-fg-subtle" data-testid="runtime-summary-restricted">
        当前接口返回非管理员安全子集，服务端未下发运行保护生效详情。
      </p>
      <p v-if="runtimeStore.degradedDetail?.hasLastGood && summaryCards.length > 0" class="mt-2 text-xs text-warn-soft-fg">
        以上摘要来自最近一次可用配置快照（降级参考）。
      </p>
    </section>

    <!-- 非 Admin / 只读权限提示 -->
    <div v-if="isReadOnly" class="flex items-start gap-2 rounded-xl border border-transparent bg-info-soft px-4 py-3 text-xs text-info-soft-fg" role="status" data-testid="runtime-readonly-banner">
      <Lock class="mt-0.5 size-3.5 shrink-0 text-info" />
      <div>
        <p class="font-semibold">{{ runtimeStore.safeSubset ? '非管理员安全子集（只读模式）' : '只读模式（需要管理员权限）' }}</p>
        <p class="mt-0.5 opacity-90">
          {{
            runtimeStore.safeSubset
              ? '当前接口仅返回安全子集，未包含生产运行保护详情；请使用管理员账号登录后查看并保存运行保护配置。'
              : '当前账号缺少系统设置修改权限（settings.update），仅管理员可修改并保存生产运行保护配置。'
          }}
        </p>
      </div>
    </div>

    <!-- 503 配置损坏降级横幅 -->
    <div v-if="runtimeStore.degraded" class="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg" role="alert" data-testid="runtime-degraded-banner">
      <div class="flex items-start gap-2 min-w-0">
        <ShieldAlert class="mt-0.5 size-4 shrink-0 text-ng" />
        <div>
          <p class="font-semibold">
            配置文件处于降级状态（HTTP 503{{ runtimeStore.degradedDetail?.configStatus ? ` · ${runtimeStore.degradedDetail.configStatus}` : '' }}）
          </p>
          <p class="mt-0.5 opacity-90">
            {{ runtimeStore.degradedDetail?.message || '服务端配置文件损坏或暂时不可读，当前已进入降级态。' }}
            {{ runtimeStore.degradedDetail?.hasLastGood ? ' 已加载最近一次可用快照供参考。' : '' }}
          </p>
        </div>
      </div>
      <UiButton variant="danger" size="xs" :disabled="runtimeStore.loading" data-testid="btn-runtime-retry-degraded" @click="handleLoadSettings">
        <RefreshCw class="size-3.5" :class="runtimeStore.loading && 'animate-spin'" />
        <span>重新加载</span>
      </UiButton>
    </div>

    <!-- 409 版本冲突横幅（保留草稿并提供刷新最新配置） -->
    <div v-if="runtimeStore.conflictRevision !== null" class="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg" role="alert" data-testid="runtime-conflict-banner">
      <div class="flex items-start gap-2 min-w-0">
        <AlertTriangle class="mt-0.5 size-4 shrink-0 text-ng" />
        <div>
          <p class="font-semibold">运行保护配置版本冲突（服务端已更新至 rev #{{ runtimeStore.conflictRevision }}）</p>
          <p class="mt-0.5 opacity-90">您的当前未保存输入已保留，尚未覆盖服务端配置。请刷新最新配置后再重新确认保存。</p>
        </div>
      </div>
      <UiButton variant="danger" size="xs" :disabled="runtimeStore.loading" data-testid="btn-runtime-refresh-latest" @click="handleLoadSettings">
        <RefreshCw class="size-3.5" :class="runtimeStore.loading && 'animate-spin'" />
        <span>刷新最新配置</span>
      </UiButton>
    </div>

    <!-- 普通错误提示 -->
    <div v-if="errorBanner && !runtimeStore.degraded" class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg" role="alert" data-testid="runtime-error-banner">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <!-- 运行保护配置表单 -->
    <section class="rounded-lg border border-border bg-surface p-5 cv-shadow-card">
      <h3 class="mb-4 text-[14px] font-semibold text-fg">生产保护机制</h3>

      <div class="grid grid-cols-1 gap-4 md:grid-cols-2">
        <div class="grid gap-1.5">
          <label for="runtime-stop-ng-input" class="text-xs font-medium text-fg-muted">连续 NG 停机报警阈值（件/次）</label>
          <input
            id="runtime-stop-ng-input"
            type="number"
            min="0"
            :max="MAX_STOP_ON_CONSECUTIVE_NG"
            :value="runtimeStore.config.stopOnConsecutiveNg"
            :disabled="formDisabled"
            data-testid="runtime-stop-ng-input"
            class="h-9 rounded-md border bg-surface px-3 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="getFieldErrors('runtime.stopOnConsecutiveNg').length ? 'border-ng' : 'border-border'"
            @input="runtimeStore.updateConfig({ stopOnConsecutiveNg: parseIntField($event, runtimeStore.config.stopOnConsecutiveNg) })"
          />
          <p class="text-xs leading-relaxed text-fg-subtle">
            允许范围 0 - 100000；设为 0 关闭。连续检测失败达到阈值时将暂停并触发停机保护。
          </p>
          <p v-for="(msg, idx) in getFieldErrors('runtime.stopOnConsecutiveNg')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
        </div>

        <div class="grid gap-1.5">
          <label for="runtime-missing-timeout-input" class="text-xs font-medium text-fg-muted">缺料等待超时（秒）</label>
          <input
            id="runtime-missing-timeout-input"
            type="number"
            min="0"
            :max="MAX_MISSING_MATERIAL_TIMEOUT_SECONDS"
            :value="runtimeStore.config.missingMaterialTimeoutSeconds"
            :disabled="formDisabled"
            data-testid="runtime-missing-timeout-input"
            class="h-9 rounded-md border bg-surface px-3 font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60"
            :class="getFieldErrors('runtime.missingMaterialTimeoutSeconds').length ? 'border-ng' : 'border-border'"
            @input="runtimeStore.updateConfig({ missingMaterialTimeoutSeconds: parseIntField($event, runtimeStore.config.missingMaterialTimeoutSeconds) })"
          />
          <p class="text-xs leading-relaxed text-fg-subtle">
            允许范围 0 - 86400 秒（设为 0 关闭，默认 120 秒）。注意：后端会将
            <span class="font-mono font-medium text-fg-muted">30</span> 秒自动规范为
            <span class="font-mono font-medium text-fg-muted">120</span> 秒。
          </p>
          <p v-if="runtimeStore.config.missingMaterialTimeoutSeconds === LEGACY_MISSING_MATERIAL_TIMEOUT_SECONDS" class="flex items-center gap-1 text-xs text-warn-soft-fg" data-testid="runtime-timeout-30-notice">
            <Info class="size-3 shrink-0 text-warn" />
            <span>当前值为 30 秒，保存后将被后端自动规范为 120 秒。</span>
          </p>
          <p v-for="(msg, idx) in getFieldErrors('runtime.missingMaterialTimeoutSeconds')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
        </div>
      </div>

      <!-- macOS Inset Grouped 布尔开关设置行 -->
      <div class="mt-5 divide-y divide-[var(--cv-hairline)] overflow-hidden rounded-xl bg-toolbar/45">
        <label
          class="flex items-center justify-between gap-4 px-4 py-3.5 text-xs text-fg"
          :class="formDisabled ? 'cursor-not-allowed opacity-65' : 'cursor-pointer'"
        >
          <span class="min-w-0 space-y-0.5">
            <span class="block text-[13px] font-medium text-fg">软件就绪后自动进入「连续运行」状态</span>
            <span class="block text-xs text-fg-subtle">启用后程序启动即自动开始连续检测，请确保外部硬件与产线触发环境安全。</span>
          </span>
          <input
            type="checkbox"
            class="cv-mac-switch shrink-0 accent-action cursor-pointer disabled:opacity-60"
            :checked="runtimeStore.config.autoRun"
            :disabled="formDisabled"
            data-testid="runtime-auto-run-checkbox"
            @change="runtimeStore.updateConfig({ autoRun: ($event.target as HTMLInputElement).checked })"
          />
        </label>

        <label
          class="flex items-center justify-between gap-4 px-4 py-3.5 text-xs text-fg"
          :class="formDisabled ? 'cursor-not-allowed opacity-65' : 'cursor-pointer'"
        >
          <span class="min-w-0 space-y-0.5">
            <span class="block text-[13px] font-medium text-fg">保存后立即启用运行保护规则</span>
            <span class="block text-xs text-fg-subtle">控制连续 NG 停机与缺料等待超时等保护规则是否生效，随运行保护配置持久化。</span>
          </span>
          <input
            type="checkbox"
            class="cv-mac-switch shrink-0 accent-action cursor-pointer disabled:opacity-60"
            :checked="runtimeStore.config.applyProtectionRules"
            :disabled="formDisabled"
            data-testid="runtime-apply-protection-checkbox"
            @change="runtimeStore.updateConfig({ applyProtectionRules: ($event.target as HTMLInputElement).checked })"
          />
        </label>
      </div>
    </section>

    <!-- 底部单一主保存操作栏 -->
    <footer class="flex flex-wrap items-center justify-between gap-3 rounded-lg border border-border bg-surface px-5 py-3.5 cv-shadow-card" data-testid="runtime-settings-footer">
      <p class="text-xs text-fg-subtle">仅保存运行保护设置，不会覆盖其他系统配置。</p>
      <div class="flex flex-wrap items-center gap-2">
        <UiButton variant="secondary" size="sm" :disabled="formDisabled || !runtimeStore.dirty || runtimeStore.saving" data-testid="btn-runtime-discard" @click="runtimeStore.discardChanges()">
          <RotateCcw class="size-3.5" />
          <span>还原修改</span>
        </UiButton>
        <UiButton variant="primary" size="sm" :disabled="!canSave" :title="isReadOnly ? '当前账号没有修改生产运行保护配置的权限（需要管理员）' : '保存运行保护配置'" data-testid="btn-runtime-save" @click="handleSaveSettings">
          <Loader2 v-if="runtimeStore.saving" class="size-3.5 animate-spin" />
          <Save v-else class="size-3.5" />
          <span>{{ runtimeStore.saving ? '保存中...' : '保存运行保护配置' }}</span>
        </UiButton>
      </div>
    </footer>
  </div>
</template>
