<script setup lang="ts">
import { computed } from 'vue';
import { AlertTriangle, ArrowRight, Cpu, Link2, Sparkles, Unlink, X } from 'lucide-vue-next';
import {
  GLOBAL_VARIABLE_CONVERSION_MODES,
  isVariableCompatibleWithDataType,
  sameId,
} from '@/engine/features/global-variables/globalVariableStore.js';
import UiButton from '@/components/ui/UiButton.vue';
import GlobalVariableBindingPicker, {
  type GroupedBindingOption,
} from '@/components/workspace/GlobalVariableBindingPicker.vue';
import {
  getGlobalVariableTypeMeta,
  GLOBAL_VARIABLE_CONVERSION_LABELS,
  isFloatPortType,
  isIntParameterType,
  isSourcePortCompatible,
  readFlowOperators,
  resolveFlowTargetParameter,
  type FlowOutputPortCandidate,
  type FlowTargetParameterCandidate,
  type FlowVariableOperatorRef,
  type GlobalVariableConversionMode,
  type GlobalVariableDraft,
  type GlobalVariableFieldErrors,
  type GlobalVariableItem,
  type GlobalVariableSourceBinding,
  type GlobalVariableTargetBinding,
} from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

const SHORT_CONVERSION_LABELS: Readonly<Record<GlobalVariableConversionMode, string>> = {
  Exact: '精确',
  Round: '四舍五入',
  Floor: '向下',
  Ceiling: '向上',
  Truncate: '截断',
};

const ROUNDING_ONLY_MODES: readonly GlobalVariableConversionMode[] = ['Round', 'Floor', 'Ceiling', 'Truncate'];

const OP_REF_META: Readonly<Record<FlowVariableOperatorRef['operatorType'], { label: string; cls: string }>> = {
  VariableRead: { label: '读取', cls: 'border-info/30 bg-info-soft text-info-soft-fg' },
  VariableWrite: { label: '写入', cls: 'border-action/30 bg-action-soft text-action-soft-fg' },
  VariableIncrement: { label: '自增', cls: 'border-warn/35 bg-warn-soft text-warn-soft-fg' },
};

const props = withDefaults(
  defineProps<{
    draft: GlobalVariableDraft;
    sourceBinding: GlobalVariableSourceBinding | null;
    targetBindings: GlobalVariableTargetBinding[];
    allTargetBindings: GlobalVariableTargetBinding[];
    allVariables: Pick<GlobalVariableItem, 'id' | 'name' | 'displayName'>[];
    outputPorts: FlowOutputPortCandidate[];
    targetParameters: FlowTargetParameterCandidate[];
    operatorRefs: FlowVariableOperatorRef[];
    flow: ProjectFlowData | null;
    errors?: GlobalVariableFieldErrors;
    readOnly?: boolean;
  }>(),
  { errors: () => ({}), readOnly: false }
);

