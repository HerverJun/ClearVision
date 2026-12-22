<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { CollapsibleContent, CollapsibleRoot, CollapsibleTrigger, SwitchRoot, SwitchThumb } from 'reka-ui';
import { ChevronDown, SlidersHorizontal } from 'lucide-vue-next';
import { GLOBAL_VARIABLE_TYPES } from '@/engine/features/global-variables/globalVariableStore.js';
import GlobalVariableBindingsSection from '@/components/workspace/GlobalVariableBindingsSection.vue';
import {
  getGlobalVariableTypeMeta,
  type FlowOutputPortCandidate,
  type FlowTargetParameterCandidate,
  type FlowVariableOperatorRef,
  type GlobalVariableConversionMode,
  type GlobalVariableDraft,
  type GlobalVariableFieldErrors,
  type GlobalVariableItem,
  type GlobalVariableSourceBinding,
  type GlobalVariableTargetBinding,
  type GlobalVariableValueType,
} from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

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
  'update:draft': [patch: Partial<GlobalVariableDraft>];
  'change-value-type': [valueType: GlobalVariableValueType];
  'select-source': [candidate: FlowOutputPortCandidate | null];
  'change-source-conversion': [mode: GlobalVariableConversionMode];
  'add-target-binding': [candidate: FlowTargetParameterCandidate];
  'change-target-conversion': [payload: { bindingId: string; mode: GlobalVariableConversionMode }];
  'unbind-target': [bindingId: string];
  'cleanup-invalid-bindings': [];
}>();

const advancedOpen = ref(false);

watch(
  () => [props.draft.id, props.errors?.min, props.errors?.max] as const,
  ([nextId, minErr, maxErr], prev) => {
    const prevId = prev?.[0];
    if (nextId !== prevId) advancedOpen.value = Boolean(minErr || maxErr);
    else if (minErr || maxErr) advancedOpen.value = true;
  },
  { immediate: true }
);

const isNumeric = computed(() => props.draft.valueType === 'Int64' || props.draft.valueType === 'Double');

const advancedSummaryTags = computed(() => {
  const tags: string[] = [];
  if (props.draft.minText.trim() || props.draft.maxText.trim()) {
    tags.push(`范围 ${props.draft.minText.trim() || '-∞'}~${props.draft.maxText.trim() || '+∞'}`);
  }
  if (!props.draft.manualWriteAllowed) tags.push('禁手写');
  if (props.draft.includeInResultMetadata) tags.push('写入结果元数据');
  if (props.draft.description.trim()) tags.push('含说明');
  return tags;
});

const inputCls =
  'h-8.5 w-full min-w-0 rounded-md border border-border bg-toolbar px-2.5 text-xs text-fg placeholder:text-fg-subtle disabled:opacity-60 disabled:cursor-not-allowed focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/15 transition-colors';
</script>

