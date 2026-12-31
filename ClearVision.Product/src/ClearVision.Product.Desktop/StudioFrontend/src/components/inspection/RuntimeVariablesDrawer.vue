<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { DialogDescription, DialogTitle, SwitchRoot, SwitchThumb } from 'reka-ui';
import { AlertCircle, Check, Eye, Loader2, RefreshCw, RotateCcw, Search, Variable, X } from 'lucide-vue-next';
import {
  coerceGlobalVariableValue,
  formatGlobalVariableValue,
  formatValueForInput,
  getTypeLabel,
  normalizeGlobalVariableSchema,
} from '@/engine/features/global-variables/globalVariableStore.js';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiButton from '@/components/ui/UiButton.vue';
import UiDrawer from '@/components/ui/UiDrawer.vue';
import { ApiError, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import { getGlobalVariableTypeMeta } from '@/types/globalVariables';
import type { RuntimeGlobalVariableValueDto } from '@/types/inspection';

const UPDATED_BY_LABELS: Readonly<Record<string, string>> = {
  initial: '初始值',
  initialvalue: '初始值',
  manual: '人工写入',
  manualwrite: '人工写入',
  manualreset: '人工重置',
  reset: '重置',
  operator: '算子写入',
  sourcebinding: '来源绑定',
  flow: '流程写入',
};

const props = withDefaults(
  defineProps<{
    open: boolean;
    variables: RuntimeGlobalVariableValueDto[];
    projectSchema?: Record<string, unknown> | null;
    loading?: boolean;
    mutating?: boolean;
    canEdit?: boolean;
    isProjectRunning?: boolean;
    onRefresh: () => Promise<unknown>;
    onUpdateValue: (variableId: string, value: unknown, version: number) => Promise<unknown>;
    onResetVariable: (variableId: string, version: number) => Promise<unknown>;
    onResetAll: () => Promise<unknown>;
  }>(),
  {
    projectSchema: null,
    loading: false,
    mutating: false,
    canEdit: false,
    isProjectRunning: false,
  }
);

const emit = defineEmits<{
  'update:open': [value: boolean];
}>();

const searchQuery = ref('');
const drafts = ref<Record<string, string>>({});
const lastSyncedValues = ref<Record<string, string>>({});
const rowErrors = ref<Record<string, string>>({});
const bannerError = ref('');

const hasAnyBlockedForResetAll = computed(() =>
  props.variables.some((v) => !v.manualWriteAllowed)
);

const initialValueById = computed(() => {
  const map = new Map<string, unknown>();
  if (!props.projectSchema) return map;
  for (const v of normalizeGlobalVariableSchema(props.projectSchema).variables) {
    map.set(v.id.toLowerCase(), v.initialValue);
  }
  return map;
});

const filteredVariables = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  if (!q) return props.variables;
  return props.variables.filter((v) =>
    [v.name, v.displayName].some((t) => String(t ?? '').toLowerCase().includes(q))
  );
});

const dirtyCount = computed(() =>
  props.variables.filter((v) => isRowDirty(v.variableId)).length
);

function isRowDirty(variableId: string): boolean {
  const synced = lastSyncedValues.value[variableId];
  const draft = drafts.value[variableId];
  return synced !== undefined && draft !== undefined && draft !== synced;
}

function getInitialValueDisplay(item: RuntimeGlobalVariableValueDto): { hasInitial: boolean; text: string; differs: boolean } {
  const key = item.variableId.toLowerCase();
  if (!initialValueById.value.has(key)) return { hasInitial: false, text: '', differs: false };
  const initialVal = initialValueById.value.get(key);
  const currentFormatted = formatValueForInput(item.valueType, item.value);
  const initialFormatted = formatValueForInput(item.valueType, initialVal);
  return {
    hasInitial: true,
    text: formatGlobalVariableValue(initialVal),
    differs: currentFormatted !== initialFormatted,
  };
}

