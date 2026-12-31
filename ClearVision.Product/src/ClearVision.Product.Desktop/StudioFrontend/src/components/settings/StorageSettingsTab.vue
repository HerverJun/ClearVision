<script setup lang="ts">
import { computed, onMounted, ref } from 'vue';
import {
  AlertTriangle,
  CheckCircle2,
  FolderOpen,
  HardDrive,
  Info,
  Loader2,
  RefreshCw,
  RotateCcw,
  Save,
  ShieldAlert,
} from 'lucide-vue-next';
import { useAuthStore } from '@/stores/auth';
import { useStorageSettingsStore } from '@/stores/storageSettings';
import { describeApiError, isPersistenceConflictError, isStaleSessionError } from '@/lib/apiClient';
import { Capabilities } from '@/lib/permissions';
import { pushToast } from '@/lib/toast';
import UiButton from '@/components/ui/UiButton.vue';
import UiSelect from '@/components/ui/UiSelect.vue';
import MacSettingsGroup from '@/components/ui/MacSettingsGroup.vue';
import MacSettingsRow from '@/components/ui/MacSettingsRow.vue';
import {
  STORAGE_SAVE_POLICIES,
  STORAGE_SAVE_POLICY_META,
  type StorageSavePolicy,
} from '@/types/storageSettings';

const FIELD_CLS =
  'h-9 rounded-md border bg-surface px-3 text-[13px] text-fg focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15 disabled:bg-toolbar disabled:opacity-60';

const auth = useAuthStore();
const storageStore = useStorageSettingsStore();
const errorBanner = ref('');

const canUpdateSettings = computed(() => auth.hasCapability(Capabilities.SETTINGS_UPDATE));
const isReadOnly = computed(() => storageStore.safeSubset || !canUpdateSettings.value);
const canSave = computed(
  () =>
    canUpdateSettings.value &&
    !storageStore.safeSubset &&
    storageStore.loaded &&
    !storageStore.loading &&
    !storageStore.saving
);

const effectiveConfig = computed(() => storageStore.savedConfig ?? storageStore.config);
const savePolicyOptions = STORAGE_SAVE_POLICIES.map((policy) => ({
  value: policy,
  label: STORAGE_SAVE_POLICY_META[policy].label,
  description: STORAGE_SAVE_POLICY_META[policy].description,
}));
const activePolicyMeta = computed(() => STORAGE_SAVE_POLICY_META[storageStore.config.savePolicy]);
const effectivePolicyLabel = computed(() => STORAGE_SAVE_POLICY_META[effectiveConfig.value.savePolicy].label);

const diskBarClass = computed(() => {
  const pct = storageStore.diskUsage?.usedPercent ?? 0;
  return pct >= 90 ? 'bg-ng' : pct >= 80 ? 'bg-warn' : 'bg-ok';
});

const diskStatusBadge = computed(() => {
  if (storageStore.diskUsageLoading) return { text: '检测中', classes: 'bg-info-soft text-info-soft-fg' };
  if (storageStore.diskUsageError) return { text: '检测异常', classes: 'bg-warn-soft text-warn-soft-fg' };
  const usage = storageStore.diskUsage;
  if (!usage) return { text: '未检测', classes: 'bg-toolbar text-fg-muted' };
  if (!usage.canWrite) return { text: '目录不可写', classes: 'bg-warn-soft text-warn-soft-fg' };
  if (!usage.isAccessible) return { text: '待自动创建', classes: 'bg-info-soft text-info-soft-fg' };
  return { text: '可访问且可写', classes: 'bg-ok-soft text-ok-soft-fg' };
});

function getFieldErrors(field: string): string[] {
  const lower = field.toLowerCase();
  return storageStore.validationErrors
    .filter((issue) => issue.field.toLowerCase() === lower)
    .map((issue) => issue.message);
}

function parseRetentionDays(event: Event): number {
  const raw = (event.target as HTMLInputElement).value.trim();
  if (!raw) return 0;
  const parsed = Number.parseInt(raw, 10);
  return Number.isFinite(parsed) ? parsed : storageStore.config.retentionDays;
}

function parseMinFreeSpaceGb(event: Event): number {
  const raw = (event.target as HTMLInputElement).value.trim();
  if (!raw) return 0;
  const parsed = Number.parseFloat(raw);
  return Number.isFinite(parsed) ? Math.max(0, Math.min(10000, parsed)) : storageStore.config.minFreeSpaceGb;
}

