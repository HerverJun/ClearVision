<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { PopoverContent, PopoverPortal, PopoverRoot, PopoverTrigger } from 'reka-ui';
import { Check, ExternalLink, Plus, Search, Unlink, Variable } from 'lucide-vue-next';
import {
  formatGlobalVariableValue,
  isVariableCompatibleWithDataType,
  normalizeGlobalVariableSchema,
  sameId,
} from '@/engine/features/global-variables/globalVariableStore.js';
import {
  formatPortDataTypeLabel,
  getGlobalVariableTypeMeta,
  isBindableOperatorParameter,
  isIntParameterType,
  type GlobalVariableConversionMode,
  type GlobalVariableItem,
} from '@/types/globalVariables';
import type { NormalizedParameter } from '@/lib/parameterPanelModel';
import type { FlowOperatorNode } from '@/types/studio';

export interface ParameterBindGlobalVariablePayload {
  nodeId: string;
  operatorName: string;
  parameterId?: string;
  parameterName: string;
  parameterValue: unknown;
  variableId: string;
  conversionMode: GlobalVariableConversionMode;
}

export interface ParameterUnbindGlobalVariablePayload {
  nodeId: string;
  parameterId?: string;
  parameterName: string;
  bindingId?: string;
}

export interface ParameterCreateAndBindGlobalVariablePayload {
  nodeId: string;
  operatorName: string;
  parameterId?: string;
  parameterName: string;
  parameterDisplayName: string;
  parameterDataType: string;
  parameterKind: NormalizedParameter['kind'];
  parameterValue: unknown;
}

const ROUNDING_MODES: ReadonlyArray<{ mode: GlobalVariableConversionMode; label: string }> = [
  { mode: 'Round', label: '四舍五入' },
  { mode: 'Floor', label: '向下' },
  { mode: 'Ceiling', label: '向上' },
  { mode: 'Truncate', label: '截断' },
];

const props = withDefaults(
  defineProps<{
    node: FlowOperatorNode;
    param: NormalizedParameter;
    globalVariables?: Record<string, unknown> | null;
    readOnly?: boolean;
  }>(),
  { globalVariables: null, readOnly: false }
);

const emit = defineEmits<{
  'bind-global-variable': [payload: ParameterBindGlobalVariablePayload];
  'unbind-global-variable': [payload: ParameterUnbindGlobalVariablePayload];
  'create-bind-global-variable': [payload: ParameterCreateAndBindGlobalVariablePayload];
  'open-global-variables': [variableId: string];
}>();

const open = ref(false);
const query = ref('');

watch(open, (next) => {
  if (next) query.value = '';
});

const canBind = computed(() =>
  isBindableOperatorParameter(props.node.type, props.param.name, props.param.kind) &&
  isBindableOperatorParameter(props.node.type, props.param.name, props.param.dataType)
);
const binding = computed(() => props.param.globalVariableBinding);
const paramTypeLabel = computed(() => formatPortDataTypeLabel(props.param.dataType || props.param.kind));
const operatorName = computed(() => props.node.title || props.node.name || props.node.type);

const normalizedVariables = computed<GlobalVariableItem[]>(() =>
  normalizeGlobalVariableSchema(props.globalVariables).variables
);

const compatibleVariables = computed(() =>
  normalizedVariables.value.filter((variable) => {
    const mode = variable.valueType === 'Double' && isIntParameterType(props.param.dataType) ? 'Round' : 'Exact';
    return isVariableCompatibleWithDataType(variable.valueType, props.param.dataType || props.param.kind, mode);
  })
);

const filteredVariables = computed(() => {
  const q = query.value.trim().toLowerCase();
  if (!q) return compatibleVariables.value;
  return compatibleVariables.value.filter((v) =>
    [v.name, v.displayName, v.description].some((t) => String(t ?? '').toLowerCase().includes(q))
  );
});

const needsRoundingForCurrentBinding = computed(() =>
  Boolean(
    binding.value &&
      !binding.value.missing &&
      binding.value.valueType === 'Double' &&
      isIntParameterType(props.param.dataType)
  )
);

function resolveConversionMode(variable: GlobalVariableItem): GlobalVariableConversionMode {
  if (variable.valueType === 'Double' && isIntParameterType(props.param.dataType)) {
    if (binding.value && sameId(binding.value.variableId, variable.id) && binding.value.conversionMode !== 'Exact') {
      return binding.value.conversionMode;
    }
    return 'Round';
  }
  return 'Exact';
}