function syncDraftsFromVariables(options?: { forceAll?: boolean; forceVariableIds?: string[] }): void {
  const forceAll = Boolean(options?.forceAll);
  const forceSet = new Set(options?.forceVariableIds ?? []);
  const nextDrafts: Record<string, string> = {};
  const nextSynced: Record<string, string> = {};
  const nextErrors: Record<string, string> = {};

  for (const item of props.variables) {
    const serverFormatted = formatValueForInput(item.valueType, item.value);
    const prevSynced = lastSyncedValues.value[item.variableId];
    const currentDraft = drafts.value[item.variableId];
    const hasUnsavedEdit = !forceAll && !forceSet.has(item.variableId) && prevSynced !== undefined && currentDraft !== undefined && currentDraft !== prevSynced;

    nextDrafts[item.variableId] = hasUnsavedEdit ? currentDraft : serverFormatted;
    nextSynced[item.variableId] = serverFormatted;
    if (hasUnsavedEdit && rowErrors.value[item.variableId]) {
      nextErrors[item.variableId] = rowErrors.value[item.variableId]!;
    }
  }

  drafts.value = nextDrafts;
  lastSyncedValues.value = nextSynced;
  rowErrors.value = nextErrors;
}

function isVersionConflictError(error: unknown): boolean {
  return error instanceof ApiError && (error.code.toUpperCase() === 'GV025' || (error.status === 409 && error.code.toUpperCase() !== 'GV031'));
}

function formatVariableError(error: unknown, fallback: string): string {
  if (error instanceof ApiError) {
    const code = error.code.toUpperCase();
    if (code === 'GV030') return '该变量不允许手动修改或重置。';
    if (code === 'GV025') return '变量值已在后台更新，已自动刷新为最新快照，请核对后重试。';
  }
  return describeApiError(error, fallback);
}

function formatUpdatedBy(raw: string): string {
  const key = raw.trim().toLowerCase().replace(/[^a-z0-9]/g, '');
  return UPDATED_BY_LABELS[key] ?? raw;
}

function formatUtcTime(iso: string | null): string {
  if (!iso) return '--';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleTimeString('zh-CN', { hour12: false });
}

watch(
  () => props.variables,
  () => syncDraftsFromVariables(),
  { immediate: true }
);

watch(
  () => props.open,
  (isOpen) => {
    if (isOpen) {
      searchQuery.value = '';
      bannerError.value = '';
      rowErrors.value = {};
      void handleRefresh();
    }
  }
);

async function handleRefresh(): Promise<void> {
  bannerError.value = '';
  try {
    await props.onRefresh();
    syncDraftsFromVariables({ forceAll: true });
  } catch (error) {
    if (isStaleSessionError(error)) return;
    bannerError.value = formatVariableError(error, '加载运行态全局变量失败');
  }
}

async function handleSaveVariable(item: RuntimeGlobalVariableValueDto): Promise<void> {
  if (!props.canEdit || !item.manualWriteAllowed || props.mutating || !isRowDirty(item.variableId)) return;
  bannerError.value = '';
  rowErrors.value = { ...rowErrors.value, [item.variableId]: '' };

  const rawInput = drafts.value[item.variableId] ?? '';
  const coerced = coerceGlobalVariableValue(item.valueType, rawInput);
  if (!coerced.ok) {
    rowErrors.value = { ...rowErrors.value, [item.variableId]: coerced.error || '变量值格式无效' };
    return;
  }

  try {
    await props.onUpdateValue(item.variableId, coerced.value, item.version);
    syncDraftsFromVariables({ forceVariableIds: [item.variableId] });
    pushToast(`已更新变量「${item.displayName || item.name}」`, 'success');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    const msg = formatVariableError(error, '更新变量失败');
    if (isVersionConflictError(error)) {
      await props.onRefresh().catch(() => {});
      syncDraftsFromVariables({ forceVariableIds: [item.variableId] });
    }
    rowErrors.value = { ...rowErrors.value, [item.variableId]: msg };
    bannerError.value = msg;
  }
}

