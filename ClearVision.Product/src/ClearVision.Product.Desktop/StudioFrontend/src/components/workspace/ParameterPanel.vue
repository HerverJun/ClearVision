<script setup lang="ts">
import { computed } from 'vue';
import { getOperatorTypeDisplayName } from '@legacy/shared/operatorDisplayNames.js';
import OperatorIcon from '@/components/ui/OperatorIcon.vue';
import ParameterFieldControl from '@/components/workspace/ParameterFieldControl.vue';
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
}>();

const normalizedParams = computed(() =>
  props.node ? buildNormalizedParameters(props.node, props.metadata, props.globalVariables) : []
);
const paramGroups = computed(() => groupNormalizedParameters(normalizedParams.value, true));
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

function handleFieldUpdate(payload: { nodeId: string; patch: Record<string, unknown> }): void {
  if (!props.node || props.readOnly) return;
  emit('update-parameters', payload);
}
</script>

<template>
  <section
    class="flex h-full min-w-0 flex-col overflow-hidden rounded-lg border border-border bg-surface"
    data-testid="property-inspector-panel"
  >
    <!-- Panel Header -->
    <div class="flex h-10 shrink-0 items-center justify-between gap-2 border-b border-border px-3.5">
      <div class="flex items-center gap-1.5 min-w-0">
        <span class="text-xs font-semibold text-fg">属性检查器</span>
        <span
          v-if="readOnly"
          class="rounded border border-info/30 bg-info-soft px-1.5 py-0.25 text-[10px] font-medium text-info-soft-fg"
          data-testid="property-readonly-badge"
        >
          只读
        </span>
      </div>
      <span v-if="node" class="truncate font-mono text-[10px] text-fg-subtle max-w-28" :title="node.id">
        {{ node.id.slice(0, 8) }}
      </span>
    </div>

    <!-- Empty State -->
    <div v-if="!node" class="flex flex-1 flex-col items-center justify-start pt-10 px-4 text-center">
      <div class="text-[11px] font-medium text-fg-muted">属性面板</div>
      <div class="mt-2 text-sm font-semibold text-fg">未选择算子</div>
      <p class="mt-6 text-xs italic text-fg-subtle">请在画布中选择一个算子</p>
    </div>

    <!-- Property Form -->
    <div v-else class="flex-1 min-h-0 overflow-y-auto px-3.5 py-3">
      <!-- Operator Identity Header -->
      <div class="mb-3.5 flex items-center gap-2.5 border-b border-border pb-3">
        <OperatorIcon
          :type="node.type"
          :category="metadata?.category"
          :icon-name="metadata?.iconName"
          :icon-path="node.iconPath || metadata?.iconPath"
          :color="node.color || metadata?.color"
          size="lg"
          badged
        />
        <div class="min-w-0 flex-1">
          <div class="text-[11px] font-medium text-fg-subtle">属性面板</div>
          <h4 class="truncate text-sm font-semibold text-fg" :title="nodeDisplayName">{{ nodeDisplayName }}</h4>
          <div class="truncate text-[11px] text-fg-muted" :title="typeDisplayLabel">{{ typeDisplayLabel }}</div>
        </div>
      </div>

      <!-- Basic Information -->
      <div class="mb-4 space-y-2 border-b border-border pb-3.5">
        <div class="text-xs font-semibold text-fg">基础信息</div>
        <div class="space-y-0.5">
          <div class="text-[11px] text-fg-subtle">当前算子</div>
          <div class="truncate text-xs text-fg" :title="nodeDisplayName">{{ nodeDisplayName }}</div>
        </div>
        <div class="space-y-0.5">
          <div class="text-[11px] text-fg-subtle">类型</div>
          <div class="truncate text-xs text-fg-muted" :title="typeDisplayLabel">{{ typeDisplayLabel }}</div>
        </div>
      </div>

      <!-- Reserved ROI Editor Slot -->
      <slot name="roi-editor" :node="node" :metadata="metadata" :read-only="readOnly" />

      <!-- Parameters Section -->
      <div class="space-y-3.5">
        <div class="flex items-center justify-between">
          <span class="text-xs font-semibold text-fg">参数</span>
          <span class="font-mono text-[10px] tabular-nums text-fg-subtle">{{ visibleParamCount }} 项</span>
        </div>

        <slot name="parameter-actions" :node="node" :metadata="metadata" :read-only="readOnly" />

        <div v-if="visibleParamCount === 0" class="py-4 text-center text-xs text-fg-subtle">
          该算子无需要配置的参数
        </div>

        <template v-else-if="paramGroups.length === 1">
          <ParameterFieldControl
            v-for="param in paramGroups[0]!.params"
            :key="param.name"
            :project-id="projectId"
            :node="node"
            :param="param"
            :all-params="normalizedParams"
            :read-only="readOnly"
            @update-parameters="handleFieldUpdate"
          />
        </template>

        <div v-else class="space-y-4">
          <div
            v-for="group in paramGroups"
            :key="group.name"
            class="space-y-3 border-t border-border pt-3 first:border-t-0 first:pt-0"
            :data-param-group="group.name"
          >
            <div class="flex items-center justify-between">
              <span class="text-[11px] font-semibold text-fg-muted">{{ group.name }}</span>
              <span class="font-mono text-[10px] tabular-nums text-fg-subtle">{{ group.params.length }}</span>
            </div>
            <ParameterFieldControl
              v-for="param in group.params"
              :key="param.name"
              :project-id="projectId"
              :node="node"
              :param="param"
              :all-params="normalizedParams"
              :read-only="readOnly"
              @update-parameters="handleFieldUpdate"
            />
          </div>
        </div>
      </div>
    </div>
  </section>
</template>
