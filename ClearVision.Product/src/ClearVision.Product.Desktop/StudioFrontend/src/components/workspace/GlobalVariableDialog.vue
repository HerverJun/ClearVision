<script setup lang="ts">
import { computed, provide, ref, watch } from 'vue';
import { DialogRoot, DialogPortal, DialogOverlay, DialogContent, DialogTitle, DialogDescription } from 'reka-ui';
import { Variable, Plus, Trash2, Search, AlertCircle, X, Check, ArrowUp, ArrowDown } from 'lucide-vue-next';
import {
  createVariableDraft, formatValueForInput, isVariableCompatibleWithDataType,
  normalizeGlobalVariableSchema, normalizeValueType, sameId,
} from '@/engine/features/global-variables/globalVariableStore.js';
import UiButton from '@/components/ui/UiButton.vue';
import { GVAR_DIALOG_PORTAL_TARGET_KEY } from '@/components/workspace/GlobalVariableBindingPicker.vue';
import GlobalVariableEditorForm from '@/components/workspace/GlobalVariableEditorForm.vue';
import {
  computeVariableHealthMap,
  validateGlobalVariableDialogDraft,
} from '@/lib/globalVariableDialogValidation';
import { createClientUuid } from '@/lib/utils';
import {
  extractFlowOutputPorts, extractFlowTargetParameters, extractFlowVariableOperatorRefs,
  getGlobalVariableTypeMeta, isFloatPortType, isIntParameterType, isSourcePortCompatible,
  matchVariableOperatorRef, readFlowOperators, resolveFlowTargetParameter,
  type FlowOutputPortCandidate, type FlowTargetParameterCandidate, type GlobalVariableConversionMode,
  type GlobalVariableDraft, type GlobalVariableFieldErrors,
  type GlobalVariableSourceBinding, type GlobalVariableTargetBinding, type GlobalVariableValueType,
  type ProjectGlobalVariableSchema,
} from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    open: boolean;
    schema: Record<string, unknown> | null | undefined;
    flow: ProjectFlowData | null;
    initialVariableId?: string | null;
    readOnly?: boolean;
  }>(),
  { initialVariableId: null, readOnly: false }
);

const emit = defineEmits<{
  'update:open': [value: boolean];
  apply: [schema: ProjectGlobalVariableSchema];
}>();

const schemaVersion = ref('1.0');
const dialogPortalHost = ref<HTMLElement | null>(null);
provide(GVAR_DIALOG_PORTAL_TARGET_KEY, dialogPortalHost);
const draftVariables = ref<GlobalVariableDraft[]>([]);
const draftSourceBindings = ref<GlobalVariableSourceBinding[]>([]);
const draftTargetBindings = ref<GlobalVariableTargetBinding[]>([]);
const selectedId = ref('');
const searchQuery = ref('');
const filterMode = ref<'all' | 'issues'>('all');
const errorsByVariableId = ref<Record<string, GlobalVariableFieldErrors>>({});
const summaryError = ref('');

const outputPorts = computed(() => extractFlowOutputPorts(props.flow));
const targetParameters = computed(() => extractFlowTargetParameters(props.flow));
const flowOperatorRefs = computed(() => extractFlowVariableOperatorRefs(props.flow));
const hasFlowOps = computed(() => readFlowOperators(props.flow).length > 0);

const healthByVariableId = computed(() =>
  computeVariableHealthMap({
    variables: draftVariables.value,
    sourceBindings: draftSourceBindings.value,
    targetBindings: draftTargetBindings.value,
    outputPorts: outputPorts.value,
    flow: props.flow,
    hasFlowOps: hasFlowOps.value,
    errorsByVariableId: errorsByVariableId.value,
  })
);

const issueCount = computed(() =>
  draftVariables.value.filter((v) => healthByVariableId.value.get(v.id.toLowerCase()) !== 'ok').length
);

const filteredVariables = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  return draftVariables.value.filter((v) => {
    if (filterMode.value === 'issues' && healthByVariableId.value.get(v.id.toLowerCase()) === 'ok') return false;
    if (!q) return true;
    return [v.name, v.displayName, v.description].some((t) => String(t ?? '').toLowerCase().includes(q));
  });
});