const emit = defineEmits<{
  'select-source': [candidate: FlowOutputPortCandidate | null];
  'change-source-conversion': [mode: GlobalVariableConversionMode];
  'add-target-binding': [candidate: FlowTargetParameterCandidate];
  'change-target-conversion': [payload: { bindingId: string; mode: GlobalVariableConversionMode }];
  'unbind-target': [bindingId: string];
  'cleanup-invalid-bindings': [];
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

const sourcePickerOptions = computed<GroupedBindingOption[]>(() =>
  compatibleOutputPorts.value.map((port) => ({
    key: port.key,
    groupId: port.operatorId,
    groupLabel: port.operatorName,
    label: port.outputPortName,
    typeColor: getGlobalVariableTypeMeta(port.dataType).color,
    typeLabel: port.dataTypeLabel,
  }))
);

const matchedSourcePort = computed(() => {
  const b = props.sourceBinding;
  if (!b) return null;
  return props.outputPorts.find((p) => sameId(p.operatorId, b.operatorId) && sameId(p.outputPortId, b.outputPortId)) ?? null;
});

const hasNestedResultPath = computed(() => {
  const b = props.sourceBinding;
  return Boolean(b && b.resultPathVersion === 1 && b.resultPath && b.resultPath !== '$');
});

const sourceBindingIssue = computed(() => {
  const b = props.sourceBinding;
  if (!b || !hasFlowOps.value) return '';
  const rawPort = matchedSourcePort.value;
  if (!rawPort) return '关联的算子或输出端口已不存在，请重新选择或清除绑定。';
  if (!hasNestedResultPath.value && !isSourcePortCompatible(props.draft.valueType, rawPort.dataType, b.conversionMode)) {
    if (props.draft.valueType === 'Int64' && isFloatPortType(rawPort.dataType) && b.conversionMode === 'Exact') {
      return '整数变量绑定小数输出端口时，转换模式不能为 Exact，请选择四舍五入或取整模式。';
    }
    return `端口类型（${rawPort.dataTypeLabel}）与当前变量类型不兼容，请清除或重新选择。`;
  }
  return '';
});

const selectedSourceKey = computed(() => {
  const b = props.sourceBinding;
  if (!b) return '';
  return compatibleOutputPorts.value.find((p) => sameId(p.operatorId, b.operatorId) && sameId(p.outputPortId, b.outputPortId))?.key ?? '';
});

const sourceTriggerDisplay = computed(() => {
  const b = props.sourceBinding;
  if (!b) {
    return { label: '固定初始值（不绑定算子输出）', subLabel: '', typeColor: '', tone: 'default' as const };
  }
  const opName = matchedSourcePort.value?.operatorName || b.operatorName || b.operatorId;
  const portName = matchedSourcePort.value?.outputPortName || b.outputPortName || b.outputPortId;
  if (sourceBindingIssue.value) {
    return { label: `失效绑定 · ${opName} / ${portName}`, subLabel: '', typeColor: 'var(--cv-ng)', tone: 'invalid' as const };
  }
  return {
    label: `${opName} · ${portName}`,
    subLabel: matchedSourcePort.value?.dataTypeLabel ?? '',
    typeColor: getGlobalVariableTypeMeta(matchedSourcePort.value?.dataType ?? props.draft.valueType).color,
    tone: 'bound' as const,
  };
});

const showSourceConversion = computed(() => {
  const b = props.sourceBinding;
  if (!b || !isNumeric.value) return false;
  if (b.conversionMode !== 'Exact') return true;
  return Boolean(props.draft.valueType === 'Int64' && matchedSourcePort.value && isFloatPortType(matchedSourcePort.value.dataType));
});

const targetItems = computed(() =>
  props.targetBindings.map((binding) => {
    if (!hasFlowOps.value) return { binding, needsRounding: false, issue: '' };
    const resolved = resolveFlowTargetParameter(props.flow, binding.operatorId, binding.parameterId, binding.parameterName);
    if (!resolved.exists) return { binding, needsRounding: false, issue: '算子或参数已失效' };
    const needsRounding = props.draft.valueType === 'Double' && isIntParameterType(resolved.dataType);
    const compatible = isVariableCompatibleWithDataType(props.draft.valueType, resolved.dataType, binding.conversionMode);
    return {
      binding,
      needsRounding,
      issue: compatible ? '' : needsRounding && binding.conversionMode === 'Exact' ? '需选择取整模式' : '类型不兼容',
    };
  })
);

const varLabelById = computed(() => {
  const map = new Map<string, string>();
  for (const v of props.allVariables) map.set(v.id.toLowerCase(), v.displayName || v.name || v.id);
  return map;
});

const targetPickerOptions = computed<GroupedBindingOption[]>(() => {
  const out: GroupedBindingOption[] = [];
  for (const param of props.targetParameters) {
    const modeForCheck = props.draft.valueType === 'Double' && isIntParameterType(param.dataType) ? 'Round' : 'Exact';
    if (!isVariableCompatibleWithDataType(props.draft.valueType, param.dataType, modeForCheck)) continue;

    const owner = props.allTargetBindings.find(
      (b) =>
        sameId(b.operatorId, param.operatorId) &&
        ((b.parameterId && sameId(b.parameterId, param.parameterId)) ||
          b.parameterName.trim().toLowerCase() === param.parameterName.trim().toLowerCase())
    );
    const ownedBySelf = Boolean(owner && sameId(owner.variableId, props.draft.id));
    const ownedByOther = Boolean(owner && !ownedBySelf);
    const otherName = ownedByOther && owner ? varLabelById.value.get(owner.variableId.toLowerCase()) || '其他变量' : '';

    out.push({
      key: param.key,
      groupId: param.operatorId,
      groupLabel: param.operatorName,
      label: param.parameterDisplayName,
      subLabel: param.parameterDisplayName !== param.parameterName ? param.parameterName : undefined,
      typeColor: getGlobalVariableTypeMeta(param.dataType).color,
      typeLabel: param.dataTypeLabel,
      badge: ownedBySelf ? '已绑定' : ownedByOther ? `已由 ${otherName} 占用` : undefined,
      badgeTone: ownedByOther ? 'warn' : 'action',
      disabled: ownedBySelf || ownedByOther,
    });
  }
  return out;
});

const hasAnyInvalidBinding = computed(() =>
  Boolean(sourceBindingIssue.value) || targetItems.value.some((item) => Boolean(item.issue))
);

function handlePickSource(key: string | null): void {
  emit('select-source', key ? (compatibleOutputPorts.value.find((p) => p.key === key) ?? null) : null);
}

function handlePickTarget(key: string | null): void {
  if (!key) return;
  const candidate = props.targetParameters.find((p) => p.key === key);
  if (candidate) emit('add-target-binding', candidate);
}
</script>

<template>
  <section class="grid gap-3.5 rounded-lg border border-border bg-surface p-4">
    <div class="flex flex-wrap items-center justify-between gap-2">
      <div class="flex items-center gap-2">
        <Link2 class="size-3.5 text-action" />
        <span class="text-xs font-semibold text-fg">数据流向与绑定</span>
        <span class="hidden sm:inline-flex items-center gap-1 rounded bg-toolbar px-1.5 py-0.5 text-[11px] text-fg-subtle">
          <span>算子输出</span><ArrowRight class="size-2.5" /><span>变量</span><ArrowRight class="size-2.5" /><span>目标参数</span>
        </span>
      </div>
      <UiButton
        v-if="hasAnyInvalidBinding && !readOnly"
        variant="danger"
        size="xs"
        data-testid="gvar-cleanup-invalid-btn"
        @click="emit('cleanup-invalid-bindings')"
      >
        <Sparkles class="size-3" />
        <span>清理失效绑定</span>
      </UiButton>
    </div>

    <!-- Write Source -->
    <div class="grid gap-2 rounded-md border border-border/80 bg-toolbar/35 p-3">
      <div class="flex items-center justify-between gap-2">
        <span class="text-xs font-medium text-fg-muted">写入来源（算子输出端口）</span>
        <UiButton
          v-if="sourceBinding"
          variant="ghost"
          size="xs"
          :disabled="readOnly"
          data-testid="gvar-clear-source-btn"
          @click="emit('select-source', null)"
        >
          <X class="size-3" /><span>清除</span>
        </UiButton>
      </div>

      <GlobalVariableBindingPicker
        :options="sourcePickerOptions"
        :selected-key="selectedSourceKey"
        :trigger-label="sourceTriggerDisplay.label"
        :trigger-sub-label="sourceTriggerDisplay.subLabel"
        :trigger-type-color="sourceTriggerDisplay.typeColor"
        :trigger-tone="sourceTriggerDisplay.tone"
        clear-label="固定初始值（不绑定算子输出）"
        search-placeholder="搜索算子或输出端口..."
        empty-text="流程中暂无兼容此类型的输出端口"
        :disabled="readOnly"
        test-id="gvar-source-picker"
        option-test-id-prefix="gvar-source-opt-"
        @select="handlePickSource"
      />

      <div v-if="sourceBinding && showSourceConversion" class="grid gap-1 pt-0.5">
        <span class="text-[11px] text-fg-subtle">数值转换模式</span>
        <div
          class="grid grid-cols-5 gap-1 rounded-md border border-border bg-surface p-0.5"
          data-testid="gvar-source-conversion-group"
        >
          <button
            v-for="m in GLOBAL_VARIABLE_CONVERSION_MODES"
            :key="m"
            type="button"
            :disabled="readOnly"
            :title="GLOBAL_VARIABLE_CONVERSION_LABELS[m]"
            :data-testid="`gvar-source-conversion-${m}`"
            class="rounded px-1.5 py-1 text-[11px] font-medium transition-colors cursor-pointer disabled:opacity-55 disabled:cursor-not-allowed"
            :class="sourceBinding.conversionMode === m ? 'bg-action text-action-fg' : 'text-fg-muted hover:bg-surface-2 hover:text-fg'"
            @click="emit('change-source-conversion', m)"
          >
            {{ SHORT_CONVERSION_LABELS[m] }}
          </button>
        </div>
      </div>

      <div v-if="sourceBinding && (hasNestedResultPath || sourceBinding.expression)" class="flex min-w-0 flex-wrap gap-2 text-[11px] text-fg-subtle">
        <span v-if="hasNestedResultPath" class="max-w-full break-all rounded border border-border bg-surface px-1.5 py-0.5">
          嵌套路径：<code class="font-mono text-fg">{{ sourceBinding.resultPath }}</code>
        </span>
        <span v-if="sourceBinding.expression" class="max-w-full break-all rounded border border-border bg-surface px-1.5 py-0.5">
          表达式：<code class="font-mono text-fg">{{ sourceBinding.expression }}</code>
        </span>
      </div>

      <div
        v-if="sourceBinding && sourceBindingIssue"
        class="flex items-start gap-2 rounded-md border border-warn/40 bg-warn-soft px-2.5 py-1.5 text-xs text-warn-soft-fg"
        data-testid="gvar-source-issue"
      >
        <AlertTriangle class="mt-0.5 size-3.5 shrink-0 text-warn" />
        <span>{{ sourceBindingIssue }}</span>
      </div>
      <span v-if="errors.sourceBinding" class="text-xs text-ng" data-testid="gvar-error-sourceBinding">{{ errors.sourceBinding }}</span>
    </div>

    <!-- Target Parameter Bindings -->
    <div class="grid gap-2 rounded-md border border-border/80 bg-toolbar/35 p-3">
      <div class="flex items-center justify-between gap-2">
        <div class="flex items-center gap-1.5">
          <span class="text-xs font-medium text-fg-muted">驱动目标参数</span>
          <span class="rounded-full bg-surface px-1.5 py-0.25 font-mono text-[11px] tabular-nums text-fg-subtle">
            {{ targetBindings.length }}
          </span>
        </div>
        <GlobalVariableBindingPicker
          v-if="!readOnly"
          button-mode="add"
          :options="targetPickerOptions"
          trigger-label="添加目标参数"
          search-placeholder="搜索算子或目标参数..."
          empty-text="流程中暂无兼容的目标算子参数"
          test-id="gvar-add-target-picker"
          option-test-id-prefix="gvar-target-opt-"
          @select="handlePickTarget"
        />
      </div>

      <div
        v-if="targetItems.length === 0"
        class="rounded-md border border-dashed border-border bg-surface/60 px-3 py-2.5 text-xs text-fg-subtle"
      >
        暂无目标参数绑定；可点击右上角“添加目标参数”，或在属性检查器参数旁就地绑定。
      </div>

      <ul v-else class="grid gap-1.5" data-testid="gvar-target-list">
        <li
          v-for="{ binding, needsRounding, issue } in targetItems"
          :key="binding.id"
          class="flex flex-wrap items-center justify-between gap-2 rounded-md border px-2.5 py-1.5 text-xs"
          :class="issue ? 'border-warn/45 bg-warn-soft/55' : 'border-border bg-surface'"
        >
          <div class="flex min-w-0 flex-1 items-center gap-1.5">
            <span class="truncate font-medium text-fg">{{ binding.operatorName || binding.operatorId }}</span>
            <span class="text-fg-subtle">·</span>
            <span class="truncate font-mono text-fg-muted">{{ binding.parameterName || binding.parameterId }}</span>
            <span v-if="issue" class="shrink-0 rounded bg-warn/15 px-1.5 py-0.25 text-[11px] font-medium text-warn-soft-fg">
              {{ issue }}
            </span>
          </div>

          <div class="flex shrink-0 items-center gap-1.5">
            <div
              v-if="needsRounding || binding.conversionMode !== 'Exact'"
              class="inline-flex items-center rounded border border-border bg-toolbar p-0.5"
            >
              <button
                v-for="mode in ROUNDING_ONLY_MODES"
                :key="mode"
                type="button"
                :disabled="readOnly"
                :title="GLOBAL_VARIABLE_CONVERSION_LABELS[mode]"
                :data-testid="`gvar-target-conv-${binding.id}-${mode}`"
                class="rounded px-1.5 py-0.5 text-[10px] font-medium transition-colors cursor-pointer disabled:opacity-50"
                :class="binding.conversionMode === mode ? 'bg-action text-action-fg' : 'text-fg-muted hover:text-fg'"
                @click="emit('change-target-conversion', { bindingId: binding.id, mode })"
              >
                {{ SHORT_CONVERSION_LABELS[mode] }}
              </button>
            </div>
            <UiButton
              variant="ghost"
              size="xs"
              :disabled="readOnly"
              :data-testid="`gvar-unbind-target-${binding.id}`"
              @click="emit('unbind-target', binding.id)"
            >
              <Unlink class="size-3" /><span>解绑</span>
            </UiButton>
          </div>
        </li>
      </ul>
      <span v-if="errors.targetBindings" class="text-xs text-ng" data-testid="gvar-error-targetBindings">{{ errors.targetBindings }}</span>
    </div>

    <!-- Flow Operator References (Read-only Overview) -->
    <div class="grid gap-1.5 rounded-md border border-border/80 bg-toolbar/25 px-3 py-2.5" data-testid="gvar-operator-refs">
      <div class="flex items-center justify-between gap-2">
        <div class="flex items-center gap-1.5 text-xs font-medium text-fg-muted">
          <Cpu class="size-3.5 text-fg-subtle" />
          <span>流程变量算子引用</span>
        </div>
        <span class="font-mono text-[11px] tabular-nums text-fg-subtle">{{ operatorRefs.length }} 处</span>
      </div>

      <div v-if="operatorRefs.length === 0" class="text-xs text-fg-subtle">
        画布中暂无 Scope=Project 的变量读/写/自增算子引用此变量
      </div>

      <div v-else class="flex min-w-0 flex-wrap gap-1.5">
        <span
          v-for="refItem in operatorRefs"
          :key="`${refItem.operatorId}-${refItem.operatorType}`"
          class="inline-flex max-w-full items-center gap-1.5 rounded-md border px-2 py-0.5 text-[11px] font-medium"
          :class="OP_REF_META[refItem.operatorType].cls"
        >
          <span class="shrink-0">{{ OP_REF_META[refItem.operatorType].label }}</span>
          <span class="min-w-0 truncate font-normal text-fg" :title="refItem.operatorName">{{ refItem.operatorName }}</span>
          <span v-if="refItem.isNestedSubGraph" class="shrink-0 rounded bg-surface/80 px-1 text-[10px] text-fg-muted">
            ForEach 子图{{ refItem.operatorType !== 'VariableRead' ? '（禁写 GV042）' : '' }}
          </span>
        </span>
      </div>
    </div>
  </section>
</template>
