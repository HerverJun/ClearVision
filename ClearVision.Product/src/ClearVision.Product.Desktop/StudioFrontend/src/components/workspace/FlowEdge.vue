<script setup lang="ts">
import { computed, inject, ref } from 'vue';
import { BaseEdge, EdgeLabelRenderer, getBezierPath, type EdgeProps } from '@vue-flow/core';
import { AlertTriangle, X } from 'lucide-vue-next';
import {
  STUDIO_CANVAS_OVERLAY_KEY,
  type FlowEdgeData,
  type StudioCanvasOverlayContext,
} from '@/lib/flowGraphBridge';

const props = defineProps<EdgeProps<FlowEdgeData>>();

const overlay = inject<StudioCanvasOverlayContext | null>(STUDIO_CANVAS_OVERLAY_KEY, null);
const hovered = ref(false);

const pathData = computed(() =>
  getBezierPath({
    sourceX: props.sourceX,
    sourceY: props.sourceY,
    sourcePosition: props.sourcePosition,
    targetX: props.targetX,
    targetY: props.targetY,
    targetPosition: props.targetPosition,
    curvature: 0.28,
  })
);

const edgePath = computed(() => pathData.value[0]);
const labelX = computed(() => pathData.value[1]);
const labelY = computed(() => pathData.value[2]);

const isIncompatible = computed(() => props.data?.isCompatible === false);
const isReadOnly = computed(() => Boolean(overlay?.readOnly.value));
const isFlowing = computed(() => {
  if (isIncompatible.value) return false;
  const statuses = overlay?.nodeRuntimeStatuses.value;
  if (!statuses) return false;
  return (
    statuses.get(props.source)?.state === 'running' ||
    statuses.get(props.target)?.state === 'running'
  );
});
const isActive = computed(() => Boolean(props.selected) || hovered.value);
const activeHoveredNodeId = computed(() =>
  overlay?.activeConnection.value ? null : (overlay?.hoveredNodeId.value ?? null)
);
const isDirectToHoveredNode = computed(
  () =>
    activeHoveredNodeId.value !== null &&
    (props.source === activeHoveredNodeId.value || props.target === activeHoveredNodeId.value)
);
const isDimmedByNodeHover = computed(
  () =>
    activeHoveredNodeId.value !== null &&
    !isDirectToHoveredNode.value &&
    !isActive.value &&
    !isIncompatible.value
);
const edgeTraceState = computed<'direct' | 'dimmed' | 'normal'>(() =>
  isDirectToHoveredNode.value ? 'direct' : isDimmedByNodeHover.value ? 'dimmed' : 'normal'
);

const computedEdgeStyle = computed(() => {
  const base = (props.style ?? {}) as Record<string, unknown>;
  const baseStroke = typeof base.stroke === 'string' ? base.stroke : 'var(--cv-port-neutral, #748294)';
  const stroke = isIncompatible.value
    ? 'var(--cv-ng)'
    : isActive.value
      ? 'var(--cv-action)'
      : baseStroke;
  const strokeWidth = isDirectToHoveredNode.value ? 2.8 : isActive.value ? 2.6 : 2;

  return {
    ...base,
    stroke,
    strokeWidth,
    ...(isIncompatible.value ? { strokeDasharray: '6 4' } : {}),
  };
});

function handleDeleteEdge(): void {
  if (isReadOnly.value) return;
  overlay?.onDeleteEdge(props.id);
}
</script>

<template>
  <g
    class="cv-studio-edge-group"
    :data-edge-trace="edgeTraceState"
    :style="{ opacity: isDimmedByNodeHover ? 0.28 : 1 }"
    @mouseenter="hovered = true"
    @mouseleave="hovered = false"
  >
    <!-- 宽透明热区，让细贝塞尔线更易悬停与选中 -->
    <path
      :d="edgePath"
      fill="none"
      stroke="transparent"
      stroke-width="18"
      class="cursor-pointer"
    />

    <BaseEdge
      :id="id"
      :path="edgePath"
      :style="computedEdgeStyle"
    />

    <path
      v-if="isFlowing"
      :d="edgePath"
      fill="none"
      stroke="var(--cv-info)"
      stroke-width="2.6"
      stroke-linecap="round"
      class="cv-edge-flow-overlay"
      data-testid="flow-edge-active-stream"
    />
  </g>

  <EdgeLabelRenderer>
    <div
      v-if="(isActive && !isReadOnly) || isIncompatible"
      class="nodrag nopan pointer-events-auto absolute z-20 flex items-center gap-1"
      :style="{
        transform: `translate(-50%, -50%) translate(${labelX}px, ${labelY}px)`,
      }"
      @mouseenter="hovered = true"
      @mouseleave="hovered = false"
    >
      <span
        v-if="isIncompatible"
        class="inline-flex size-5 items-center justify-center rounded-full border border-ng/50 bg-surface text-ng cv-shadow-card"
        :title="data?.incompatibilityMessage || '端口类型不兼容'"
      >
        <AlertTriangle class="size-3" />
      </span>

      <button
        v-if="!isReadOnly && isActive"
        type="button"
        title="断开连线"
        aria-label="断开连线"
        :data-testid="`edge-delete-${id}`"
        class="inline-flex size-5 items-center justify-center rounded-full border border-border-strong bg-surface text-fg-muted hover:border-ng hover:bg-ng hover:text-white cv-shadow-card transition-colors cursor-pointer"
        @mousedown.stop
        @click.stop="handleDeleteEdge"
      >
        <X class="size-3" />
      </button>
    </div>
  </EdgeLabelRenderer>
</template>
