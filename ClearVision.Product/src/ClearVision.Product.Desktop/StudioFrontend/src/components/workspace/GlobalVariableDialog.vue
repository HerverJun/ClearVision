<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { DialogRoot, DialogPortal, DialogOverlay, DialogContent, DialogTitle, DialogDescription } from 'reka-ui';
import { Variable, Plus, Trash2, Search, AlertCircle, X, Check } from 'lucide-vue-next';
import {
  createVariableDraft, formatGlobalVariableValue, formatValueForInput, getTypeLabel,
  isVariableCompatibleWithDataType, normalizeGlobalVariableSchema, normalizeValueType,
  sameId, serializeVariableDraft,
} from '@/engine/features/global-variables/globalVariableStore.js';
import UiButton from '@/components/ui/UiButton.vue';
import GlobalVariableEditorForm from '@/components/workspace/GlobalVariableEditorForm.vue';
import { createClientUuid } from '@/lib/utils';
import {
  extractFlowOutputPorts, isFloatPortType, isSourcePortCompatible, readFlowOperators, resolveFlowTargetParameter,
  type FlowOutputPortCandidate, type GlobalVariableConversionMode, type GlobalVariableDraft,
  type GlobalVariableFieldErrors, type GlobalVariableItem, type GlobalVariableSourceBinding,
  type GlobalVariableTargetBinding, type GlobalVariableValueType, type ProjectGlobalVariableSchema,
} from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    open: boolean;
    schema: Record<string, unknown> | null | undefined;
    flow: ProjectFlowData | null;
    readOnly?: boolean;
  }>(),
  { readOnly: false }
);

const emit = defineEmits<{
  'update:open': [value: boolean];
  apply: [schema: ProjectGlobalVariableSchema];
}>();

const schemaVersion = ref('1.0');
const draftVariables = ref<GlobalVariableDraft[]>([]);
const draftSourceBindings = ref<GlobalVariableSourceBinding[]>([]);
const draftTargetBindings = ref<GlobalVariableTargetBinding[]>([]);
const selectedId = ref('');
const searchQuery = ref('');
const errorsByVariableId = ref<Record<string, GlobalVariableFieldErrors>>({});
const summaryError = ref('');

const outputPorts = computed(() => extractFlowOutputPorts(props.flow));
const hasFlowOps = computed(() => readFlowOperators(props.flow).length > 0);

const filteredVariables = computed(() => {
  const q = searchQuery.value.trim().toLowerCase();
  if (!q) return draftVariables.value;
  return draftVariables.value.filter((v) =>
    [v.name, v.displayName, v.description].some((t) => String(t ?? '').toLowerCase().includes(q))
  );
});

const selectedDraft = computed(() => draftVariables.value.find((v) => sameId(v.id, selectedId.value)) ?? null);
const selectedSourceBinding = computed(() =>
  selectedDraft.value ? draftSourceBindings.value.find((b) => sameId(b.variableId, selectedDraft.value!.id)) ?? null : null
);
const selectedTargetBindings = computed(() =>
  selectedDraft.value ? draftTargetBindings.value.filter((b) => sameId(b.variableId, selectedDraft.value!.id)) : []
);
const selectedErrors = computed<GlobalVariableFieldErrors>(() =>
  selectedDraft.value ? (errorsByVariableId.value[selectedDraft.value.id] ?? {}) : {}
);
const selectedInitialPreview = computed(() => {
  const d = selectedDraft.value;
  if (!d) return '';
  return formatGlobalVariableValue(d.valueType === 'Boolean' ? d.initialValueText === 'true' : d.initialValueText);
});

function initFromSchema(): void {
  const normalized = normalizeGlobalVariableSchema(props.schema);
  schemaVersion.value = normalized.schemaVersion || '1.0';
  draftVariables.value = normalized.variables.map((v) => createVariableDraft(v));
  draftSourceBindings.value = normalized.sourceBindings.map((b) => ({ ...b }));
  draftTargetBindings.value = normalized.targetBindings.map((b) => ({ ...b }));
  selectedId.value = draftVariables.value[0]?.id ?? '';
  searchQuery.value = '';
  errorsByVariableId.value = {};
  summaryError.value = '';
}

watch(() => props.open, (isOpen) => { if (isOpen) initFromSchema(); }, { immediate: true });