function handlePickVariable(variable: GlobalVariableItem): void {
  if (props.readOnly) return;
  emit('bind-global-variable', {
    nodeId: props.node.id,
    operatorName: operatorName.value,
    parameterId: props.param.id,
    parameterName: props.param.name,
    parameterValue: props.param.value,
    variableId: variable.id,
    conversionMode: resolveConversionMode(variable),
  });
  open.value = false;
}

function handleChangeConversion(mode: GlobalVariableConversionMode): void {
  if (props.readOnly || !binding.value) return;
  emit('bind-global-variable', {
    nodeId: props.node.id,
    operatorName: operatorName.value,
    parameterId: props.param.id,
    parameterName: props.param.name,
    parameterValue: props.param.value,
    variableId: binding.value.variableId,
    conversionMode: mode,
  });
}

function handleUnbind(): void {
  if (props.readOnly || !binding.value) return;
  emit('unbind-global-variable', {
    nodeId: props.node.id,
    parameterId: props.param.id,
    parameterName: props.param.name,
    bindingId: binding.value.bindingId,
  });
  open.value = false;
}

function handleCreateAndBind(): void {
  if (props.readOnly) return;
  emit('create-bind-global-variable', {
    nodeId: props.node.id,
    operatorName: operatorName.value,
    parameterId: props.param.id,
    parameterName: props.param.name,
    parameterDisplayName: props.param.displayName,
    parameterDataType: props.param.dataType || props.param.kind,
    parameterKind: props.param.kind,
    parameterValue: props.param.value,
  });
  open.value = false;
}

function handleOpenManager(): void {
  emit('open-global-variables', binding.value?.variableId ?? '');
  open.value = false;
}
</script>