<template>
  <div class="grid gap-3.5" data-testid="gvar-editor-form">
    <!-- Section 1: Core Definition -->
    <section class="grid gap-3.5 rounded-lg border border-border bg-surface p-4">
      <div class="flex items-center justify-between gap-2">
        <span class="text-xs font-semibold text-fg">核心定义</span>
        <span class="inline-flex items-center gap-1.5 rounded-full border border-border bg-toolbar px-2 py-0.5 font-mono text-[11px] text-fg-muted">
          <span
            class="size-1.5 rounded-full"
            :style="{ backgroundColor: getGlobalVariableTypeMeta(draft.valueType).color }"
          />
          <span>{{ draft.valueType }}</span>
        </span>
      </div>

      <div class="grid gap-3 sm:grid-cols-2">
        <label class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">变量名称 <span class="text-ng">*</span></span>
          <input
            type="text" autocomplete="off" placeholder="例如：judge.expected_count"
            :value="draft.name" :disabled="readOnly" data-testid="gvar-input-name" :class="[inputCls, 'font-mono']"
            @input="(e) => emit('update:draft', { name: (e.target as HTMLInputElement).value })"
          />
          <span v-if="errors.name" class="text-xs text-ng" data-testid="gvar-error-name">{{ errors.name }}</span>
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

      <!-- Segmented Type Selector + Matched Initial Value -->
      <div class="grid gap-3 sm:grid-cols-[1.2fr_1fr] sm:items-start">
        <div class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">数据类型</span>
          <div
            role="radiogroup"
            aria-label="数据类型"
            data-testid="gvar-type-selector"
            class="grid grid-cols-4 gap-1 rounded-lg border border-border bg-toolbar p-1"
          >
            <button
              v-for="t in GLOBAL_VARIABLE_TYPES"
              :key="t"
              type="button"
              role="radio"
              :aria-checked="draft.valueType === t"
              :disabled="readOnly"
              :data-testid="`gvar-type-${t}`"
              class="flex h-7 items-center justify-center gap-1.5 rounded-md px-1.5 text-xs font-medium transition-all cursor-pointer disabled:opacity-55 disabled:cursor-not-allowed"
              :class="
                draft.valueType === t
                  ? 'border border-action/45 bg-surface text-fg cv-shadow-card'
                  : 'border border-transparent text-fg-muted hover:text-fg'
              "
              @click="emit('change-value-type', t)"
            >
              <span
                class="size-2 shrink-0 rounded-full"
                :style="{ backgroundColor: getGlobalVariableTypeMeta(t).color }"
              />
              <span>{{ getGlobalVariableTypeMeta(t).label }}</span>
            </button>
          </div>
          <span v-if="errors.valueType" class="text-xs text-ng">{{ errors.valueType }}</span>
        </div>

        <div class="grid gap-1">
          <span class="text-xs font-medium text-fg-muted">初始值</span>
          <div
            v-if="draft.valueType === 'Boolean'"
            class="flex h-9 items-center justify-between rounded-md border border-border bg-toolbar px-3"
          >
            <SwitchRoot
              :model-value="draft.initialValueText === 'true'"
              :disabled="readOnly"
              data-testid="gvar-input-initial"
              class="relative inline-flex h-5 w-9 shrink-0 cursor-pointer items-center rounded-full border border-border transition-colors duration-100 data-[state=checked]:border-action data-[state=checked]:bg-action data-[state=unchecked]:bg-surface-2 disabled:opacity-55 disabled:cursor-not-allowed focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/25"
              @update:model-value="(val) => emit('update:draft', { initialValueText: val ? 'true' : 'false' })"
            >
              <SwitchThumb class="block size-3.5 translate-x-0.5 rounded-full bg-white shadow-xs transition-transform duration-100 data-[state=checked]:translate-x-4" />
            </SwitchRoot>
            <span class="text-xs font-medium" :class="draft.initialValueText === 'true' ? 'text-action' : 'text-fg-subtle'">
              {{ draft.initialValueText === 'true' ? '是 (true)' : '否 (false)' }}
            </span>
          </div>
          <input
            v-else
            type="text"
            :inputmode="draft.valueType === 'Int64' ? 'numeric' : draft.valueType === 'Double' ? 'decimal' : 'text'"
            :value="draft.initialValueText"
            :disabled="readOnly"
            :placeholder="isNumeric ? '请输入数值' : '可选默认文本'"
            data-testid="gvar-input-initial"
            :class="[inputCls, isNumeric && 'font-mono tabular-nums']"
            @input="(e) => emit('update:draft', { initialValueText: (e.target as HTMLInputElement).value })"
          />
          <span v-if="errors.initialValue" class="text-xs text-ng" data-testid="gvar-error-initialValue">{{ errors.initialValue }}</span>
        </div>
      </div>
    </section>

    <!-- Section 2: Data Flow & Bindings -->
    <GlobalVariableBindingsSection
      :draft="draft"
      :source-binding="sourceBinding"
      :target-bindings="targetBindings"
      :all-target-bindings="allTargetBindings"
      :all-variables="allVariables"
      :output-ports="outputPorts"
      :target-parameters="targetParameters"
      :operator-refs="operatorRefs"
      :flow="flow"
      :errors="errors"
      :read-only="readOnly"
      @select-source="(c) => emit('select-source', c)"
      @change-source-conversion="(m) => emit('change-source-conversion', m)"
      @add-target-binding="(c) => emit('add-target-binding', c)"
      @change-target-conversion="(p) => emit('change-target-conversion', p)"
      @unbind-target="(id) => emit('unbind-target', id)"
      @cleanup-invalid-bindings="emit('cleanup-invalid-bindings')"
    />

    <!-- Section 3: Advanced & Safety Policies (Collapsible) -->
    <CollapsibleRoot v-model:open="advancedOpen" class="overflow-hidden rounded-lg border border-border bg-surface">
      <CollapsibleTrigger
        data-testid="gvar-advanced-toggle"
        class="flex w-full items-center justify-between gap-2 px-4 py-2.5 text-left hover:bg-toolbar/50 transition-colors cursor-pointer"
      >
        <div class="flex items-center gap-2 min-w-0">
          <SlidersHorizontal class="size-3.5 shrink-0 text-fg-subtle" />
          <span class="text-xs font-semibold text-fg">高级与安全策略</span>
          <div v-if="!advancedOpen && advancedSummaryTags.length > 0" class="flex flex-wrap items-center gap-1">
            <span
              v-for="tag in advancedSummaryTags"
              :key="tag"
              class="rounded bg-toolbar px-1.5 py-0.25 text-[11px] text-fg-muted"
            >
              {{ tag }}
            </span>
          </div>
        </div>
        <ChevronDown
          class="size-4 shrink-0 text-fg-subtle transition-transform duration-150"
          :class="advancedOpen && 'rotate-180'"
        />
      </CollapsibleTrigger>

      <CollapsibleContent class="grid gap-3.5 border-t border-border p-4">
        <div v-if="isNumeric" class="grid gap-3 sm:grid-cols-2">
          <label class="grid gap-1">
            <span class="text-xs font-medium text-fg-muted">最小值（可选）</span>
            <input
              type="text" :inputmode="draft.valueType === 'Int64' ? 'numeric' : 'decimal'" placeholder="不限制"
              :value="draft.minText" :disabled="readOnly" data-testid="gvar-input-min" :class="[inputCls, 'font-mono tabular-nums']"
              @input="(e) => emit('update:draft', { minText: (e.target as HTMLInputElement).value })"
            />
            <span v-if="errors.min" class="text-xs text-ng" data-testid="gvar-error-min">{{ errors.min }}</span>
          </label>

          <label class="grid gap-1">
            <span class="text-xs font-medium text-fg-muted">最大值（可选）</span>
            <input
              type="text" :inputmode="draft.valueType === 'Int64' ? 'numeric' : 'decimal'" placeholder="不限制"
              :value="draft.maxText" :disabled="readOnly" data-testid="gvar-input-max" :class="[inputCls, 'font-mono tabular-nums']"
              @input="(e) => emit('update:draft', { maxText: (e.target as HTMLInputElement).value })"
            />
            <span v-if="errors.max" class="text-xs text-ng" data-testid="gvar-error-max">{{ errors.max }}</span>
          </label>
        </div>

        <div class="grid gap-2.5 sm:grid-cols-2">
          <div class="flex items-center justify-between gap-3 rounded-md border border-border/80 bg-toolbar/40 px-3 py-2">
            <div class="min-w-0">
              <div class="text-xs font-medium text-fg">允许人工写入</div>
              <div class="text-[11px] text-fg-subtle">关闭后运行态禁止手动改写与重置</div>
            </div>
            <SwitchRoot
              :model-value="draft.manualWriteAllowed"
              :disabled="readOnly"
              data-testid="gvar-check-manual-write"
              class="relative inline-flex h-5 w-9 shrink-0 cursor-pointer items-center rounded-full border border-border transition-colors duration-100 data-[state=checked]:border-action data-[state=checked]:bg-action data-[state=unchecked]:bg-surface-2 disabled:opacity-55 disabled:cursor-not-allowed"
              @update:model-value="(val) => emit('update:draft', { manualWriteAllowed: Boolean(val) })"
            >
              <SwitchThumb class="block size-3.5 translate-x-0.5 rounded-full bg-white shadow-xs transition-transform duration-100 data-[state=checked]:translate-x-4" />
            </SwitchRoot>
          </div>

          <div class="flex items-center justify-between gap-3 rounded-md border border-border/80 bg-toolbar/40 px-3 py-2">
            <div class="min-w-0">
              <div class="text-xs font-medium text-fg">持久化到结果元数据</div>
              <div class="text-[11px] text-fg-subtle">检测完成时附带变量值快照</div>
            </div>
            <SwitchRoot
              :model-value="draft.includeInResultMetadata"
              :disabled="readOnly"
              data-testid="gvar-check-metadata"
              class="relative inline-flex h-5 w-9 shrink-0 cursor-pointer items-center rounded-full border border-border transition-colors duration-100 data-[state=checked]:border-action data-[state=checked]:bg-action data-[state=unchecked]:bg-surface-2 disabled:opacity-55 disabled:cursor-not-allowed"
              @update:model-value="(val) => emit('update:draft', { includeInResultMetadata: Boolean(val) })"
            >
              <SwitchThumb class="block size-3.5 translate-x-0.5 rounded-full bg-white shadow-xs transition-transform duration-100 data-[state=checked]:translate-x-4" />
            </SwitchRoot>
          </div>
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
      </CollapsibleContent>
    </CollapsibleRoot>
  </div>
</template>