const hasSourceBinding = (id: string) => draftSourceBindings.value.some((b) => sameId(b.variableId, id));
const hasError = (id: string) => Object.keys(errorsByVariableId.value[id] ?? {}).length > 0;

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
  selectedId.value = created.id;
  summaryError.value = '';
}

function handleDeleteVariable(variableId: string): void {
  if (props.readOnly) return;
  const idx = draftVariables.value.findIndex((v) => sameId(v.id, variableId));
  if (idx < 0) return;
  draftVariables.value = draftVariables.value.filter((v) => !sameId(v.id, variableId));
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
      sameId(b.variableId, variableId) && b.conversionMode !== 'Exact'
        ? { ...b, conversionMode: 'Exact' }
        : b
    );
  }
  if (normalizedType !== 'Double') {
    draftTargetBindings.value = draftTargetBindings.value.map((b) =>
      sameId(b.variableId, variableId) && b.conversionMode !== 'Exact'
        ? { ...b, conversionMode: 'Exact' }
        : b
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
  const samePort = Boolean(
    existing && sameId(existing.operatorId, candidate.operatorId) && sameId(existing.outputPortId, candidate.outputPortId)
  );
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

function handleUnbindTarget(bindingId: string): void {
  if (props.readOnly) return;
  draftTargetBindings.value = draftTargetBindings.value.filter((b) => !sameId(b.id, bindingId));
  if (selectedDraft.value) clearVariableError(selectedDraft.value.id);
}

function handleApply(): void {
  if (props.readOnly) return;
  const nextErrors: Record<string, GlobalVariableFieldErrors> = {};
  const serializedVariables: GlobalVariableItem[] = [];
  const peerSchema = {
    schemaVersion: schemaVersion.value,
    variables: draftVariables.value.map((v) => ({ id: v.id, name: v.name.trim(), valueType: v.valueType })),
    sourceBindings: [],
    targetBindings: [],
  };
  const addError = (varId: string, field: keyof GlobalVariableFieldErrors, msg: string) => {
    nextErrors[varId] = { ...(nextErrors[varId] ?? {}), [field]: msg };
  };

  for (const draft of draftVariables.value) {
    const res = serializeVariableDraft(draft, peerSchema, { id: draft.id });
    if (!res.ok || !res.variable) {
      nextErrors[draft.id] = { ...(nextErrors[draft.id] ?? {}), ...res.errors };
    } else {
      serializedVariables.push(res.variable);
    }
  }

  const varById = new Map(draftVariables.value.map((v) => [v.id.toLowerCase(), v]));
  const activeSources = draftSourceBindings.value.filter((b) => varById.has(b.variableId.toLowerCase()));
  const activeTargets = draftTargetBindings.value.filter((b) => varById.has(b.variableId.toLowerCase()));

  const sourceCounts = new Map<string, number>();
  for (const b of activeSources) {
    const key = b.variableId.toLowerCase();
    sourceCounts.set(key, (sourceCounts.get(key) ?? 0) + 1);
    const variable = varById.get(key);
    if (!variable) continue;
    if ((sourceCounts.get(key) ?? 0) > 1) {
      addError(variable.id, 'sourceBinding', '同一变量存在冲突的重复来源绑定，请重新选择或清除。');
      continue;
    }
    const nested = b.resultPathVersion === 1 && Boolean(b.resultPath) && b.resultPath !== '$';
    if (hasFlowOps.value) {
      const port = outputPorts.value.find((p) => sameId(p.operatorId, b.operatorId) && sameId(p.outputPortId, b.outputPortId));
      if (!port) {
        addError(variable.id, 'sourceBinding', '关联的算子或输出端口已不存在，请清除或重新选择。');
        continue;
      }
      if (!nested && !isSourcePortCompatible(variable.valueType, port.dataType, b.conversionMode)) {
        const msg = variable.valueType === 'Int64' && isFloatPortType(port.dataType) && b.conversionMode === 'Exact'
          ? '整数变量绑定小数输出端口时必须选择显式取整转换模式（不能为 Exact）。'
          : '来源输出端口类型与变量类型不兼容，请清除或重新选择。';
        addError(variable.id, 'sourceBinding', msg);
      }
    }
  }

  const targetGroups = new Map<string, GlobalVariableTargetBinding[]>();
  for (const b of activeTargets) {
    const key = `${b.operatorId.toLowerCase()}::${b.parameterId.toLowerCase()}`;
    targetGroups.set(key, [...(targetGroups.get(key) ?? []), b]);
  }
  for (const group of targetGroups.values()) {
    if (group.length > 1) {
      for (const b of group) {
        const v = varById.get(b.variableId.toLowerCase());
        if (v) addError(v.id, 'targetBindings', '存在目标参数绑定冲突：同一算子参数只能绑定一个全局变量，请解绑冲突项。');
      }
    }
  }
  if (hasFlowOps.value) {
    for (const b of activeTargets) {
      const v = varById.get(b.variableId.toLowerCase());
      if (!v) continue;
      const info = resolveFlowTargetParameter(props.flow, b.operatorId, b.parameterId, b.parameterName);
      if (!info.exists) {
        addError(v.id, 'targetBindings', '关联的目标算子或参数已不存在，请先解绑失效项。');
      } else if (!isVariableCompatibleWithDataType(v.valueType, info.dataType, b.conversionMode)) {
        addError(v.id, 'targetBindings', '目标参数类型与当前变量类型不兼容，请解绑或调整变量类型。');
      }
    }
  }

  const firstInvalid = draftVariables.value.find((v) => Object.keys(nextErrors[v.id] ?? {}).length > 0);
  if (firstInvalid) {
    errorsByVariableId.value = nextErrors;
    selectedId.value = firstInvalid.id;
    const firstMsg = Object.values(nextErrors[firstInvalid.id]!).find(Boolean) ?? '变量校验未通过。';
    summaryError.value = `变量“${firstInvalid.name.trim() || firstInvalid.displayName.trim() || '未命名变量'}”：${firstMsg}`;
    return;
  }

  serializedVariables.sort((a, b) => Number(a.order ?? 0) - Number(b.order ?? 0));
  const normalized = normalizeGlobalVariableSchema({
    schemaVersion: schemaVersion.value,
    variables: serializedVariables,
    sourceBindings: activeSources,
    targetBindings: activeTargets,
  });
  errorsByVariableId.value = {};
  summaryError.value = '';
  emit('apply', normalized);
  emit('update:open', false);
}
</script>

<template>
  <DialogRoot :open="open" @update:open="(v) => emit('update:open', v)">
    <DialogPortal>
      <DialogOverlay class="cv-overlay-anim fixed inset-0 z-[150] bg-black/45 backdrop-blur-[1px]" />
      <DialogContent
        class="cv-dialog-anim fixed top-1/2 left-1/2 z-[160] flex h-[min(78vh,660px)] w-[min(920px,calc(100vw-24px))] -translate-x-1/2 -translate-y-1/2 flex-col overflow-hidden rounded-[10px] border border-border bg-surface cv-shadow-float focus:outline-none"
        data-testid="global-variable-dialog"
      >
        <!-- Header -->
        <div class="flex shrink-0 items-center justify-between gap-3 border-b border-border px-5 py-3.5">
          <div class="flex items-center gap-2.5 min-w-0">
            <div class="grid size-8 shrink-0 place-items-center rounded-md border border-action/25 bg-action-soft text-action">
              <Variable class="size-4" />
            </div>
            <div class="min-w-0">
              <div class="flex items-center gap-2">
                <DialogTitle class="text-sm font-semibold text-fg">全局变量管理</DialogTitle>
                <span v-if="readOnly" class="rounded border border-info/30 bg-info-soft px-1.5 py-0.25 text-xs font-medium text-info-soft-fg" data-testid="gvar-readonly-badge">只读</span>
              </div>
              <DialogDescription class="text-xs text-fg-subtle">
                配置工程级变量定义与算子绑定；点击应用后写入工作区草稿，随保存工程一并落盘
              </DialogDescription>
            </div>
          </div>
          <button
            type="button" aria-label="关闭" data-testid="gvar-close-btn"
            class="grid size-7 shrink-0 place-items-center rounded-md text-fg-subtle hover:bg-toolbar hover:text-fg transition-colors cursor-pointer"
            @click="emit('update:open', false)"
          >
            <X class="size-4" />
          </button>
        </div>

        <!-- Validation Summary -->
        <div
          v-if="summaryError" role="alert" data-testid="gvar-summary-error"
          class="mx-5 mt-3 flex shrink-0 items-start gap-2 rounded-md border border-ng/30 bg-ng-soft px-3 py-2 text-xs text-ng-soft-fg"
        >
          <AlertCircle class="mt-0.5 size-3.5 shrink-0 text-ng" />
          <span>{{ summaryError }}</span>
        </div>

        <!-- Split Body -->
        <div class="grid min-h-0 flex-1 grid-cols-1 md:grid-cols-[268px_1fr]">
          <aside class="flex min-h-0 flex-col border-b border-border bg-toolbar/40 md:border-r md:border-b-0">
            <div class="flex shrink-0 items-center gap-1.5 border-b border-border p-3">
              <div class="relative flex-1 min-w-0">
                <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
                <input
                  v-model="searchQuery" type="search" placeholder="搜索变量名称或说明..." aria-label="搜索全局变量"
                  data-testid="gvar-search-input"
                  class="h-8 w-full rounded-md border border-border bg-surface pr-2.5 pl-8 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:outline-none focus:ring-2 focus:ring-action/15"
                />
              </div>
              <UiButton variant="primary" size="sm" :disabled="readOnly" data-testid="gvar-add-btn" @click="handleAddVariable">
                <Plus class="size-3.5" /><span>新增</span>
              </UiButton>
            </div>

            <div class="flex-1 overflow-y-auto p-2" data-testid="gvar-list">
              <div v-if="filteredVariables.length === 0" class="px-3 py-8 text-center text-xs text-fg-subtle">
                {{ draftVariables.length === 0 ? '暂无全局变量，点击上方“新增”创建' : '没有匹配的全局变量' }}
              </div>
              <div v-else class="grid gap-1">
                <div
                  v-for="item in filteredVariables" :key="item.id" :data-testid="`gvar-item-${item.id}`"
                  class="group flex items-center gap-1.5 rounded-md border px-2.5 py-2 transition-colors"
                  :class="sameId(item.id, selectedId) ? 'border-action/55 bg-action-soft/60 text-fg' : 'border-transparent hover:border-border hover:bg-surface'"
                >
                  <button type="button" class="min-w-0 flex-1 text-left cursor-pointer" @click="selectedId = item.id">
                    <div class="flex items-center gap-1.5 min-w-0">
                      <span v-if="hasError(item.id)" class="size-1.5 shrink-0 rounded-full bg-ng" title="存在校验错误" />
                      <span class="truncate text-xs font-medium text-fg">{{ item.displayName || item.name || '未命名变量' }}</span>
                    </div>
                    <div class="mt-0.5 flex items-center gap-1.5 truncate text-xs text-fg-subtle">
                      <span class="truncate font-mono">{{ item.name || '(待填写)' }}</span>
                      <span>·</span><span class="shrink-0">{{ getTypeLabel(item.valueType) }}</span>
                      <span>·</span><span class="shrink-0">{{ hasSourceBinding(item.id) ? '算子输出' : '固定初值' }}</span>
                    </div>
                  </button>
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
          </aside>

          <section class="min-h-0 overflow-y-auto p-4">
            <div v-if="!selectedDraft" class="flex h-full flex-col items-center justify-center gap-2 text-center">
              <div class="text-sm font-medium text-fg">未选择全局变量</div>
              <p class="text-xs text-fg-subtle">请从左侧选择一个变量，或点击“新增”创建变量。</p>
            </div>
            <div v-else class="grid gap-3">
              <div class="flex items-center justify-between gap-2">
                <div class="min-w-0">
                  <div class="truncate text-xs font-semibold text-fg">{{ selectedDraft.displayName || selectedDraft.name || '新建全局变量' }}</div>
                  <div class="text-xs text-fg-subtle">默认初始值预览：{{ selectedInitialPreview }}</div>
                </div>
                <UiButton variant="danger" size="xs" :disabled="readOnly" data-testid="gvar-delete-selected-btn" @click="handleDeleteVariable(selectedDraft.id)">
                  <Trash2 class="size-3" /><span>删除变量</span>
                </UiButton>
              </div>
              <GlobalVariableEditorForm
                :draft="selectedDraft" :source-binding="selectedSourceBinding" :target-bindings="selectedTargetBindings"
                :output-ports="outputPorts" :flow="flow" :errors="selectedErrors" :read-only="readOnly"
                @update:draft="handleUpdateDraft" @change-value-type="handleChangeValueType"
                @select-source="handleSelectSource" @change-source-conversion="handleChangeSourceConversion"
                @unbind-target="handleUnbindTarget"
              />
            </div>
          </section>
        </div>

        <!-- Footer -->
        <div class="flex shrink-0 items-center justify-between gap-3 border-t border-border bg-toolbar/50 px-5 py-3">
          <span class="text-xs text-fg-subtle">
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
      </DialogContent>
    </DialogPortal>
  </DialogRoot>
</template>