const canReorderList = computed(() => !props.readOnly && !searchQuery.value.trim() && filterMode.value === 'all');

const selectedDraft = computed(() => draftVariables.value.find((v) => sameId(v.id, selectedId.value)) ?? null);
const selectedSourceBinding = computed(() =>
  selectedDraft.value ? draftSourceBindings.value.find((b) => sameId(b.variableId, selectedDraft.value!.id)) ?? null : null
);
const selectedTargetBindings = computed(() =>
  selectedDraft.value ? draftTargetBindings.value.filter((b) => sameId(b.variableId, selectedDraft.value!.id)) : []
);
const selectedOperatorRefs = computed(() =>
  selectedDraft.value ? flowOperatorRefs.value.filter((r) => matchVariableOperatorRef(r, selectedDraft.value!)) : []
);
const selectedErrors = computed<GlobalVariableFieldErrors>(() =>
  selectedDraft.value ? (errorsByVariableId.value[selectedDraft.value.id] ?? {}) : {}
);

function initFromSchema(): void {
  const normalized = normalizeGlobalVariableSchema(props.schema);
  schemaVersion.value = normalized.schemaVersion || '1.0';
  const sorted = [...normalized.variables].sort((a, b) => Number(a.order ?? 0) - Number(b.order ?? 0));
  draftVariables.value = sorted.map((v, idx) => ({ ...createVariableDraft(v), order: idx }));
  draftSourceBindings.value = normalized.sourceBindings.map((b) => ({ ...b }));
  draftTargetBindings.value = normalized.targetBindings.map((b) => ({ ...b }));

  const targetInitial = props.initialVariableId
    ? draftVariables.value.find((v) => sameId(v.id, props.initialVariableId))
    : null;
  selectedId.value = targetInitial?.id ?? draftVariables.value[0]?.id ?? '';
  searchQuery.value = '';
  filterMode.value = 'all';
  errorsByVariableId.value = {};
  summaryError.value = '';
}

watch(() => props.open, (isOpen) => { if (isOpen) initFromSchema(); }, { immediate: true });

const hasSourceBinding = (id: string) => draftSourceBindings.value.some((b) => sameId(b.variableId, id));
const countReferences = (v: GlobalVariableDraft) =>
  draftTargetBindings.value.filter((b) => sameId(b.variableId, v.id)).length +
  flowOperatorRefs.value.filter((r) => matchVariableOperatorRef(r, v)).length;

function clearVariableError(variableId: string): void {
  if (errorsByVariableId.value[variableId]) {
    const next = { ...errorsByVariableId.value };
    delete next[variableId];
    errorsByVariableId.value = next;
  }
  summaryError.value = '';
}

function handleAddVariable(): void {
  if (props.readOnly) return;
  const created = createVariableDraft(null, draftVariables.value.length);
  draftVariables.value = [...draftVariables.value, created];
  searchQuery.value = '';
  filterMode.value = 'all';
  selectedId.value = created.id;
  summaryError.value = '';
}

function handleMoveVariable(variableId: string, delta: -1 | 1): void {
  if (!canReorderList.value) return;
  const idx = draftVariables.value.findIndex((v) => sameId(v.id, variableId));
  const nextIdx = idx + delta;
  if (idx < 0 || nextIdx < 0 || nextIdx >= draftVariables.value.length) return;
  const next = draftVariables.value.slice();
  const [moved] = next.splice(idx, 1);
  next.splice(nextIdx, 0, moved!);
  draftVariables.value = next.map((v, i) => ({ ...v, order: i }));
}

