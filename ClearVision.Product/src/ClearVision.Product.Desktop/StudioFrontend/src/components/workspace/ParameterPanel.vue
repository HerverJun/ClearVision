<script setup lang="ts">
import { computed, ref, watch } from 'vue';
import { CollapsibleContent, CollapsibleRoot, CollapsibleTrigger } from 'reka-ui';
import { ChevronDown, Search, SlidersHorizontal, X } from 'lucide-vue-next';
import { getOperatorTypeDisplayName } from '@/engine/shared/operatorDisplayNames.js';
import OperatorIcon from '@/components/ui/OperatorIcon.vue';
import ParameterFieldControl from '@/components/workspace/ParameterFieldControl.vue';
import type {
  ParameterBindGlobalVariablePayload,
  ParameterCreateAndBindGlobalVariablePayload,
  ParameterUnbindGlobalVariablePayload,
} from '@/components/workspace/ParameterGlobalVarPopover.vue';
import { buildNormalizedParameters, groupNormalizedParameters } from '@/lib/parameterPanelModel';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    projectId?: string;
    node: FlowOperatorNode | null;
    metadata: OperatorMetadata | undefined;
    readOnly?: boolean;
    globalVariables?: Record<string, unknown> | null;
  }>(),
  {
    projectId: '',
    readOnly: false,
    globalVariables: null,
  }
);

const emit = defineEmits<{
  'update-parameters': [payload: { nodeId: string; patch: Record<string, unknown> }];
  'bind-global-variable': [payload: ParameterBindGlobalVariablePayload];
  'unbind-global-variable': [payload: ParameterUnbindGlobalVariablePayload];
  'create-bind-global-variable': [payload: ParameterCreateAndBindGlobalVariablePayload];
  'open-global-variables': [variableId: string];
}>();

const paramFilter = ref('');
const collapsedGroups = ref<Record<string, boolean>>({});

watch(
  () => props.node?.id,
  () => {
    paramFilter.value = '';
    collapsedGroups.value = {};
  }
);

const normalizedParams = computed(() =>
  props.node ? buildNormalizedParameters(props.node, props.metadata, props.globalVariables) : []
);
const allParamGroups = computed(() => groupNormalizedParameters(normalizedParams.value, true));
const totalVisibleParamCount = computed(() =>
  allParamGroups.value.reduce((sum, group) => sum + group.params.length, 0)
);

const paramGroups = computed(() => {
  const q = paramFilter.value.trim().toLowerCase();
  if (!q) return allParamGroups.value;
  return allParamGroups.value
    .map((group) => ({
      ...group,
      params: group.params.filter(
        (p) =>
          p.displayName.toLowerCase().includes(q) ||
          p.name.toLowerCase().includes(q) ||
          (p.description ?? '').toLowerCase().includes(q)
      ),
    }))
    .filter((group) => group.params.length > 0);
});

const visibleParamCount = computed(() => paramGroups.value.reduce((sum, group) => sum + group.params.length, 0));

const nodeDisplayName = computed(() => {
  if (!props.node) return '';
  return props.node.title || props.node.name || getOperatorTypeDisplayName(props.node.type, props.node.type);
});

const typeDisplayLabel = computed(() => {
  if (!props.node) return '';
  const zh = getOperatorTypeDisplayName(props.node.type, props.node.type);
  return zh && zh !== props.node.type ? `${zh} (${props.node.type})` : props.node.type;
});

function isGroupOpen(name: string): boolean {
  return collapsedGroups.value[name] !== true;
}

function setGroupOpen(name: string, open: boolean): void {
  collapsedGroups.value = { ...collapsedGroups.value, [name]: !open };
}

function handleFieldUpdate(payload: { nodeId: string; patch: Record<string, unknown> }): void {
  if (!props.node || props.readOnly) return;
  emit('update-parameters', payload);
}
</script>