async function handleResetOne(item: RuntimeGlobalVariableValueDto): Promise<void> {
  if (!props.canEdit || !item.manualWriteAllowed || props.mutating) return;
  bannerError.value = '';
  rowErrors.value = { ...rowErrors.value, [item.variableId]: '' };
  try {
    await props.onResetVariable(item.variableId, item.version);
    syncDraftsFromVariables({ forceVariableIds: [item.variableId] });
    pushToast(`已重置变量「${item.displayName || item.name}」`, 'success');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    const msg = formatVariableError(error, '重置变量失败');
    if (isVersionConflictError(error)) {
      await props.onRefresh().catch(() => {});
      syncDraftsFromVariables({ forceVariableIds: [item.variableId] });
    }
    rowErrors.value = { ...rowErrors.value, [item.variableId]: msg };
    bannerError.value = msg;
  }
}

async function handleResetAll(): Promise<void> {
  if (!props.canEdit || props.mutating || props.variables.length === 0 || hasAnyBlockedForResetAll.value) return;
  bannerError.value = '';
  try {
    await props.onResetAll();
    syncDraftsFromVariables({ forceAll: true });
    pushToast('已重置全部运行态全局变量', 'success');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    const msg = formatVariableError(error, '重置全部变量失败');
    if (isVersionConflictError(error)) {
      await props.onRefresh().catch(() => {});
      syncDraftsFromVariables({ forceAll: true });
    }
    bannerError.value = msg;
  }
}
</script>

