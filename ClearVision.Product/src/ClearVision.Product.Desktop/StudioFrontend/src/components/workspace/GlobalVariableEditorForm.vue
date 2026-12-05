<script setup lang="ts">
import { computed } from 'vue';
import { Link2, Unlink, AlertTriangle, X } from 'lucide-vue-next';
import {
  GLOBAL_VARIABLE_CONVERSION_MODES,
  GLOBAL_VARIABLE_TYPES,
  getTypeLabel,
  isVariableCompatibleWithDataType,
  sameId,
} from '@legacy/features/global-variables/globalVariableStore.js';
import UiButton from '@/components/ui/UiButton.vue';
import {
  isFloatPortType,
  isSourcePortCompatible,
  readFlowOperators,
  resolveFlowTargetParameter,
  type FlowOutputPortCandidate,
  type GlobalVariableConversionMode,
  type GlobalVariableDraft,
  type GlobalVariableFieldErrors,
  type GlobalVariableSourceBinding,
  type GlobalVariableTargetBinding,
  type GlobalVariableValueType,
} from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

const CONVERSION_LABELS: Readonly<Record<GlobalVariableConversionMode, string>> = {
  Exact: '精确匹配 (Exact)',
  Round: '四舍五入 (Round)',
  Floor: '向下取整 (Floor)',
  Ceiling: '向上取整 (Ceiling)',
  Truncate: '截断小数 (Truncate)',
};

const props = withDefaults(
  defineProps<{
    draft: GlobalVariableDraft;
    sourceBinding: GlobalVariableSourceBinding | null;
    targetBindings: GlobalVariableTargetBinding[];
    outputPorts: FlowOutputPortCandidate[];
    flow: ProjectFlowData | null;
    errors?: GlobalVariableFieldErrors;
    readOnly?: boolean;
  }>(),
  { errors: () => ({}), readOnly: false }
);

const emit = defineEmits<{
  'update:draft': [patch: Partial<GlobalVariableDraft>];
  'change-value-type': [valueType: GlobalVariableValueType];
  'select-source': [candidate: FlowOutputPortCandidate | null];
  'change-source-conversion': [mode: GlobalVariableConversionMode];
  'unbind-target': [bindingId: string];
}>();

const isNumeric = computed(() => props.draft.valueType === 'Int64' || props.draft.valueType === 'Double');
const hasFlowOps = computed(() => readFlowOperators(props.flow).length > 0);

const compatibleOutputPorts = computed(() =>
  props.outputPorts.filter((port) =>
    isSourcePortCompatible(props.draft.valueType, port.dataType, props.sourceBinding?.conversionMode ?? 'Exact', {
      allowSelectableFloatForInt64: true,
    })
  )
);
const hasNestedResultPath = computed(() => {
  const b = props.sourceBinding;
  return Boolean(b && b.resultPathVersion === 1 && b.resultPath && b.resultPath !== '$');
});

const selectedSourceKey = computed(() => {
  const b = props.sourceBinding;
  if (!b) return '';
  return compatibleOutputPorts.value.find((p) => sameId(p.operatorId, b.operatorId) && sameId(p.outputPortId, b.outputPortId))?.key ?? '';
});

const sourceBindingIssue = computed(() => {
  const b = props.sourceBinding;
  if (!b || !hasFlowOps.value) return '';
  const rawPort = props.outputPorts.find((p) => sameId(p.operatorId, b.operatorId) && sameId(p.outputPortId, b.outputPortId));
  if (!rawPort) return '关联的算子或输出端口已不存在，请重新选择或清除绑定。';
  if (!hasNestedResultPath.value && !isSourcePortCompatible(props.draft.valueType, rawPort.dataType, b.conversionMode)) {
    if (props.draft.valueType === 'Int64' && isFloatPortType(rawPort.dataType) && b.conversionMode === 'Exact') {
      return '整数变量绑定小数输出端口时，转换模式不能为 Exact，请选择四舍五入或取整模式。';
    }
    return `端口类型（${rawPort.dataTypeLabel}）与当前变量类型不兼容，请清除或重新选择。`;
  }
  return '';
});