<template>
  <section
    class="cv-panel-surface cv-mac-form-scope flex h-full min-w-0 flex-col overflow-hidden rounded-xl border border-border bg-surface"
    data-testid="property-inspector-panel"
  >
    <!-- Panel Header -->
    <div class="flex h-10 shrink-0 items-center justify-between gap-2 border-b border-[var(--cv-hairline)] bg-transparent px-3.5">
      <div class="flex items-center gap-2 min-w-0">
        <SlidersHorizontal class="size-3.5 shrink-0 text-action" />
        <span class="text-[13px] font-semibold text-fg">属性检查器</span>
        <span
          v-if="readOnly"
          class="rounded-full border-0 bg-info-soft px-2 py-0.5 text-[11px] font-medium text-info-soft-fg"
          data-testid="property-readonly-badge"
        >
          只读
        </span>
      </div>
      <span v-if="node" class="truncate font-mono text-[10.5px] text-fg-subtle/60 max-w-28" :title="node.id">
        #{{ node.id.slice(0, 8) }}
      </span>
    </div>

    <!-- Empty State -->
    <div v-if="!node" class="flex flex-1 flex-col items-center justify-center pb-12 px-5 text-center">
      <svg viewBox="0 0 56 56" class="size-14 text-fg-subtle/75" fill="none" aria-hidden="true">
        <circle cx="28" cy="28" r="21" stroke="currentColor" stroke-width="1" stroke-dasharray="3 3" opacity="0.55" />
        <circle cx="28" cy="28" r="12" stroke="currentColor" stroke-width="1.15" opacity="0.8" />
        <path d="M28 3v8M28 45v8M3 28h8M45 28h8" stroke="currentColor" stroke-width="1.15" stroke-linecap="round" opacity="0.7" />
        <path d="M11 17V11h6M45 17V11h-6M11 39v6h6M45 39v6h-6" stroke="currentColor" stroke-width="1.1" stroke-linecap="round" stroke-linejoin="round" opacity="0.45" />
        <circle cx="28" cy="28" r="2.2" fill="var(--cv-action)" opacity="0.9" />
      </svg>
      <div class="mt-3 text-[14px] font-semibold text-fg">未选择算子</div>
      <p class="mt-1.5 max-w-[230px] text-[12.5px] leading-relaxed text-fg-subtle">
        点击画布中的算子节点编辑参数，或按
        <kbd class="mx-0.5 inline-flex items-center rounded-md border border-border/80 bg-surface px-1.5 py-0.5 font-mono text-[11px] font-medium text-fg-muted shadow-[0_1px_0_rgba(0,0,0,0.08)] dark:shadow-[0_1px_0_rgba(0,0,0,0.45)]">Ctrl+K</kbd>
        快速添加
      </p>
    </div>

    <!-- Property Form -->
    <div v-else class="flex-1 min-h-0 overflow-y-auto px-4 py-3.5">
      <!-- Unified Operator Identity Header (borderless hairline section, zero box-in-box) -->
      <div class="mb-4 flex items-center gap-3 border-b border-[var(--cv-hairline)] pb-3.5">
        <OperatorIcon
          :type="node.type"
          :category="metadata?.category"
          size="lg"
          badged
        />
        <div class="min-w-0 flex-1">
          <div class="flex items-center gap-1.5">
            <h4 class="truncate text-[15px] font-semibold text-fg" :title="nodeDisplayName">{{ nodeDisplayName }}</h4>
          </div>
          <div class="mt-0.5 truncate font-mono text-xs text-fg-muted" :title="typeDisplayLabel">{{ typeDisplayLabel }}</div>
        </div>
      </div>

      <!-- Reserved ROI Editor Slot -->
      <slot name="roi-editor" :node="node" :metadata="metadata" :read-only="readOnly" />

      <!-- Parameters Section -->
      <div class="space-y-3.5">
        <div class="flex items-center justify-between gap-2">
          <span class="text-[13px] font-semibold text-fg">参数配置</span>
          <span class="font-mono text-xs tabular-nums text-fg-subtle">
            {{ paramFilter.trim() ? `${visibleParamCount} / ${totalVisibleParamCount}` : `${totalVisibleParamCount} 项` }}
          </span>
        </div>

        <!-- Quick Parameter Filter (appears for complex operators with >= 6 params) -->
        <div v-if="totalVisibleParamCount >= 6" class="relative">
          <Search class="pointer-events-none absolute top-1/2 left-2.5 size-3.5 -translate-y-1/2 text-fg-subtle" />
          <input
            v-model="paramFilter"
            type="text"
            placeholder="筛选参数名或说明..."
            data-testid="param-filter-input"
            class="h-8 w-full rounded-[10px] border border-transparent bg-toolbar pl-8 pr-7 text-xs text-fg placeholder:text-fg-subtle hover:bg-surface-2/80 focus:border-action focus:bg-surface focus:outline-none focus:ring-2 focus:ring-action/18 transition-colors"
          />
          <button
            v-if="paramFilter"
            type="button"
            aria-label="清空参数筛选"
            class="absolute top-1/2 right-1.5 -translate-y-1/2 inline-flex size-5 items-center justify-center rounded-full text-fg-subtle hover:bg-surface-2 hover:text-fg cursor-pointer"
            @click="paramFilter = ''"
          >
            <X class="size-3.5" />
          </button>
        </div>

        <slot name="parameter-actions" :node="node" :metadata="metadata" :read-only="readOnly" />

        <div v-if="totalVisibleParamCount === 0" class="py-6 text-center text-[13px] text-fg-subtle">
          该算子无需要配置的参数
        </div>

        <div v-else-if="visibleParamCount === 0" class="py-6 text-center text-[13px] text-fg-subtle">
          没有匹配「{{ paramFilter }}」的参数
        </div>

        <template v-else-if="paramGroups.length === 1">
          <ParameterFieldControl
            v-for="param in paramGroups[0]!.params"
            :key="param.name"
            :project-id="projectId"
            :node="node"
            :param="param"
            :all-params="normalizedParams"
            :global-variables="globalVariables"
            :read-only="readOnly"
            @update-parameters="handleFieldUpdate"
            @bind-global-variable="(p) => emit('bind-global-variable', p)"
            @unbind-global-variable="(p) => emit('unbind-global-variable', p)"
            @create-bind-global-variable="(p) => emit('create-bind-global-variable', p)"
            @open-global-variables="(id) => emit('open-global-variables', id)"
          />
        </template>

        <div v-else class="divide-y divide-[var(--cv-hairline)] border-t border-[var(--cv-hairline)]">
          <CollapsibleRoot
            v-for="group in paramGroups"
            :key="group.name"
            :open="isGroupOpen(group.name)"
            class="py-1"
            :data-param-group="group.name"
            @update:open="(open) => setGroupOpen(group.name, open)"
          >
            <CollapsibleTrigger
              class="flex w-full items-center justify-between gap-2 rounded-md px-1.5 py-2 text-left text-[13px] font-semibold text-fg hover:bg-surface-2/70 transition-colors cursor-pointer"
            >
              <span class="flex items-center gap-1.5 min-w-0">
                <ChevronDown
                  class="size-3.5 shrink-0 text-fg-subtle transition-transform duration-150"
                  :class="!isGroupOpen(group.name) && '-rotate-90'"
                />
                <span class="truncate">{{ group.name }}</span>
              </span>
              <span class="font-mono text-xs font-normal tabular-nums text-fg-subtle">
                {{ group.params.length }}
              </span>
            </CollapsibleTrigger>
            <CollapsibleContent class="space-y-3.5 px-1.5 pt-2 pb-3">
              <ParameterFieldControl
                v-for="param in group.params"
                :key="param.name"
                :project-id="projectId"
                :node="node"
                :param="param"
                :all-params="normalizedParams"
                :global-variables="globalVariables"
                :read-only="readOnly"
                @update-parameters="handleFieldUpdate"
                @bind-global-variable="(p) => emit('bind-global-variable', p)"
                @unbind-global-variable="(p) => emit('unbind-global-variable', p)"
                @create-bind-global-variable="(p) => emit('create-bind-global-variable', p)"
                @open-global-variables="(id) => emit('open-global-variables', id)"
              />
            </CollapsibleContent>
          </CollapsibleRoot>
        </div>
      </div>
    </div>
  </section>
</template>