function handleDeleteVariable(variableId: string): void {
  if (props.readOnly) return;
  const idx = draftVariables.value.findIndex((v) => sameId(v.id, variableId));
  if (idx < 0) return;
  draftVariables.value = draftVariables.value
    .filter((v) => !sameId(v.id, variableId))
    .map((v, i) => ({ ...v, order: i }));
  draftSourceBindings.value = draftSourceBindings.value.filter((b) => !sameId(b.variableId, variableId));
  draftTargetBindings.value = draftTargetBindings.value.filter((b) => !sameId(b.variableId, variableId));
  clearVariableError(variableId);
  if (sameId(selectedId.value, variableId)) {
    selectedId.value = (draftVariables.value[idx] ?? draftVariables.value[idx - 1] ?? draftVariables.value[0])?.id ?? '';
  }
}

function handleUpdateDraft(patch: Partial<GlobalVariableDraft>): void {
  if (props.readOnly || !selectedDraft.value) return;
  const id = selectedDraft.value.id;
  draftVariables.value = draftVariables.value.map((v) => (sameId(v.id, id) ? { ...v, ...patch } : v));
  clearVariableError(id);
}

function handleChangeValueType(nextType: GlobalVariableValueType): void {
  if (props.readOnly || !selectedDraft.value) return;
  const variableId = selectedDraft.value.id;
  const normalizedType = normalizeValueType(nextType);
  const patch: Partial<GlobalVariableDraft> = { valueType: normalizedType };
  if (normalizedType === 'Boolean') {
    patch.initialValueText = formatValueForInput('Boolean', selectedDraft.value.initialValueText);
  }
  if (normalizedType !== 'Int64' && normalizedType !== 'Double') {
    patch.minText = '';
    patch.maxText = '';
  }
  if (normalizedType !== 'Int64') {
    draftSourceBindings.value = draftSourceBindings.value.map((b) =>
      sameId(b.variableId, variableId) && b.conversionMode !== 'Exact' ? { ...b, conversionMode: 'Exact' } : b
    );
  }
  if (normalizedType !== 'Double') {
    draftTargetBindings.value = draftTargetBindings.value.map((b) =>
      sameId(b.variableId, variableId) && b.conversionMode !== 'Exact' ? { ...b, conversionMode: 'Exact' } : b
    );
  }
  handleUpdateDraft(patch);
}

function handleSelectSource(candidate: FlowOutputPortCandidate | null): void {
  if (props.readOnly || !selectedDraft.value) return;
  const variableId = selectedDraft.value.id;
  const existing = draftSourceBindings.value.find((b) => sameId(b.variableId, variableId)) ?? null;
  const others = draftSourceBindings.value.filter((b) => !sameId(b.variableId, variableId));
  if (!candidate) {
    draftSourceBindings.value = others;
    clearVariableError(variableId);
    return;
  }
  const samePort = Boolean(existing && sameId(existing.operatorId, candidate.operatorId) && sameId(existing.outputPortId, candidate.outputPortId));
  const needsRounding = selectedDraft.value.valueType === 'Int64' && isFloatPortType(candidate.dataType);
  const nextBinding: GlobalVariableSourceBinding = {
    id: samePort && existing?.id ? existing.id : createClientUuid(),
    variableId,
    operatorId: candidate.operatorId,
    outputPortId: candidate.outputPortId,
    operatorName: candidate.operatorName,
    outputPortName: candidate.outputPortName,
    conversionMode: needsRounding ? (samePort && existing && existing.conversionMode !== 'Exact' ? existing.conversionMode : 'Round') : 'Exact',
    expression: samePort && existing ? existing.expression : '',
  };
  if (samePort && existing && existing.resultPathVersion === 1 && existing.resultPath) {
    nextBinding.resultPathVersion = existing.resultPathVersion;
    nextBinding.resultPath = existing.resultPath;
  }
  draftSourceBindings.value = [...others, nextBinding];
  clearVariableError(variableId);
}

function handleChangeSourceConversion(mode: GlobalVariableConversionMode): void {
  if (props.readOnly || !selectedDraft.value) return;
  const variableId = selectedDraft.value.id;
  draftSourceBindings.value = draftSourceBindings.value.map((b) =>
    sameId(b.variableId, variableId) ? { ...b, conversionMode: mode } : b
  );
  clearVariableError(variableId);
}

