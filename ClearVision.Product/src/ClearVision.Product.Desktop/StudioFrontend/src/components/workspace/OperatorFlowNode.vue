<script setup lang="ts">
import { computed, inject } from 'vue';
import { Handle, Position, type NodeProps } from '@vue-flow/core';
import { ShieldCheck } from 'lucide-vue-next';
import {
  buildPortTooltipModel,
  getPortTypeColor,
} from '@/engine/core/canvas/portTypeCompatibility.mjs';
import OperatorIcon from '@/components/ui/OperatorIcon.vue';
import {
  STUDIO_CANVAS_OVERLAY_KEY,
  type FlowPortData,
  type NodeGlobalVarBadges,
  type OperatorNodeData,
  type StudioCanvasOverlayContext,
} from '@/lib/flowGraphBridge';

const props = defineProps<NodeProps<OperatorNodeData>>();

const overlay = inject<StudioCanvasOverlayContext | null>(STUDIO_CANVAS_OVERLAY_KEY, null);

const isDecisionSource = computed(
  () => overlay?.decisionSourceNodeId.value === props.id
);

const gvBadges = computed<NodeGlobalVarBadges | null>(
  () => overlay?.globalVarBadges.value.get(props.id) ?? null
);

const portRows = computed(() => {
  const inputs = props.data?.inputs ?? [];
  const outputs = props.data?.outputs ?? [];
  const count = Math.max(inputs.length, outputs.length);
  return Array.from({ length: count }, (_, idx) => ({
    idx,
    input: inputs[idx] ?? null,
    output: outputs[idx] ?? null,
  }));
});

function portColor(port: FlowPortData): string {
  return getPortTypeColor(port.dataType || port.type) || '#5ac8fa';
}

function portTitle(port: FlowPortData, direction: 'input' | 'output'): string {
  const model = buildPortTooltipModel(port as unknown as Record<string, unknown>, { direction });
  return model?.text || `${port.displayName || port.name} (${port.dataType || 'Any'})`;
}

function handleDoubleClick(): void {
  if (overlay && !overlay.readOnly.value) {
    overlay.onDoubleClickNode(props.id);
  }
}
</script>

<template>
  <div
    class="cv-vf-node group relative min-w-[208px] max-w-[248px] rounded-lg border bg-surface text-fg transition-[border-color,box-shadow,opacity] duration-100 select-none"
    :class="[
      selected
        ? 'border-action ring-2 ring-action/25 cv-shadow-float'
        : 'border-border-strong/85 hover:border-border-strong cv-shadow-card',
      data.disabled && 'opacity-60 border-dashed',
    ]"
    :data-testid="`flow-node-${id}`"
    :data-operator-type="data.operatorType"
    @dblclick.stop="handleDoubleClick"
  >
    <!-- 顶部算子分类色带 -->
    <div
      class="h-1 w-full rounded-t-[7px]"
      :style="{ backgroundColor: data.disabled ? 'var(--cv-fg-subtle)' : data.color }"
    />

    <!-- 标题栏 -->
    <header class="flex items-center gap-2 border-b border-border/75 px-2.5 py-2">
      <OperatorIcon
        :type="data.operatorType"
        :category="data.category"
        :icon-name="data.iconName"
        :icon-path="data.iconPath"
        :color="data.color"
        size="sm"
        badged
      />
      <div class="min-w-0 flex-1">
        <div class="truncate text-[13px] font-semibold leading-tight text-fg" :title="data.title">
          {{ data.title }}
        </div>
        <div class="truncate font-mono text-xs leading-tight text-fg-subtle">
          {{ data.operatorType }}
        </div>
      </div>

      <!-- 状态与语义角标 -->
      <div class="flex shrink-0 items-center gap-1">
        <span
          v-if="data.disabled"
          class="rounded border border-border bg-toolbar px-1.5 py-0.5 text-xs font-medium text-fg-muted"
          title="该算子已禁用，运行时将跳过"
        >
          禁用
        </span>
        <span
          v-if="isDecisionSource"
          class="inline-flex items-center gap-0.5 rounded border border-ok/35 bg-ok-soft px-1.5 py-0.5 text-xs font-semibold text-ok-soft-fg"
          title="当前流程最终判定来源算子"
        >
          <ShieldCheck class="size-3" />
          判定
        </span>
        <span
          v-if="gvBadges?.writes.length"
          class="rounded border border-info/35 bg-info-soft px-1 py-0.5 font-mono text-xs font-semibold text-info-soft-fg"
          :title="`写入全局变量：${gvBadges.writes.join('、')}`"
        >
          G↑{{ gvBadges.writes.length }}
        </span>
        <span
          v-if="gvBadges?.reads.length"
          class="rounded border border-warn/35 bg-warn-soft px-1 py-0.5 font-mono text-xs font-semibold text-warn-soft-fg"
          :title="`读取全局变量：${gvBadges.reads.join('、')}`"
        >
          G↓{{ gvBadges.reads.length }}
        </span>
      </div>
    </header>

    <!-- 端口行（左输入 Handle / 右输出 Handle） -->
    <div v-if="portRows.length > 0" class="py-1.5 space-y-0.5">
      <div
        v-for="row in portRows"
        :key="row.idx"
        class="relative flex min-h-[24px] items-center justify-between gap-3 px-2.5 text-xs"
      >
        <!-- 输入端口 -->
        <div class="relative flex min-w-0 items-center gap-1.5">
          <template v-if="row.input">
            <Handle
              :id="row.input.id"
              type="target"
              :position="Position.Left"
              class="cv-vf-handle"
              :style="{
                backgroundColor: portColor(row.input),
                left: '-16px',
              }"
              :title="portTitle(row.input, 'input')"
              :data-port-name="row.input.name"
            />
            <span
              class="truncate text-xs text-fg-muted"
              :title="portTitle(row.input, 'input')"
            >
              {{ row.input.displayName || row.input.name }}
              <span v-if="row.input.isRequired" class="text-ng">*</span>
            </span>
          </template>
        </div>

        <!-- 输出端口 -->
        <div class="relative flex min-w-0 items-center justify-end gap-1.5">
          <template v-if="row.output">
            <span
              class="truncate text-right text-xs text-fg-muted"
              :title="portTitle(row.output, 'output')"
            >
              {{ row.output.displayName || row.output.name }}
            </span>
            <Handle
              :id="row.output.id"
              type="source"
              :position="Position.Right"
              class="cv-vf-handle"
              :style="{
                backgroundColor: portColor(row.output),
                right: '-16px',
              }"
              :title="portTitle(row.output, 'output')"
              :data-port-name="row.output.name"
            />
          </template>
        </div>
      </div>
    </div>

    <div v-else class="px-3 py-2 text-center text-xs text-fg-subtle">
      无连接端口
    </div>
  </div>
</template>
