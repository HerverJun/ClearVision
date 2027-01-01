<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import {
  AlertTriangle, Loader2, Lock, RefreshCw, RotateCcw, Save, ShieldAlert, ShieldCheck,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useCameraStore } from '@/stores/camera';
import { useCommunicationProfilesStore } from '@/stores/communicationProfiles';
import { useProjectsStore } from '@/stores/projects';
import { useRuntimeSettingsStore } from '@/stores/runtimeSettings';
import { describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect, { type UiSelectOption } from '@/components/ui/UiSelect.vue';
import MacSettingsGroup from '@/components/ui/MacSettingsGroup.vue';
import MacSettingsRow from '@/components/ui/MacSettingsRow.vue';
import {
  MAX_MISSING_MATERIAL_TIMEOUT_SECONDS,
  MAX_STOP_ON_CONSECUTIVE_NG,
} from '@/types/runtimeSettings';

const auth = useAuthStore();
const projectsStore = useProjectsStore();
const cameraStore = useCameraStore();
const commStore = useCommunicationProfilesStore();
const runtimeStore = useRuntimeSettingsStore();
const errorBanner = ref('');

const canUpdateSettings = computed(() => auth.hasCapability(Capabilities.SETTINGS_UPDATE));
const canOperateHardware = computed(
  () =>
    !auth.isAuthenticated ||
    auth.hasCapability(Capabilities.CAMERA_BINDINGS_UPDATE) ||
    auth.hasCapability(Capabilities.CAMERA_CAPTURE) ||
    auth.hasCapability(Capabilities.PLC_CONNECTION_TEST) ||
    auth.hasCapability(Capabilities.SETTINGS_UPDATE)
);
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

const projectOptions = computed<UiSelectOption[]>(() => [
  { value: '', label: '未指定（不自动选择工程）' },
  ...projectsStore.projects.map((p) => ({ value: p.id, label: p.name })),
]);

const cameraOptions = computed<UiSelectOption[]>(() => [
  { value: '', label: '默认相机' },
  ...cameraStore.bindings.map((c) => ({
    value: c.id,
    label: c.displayName ? `${c.displayName} (${c.serialNumber || c.id})` : c.id,
  })),
]);

const plcProfileOptions = computed<UiSelectOption[]>(() => [
  { value: '', label: '未配置（仅软件停机）' },
  ...commStore.saved.plcProfiles.map((p) => ({
    value: p.id,
    label: `${p.name || p.id} (${p.protocol})`,
  })),
]);

const hasPlcOutputConfigured = computed(() =>
  Boolean(
    runtimeStore.config.protectionStopPlcProfileId?.trim() &&
      runtimeStore.config.protectionStopPlcAddress?.trim()
  )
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
  try {
    const result = await runtimeStore.saveSettings();
    pushToast(result.message, 'success');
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
  if (projectsStore.projects.length === 0) void projectsStore.fetchProjects().catch(() => {});
  if (canOperateHardware.value) {
    if (cameraStore.bindings.length === 0) void cameraStore.loadBindings().catch(() => {});
    if (!commStore.loaded) void commStore.load().catch(() => {});
  }
});
</script>

<template>
  <div class="flex flex-1 flex-col gap-5" data-testid="runtime-settings-tab">
    <!-- Native macOS System Settings Page Header (Frameless) -->
    <header class="flex flex-wrap items-start justify-between gap-3">
      <div class="min-w-0 space-y-1">
        <div class="flex flex-wrap items-center gap-2">
          <ShieldCheck class="size-4 shrink-0 text-action" />
          <h2 class="text-[18px] font-semibold tracking-[-0.02em] text-fg">生产运行保护</h2>
          <span v-if="runtimeStore.dirty" class="rounded-full bg-warn-soft px-2 py-0.5 text-[11px] font-medium text-warn-soft-fg" data-testid="runtime-dirty-badge">
            未保存修改
          </span>
        </div>
        <p class="text-[12.5px] text-fg-muted">配置连续检测自动运行逻辑、连续 NG 停机阈值与缺料等待超时保护规则。</p>
      </div>

      <div class="flex flex-wrap items-center gap-2">
        <span class="inline-flex items-center gap-1.5 rounded-full px-2.5 py-1 text-[11.5px] font-medium" :class="protectionStatusBadge.classes" data-testid="runtime-protection-status-badge">
          <span class="size-1.5 rounded-full" :class="protectionStatusBadge.dot" />
          <span>{{ protectionStatusBadge.text }}</span>
        </span>
        <UiButton variant="secondary" size="sm" :disabled="runtimeStore.loading || runtimeStore.saving" data-testid="btn-runtime-reload" @click="handleLoadSettings">
          <RefreshCw class="size-3.5" :class="runtimeStore.loading && 'animate-spin'" />
          <span>刷新</span>
        </UiButton>
      </div>
    </header>

    <!-- Effective Summary Grouped Strip -->
    <MacSettingsGroup v-if="summaryCards.length > 0" title="当前生效保护摘要">
      <div class="grid grid-cols-2 divide-y divide-[var(--cv-hairline)] lg:grid-cols-4 lg:divide-x lg:divide-y-0" data-testid="runtime-effective-summary">
        <div v-for="item in summaryCards" :key="item.key" class="px-4 py-3">
          <div class="text-[11.5px] text-fg-subtle">{{ item.label }}</div>
          <div class="mt-1 font-mono text-[13.5px] font-semibold tabular-nums" :class="item.tone">{{ item.value }}</div>
        </div>
      </div>
    </MacSettingsGroup>
    <p v-else-if="runtimeStore.loading" class="text-xs text-fg-subtle" data-testid="runtime-summary-loading">
      正在读取当前生效的运行保护配置...
    </p>
    <p v-else-if="runtimeStore.safeSubset" class="text-xs text-fg-subtle" data-testid="runtime-summary-restricted">
      当前接口返回非管理员安全子集，服务端未下发运行保护生效详情。
    </p>
    <p v-if="runtimeStore.degradedDetail?.hasLastGood && summaryCards.length > 0" class="-mt-3 text-xs text-warn-soft-fg">
      以上摘要来自最近一次可用配置快照（降级参考）。
    </p>

    <!-- 非 Admin / 只读权限提示 -->
    <div v-if="isReadOnly" class="flex items-start gap-2 rounded-xl border border-transparent bg-info-soft px-4 py-3 text-xs text-info-soft-fg" role="status" data-testid="runtime-readonly-banner">
      <Lock class="mt-0.5 size-3.5 shrink-0 text-info" />
      <div>
        <p class="font-semibold">{{ runtimeStore.safeSubset ? '非管理员安全子集（只读模式）' : '只读模式（需要管理员权限）' }}</p>
        <p class="mt-0.5 opacity-90">
          {{
            runtimeStore.safeSubset
              ? '当前接口仅返回安全子集，未包含生产运行保护详情；请使用管理员账号登录后查看并保存运行保护配置。'
              : '当前账号缺少系统配置修改权限，仅管理员可修改并保存生产运行保护配置。'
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
            配置文件处于降级状态{{ runtimeStore.degradedDetail?.configStatus ? `（${runtimeStore.degradedDetail.configStatus}）` : '' }}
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
          <p class="font-semibold">运行保护配置版本冲突</p>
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

    <!-- 运行保护配置表单（Grouped Inset 行式表单） -->
    <MacSettingsGroup title="阈值参数">
      <MacSettingsRow
        label="连续 NG 停机报警阈值（件/次）"
        description="允许范围 0 - 100000；设为 0 关闭。连续检测失败达到阈值时将暂停并触发停机保护。"
        html-for="runtime-stop-ng-input"
      >
        <div class="flex flex-col items-end gap-1">
          <input
            id="runtime-stop-ng-input"
            type="number"
            min="0"
            :max="MAX_STOP_ON_CONSECUTIVE_NG"
            :value="runtimeStore.config.stopOnConsecutiveNg"
            :disabled="formDisabled"
            data-testid="runtime-stop-ng-input"
            class="h-8 w-36 rounded-[7px] border bg-surface px-2.5 text-right font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 disabled:bg-toolbar disabled:opacity-60"
            :class="getFieldErrors('runtime.stopOnConsecutiveNg').length ? 'border-ng' : 'border-[var(--cv-hairline-strong)]'"
            @input="runtimeStore.updateConfig({ stopOnConsecutiveNg: parseIntField($event, runtimeStore.config.stopOnConsecutiveNg) })"
          />
          <p v-for="(msg, idx) in getFieldErrors('runtime.stopOnConsecutiveNg')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
        </div>
      </MacSettingsRow>

      <MacSettingsRow
        label="缺料等待超时（秒）"
        description="允许范围 0 - 86400 秒（设为 0 关闭，默认 120 秒）。"
        html-for="runtime-missing-timeout-input"
      >
        <div class="flex flex-col items-end gap-1">
          <input
            id="runtime-missing-timeout-input"
            type="number"
            min="0"
            :max="MAX_MISSING_MATERIAL_TIMEOUT_SECONDS"
            :value="runtimeStore.config.missingMaterialTimeoutSeconds"
            :disabled="formDisabled"
            data-testid="runtime-missing-timeout-input"
            class="h-8 w-36 rounded-[7px] border bg-surface px-2.5 text-right font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 disabled:bg-toolbar disabled:opacity-60"
            :class="getFieldErrors('runtime.missingMaterialTimeoutSeconds').length ? 'border-ng' : 'border-[var(--cv-hairline-strong)]'"
            @input="runtimeStore.updateConfig({ missingMaterialTimeoutSeconds: parseIntField($event, runtimeStore.config.missingMaterialTimeoutSeconds) })"
          />
          <p v-for="(msg, idx) in getFieldErrors('runtime.missingMaterialTimeoutSeconds')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
        </div>
      </MacSettingsRow>

      <MacSettingsRow
        label="连续执行失败停机阈值（次）"
        description="允许范围 0 - 10000（设为 0 关闭，默认 5 次）。当连续执行出错或异常达到阈值时触发停机保护。"
        html-for="runtime-failure-threshold-input"
      >
        <div class="flex flex-col items-end gap-1">
          <input
            id="runtime-failure-threshold-input"
            type="number"
            min="0"
            max="10000"
            :value="runtimeStore.config.consecutiveFailureStopThreshold"
            :disabled="formDisabled"
            data-testid="runtime-failure-threshold-input"
            class="h-8 w-36 rounded-[7px] border bg-surface px-2.5 text-right font-mono text-[13px] tabular-nums text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 disabled:bg-toolbar disabled:opacity-60"
            :class="getFieldErrors('runtime.consecutiveFailureStopThreshold').length ? 'border-ng' : 'border-[var(--cv-hairline-strong)]'"
            @input="runtimeStore.updateConfig({ consecutiveFailureStopThreshold: parseIntField($event, runtimeStore.config.consecutiveFailureStopThreshold) })"
          />
          <p v-for="(msg, idx) in getFieldErrors('runtime.consecutiveFailureStopThreshold')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
        </div>
      </MacSettingsRow>
    </MacSettingsGroup>

    <MacSettingsGroup title="开机自启动与保护联动">
      <MacSettingsRow
        label="软件就绪后自动进入「连续运行」状态"
        description="启用后程序启动即自动开始连续检测，请确保外部硬件与产线触发环境安全。"
        html-for="runtime-auto-run-checkbox"
      >
        <input
          id="runtime-auto-run-checkbox"
          type="checkbox"
          class="cv-mac-switch shrink-0 accent-action cursor-pointer disabled:opacity-60"
          :checked="runtimeStore.config.autoRun"
          :disabled="formDisabled"
          data-testid="runtime-auto-run-checkbox"
          @change="runtimeStore.updateConfig({ autoRun: ($event.target as HTMLInputElement).checked })"
        />
      </MacSettingsRow>

      <MacSettingsRow
        v-if="runtimeStore.config.autoRun"
        label="自动运行目标工程"
        description="开机自动连续检测时所加载的检测工程。"
      >
        <div class="w-60">
          <UiSelect
            :model-value="runtimeStore.config.autoRunProjectId ?? ''"
            :options="projectOptions"
            :disabled="formDisabled"
            size="sm"
            aria-label="自动运行目标工程"
            test-id="runtime-autorun-project-select"
            @update:model-value="(v) => runtimeStore.updateConfig({ autoRunProjectId: v || null })"
          />
        </div>
      </MacSettingsRow>

      <MacSettingsRow
        v-if="runtimeStore.config.autoRun"
        label="自动运行绑定相机"
        description="可选，指定连续检测默认使用的相机设备。"
      >
        <div class="w-60">
          <UiSelect
            :model-value="runtimeStore.config.autoRunCameraId ?? ''"
            :options="cameraOptions"
            :disabled="formDisabled"
            size="sm"
            aria-label="自动运行绑定相机"
            test-id="runtime-autorun-camera-select"
            @update:model-value="(v) => runtimeStore.updateConfig({ autoRunCameraId: v || null })"
          />
        </div>
      </MacSettingsRow>

      <MacSettingsRow
        label="保存后立即启用运行保护规则"
        description="控制连续 NG 停机与缺料等待超时等保护规则是否生效，随运行保护配置持久化。"
        html-for="runtime-apply-protection-checkbox"
      >
        <input
          id="runtime-apply-protection-checkbox"
          type="checkbox"
          class="cv-mac-switch shrink-0 accent-action cursor-pointer disabled:opacity-60"
          :checked="runtimeStore.config.applyProtectionRules"
          :disabled="formDisabled"
          data-testid="runtime-apply-protection-checkbox"
          @change="runtimeStore.updateConfig({ applyProtectionRules: ($event.target as HTMLInputElement).checked })"
        />
      </MacSettingsRow>
    </MacSettingsGroup>

    <details class="rounded-xl border border-[var(--cv-hairline)] bg-surface px-4 py-3" data-testid="runtime-plc-stop-details">
      <summary class="flex cursor-pointer select-none items-center justify-between gap-2 text-[13px] font-medium text-fg">
        <span>保护停机 PLC/IO 报警输出（可选）</span>
        <span
          class="rounded-full px-2 py-0.5 text-[11px] font-medium"
          :class="hasPlcOutputConfigured ? 'bg-ok-soft text-ok-soft-fg' : 'bg-toolbar text-fg-muted'"
        >
          {{ hasPlcOutputConfigured ? '已配置联动输出' : '仅软件停机' }}
        </span>
      </summary>
      <div class="mt-3 divide-y divide-[var(--cv-hairline)] border-t border-[var(--cv-hairline)] pt-2">
        <MacSettingsRow label="PLC 设备连接" description="未配置时触发保护后仅执行软件停机，不下发硬件报警信号。">
          <div class="w-60">
            <UiSelect
              :model-value="runtimeStore.config.protectionStopPlcProfileId ?? ''"
              :options="plcProfileOptions"
              :disabled="formDisabled"
              size="sm"
              aria-label="保护停机 PLC 设备连接"
              test-id="runtime-stop-plc-profile-select"
              @update:model-value="(v) => runtimeStore.updateConfig({ protectionStopPlcProfileId: v || null })"
            />
          </div>
        </MacSettingsRow>
        <MacSettingsRow label="报警输出寄存器/线圈地址" description="例如 D100、M10 或 0（Modbus 使用 0 基寄存器/线圈偏移）。" html-for="runtime-stop-plc-addr">
          <input
            id="runtime-stop-plc-addr"
            type="text"
            :value="runtimeStore.config.protectionStopPlcAddress ?? ''"
            :disabled="formDisabled"
            placeholder="例如 D100"
            data-testid="runtime-stop-plc-address-input"
            class="h-8 w-44 rounded-[7px] border border-[var(--cv-hairline-strong)] bg-surface px-2.5 font-mono text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 disabled:bg-toolbar disabled:opacity-60"
            @input="runtimeStore.updateConfig({ protectionStopPlcAddress: ($event.target as HTMLInputElement).value.trim() || null })"
          />
        </MacSettingsRow>
        <MacSettingsRow label="报警写入值" description="触发保护停机时向该地址写入的值（默认 1 / true）。" html-for="runtime-stop-plc-val">
          <input
            id="runtime-stop-plc-val"
            type="text"
            :value="runtimeStore.config.protectionStopPlcValue ?? ''"
            :disabled="formDisabled"
            placeholder="例如 1"
            data-testid="runtime-stop-plc-value-input"
            class="h-8 w-44 rounded-[7px] border border-[var(--cv-hairline-strong)] bg-surface px-2.5 font-mono text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 disabled:bg-toolbar disabled:opacity-60"
            @input="runtimeStore.updateConfig({ protectionStopPlcValue: ($event.target as HTMLInputElement).value.trim() || null })"
          />
        </MacSettingsRow>
      </div>
    </details>

    <!-- 底部单一主保存操作栏（扁平发丝线收口） -->
    <footer class="mt-auto flex flex-wrap items-center justify-between gap-3 border-t border-[var(--cv-hairline)] pt-4" data-testid="runtime-settings-footer">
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