function handleAddTargetBinding(candidate: FlowTargetParameterCandidate): void {
  if (props.readOnly || !selectedDraft.value) return;
  const variableId = selectedDraft.value.id;
  const alreadyBound = draftTargetBindings.value.some(
    (b) => sameId(b.operatorId, candidate.operatorId) && sameId(b.parameterId, candidate.parameterId)
  );
  if (alreadyBound) return;
  const needsRounding = selectedDraft.value.valueType === 'Double' && isIntParameterType(candidate.dataType);
  draftTargetBindings.value = [
    ...draftTargetBindings.value,
    {
      id: createClientUuid(),
      variableId,
      operatorId: candidate.operatorId,
      parameterId: candidate.parameterId,
      operatorName: candidate.operatorName,
      parameterName: candidate.parameterName,
      conversionMode: needsRounding ? 'Round' : 'Exact',
      expression: '',
    },
  ];
  clearVariableError(variableId);
}

function handleChangeTargetConversion(payload: { bindingId: string; mode: GlobalVariableConversionMode }): void {
  if (props.readOnly || !selectedDraft.value) return;
  draftTargetBindings.value = draftTargetBindings.value.map((b) =>
    sameId(b.id, payload.bindingId) ? { ...b, conversionMode: payload.mode } : b
  );
  clearVariableError(selectedDraft.value.id);
}

function handleUnbindTarget(bindingId: string): void {
  if (props.readOnly) return;
  draftTargetBindings.value = draftTargetBindings.value.filter((b) => !sameId(b.id, bindingId));
  if (selectedDraft.value) clearVariableError(selectedDraft.value.id);
}

function handleCleanupInvalidBindings(): void {
  if (props.readOnly || !selectedDraft.value || !hasFlowOps.value) return;
  const v = selectedDraft.value;
  draftSourceBindings.value = draftSourceBindings.value.filter((b) => {
    if (!sameId(b.variableId, v.id)) return true;
    const nested = b.resultPathVersion === 1 && Boolean(b.resultPath) && b.resultPath !== '$';
    const port = outputPorts.value.find((p) => sameId(p.operatorId, b.operatorId) && sameId(p.outputPortId, b.outputPortId));
    return Boolean(port && (nested || isSourcePortCompatible(v.valueType, port.dataType, b.conversionMode)));
  });
  draftTargetBindings.value = draftTargetBindings.value.filter((b) => {
    if (!sameId(b.variableId, v.id)) return true;
    const resolved = resolveFlowTargetParameter(props.flow, b.operatorId, b.parameterId, b.parameterName);
    return resolved.exists && isVariableCompatibleWithDataType(v.valueType, resolved.dataType, b.conversionMode);
  });
  clearVariableError(v.id);
}

function handleApply(): void {
  if (props.readOnly) return;
  const result = validateGlobalVariableDialogDraft({
    schemaVersion: schemaVersion.value,
    variables: draftVariables.value,
    sourceBindings: draftSourceBindings.value,
    targetBindings: draftTargetBindings.value,
    outputPorts: outputPorts.value,
    flow: props.flow,
    hasFlowOps: hasFlowOps.value,
  });
  if (!result.ok) {
    errorsByVariableId.value = result.errorsByVariableId;
    selectedId.value = result.firstInvalidId;
    summaryError.value = result.summaryError;
    return;
  }
  errorsByVariableId.value = {};
  summaryError.value = '';
  emit('apply', result.schema);
  emit('update:open', false);
}
</script>