async function handleLoadSettings(): Promise<void> {
  errorBanner.value = '';
  try {
    await storageStore.loadSettings();
  } catch (err) {
    if (isStaleSessionError(err)) return;
    errorBanner.value = describeApiError(err, '加载文件存储配置失败');
    pushToast(errorBanner.value, 'error');
  }
}

async function handleCheckDiskUsage(): Promise<void> {
  await storageStore.loadDiskUsage(storageStore.config.imageSavePath);
}

async function handleSaveSettings(): Promise<void> {
  errorBanner.value = '';
  try {
    const result = await storageStore.saveSettings();
    pushToast(result.message, 'success');
  } catch (err) {
    if (isStaleSessionError(err)) return;
    if (isPersistenceConflictError(err)) {
      pushToast('存储配置存在版本冲突，当前输入已保留，请先刷新最新配置。', 'warning', 5000);
      return;
    }
    errorBanner.value = describeApiError(err, '保存文件存储配置失败');
    pushToast(errorBanner.value, 'error');
  }
}

onMounted(() => {
  void handleLoadSettings();
});
</script>

<template>
  <div class="flex flex-1 flex-col gap-5" data-testid="storage-settings-tab">
    <!-- Native macOS System Settings Page Header (Frameless) -->
    <header class="flex flex-wrap items-start justify-between gap-3">
      <div class="min-w-0 space-y-1">
        <div class="flex flex-wrap items-center gap-2">
          <HardDrive class="size-4 shrink-0 text-action" />
          <h2 class="text-[18px] font-semibold tracking-[-0.02em] text-fg">文件存储设置</h2>
          <span v-if="storageStore.dirty" class="rounded-full bg-warn-soft px-2 py-0.5 text-[11px] font-medium text-warn-soft-fg" data-testid="storage-dirty-badge">
            未保存修改
          </span>
        </div>
        <p class="text-[12.5px] text-fg-muted">配置检测图像保存目录、留图策略与按天保留周期，并查看目标磁盘可用空间。</p>
      </div>

      <UiButton variant="secondary" size="sm" :disabled="storageStore.loading || storageStore.saving" data-testid="btn-storage-reload" @click="handleLoadSettings">
        <RefreshCw class="size-3.5" :class="storageStore.loading && 'animate-spin'" />
        <span>刷新</span>
      </UiButton>
    </header>

    <div v-if="isReadOnly" class="flex items-start gap-2 rounded-[10px] bg-warn-soft/80 px-3.5 py-2.5 text-xs text-warn-soft-fg" role="status" data-testid="storage-admin-only-banner">
      <ShieldAlert class="mt-0.5 size-4 shrink-0 text-warn" />
      <span v-if="storageStore.safeSubset">当前账号为非管理员，服务端仅返回安全配置子集。查看和修改文件存储路径与磁盘空间需要管理员权限。</span>
      <span v-else>当前账号缺少系统配置修改权限，仅支持只读查看，保存操作已禁用。</span>
    </div>

    <MacSettingsGroup v-if="!storageStore.safeSubset" title="当前生效与磁盘健康">
      <div class="grid grid-cols-1 divide-y divide-[var(--cv-hairline)] lg:grid-cols-2 lg:divide-x lg:divide-y-0">
        <div class="flex flex-col justify-between gap-3 p-4" data-testid="storage-summary-card">
          <div class="space-y-2.5">
            <div class="flex items-center gap-1.5 text-[12.5px] font-semibold text-fg">
              <FolderOpen class="size-3.5 text-action" />
              <span>当前生效存储配置</span>
            </div>
            <dl class="space-y-2 text-xs">
              <div class="flex items-baseline justify-between gap-3">
                <dt class="shrink-0 text-fg-muted">保存目录</dt>
                <dd class="truncate font-mono text-fg" :title="effectiveConfig.imageSavePath" data-testid="storage-summary-path">{{ effectiveConfig.imageSavePath || '--' }}</dd>
              </div>
              <div class="flex items-baseline justify-between gap-3">
                <dt class="shrink-0 text-fg-muted">留图策略</dt>
                <dd class="font-medium text-fg" data-testid="storage-summary-policy">{{ effectivePolicyLabel }}</dd>
              </div>
              <div class="flex items-baseline justify-between gap-3">
                <dt class="shrink-0 text-fg-muted">保留天数</dt>
                <dd class="font-mono tabular-nums text-fg" data-testid="storage-summary-retention">
                  {{ effectiveConfig.retentionDays === 0 ? '0 天（不自动按天清理）' : `${effectiveConfig.retentionDays} 天` }}
                </dd>
              </div>
            </dl>
          </div>
          <p class="border-t border-[var(--cv-hairline)] pt-2 text-[11px] text-fg-subtle">
            修改下方参数并保存后，新采集图像将按新路径与保留策略自动落盘。
          </p>
        </div>

        <div class="space-y-3 p-4" data-testid="storage-disk-card">
          <div class="flex flex-wrap items-center justify-between gap-2">
            <span class="inline-flex items-center gap-1.5 text-[13px] font-semibold text-fg" data-testid="storage-disk-drive">
              <HardDrive class="size-3.5 text-action" />
              <span>{{ storageStore.diskUsage?.driveName?.trim() ? `${storageStore.diskUsage.driveName.trim()} 磁盘可用空间` : '目标磁盘可用空间' }}</span>
            </span>
            <span class="rounded-full border border-transparent px-2.5 py-0.5 text-[11.5px] font-medium" :class="diskStatusBadge.classes" data-testid="storage-disk-status-badge">
              {{ diskStatusBadge.text }}
            </span>
          </div>

          <template v-if="storageStore.diskUsage">
            <div class="space-y-1.5">
              <div class="flex items-center justify-between text-xs text-fg-muted">
                <span>已用比例</span>
                <span class="font-mono font-semibold tabular-nums text-fg" data-testid="storage-disk-percent">{{ storageStore.diskUsage.usedPercent.toFixed(1) }}%</span>
              </div>
              <div class="h-2 w-full overflow-hidden rounded-full bg-surface-2" role="progressbar" :aria-valuenow="storageStore.diskUsage.usedPercent" aria-valuemin="0" aria-valuemax="100">
                <div class="h-full rounded-full transition-all duration-200" :class="diskBarClass" :style="{ width: `${storageStore.diskUsage.usedPercent}%` }" />
              </div>
            </div>

            <div class="grid grid-cols-3 gap-2 text-xs">
              <div>
                <span class="block text-xs text-fg-subtle">总容量</span>
                <span class="font-mono font-semibold tabular-nums text-fg" data-testid="storage-disk-total">{{ storageStore.diskUsage.totalGb.toFixed(2) }} GB</span>
              </div>
              <div>
                <span class="block text-xs text-fg-subtle">已用空间</span>
                <span class="font-mono font-semibold tabular-nums text-fg" data-testid="storage-disk-used">{{ storageStore.diskUsage.usedGb.toFixed(2) }} GB</span>
              </div>
              <div>
                <span class="block text-xs text-fg-subtle">剩余可用</span>
                <span class="font-mono font-semibold tabular-nums text-ok-soft-fg" data-testid="storage-disk-free">{{ storageStore.diskUsage.freeGb.toFixed(2) }} GB</span>
              </div>
            </div>

            <p class="truncate font-mono text-xs text-fg-subtle" :title="storageStore.diskUsage.sourcePath" data-testid="storage-disk-source-path">
              检查目录：{{ storageStore.diskUsage.sourcePath || '--' }}
            </p>

            <div v-if="!storageStore.diskUsage.canWrite" class="flex items-start gap-2 rounded-lg bg-warn-soft/80 px-3 py-2 text-xs text-warn-soft-fg" role="alert" data-testid="storage-disk-readonly-warning">
              <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
              <span>{{
                storageStore.diskUsage.isAccessible
                  ? '目标目录当前不可写（权限不足或介质只读）。此提示不会阻断保存，最终校验由服务端执行。'
                  : '目标目录尚未创建且当前无权限自动创建/写入。此提示不会阻断保存，最终校验由服务端执行。'
              }}</span>
            </div>
            <div v-else-if="!storageStore.diskUsage.isAccessible" class="flex items-start gap-2 rounded-lg bg-info-soft/80 px-3 py-2 text-xs text-info-soft-fg" data-testid="storage-disk-pending-create-hint">
              <Info class="mt-0.5 size-3.5 shrink-0 text-info" />
              <span>目录尚不存在，但当前路径具备创建与写入权限，运行时将自动创建。</span>
            </div>
            <div v-else class="flex items-center gap-1.5 text-xs text-ok-soft-fg" data-testid="storage-disk-writable-ok">
              <CheckCircle2 class="size-3.5 shrink-0 text-ok" />
              <span>目标目录可访问且具备写入权限。</span>
            </div>
          </template>

          <div v-else-if="storageStore.diskUsageError" class="flex items-start gap-2 rounded-lg bg-warn-soft/80 px-3 py-2 text-xs text-warn-soft-fg" data-testid="storage-disk-error">
            <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
            <span>{{ storageStore.diskUsageError }}（仍可直接保存，最终校验交由服务端执行）</span>
          </div>
          <p v-else class="text-xs text-fg-subtle">
            {{ storageStore.diskUsageLoading ? '正在检测目标磁盘可用空间...' : '尚未获取磁盘空间信息，点击「检测磁盘」刷新。' }}
          </p>
        </div>
      </div>
    </MacSettingsGroup>

    <!-- 409 版本冲突横幅 -->
    <div v-if="storageStore.conflictRevision !== null" class="flex flex-wrap items-center justify-between gap-3 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg" role="alert" data-testid="storage-conflict-banner">
      <div class="flex min-w-0 items-start gap-2">
        <AlertTriangle class="mt-0.5 size-4 shrink-0 text-ng" />
        <div>
          <p class="font-semibold">存储配置版本冲突</p>
          <p class="mt-0.5 opacity-90">您当前的未保存输入已保留，尚未覆盖服务端配置。请刷新最新配置后再确认保存。</p>
        </div>
      </div>
      <UiButton variant="danger" size="xs" :disabled="storageStore.loading" data-testid="btn-storage-refresh-latest" @click="handleLoadSettings">
        <RefreshCw class="size-3.5" :class="storageStore.loading && 'animate-spin'" />
        <span>刷新最新配置</span>
      </UiButton>
    </div>

    <div v-if="errorBanner" class="flex items-start gap-2 rounded-xl border border-transparent bg-ng-soft px-4 py-3 text-xs text-ng-soft-fg" role="alert" data-testid="storage-error-banner">
      <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-ng" />
      <span>{{ errorBanner }}</span>
    </div>

    <!-- 存储配置表单（Grouped Inset 行式表单） -->
    <div v-if="!storageStore.safeSubset" data-testid="storage-form-card">
      <MacSettingsGroup title="图像落盘与保留策略">
        <MacSettingsRow
          label="图像保存目录"
          description="支持手动输入绝对路径，失焦或点击「检测磁盘」刷新目标卷空间与权限提示。"
          html-for="storage-image-save-path"
        >
          <div class="flex flex-col items-end gap-1 w-[360px] max-w-full">
            <div class="flex w-full items-center gap-1.5">
              <input
                id="storage-image-save-path"
                type="text"
                :value="storageStore.config.imageSavePath"
                :disabled="isReadOnly"
                placeholder="例如 D:\VisionData\Images"
                data-testid="storage-path-input"
                :class="[FIELD_CLS, 'h-8 min-w-0 flex-1 font-mono text-[12px] placeholder:font-sans placeholder:text-fg-subtle', getFieldErrors('storage.imageSavePath').length ? 'border-ng' : 'border-[var(--cv-hairline-strong)]']"
                @input="storageStore.updateDraft({ imageSavePath: ($event.target as HTMLInputElement).value })"
                @blur="handleCheckDiskUsage"
              />
              <UiButton variant="secondary" size="xs" class="h-8 shrink-0" :disabled="storageStore.diskUsageLoading || storageStore.loading" data-testid="btn-storage-check-disk" @click="handleCheckDiskUsage">
                <Loader2 v-if="storageStore.diskUsageLoading" class="size-3.5 animate-spin" />
                <HardDrive v-else class="size-3.5" />
                <span>检测</span>
              </UiButton>
            </div>
            <p v-for="(msg, idx) in getFieldErrors('storage.imageSavePath')" :key="idx" class="text-xs text-ng-soft-fg" data-testid="storage-path-error">{{ msg }}</p>
          </div>
        </MacSettingsRow>

        <MacSettingsRow
          label="留图策略"
          :description="activePolicyMeta.description"
        >
          <div class="flex flex-col items-end gap-1 w-[260px]">
            <UiSelect
              :model-value="storageStore.config.savePolicy"
              :options="savePolicyOptions"
              :disabled="isReadOnly"
              size="sm"
              aria-label="留图策略"
              test-id="storage-policy-select"
              :trigger-class="getFieldErrors('storage.savePolicy').length ? 'border-ng' : ''"
              @update:model-value="(val) => storageStore.updateDraft({ savePolicy: val as StorageSavePolicy })"
            />
            <p v-for="(msg, idx) in getFieldErrors('storage.savePolicy')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
          </div>
        </MacSettingsRow>

        <MacSettingsRow
          label="图像保留天数 (0–3650)"
          description="设为 0 表示不按天数自动清理。"
          html-for="storage-retention-input"
        >
          <div class="flex flex-col items-end gap-1">
            <div class="flex items-center gap-2">
              <input
                id="storage-retention-input"
                type="number"
                min="0"
                max="3650"
                :value="storageStore.config.retentionDays"
                :disabled="isReadOnly"
                data-testid="storage-retention-input"
                :class="[FIELD_CLS, 'h-8 w-28 text-right font-mono tabular-nums', getFieldErrors('storage.retentionDays').length ? 'border-ng' : 'border-[var(--cv-hairline-strong)]']"
                @input="storageStore.updateDraft({ retentionDays: parseRetentionDays($event) })"
              />
              <span class="text-xs text-fg-muted">天</span>
            </div>
            <p v-for="(msg, idx) in getFieldErrors('storage.retentionDays')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
          </div>
        </MacSettingsRow>

        <MacSettingsRow
          label="磁盘最低预留空间 (GB)"
          description="剩余空间低于此阈值时触发存储空间告警（设为 0 不限制）。"
          html-for="storage-min-free-gb-input"
        >
          <div class="flex flex-col items-end gap-1">
            <div class="flex items-center gap-2">
              <input
                id="storage-min-free-gb-input"
                type="number"
                min="0"
                max="10000"
                step="1"
                :value="storageStore.config.minFreeSpaceGb"
                :disabled="isReadOnly"
                data-testid="storage-min-free-gb-input"
                :class="[FIELD_CLS, 'h-8 w-28 text-right font-mono tabular-nums', getFieldErrors('storage.minFreeSpaceGb').length ? 'border-ng' : 'border-[var(--cv-hairline-strong)]']"
                @input="storageStore.updateDraft({ minFreeSpaceGb: parseMinFreeSpaceGb($event) })"
              />
              <span class="text-xs text-fg-muted">GB</span>
            </div>
            <p v-for="(msg, idx) in getFieldErrors('storage.minFreeSpaceGb')" :key="idx" class="text-xs text-ng-soft-fg">{{ msg }}</p>
          </div>
        </MacSettingsRow>
      </MacSettingsGroup>
    </div>

    <!-- 底部操作栏：扁平发丝线收口 -->
    <footer class="mt-auto flex flex-wrap items-center justify-between gap-3 border-t border-[var(--cv-hairline)] pt-4" data-testid="storage-settings-footer">
      <p class="text-xs text-fg-subtle">仅保存文件存储设置，不会覆盖其他系统配置。</p>
      <div class="flex flex-wrap items-center gap-2">
        <UiButton variant="secondary" size="sm" :disabled="storageStore.safeSubset || !storageStore.dirty || storageStore.saving" data-testid="btn-storage-discard" @click="storageStore.discardChanges()">
          <RotateCcw class="size-3.5" />
          <span>还原修改</span>
        </UiButton>
        <UiButton variant="primary" size="sm" :disabled="!canSave" :title="isReadOnly ? '仅管理员可修改文件存储配置' : '保存文件存储配置'" data-testid="btn-storage-save" @click="handleSaveSettings">
          <Loader2 v-if="storageStore.saving" class="size-3.5 animate-spin" />
          <Save v-else class="size-3.5" />
          <span>{{ storageStore.saving ? '保存中...' : '保存存储配置' }}</span>
        </UiButton>
      </div>
    </footer>
  </div>
</template>