const targetItems = computed(() =>
  props.targetBindings.map((binding) => {
    if (!hasFlowOps.value) return { binding, issue: '' };
    const resolved = resolveFlowTargetParameter(props.flow, binding.operatorId, binding.parameterId);
    if (!resolved.exists) return { binding, issue: '算子或参数已失效' };
    const compatible = isVariableCompatibleWithDataType(props.draft.valueType, resolved.dataType, binding.conversionMode);
    return { binding, issue: compatible ? '' : '类型不兼容' };
  })
);

function handleSourceChange(event: Event): void {
  const key = (event.target as HTMLSelectElement).value;
  emit('select-source', key ? (compatibleOutputPorts.value.find((p) => p.key === key) ?? null) : null);
}

function handleOrderInput(event: Event): void {
  const parsed = Number.parseInt((event.target as HTMLInputElement).value.trim() || '0', 10);
  emit('update:draft', { order: Number.isFinite(parsed) ? parsed : 0 });
}

const inputCls =
  'h-8 w-full min-w-0 rounded-md border border-border bg-toolbar px-2.5 text-xs text-fg placeholder:text-fg-subtle disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors';
</script>

<template>
  <div class="grid gap-3.5" data-testid="gvar-editor-form">
    <!-- Basic Fields -->
    <section class="grid gap-3 rounded-lg border border-border bg-surface p-3.5">
      <div class="text-xs font-semibold text-fg">基础定义</div>

      <div class="grid gap-3 sm:grid-cols-2">
        <label class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">变量名称 <span class="text-ng">*</span></span>
          <input
            type="text" autocomplete="off" placeholder="例如：judge.expected_count"
            :value="draft.name" :disabled="readOnly" data-testid="gvar-input-name" :class="inputCls"
            @input="(e) => emit('update:draft', { name: (e.target as HTMLInputElement).value })"
          />
          <span v-if="errors.name" class="text-[11px] text-ng" data-testid="gvar-error-name">{{ errors.name }}</span>
        </label>

        <label class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">显示名称</span>
          <input
            type="text" autocomplete="off" placeholder="留空则默认使用变量名称"
            :value="draft.displayName" :disabled="readOnly" data-testid="gvar-input-display-name" :class="inputCls"
            @input="(e) => emit('update:draft', { displayName: (e.target as HTMLInputElement).value })"
          />
        </label>
      </div>

      <div class="grid gap-3 sm:grid-cols-2">
        <label class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">数据类型</span>
          <select
            :value="draft.valueType" :disabled="readOnly" data-testid="gvar-select-type" :class="inputCls"
            @change="(e) => emit('change-value-type', (e.target as HTMLSelectElement).value as GlobalVariableValueType)"
          >
            <option v-for="t in GLOBAL_VARIABLE_TYPES" :key="t" :value="t">{{ getTypeLabel(t) }} ({{ t }})</option>
          </select>
          <span v-if="errors.valueType" class="text-[11px] text-ng">{{ errors.valueType }}</span>
        </label>

        <label class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">初始值</span>
          <select
            v-if="draft.valueType === 'Boolean'"
            :value="draft.initialValueText === 'true' ? 'true' : 'false'" :disabled="readOnly"
            data-testid="gvar-input-initial" :class="inputCls"
            @change="(e) => emit('update:draft', { initialValueText: (e.target as HTMLSelectElement).value })"
          >
            <option value="false">否 (false)</option>
            <option value="true">是 (true)</option>
          </select>
          <input
            v-else type="text"
            :inputmode="draft.valueType === 'Int64' ? 'numeric' : draft.valueType === 'Double' ? 'decimal' : 'text'"
            :value="draft.initialValueText" :disabled="readOnly"
            :placeholder="isNumeric ? '请输入数值' : '可选默认文本'"
            data-testid="gvar-input-initial" :class="[inputCls, isNumeric && 'font-mono']"
            @input="(e) => emit('update:draft', { initialValueText: (e.target as HTMLInputElement).value })"
          />
          <span v-if="errors.initialValue" class="text-[11px] text-ng" data-testid="gvar-error-initialValue">{{ errors.initialValue }}</span>
        </label>
      </div>

      <div v-if="isNumeric" class="grid gap-3 sm:grid-cols-2">
        <label class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">最小值（可选）</span>
          <input
            type="text" :inputmode="draft.valueType === 'Int64' ? 'numeric' : 'decimal'" placeholder="不限制"
            :value="draft.minText" :disabled="readOnly" data-testid="gvar-input-min" :class="[inputCls, 'font-mono']"
            @input="(e) => emit('update:draft', { minText: (e.target as HTMLInputElement).value })"
          />
          <span v-if="errors.min" class="text-[11px] text-ng" data-testid="gvar-error-min">{{ errors.min }}</span>
        </label>

        <label class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">最大值（可选）</span>
          <input
            type="text" :inputmode="draft.valueType === 'Int64' ? 'numeric' : 'decimal'" placeholder="不限制"
            :value="draft.maxText" :disabled="readOnly" data-testid="gvar-input-max" :class="[inputCls, 'font-mono']"
            @input="(e) => emit('update:draft', { maxText: (e.target as HTMLInputElement).value })"
          />
          <span v-if="errors.max" class="text-[11px] text-ng" data-testid="gvar-error-max">{{ errors.max }}</span>
        </label>
      </div>

      <label class="grid gap-1">
        <span class="text-xs font-medium text-fg-muted">说明描述</span>
        <textarea
          rows="2" placeholder="可选：记录变量业务含义、单位或上下游用途"
          :value="draft.description" :disabled="readOnly" data-testid="gvar-input-description"
          class="w-full resize-none rounded-md border border-border bg-toolbar px-2.5 py-1.5 text-xs text-fg placeholder:text-fg-subtle disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors"
          @input="(e) => emit('update:draft', { description: (e.target as HTMLTextAreaElement).value })"
        />
      </label>

      <div class="grid gap-2.5 pt-0.5 sm:grid-cols-[1fr_1fr_92px] sm:items-center">
        <label class="inline-flex items-center gap-2 text-xs text-fg-muted select-none cursor-pointer">
          <input
            type="checkbox" :checked="draft.includeInResultMetadata" :disabled="readOnly"
            data-testid="gvar-check-metadata" class="rounded border-border accent-action disabled:cursor-not-allowed"
            @change="(e) => emit('update:draft', { includeInResultMetadata: (e.target as HTMLInputElement).checked })"
          />
          <span>持久化到结果元数据</span>
        </label>
        <label class="inline-flex items-center gap-2 text-xs text-fg-muted select-none cursor-pointer">
          <input
            type="checkbox" :checked="draft.manualWriteAllowed" :disabled="readOnly"
            data-testid="gvar-check-manual-write" class="rounded border-border accent-action disabled:cursor-not-allowed"
            @change="(e) => emit('update:draft', { manualWriteAllowed: (e.target as HTMLInputElement).checked })"
          />
          <span>允许人工写入</span>
        </label>
        <label class="flex items-center gap-1.5 text-xs text-fg-muted">
          <span class="shrink-0">排序</span>
          <input
            type="number" :value="draft.order" :disabled="readOnly" data-testid="gvar-input-order"
            class="h-7 w-full min-w-0 rounded-md border border-border bg-toolbar px-2 font-mono text-xs text-fg disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none"
            @input="handleOrderInput"
          />
        </label>
      </div>
    </section>

    <!-- Source Binding -->
    <section class="grid gap-2.5 rounded-lg border border-border bg-surface p-3.5">
      <div class="flex items-center justify-between gap-2">
        <div class="flex items-center gap-1.5 text-xs font-semibold text-fg">
          <Link2 class="size-3.5 text-action" />
          <span>来源绑定（算子输出端口）</span>
        </div>
        <UiButton
          v-if="sourceBinding" variant="ghost" size="xs" :disabled="readOnly"
          data-testid="gvar-clear-source-btn" @click="emit('select-source', null)"
        >
          <X class="size-3" /><span>清除绑定</span>
        </UiButton>
      </div>

      <div class="grid gap-2.5 sm:grid-cols-2">
        <label class="grid gap-1" :class="!(sourceBinding && isNumeric) && 'sm:col-span-2'">
          <span class="text-[11px] text-fg-subtle">兼容的输出端口候选</span>
          <select
            :value="selectedSourceKey" :disabled="readOnly" data-testid="gvar-select-source" :class="inputCls"
            @change="handleSourceChange"
          >
            <option value="">固定初始值（不绑定算子输出）</option>
            <option v-for="port in compatibleOutputPorts" :key="port.key" :value="port.key">
              {{ port.operatorName }} · {{ port.outputPortName }} ({{ port.dataTypeLabel }})
            </option>
          </select>
        </label>

        <label v-if="sourceBinding && isNumeric" class="grid gap-1">
          <span class="text-[11px] text-fg-subtle">数值转换模式</span>
          <select
            :value="sourceBinding.conversionMode" :disabled="readOnly" data-testid="gvar-select-conversion" :class="inputCls"
            @change="(e) => emit('change-source-conversion', (e.target as HTMLSelectElement).value as GlobalVariableConversionMode)"
          >
            <option v-for="m in GLOBAL_VARIABLE_CONVERSION_MODES" :key="m" :value="m">{{ CONVERSION_LABELS[m] }}</option>
          </select>
        </label>
      </div>

      <div v-if="sourceBinding && hasNestedResultPath" class="text-[11px] text-fg-subtle">
        已保留嵌套字段路径：<span class="font-mono text-fg">{{ sourceBinding.resultPath }}</span>
      </div>
      <div
        v-if="sourceBinding && sourceBindingIssue"
        class="flex items-start gap-2 rounded-md border border-warn/35 bg-warn-soft px-2.5 py-1.5 text-[11px] text-warn-soft-fg"
        data-testid="gvar-source-issue"
      >
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
        <span>当前绑定：{{ sourceBinding.operatorName || sourceBinding.operatorId }}.{{ sourceBinding.outputPortName || sourceBinding.outputPortId }} — {{ sourceBindingIssue }}</span>
      </div>
      <span v-if="errors.sourceBinding" class="text-[11px] text-ng" data-testid="gvar-error-sourceBinding">{{ errors.sourceBinding }}</span>
    </section>

    <!-- Target Parameter Bindings -->
    <section class="grid gap-2 rounded-lg border border-border bg-surface p-3.5">
      <div class="flex items-center justify-between gap-2">
        <span class="text-xs font-semibold text-fg">已绑定目标参数</span>
        <span class="font-mono text-[10px] text-fg-subtle">{{ targetBindings.length }} 项</span>
      </div>

      <div v-if="targetItems.length === 0" class="rounded-md border border-dashed border-border bg-toolbar/50 px-3 py-2.5 text-xs text-fg-subtle">
        暂无已绑定的算子目标参数
      </div>

      <ul v-else class="grid gap-1.5" data-testid="gvar-target-list">
        <li
          v-for="{ binding, issue } in targetItems" :key="binding.id"
          class="flex items-center justify-between gap-2 rounded-md border px-2.5 py-1.5 text-xs"
          :class="issue ? 'border-warn/40 bg-warn-soft/60' : 'border-border bg-toolbar/60'"
        >
          <div class="min-w-0 truncate">
            <span class="font-medium text-fg">{{ binding.operatorName || binding.operatorId }}</span>
            <span class="mx-1 text-fg-subtle">·</span>
            <span class="font-mono text-[11px] text-fg-muted">{{ binding.parameterName || binding.parameterId }}</span>
            <span v-if="issue" class="ml-1.5 rounded bg-warn/15 px-1.5 py-0.5 text-[10px] font-medium text-warn-soft-fg">{{ issue }}</span>
          </div>
          <UiButton
            variant="ghost" size="xs" :disabled="readOnly"
            :data-testid="`gvar-unbind-target-${binding.id}`" @click="emit('unbind-target', binding.id)"
          >
            <Unlink class="size-3" /><span>解绑</span>
          </UiButton>
        </li>
      </ul>
      <span v-if="errors.targetBindings" class="text-[11px] text-ng" data-testid="gvar-error-targetBindings">{{ errors.targetBindings }}</span>
    </section>
  </div>
</template>