<template>
  <PopoverRoot v-if="canBind && (!readOnly || binding)" v-model:open="open">
    <PopoverTrigger as-child>
      <button
        type="button"
        :data-testid="`param-gv-trigger-${param.name}`"
        :title="binding ? `已绑定全局变量：${binding.displayName}（点击切换或解绑）` : '绑定工程全局变量'"
        class="inline-flex size-5.5 shrink-0 items-center justify-center rounded-md transition-all cursor-pointer focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-action/30"
        :class="
          binding
            ? binding.missing
              ? 'border border-ng/35 bg-ng-soft text-ng-soft-fg'
              : 'border border-action/35 bg-action-soft text-action-soft-fg'
            : 'opacity-45 text-fg-subtle hover:opacity-100 hover:bg-surface-2 hover:text-action focus-visible:opacity-100'
        "
      >
        <Variable class="size-3.5 shrink-0" />
      </button>
    </PopoverTrigger>

    <PopoverPortal>
      <PopoverContent
        align="end"
        :side-offset="6"
        class="cv-popover-anim cv-glass-popover z-[var(--cv-z-popover)] w-[296px] overflow-hidden rounded-xl border border-border-strong/75 focus:outline-none"
        :data-testid="`param-gv-popover-${param.name}`"
      >
        <!-- Header -->
        <div class="flex items-center justify-between gap-2 border-b border-[var(--cv-hairline)] bg-toolbar/50 px-3 py-2">
          <div class="min-w-0">
            <div class="text-xs font-semibold text-fg">绑定全局变量</div>
            <div class="truncate font-mono text-[11px] text-fg-subtle">
              {{ param.name }} · {{ paramTypeLabel }}
            </div>
          </div>
          <button
            type="button"
            class="inline-flex items-center gap-1 rounded px-1.5 py-0.5 text-[11px] text-fg-muted hover:bg-surface-2 hover:text-action cursor-pointer transition-colors"
            data-testid="param-gv-open-manager"
            @click="handleOpenManager"
          >
            <span>管理</span>
            <ExternalLink class="size-3" />
          </button>
        </div>

        <!-- Active Binding Banner -->
        <div v-if="binding" class="space-y-2 border-b border-[var(--cv-hairline)] bg-toolbar/30 px-3 py-2.5">
          <div class="flex items-center justify-between gap-2">
            <div class="flex items-center gap-1.5 min-w-0">
              <span
                class="size-2 shrink-0 rounded-full"
                :style="{ backgroundColor: binding.missing ? 'var(--cv-ng)' : getGlobalVariableTypeMeta(binding.valueType).color }"
              />
              <span class="truncate text-xs font-medium text-fg">
                {{ binding.displayName }}
              </span>
              <span v-if="binding.missing" class="shrink-0 rounded bg-ng-soft px-1 py-0.25 text-[10px] font-medium text-ng-soft-fg">缺失</span>
            </div>
            <button
              v-if="!readOnly"
              type="button"
              :data-testid="`param-gv-unbind-${param.name}`"
              class="inline-flex shrink-0 items-center gap-1 rounded px-1.5 py-0.5 text-[11px] text-ng hover:bg-ng-soft cursor-pointer transition-colors"
              @click="handleUnbind"
            >
              <Unlink class="size-3" />
              <span>解绑</span>
            </button>
          </div>

          <div v-if="needsRoundingForCurrentBinding && !readOnly" class="space-y-1">
            <div class="text-[11px] text-fg-subtle">小数 → 整数取整策略</div>
            <div class="grid grid-cols-4 gap-1 rounded-md border border-border bg-surface p-0.5">
              <button
                v-for="opt in ROUNDING_MODES"
                :key="opt.mode"
                type="button"
                :data-testid="`param-gv-mode-${opt.mode}`"
                class="rounded px-1 py-1 text-[11px] font-medium transition-colors cursor-pointer"
                :class="
                  binding.conversionMode === opt.mode
                    ? 'bg-action text-action-fg'
                    : 'text-fg-muted hover:bg-surface-2 hover:text-fg'
                "
                @click="handleChangeConversion(opt.mode)"
              >
                {{ opt.label }}
              </button>
            </div>
          </div>
        </div>

        <!-- Search & Compatible Variables -->
        <div class="p-2 space-y-1.5">
          <div v-if="compatibleVariables.length >= 5" class="relative">
            <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
            <input
              v-model="query"
              type="text"
              placeholder="搜索兼容变量..."
              data-testid="param-gv-search"
              class="h-7.5 w-full rounded-[10px] border border-transparent bg-toolbar pl-8 pr-2.5 text-xs text-fg placeholder:text-fg-subtle focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors"
            />
          </div>

          <div v-if="filteredVariables.length === 0" class="px-2 py-4 text-center text-xs text-fg-subtle">
            {{ compatibleVariables.length === 0 ? '暂无兼容该参数类型的全局变量' : '未找到匹配的变量' }}
          </div>

          <div v-else class="max-h-48 overflow-y-auto space-y-0.5">
            <button
              v-for="v in filteredVariables"
              :key="v.id"
              type="button"
              :disabled="readOnly"
              :data-testid="`param-gv-option-${v.id}`"
              class="flex w-full items-center justify-between gap-2 rounded-md px-2 py-1.5 text-left transition-colors cursor-pointer disabled:opacity-55 disabled:cursor-not-allowed"
              :class="
                binding && sameId(binding.variableId, v.id)
                  ? 'bg-action-soft text-action-soft-fg'
                  : 'hover:bg-surface-2 text-fg'
              "
              @click="handlePickVariable(v)"
            >
              <div class="flex items-center gap-2 min-w-0">
                <span
                  class="size-2 shrink-0 rounded-full"
                  :style="{ backgroundColor: getGlobalVariableTypeMeta(v.valueType).color }"
                />
                <div class="min-w-0">
                  <div class="truncate text-xs font-medium">{{ v.displayName || v.name }}</div>
                  <div class="truncate font-mono text-[11px] text-fg-subtle">{{ v.name }}</div>
                </div>
              </div>
              <div class="flex shrink-0 items-center gap-1.5">
                <span class="max-w-16 truncate rounded bg-toolbar px-1.5 py-0.5 font-mono text-[11px] text-fg-muted">
                  {{ formatGlobalVariableValue(v.initialValue) }}
                </span>
                <Check v-if="binding && sameId(binding.variableId, v.id)" class="size-3.5 text-action" />
              </div>
            </button>
          </div>
        </div>

        <!-- Footer: Quick Create & Bind -->
        <div v-if="!readOnly" class="border-t border-[var(--cv-hairline)] bg-toolbar/40 p-2">
          <button
            type="button"
            :data-testid="`param-gv-create-bind-${param.name}`"
            class="flex w-full items-center justify-center gap-1.5 rounded-md border border-dashed border-action/45 bg-action-soft/40 px-2.5 py-1.5 text-xs font-medium text-action hover:bg-action-soft cursor-pointer transition-colors"
            @click="handleCreateAndBind"
          >
            <Plus class="size-3.5" />
            <span>新建变量并绑定此参数</span>
          </button>
        </div>
      </PopoverContent>
    </PopoverPortal>
  </PopoverRoot>
</template>