<template>
  <DialogRoot :open="open" @update:open="(v) => emit('update:open', v)">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim cv-modal-backdrop fixed inset-0 z-[var(--cv-z-overlay)]" />
      <DialogContent
        class="cv-dialog-anim cv-modal-surface fixed top-1/2 left-1/2 z-[var(--cv-z-modal)] flex h-[min(82vh,700px)] w-[min(980px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 flex-col rounded-xl border focus:outline-none"
        data-testid="global-variable-dialog"
      >
        <div ref="dialogPortalHost" class="relative flex min-h-0 flex-1 flex-col rounded-[inherit]">
          <div class="flex min-h-0 flex-1 flex-col overflow-hidden rounded-[inherit]">
            <!-- Header -->
            <div class="flex shrink-0 items-center justify-between gap-3 border-b border-[var(--cv-hairline)] px-5 py-3.5">
              <div class="flex items-center gap-3 min-w-0">
                <div class="grid size-9 shrink-0 place-items-center rounded-xl border-0 bg-action-soft text-action">
                  <Variable class="size-4.5" />
                </div>
                <div class="min-w-0">
                  <div class="flex items-center gap-2">
                    <DialogTitle class="text-sm font-semibold text-fg">全局变量管理</DialogTitle>
                    <span v-if="readOnly" class="rounded-full border-0 bg-info-soft px-2 py-0.5 text-xs font-medium text-info-soft-fg" data-testid="gvar-readonly-badge">只读</span>
                  </div>
                  <DialogDescription class="text-xs text-fg-subtle">
                    统一定义工程级变量与算子读写绑定；点击应用后写入草稿，随保存工程一并落盘
                  </DialogDescription>
                </div>
              </div>
              <button
                type="button" aria-label="关闭" data-testid="gvar-close-btn"
                class="cv-modal-close-btn grid size-7 shrink-0 place-items-center rounded-full text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer"
                @click="emit('update:open', false)"
              >
                <X class="size-4" />
              </button>
            </div>

            <!-- Validation Summary -->
            <div
              v-if="summaryError" role="alert" data-testid="gvar-summary-error"
              class="mx-5 mt-3 flex shrink-0 items-start gap-2 rounded-xl border border-ng/30 bg-ng-soft px-3.5 py-2 text-xs text-ng-soft-fg"
            >
              <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" />
              <span>{{ summaryError }}</span>
            </div>

            <!-- Split Body -->
            <div class="grid min-h-0 flex-1 grid-cols-1 md:grid-cols-[288px_minmax(0,1fr)]">
              <!-- Left Directory -->
              <aside class="flex min-h-0 flex-col border-b border-[var(--cv-hairline)] bg-toolbar/55 md:border-r md:border-b-0">
                <div class="grid shrink-0 gap-2 border-b border-[var(--cv-hairline)] p-3">
                  <div class="flex items-center gap-1.5">
                    <div class="relative flex-1 min-w-0">
                      <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
                      <input
                        v-model="searchQuery" type="search" placeholder="搜索名称或说明..." aria-label="搜索全局变量"
                        data-testid="gvar-search-input"
                        class="h-8.5 w-full rounded-[10px] border border-transparent bg-surface pr-2.5 pl-8 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors"
                      />
                    </div>
                    <UiButton variant="primary" size="sm" class="shrink-0 rounded-[10px]" :disabled="readOnly" data-testid="gvar-add-btn" @click="handleAddVariable">
                      <Plus class="size-3.5" /><span>新增</span>
                    </UiButton>
                  </div>

                  <div class="inline-flex items-center gap-0.5 rounded-lg bg-surface-2/80 p-0.5">
                    <button
                      type="button" data-testid="gvar-filter-all"
                      class="flex-1 rounded-[6px] px-2.5 py-1 text-[11px] font-medium transition-colors cursor-pointer"
                      :class="filterMode === 'all' ? 'bg-surface text-fg cv-shadow-card dark:bg-white/14' : 'text-fg-muted hover:text-fg'"
                      @click="filterMode = 'all'"
                    >
                      全部 ({{ draftVariables.length }})
                    </button>
                    <button
                      type="button" data-testid="gvar-filter-issues"
                      class="inline-flex flex-1 items-center justify-center gap-1 rounded-[6px] px-2.5 py-1 text-[11px] font-medium transition-colors cursor-pointer"
                      :class="filterMode === 'issues' ? 'bg-surface text-warn-soft-fg cv-shadow-card dark:bg-white/14' : 'text-fg-muted hover:text-fg'"
                      @click="filterMode = 'issues'"
                    >
                      <span v-if="issueCount > 0" class="size-1.5 rounded-full bg-warn" />
                      <span>仅异常 ({{ issueCount }})</span>
                    </button>
                  </div>
                </div>

                <div class="flex-1 overflow-y-auto p-2" data-testid="gvar-list">
                  <div v-if="filteredVariables.length === 0" class="px-3 py-8 text-center text-xs text-fg-subtle">
                    {{ draftVariables.length === 0 ? '暂无全局变量，点击上方“新增”创建' : filterMode === 'issues' ? '当前没有异常变量' : '没有匹配的全局变量' }}
                  </div>
                  <div v-else class="grid grid-cols-1 gap-1">
                    <div
                      v-for="(item, idx) in filteredVariables" :key="item.id" :data-testid="`gvar-item-${item.id}`"
                      class="group flex min-w-0 items-center gap-1.5 rounded-[10px] border border-transparent px-2.5 py-2 transition-colors"
                      :class="sameId(item.id, selectedId) ? 'bg-action-soft/75 text-fg' : 'hover:bg-surface/80'"
                    >
                      <button type="button" class="min-w-0 flex-1 text-left cursor-pointer" @click="selectedId = item.id">
                        <div class="flex items-center gap-1.5 min-w-0">
                          <span
                            class="size-2 shrink-0 rounded-full"
                            :style="{ backgroundColor: getGlobalVariableTypeMeta(item.valueType).color }"
                            :title="getGlobalVariableTypeMeta(item.valueType).label"
                          />
                          <span class="truncate text-xs font-medium text-fg">{{ item.displayName || item.name || '未命名变量' }}</span>
                          <span
                            v-if="healthByVariableId.get(item.id.toLowerCase()) === 'error'"
                            class="size-1.5 shrink-0 rounded-full bg-ng" title="存在校验错误或绑定冲突"
                          />
                          <span
                            v-else-if="healthByVariableId.get(item.id.toLowerCase()) === 'warn'"
                            class="size-1.5 shrink-0 rounded-full bg-warn" title="存在失效或不兼容绑定"
                          />
                        </div>
                        <div class="mt-0.5 flex items-center gap-1.5 truncate text-[11px] text-fg-subtle">
                          <span class="truncate font-mono">{{ item.name || '(待填写)' }}</span>
                          <span class="shrink-0 rounded bg-surface/80 px-1 py-0.25 text-[10px] text-fg-muted">
                            {{ hasSourceBinding(item.id) ? '算子写' : '固定值' }}
                          </span>
                          <span v-if="countReferences(item) > 0" class="shrink-0 font-mono text-[10px] text-action">
                            引 {{ countReferences(item) }}
                          </span>
                        </div>
                      </button>

                      <div class="flex shrink-0 items-center gap-0.5">
                        <div
                          v-if="canReorderList && draftVariables.length > 1"
                          class="flex items-center gap-0.5 opacity-0 group-hover:opacity-100 group-focus-within:opacity-100 transition-opacity"
                        >
                          <button
                            type="button" aria-label="上移" :disabled="idx === 0" :data-testid="`gvar-move-up-${item.id}`"
                            class="grid size-5.5 place-items-center rounded text-fg-subtle hover:bg-surface-2 hover:text-fg disabled:opacity-25 disabled:pointer-events-none cursor-pointer"
                            @click="handleMoveVariable(item.id, -1)"
                          >
                            <ArrowUp class="size-3" />
                          </button>
                          <button
                            type="button" aria-label="下移" :disabled="idx === filteredVariables.length - 1" :data-testid="`gvar-move-down-${item.id}`"
                            class="grid size-5.5 place-items-center rounded text-fg-subtle hover:bg-surface-2 hover:text-fg disabled:opacity-25 disabled:pointer-events-none cursor-pointer"
                            @click="handleMoveVariable(item.id, 1)"
                          >
                            <ArrowDown class="size-3" />
                          </button>
                        </div>
                        <button
                          type="button" aria-label="删除变量" :disabled="readOnly" :data-testid="`gvar-delete-btn-${item.id}`"
                          class="grid size-6 shrink-0 place-items-center rounded text-fg-subtle hover:bg-ng-soft hover:text-ng disabled:opacity-35 disabled:pointer-events-none cursor-pointer transition-colors"
                          @click="handleDeleteVariable(item.id)"
                        >
                          <Trash2 class="size-3.5" />
                        </button>
                      </div>
                    </div>
                  </div>
                </div>
              </aside>

              <!-- Right Detail Editor -->
              <section class="min-h-0 min-w-0 overflow-y-auto bg-surface/50 p-4">
                <div v-if="!selectedDraft" class="flex h-full flex-col items-center justify-center gap-2.5 text-center">
                  <div class="grid size-12 place-items-center rounded-2xl bg-toolbar text-fg-subtle">
                    <Variable class="size-5.5" />
                  </div>
                  <div class="text-sm font-semibold text-fg">未选择全局变量</div>
                  <p class="max-w-xs text-xs text-fg-subtle">请从左侧选择一个变量，或直接新建一个工程级变量。</p>
                  <UiButton v-if="!readOnly" variant="primary" size="sm" class="mt-1" data-testid="gvar-empty-add-btn" @click="handleAddVariable">
                    <Plus class="size-3.5" /><span>新建全局变量</span>
                  </UiButton>
                </div>
                <div v-else class="grid min-w-0 grid-cols-1 gap-3.5">
                  <div class="flex items-center justify-between gap-2">
                    <div class="flex items-center gap-2 min-w-0">
                      <span
                        class="size-2.5 shrink-0 rounded-full"
                        :style="{ backgroundColor: getGlobalVariableTypeMeta(selectedDraft.valueType).color }"
                      />
                      <div class="truncate text-sm font-semibold text-fg">
                        {{ selectedDraft.displayName || selectedDraft.name || '新建全局变量' }}
                      </div>
                      <span v-if="selectedDraft.name" class="hidden sm:inline truncate font-mono text-xs text-fg-subtle">
                        {{ selectedDraft.name }}
                      </span>
                    </div>
                    <UiButton variant="danger" size="xs" :disabled="readOnly" data-testid="gvar-delete-selected-btn" @click="handleDeleteVariable(selectedDraft.id)">
                      <Trash2 class="size-3" /><span>删除变量</span>
                    </UiButton>
                  </div>

                  <GlobalVariableEditorForm
                    :draft="selectedDraft"
                    :source-binding="selectedSourceBinding"
                    :target-bindings="selectedTargetBindings"
                    :all-target-bindings="draftTargetBindings"
                    :all-variables="draftVariables"
                    :output-ports="outputPorts"
                    :target-parameters="targetParameters"
                    :operator-refs="selectedOperatorRefs"
                    :flow="flow"
                    :errors="selectedErrors"
                    :read-only="readOnly"
                    @update:draft="handleUpdateDraft"
                    @change-value-type="handleChangeValueType"
                    @select-source="handleSelectSource"
                    @change-source-conversion="handleChangeSourceConversion"
                    @add-target-binding="handleAddTargetBinding"
                    @change-target-conversion="handleChangeTargetConversion"
                    @unbind-target="handleUnbindTarget"
                    @cleanup-invalid-bindings="handleCleanupInvalidBindings"
                  />
                </div>
              </section>
            </div>

            <!-- Footer -->
            <div class="flex shrink-0 items-center justify-between gap-3 border-t border-[var(--cv-hairline)] bg-toolbar/40 px-5 py-3">
              <span class="text-xs text-fg-subtle tabular-nums">
                共 {{ draftVariables.length }} 个变量 · {{ draftSourceBindings.length }} 个来源绑定 · {{ draftTargetBindings.length }} 个目标绑定
              </span>
              <div class="flex items-center gap-2">
                <UiButton variant="secondary" size="sm" data-testid="gvar-cancel-btn" @click="emit('update:open', false)">
                  {{ readOnly ? '关闭' : '取消' }}
                </UiButton>
                <UiButton v-if="!readOnly" variant="primary" size="sm" data-testid="gvar-apply-btn" @click="handleApply">
                  <Check class="size-3.5" /><span>应用到工程草稿</span>
                </UiButton>
              </div>
            </div>
          </div>
        </div>
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
