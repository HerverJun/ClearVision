<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { DialogDescription, DialogTitle } from 'reka-ui';
import { AlertCircle, Check, Eye, Loader2, RefreshCw, RotateCcw, Variable } from 'lucide-vue-next';
import {
  coerceGlobalVariableValue,
  formatGlobalVariableValue,
  formatValueForInput,
  getTypeLabel,
} from '@/engine/features/global-variables/globalVariableStore.js';
import UiBadge from '@/components/ui/UiBadge.vue';
import UiButton from '@/components/ui/UiButton.vue';
import UiDrawer from '@/components/ui/UiDrawer.vue';
import { ApiError, describeApiError, isStaleSessionError } from '@/lib/apiClient';
import { pushToast } from '@/lib/toast';
import type { RuntimeGlobalVariableValueDto } from '@/types/inspection';

const props = withDefaults(
  defineProps<{
    open: boolean;
    variables: RuntimeGlobalVariableValueDto[];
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
    loading: false,
    mutating: false,
    canEdit: false,
    isProjectRunning: false,
  }
);

const emit = defineEmits<{
  'update:open': [value: boolean];
}>();

const drafts = ref<Record<string, string>>({});
const rowErrors = ref<Record<string, string>>({});
const bannerError = ref('');

const hasAnyBlockedForResetAll = computed(() =>
  props.variables.some((v) => !v.manualWriteAllowed)
);

function syncDraftsFromVariables(): void {
  const next: Record<string, string> = {};
  for (const item of props.variables) {
    next[item.variableId] = formatValueForInput(item.valueType, item.value);
  }
  drafts.value = next;
  rowErrors.value = {};
}

function formatVariableError(error: unknown, fallback: string): string {
  if (error instanceof ApiError && error.code.toUpperCase() === 'GV030') {
    return '该变量不允许手动修改或重置（GV030）。';
  }
  return describeApiError(error, fallback);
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
    syncDraftsFromVariables();
  } catch (error) {
    if (isStaleSessionError(error)) return;
    bannerError.value = formatVariableError(error, '加载运行态全局变量失败');
  }
}

async function handleSaveVariable(item: RuntimeGlobalVariableValueDto): Promise<void> {
  if (!props.canEdit || !item.manualWriteAllowed || props.mutating) return;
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
    pushToast(`已更新变量「${item.displayName || item.name}」`, 'success');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    const msg = formatVariableError(error, '更新变量失败');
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
    pushToast(`已重置变量「${item.displayName || item.name}」`, 'success');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    const msg = formatVariableError(error, '重置变量失败');
    rowErrors.value = { ...rowErrors.value, [item.variableId]: msg };
    bannerError.value = msg;
  }
}

async function handleResetAll(): Promise<void> {
  if (!props.canEdit || props.mutating || props.variables.length === 0) return;
  bannerError.value = '';
  try {
    await props.onResetAll();
    pushToast('已重置全部运行态全局变量', 'success');
  } catch (error) {
    if (isStaleSessionError(error)) return;
    bannerError.value = formatVariableError(error, '重置全部变量失败');
  }
}

function formatUtcTime(iso: string | null): string {
  if (!iso) return '--';
  const d = new Date(iso);
  return Number.isNaN(d.getTime()) ? iso : d.toLocaleTimeString('zh-CN', { hour12: false });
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
      <div class="flex items-center gap-2 min-w-0">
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
      <!-- Toolbar -->
      <div class="flex shrink-0 items-center justify-between gap-2 border-b border-border bg-toolbar/60 px-4 py-2">
        <span class="text-xs text-fg-muted">共 {{ variables.length }} 个变量</span>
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
            :disabled="!canEdit || mutating || variables.length === 0"
            :title="
              !canEdit
                ? '需要工程编辑权限（project.edit）'
                : hasAnyBlockedForResetAll
                  ? '存在禁止手动写入的变量，全部重置将返回 GV030'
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

      <!-- Notices -->
      <div v-if="isProjectRunning" class="mx-4 mt-3 rounded-md border border-warn/30 bg-warn-soft px-3 py-2 text-xs text-warn-soft-fg">
        当前工程正在连续运行，手动修改或重置将返回冲突（GV031）；请先停止检测后再操作。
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

          <article
            v-for="item in variables"
            :key="item.variableId"
            class="rounded-md border border-border bg-surface p-3 space-y-2"
            :data-testid="`runtime-var-row-${item.variableId}`"
          >
            <div class="flex items-start justify-between gap-2">
              <div class="min-w-0">
                <div class="flex items-center gap-1.5 min-w-0">
                  <span class="truncate text-xs font-semibold text-fg">{{ item.displayName || item.name }}</span>
                  <span class="shrink-0 rounded border border-border bg-toolbar px-1.5 py-0.25 text-xs text-fg-muted">
                    {{ getTypeLabel(item.valueType) }}
                  </span>
                </div>
                <div class="mt-0.5 flex flex-wrap items-center gap-x-2 gap-y-0.5 font-mono text-xs text-fg-subtle">
                  <span>{{ item.name }}</span>
                  <span>v{{ item.version }}</span>
                  <span v-if="item.updatedBy">{{ item.updatedBy }}</span>
                  <span>{{ formatUtcTime(item.updatedAtUtc) }}</span>
                </div>
              </div>
              <span
                v-if="!item.manualWriteAllowed"
                class="shrink-0 rounded border border-warn/30 bg-warn-soft px-1.5 py-0.5 text-xs text-warn-soft-fg"
                title="后端禁止手动写入或重置此变量（GV030）"
              >
                禁手写
              </span>
            </div>

            <div class="text-xs text-fg-muted">
              当前值：<strong class="font-mono text-fg">{{ formatGlobalVariableValue(item.value) }}</strong>
            </div>

            <div class="flex items-center gap-1.5">
              <select
                v-if="item.valueType === 'Boolean'"
                v-model="drafts[item.variableId]"
                :disabled="!canEdit || !item.manualWriteAllowed || mutating"
                class="h-8 flex-1 rounded-md border border-border bg-toolbar px-2 text-xs text-fg focus:border-action focus:outline-none disabled:opacity-50"
                :data-testid="`runtime-var-input-${item.variableId}`"
              >
                <option value="true">true</option>
                <option value="false">false</option>
              </select>
              <input
                v-else
                v-model="drafts[item.variableId]"
                type="text"
                :disabled="!canEdit || !item.manualWriteAllowed || mutating"
                :placeholder="item.valueType === 'Int64' ? '输入整数' : item.valueType === 'Double' ? '输入数字' : '输入文本'"
                class="h-8 flex-1 rounded-md border border-border bg-toolbar px-2 font-mono text-xs text-fg focus:border-action focus:outline-none disabled:opacity-50"
                :data-testid="`runtime-var-input-${item.variableId}`"
                @keyup.enter="handleSaveVariable(item)"
              />

              <UiButton
                variant="primary"
                size="xs"
                :disabled="!canEdit || !item.manualWriteAllowed || mutating"
                :data-testid="`runtime-var-save-${item.variableId}`"
                @click="handleSaveVariable(item)"
              >
                <Check class="size-3" /><span>保存</span>
              </UiButton>
              <UiButton
                variant="secondary"
                size="xs"
                :disabled="!canEdit || !item.manualWriteAllowed || mutating"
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