<template>
  <UiDrawer
    :open="open"
    title="运行态全局变量"
    size="sm"
    test-id="runtime-variables-drawer"
    close-test-id="btn-close-runtime-vars"
    header-class="px-4 py-3"
    body-class="p-4 space-y-2.5"
    @update:open="(v) => emit('update:open', v)"
  >
    <template #header>
      <div class="flex items-center gap-2.5 min-w-0">
        <div class="grid size-8 shrink-0 place-items-center rounded-md border border-action/25 bg-action-soft text-action">
          <Variable class="size-4" />
        </div>
        <div class="min-w-0">
          <div class="flex items-center gap-2">
            <DialogTitle class="text-sm font-semibold text-fg">运行态全局变量</DialogTitle>
            <UiBadge v-if="!canEdit" tone="info" data-testid="runtime-vars-readonly-badge">
              <Eye class="size-3" />只读
            </UiBadge>
          </div>
          <DialogDescription class="text-xs text-fg-subtle">
            查看与维护当前工程运行会话中的实时变量值
          </DialogDescription>
        </div>
      </div>
    </template>

    <template #subheader>
      <!-- Toolbar & Search -->
      <div class="space-y-2 border-b border-border bg-toolbar/60 px-4 py-2.5">
        <div class="flex items-center justify-between gap-2">
          <div class="flex items-center gap-2 text-xs text-fg-muted">
            <span>共 {{ variables.length }} 个变量</span>
            <span
              v-if="dirtyCount > 0"
              class="rounded-full bg-action-soft px-1.5 py-0.25 text-[11px] font-medium text-action-soft-fg"
            >
              {{ dirtyCount }} 项未保存
            </span>
          </div>
          <div class="flex items-center gap-1.5">
            <UiButton
              variant="secondary"
              size="xs"
              :disabled="loading"
              data-testid="btn-refresh-runtime-vars"
              @click="handleRefresh"
            >
              <Loader2 v-if="loading" class="size-3 animate-spin" />
              <RefreshCw v-else class="size-3" />
              <span>刷新</span>
            </UiButton>
            <UiButton
              variant="danger"
              size="xs"
              :disabled="!canEdit || isProjectRunning || mutating || variables.length === 0 || hasAnyBlockedForResetAll"
              :title="
                !canEdit
                  ? '需要工程师或管理员权限'
                  : isProjectRunning
                    ? '连续运行中禁止修改或重置变量，请先停止检测'
                    : hasAnyBlockedForResetAll
                      ? '存在禁止手动写入的变量，无法执行全部重置'
                      : '重置全部运行态变量到初始值'
              "
              data-testid="btn-reset-all-runtime-vars"
              @click="handleResetAll"
            >
              <RotateCcw class="size-3" />
              <span>重置全部</span>
            </UiButton>
          </div>
        </div>

        <div v-if="variables.length > 0" class="relative">
          <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
          <input
            v-model="searchQuery"
            type="text"
            placeholder="搜索变量名称或显示名..."
            data-testid="runtime-vars-search-input"
            class="h-8 w-full rounded-md border border-border bg-surface pl-8 pr-7 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
          />
          <button
            v-if="searchQuery"
            type="button"
            aria-label="清空搜索"
            class="absolute top-1/2 right-1.5 -translate-y-1/2 grid size-5 place-items-center rounded text-fg-subtle hover:bg-surface-2 hover:text-fg cursor-pointer"
            @click="searchQuery = ''"
          >
            <X class="size-3" />
          </button>
        </div>
      </div>

      <!-- Notices -->
      <div
        v-if="isProjectRunning"
        class="mx-4 mt-3 rounded-md border border-warn/30 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg"
        data-testid="runtime-vars-running-lock-notice"
      >
        当前工程正在连续运行，已锁定变量编辑与重置；请先停止检测后再操作。
      </div>

      <div
        v-if="bannerError"
        role="alert"
        data-testid="runtime-vars-error-banner"
        class="mx-4 mt-3 flex items-start gap-2 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
      >
        <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" />
        <span>{{ bannerError }}</span>
      </div>
    </template>

    <!-- Variable List -->
    <div v-if="loading && variables.length === 0" class="flex items-center justify-center gap-2 py-12 text-xs text-fg-muted">
      <Loader2 class="size-4 animate-spin text-action" />
      <span>正在加载运行态变量...</span>
    </div>

    <div v-else-if="variables.length === 0" class="py-12 text-center text-xs text-fg-subtle">
      当前工程未定义全局变量
    </div>

    <div v-else-if="filteredVariables.length === 0" class="py-12 text-center text-xs text-fg-subtle">
      没有匹配「{{ searchQuery }}」的变量
    </div>

    <article
      v-for="item in filteredVariables"
      :key="item.variableId"
      class="rounded-lg border p-3 space-y-2.5 transition-colors"
      :class="
        isRowDirty(item.variableId)
          ? 'border-action/50 bg-action-soft/15'
          : 'border-border bg-surface'
      "
      :data-testid="`runtime-var-row-${item.variableId}`"
    >
      <!-- Row Header -->
      <div class="flex items-start justify-between gap-2">
        <div class="min-w-0">
          <div class="flex items-center gap-1.5 min-w-0">
            <span
              class="size-2 shrink-0 rounded-full"
              :style="{ backgroundColor: getGlobalVariableTypeMeta(item.valueType).color }"
            />
            <span class="truncate text-xs font-semibold text-fg">{{ item.displayName || item.name }}</span>
            <span class="shrink-0 rounded border border-border bg-toolbar px-1.5 py-0.25 text-[11px] text-fg-muted">
              {{ getTypeLabel(item.valueType) }}
            </span>
            <span
              v-if="isRowDirty(item.variableId)"
              :data-testid="`runtime-var-dirty-${item.variableId}`"
              class="shrink-0 rounded bg-action-soft px-1.5 py-0.25 text-[10px] font-medium text-action-soft-fg"
            >
              已修改
            </span>
          </div>
          <div class="mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-0.5 font-mono text-[11px] text-fg-subtle">
            <span>{{ item.name }}</span>
            <span class="rounded bg-toolbar px-1 text-fg-muted">v{{ item.version }}</span>
            <span v-if="item.updatedBy" class="font-sans">{{ formatUpdatedBy(item.updatedBy) }}</span>
            <span>{{ formatUtcTime(item.updatedAtUtc) }}</span>
          </div>
        </div>
        <span
          v-if="!item.manualWriteAllowed"
          class="shrink-0 rounded border border-warn/30 bg-warn-soft px-1.5 py-0.5 text-[11px] text-warn-soft-fg"
          title="此变量仅允许只读观察，不允许手动写入或重置"
        >
          只读
        </span>
      </div>

      <!-- Current vs Initial Comparison -->
      <div class="flex min-w-0 flex-wrap items-center justify-between gap-2 rounded-md bg-toolbar/55 px-2.5 py-1.5 text-xs">
        <div class="min-w-0 break-all text-fg-muted">
          当前值：<strong class="font-mono text-fg tabular-nums">{{ formatGlobalVariableValue(item.value) }}</strong>
        </div>
        <div v-if="getInitialValueDisplay(item).hasInitial" class="min-w-0 break-all text-[11px] text-fg-subtle">
          <template v-if="getInitialValueDisplay(item).differs">
            初值：<span class="font-mono text-fg-muted tabular-nums">{{ getInitialValueDisplay(item).text }}</span>
          </template>
          <span v-else>与初值一致</span>
        </div>
      </div>

      <!-- Inline Editor -->
      <div class="flex items-center gap-1.5">
        <div
          v-if="item.valueType === 'Boolean'"
          class="flex h-8 flex-1 items-center justify-between rounded-md border border-border bg-toolbar px-2.5"
        >
          <SwitchRoot
            :model-value="drafts[item.variableId] === 'true'"
            :disabled="!canEdit || !item.manualWriteAllowed || mutating || isProjectRunning"
            :data-testid="`runtime-var-input-${item.variableId}`"
            class="relative inline-flex h-5 w-9 shrink-0 cursor-pointer items-center rounded-full border border-border transition-colors duration-100 data-[state=checked]:border-action data-[state=checked]:bg-action data-[state=unchecked]:bg-surface-2 disabled:opacity-50 disabled:cursor-not-allowed"
            @update:model-value="(val) => { drafts[item.variableId] = val ? 'true' : 'false'; }"
          >
            <SwitchThumb class="block size-3.5 translate-x-0.5 rounded-full bg-white shadow-xs transition-transform duration-100 data-[state=checked]:translate-x-4" />
          </SwitchRoot>
          <span
            class="text-xs font-medium"
            :class="drafts[item.variableId] === 'true' ? 'text-action' : 'text-fg-subtle'"
          >
            {{ drafts[item.variableId] === 'true' ? '是' : '否' }}
          </span>
        </div>
        <input
          v-else
          v-model="drafts[item.variableId]"
          type="text"
          :disabled="!canEdit || !item.manualWriteAllowed || mutating || isProjectRunning"
          :placeholder="item.valueType === 'Int64' ? '输入整数' : item.valueType === 'Double' ? '输入数字' : '输入文本'"
          class="h-8 flex-1 min-w-0 rounded-md border border-border bg-toolbar px-2.5 font-mono text-xs text-fg tabular-nums focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 disabled:opacity-50"
          :data-testid="`runtime-var-input-${item.variableId}`"
          @keyup.enter="handleSaveVariable(item)"
        />

        <UiButton
          variant="primary"
          size="xs"
          :disabled="!canEdit || !item.manualWriteAllowed || mutating || isProjectRunning || !isRowDirty(item.variableId)"
          :title="isProjectRunning ? '运行中禁止保存' : isRowDirty(item.variableId) ? '保存当前修改' : '修改值后可保存'"
          :data-testid="`runtime-var-save-${item.variableId}`"
          @click="handleSaveVariable(item)"
        >
          <Check class="size-3" /><span>保存</span>
        </UiButton>
        <UiButton
          variant="secondary"
          size="xs"
          :disabled="!canEdit || !item.manualWriteAllowed || mutating || isProjectRunning"
          :title="isProjectRunning ? '运行中禁止重置' : '重置为初始值'"
          :data-testid="`runtime-var-reset-${item.variableId}`"
          @click="handleResetOne(item)"
        >
          <RotateCcw class="size-3" />
        </UiButton>
      </div>

      <div v-if="rowErrors[item.variableId]" class="text-xs text-ng-soft-fg">
        {{ rowErrors[item.variableId] }}
      </div>
    </article>
  </UiDrawer>
</template>
