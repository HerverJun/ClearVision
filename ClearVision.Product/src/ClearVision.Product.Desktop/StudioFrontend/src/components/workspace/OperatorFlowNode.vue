<script setup lang="ts">
import { computed, inject, onBeforeUnmount, ref, watch } from 'vue';
import { Handle, Position, type NodeProps } from '@vue-flow/core';
import {
  AlertCircle,
  ChevronDown,
  ChevronUp,
  Copy,
  HelpCircle,
  Loader2,
  Play,
  Power,
  ShieldCheck,
  Trash2,
} from 'lucide-vue-next';
import { buildPortTooltipModel } from '@/engine/core/canvas/portTypeCompatibility.mjs';
import {
  STUDIO_CANVAS_OVERLAY_KEY,
  type FlowPortData,
  type NodeGlobalVarBadges,
  type OperatorNodeData,
  type StudioCanvasOverlayContext,
} from '@/lib/flowGraphBridge';
import {
  buildNodeCompactSummary,
  getRefinedPortColor,
  resolveNodeVisualPreset,
  type NodeRuntimeStatus,
} from '@/lib/flowNodeVisuals';
import {
  isPortCompatibleWithActiveConnection,
  resolveNodeVisiblePorts,
} from '@/lib/flowPortVisibility';

const props = defineProps<NodeProps<OperatorNodeData>>();

const overlay = inject<StudioCanvasOverlayContext | null>(STUDIO_CANVAS_OVERLAY_KEY, null);

const isReadOnly = computed(() => Boolean(overlay?.readOnly.value));
const isDecisionSource = computed(() => overlay?.decisionSourceNodeId.value === props.id);
const gvBadges = computed<NodeGlobalVarBadges | null>(
  () => overlay?.globalVarBadges.value.get(props.id.toLowerCase()) ?? overlay?.globalVarBadges.value.get(props.id) ?? null
);
const runtimeStatus = computed<NodeRuntimeStatus | null>(
  () => overlay?.nodeRuntimeStatuses.value.get(props.id) ?? null
);
const connectedPorts = computed(() => overlay?.connectedPortIndex.value.get(props.id) ?? null);
const isExpanded = computed(() => Boolean(overlay?.expandedNodeIds.value.has(props.id)));
const activeConnection = computed(() => overlay?.activeConnection.value ?? null);

const visual = computed(() =>
  resolveNodeVisualPreset(props.data?.operatorType ?? '', props.data?.category)
);

const compactSummary = computed(() =>
  buildNodeCompactSummary(
    props.data?.operatorType ?? '',
    props.data?.category,
    props.data?.parameters
  )
);

const resolvedPorts = computed(() =>
  resolveNodeVisiblePorts(props.id, props.data, {
    connected: connectedPorts.value,
    expanded: isExpanded.value,
    activeConnection: activeConnection.value,
  })
);

const baselineCollapsedPorts = computed(() =>
  resolveNodeVisiblePorts(props.id, props.data, {
    connected: connectedPorts.value,
    expanded: false,
    activeConnection: null,
  })
);

const canToggleExpand = computed(
  () => baselineCollapsedPorts.value.totalHiddenCount > 0 || isExpanded.value
);

const portRows = computed(() => {
  const inputs = resolvedPorts.value.visibleInputs;
  const outputs = resolvedPorts.value.visibleOutputs;
  const count = Math.max(inputs.length, outputs.length);
  return Array.from({ length: count }, (_, idx) => ({
    idx,
    input: inputs[idx] ?? null,
    output: outputs[idx] ?? null,
  }));
});

const visiblePortSignature = computed(() => {
  const inSig = resolvedPorts.value.visibleInputs.map((p) => p.id).join(',');
  const outSig = resolvedPorts.value.visibleOutputs.map((p) => p.id).join(',');
  return `${inSig}|${outSig}`;
});

watch(
  visiblePortSignature,
  () => {
    overlay?.onRefreshNodeInternals(props.id);
  },
  { flush: 'post' }
);

function portColor(port: FlowPortData): string {
  return getRefinedPortColor(port.dataType || port.type);
}

function portTitle(port: FlowPortData, direction: 'input' | 'output'): string {
  const model = buildPortTooltipModel(port as unknown as Record<string, unknown>, { direction });
  return model?.text || `${port.displayName || port.name} (${port.dataType || 'Any'})`;
}

function isPortConnected(portId: string, direction: 'input' | 'output'): boolean {
  const set = direction === 'input' ? connectedPorts.value?.inputs : connectedPorts.value?.outputs;
  return Boolean(set?.has(portId));
}

function getPortConnectionState(
  port: FlowPortData,
  direction: 'input' | 'output'
): 'neutral' | 'compatible' | 'incompatible' {
  const active = activeConnection.value;
  if (!active) return 'neutral';
  if (active.nodeId === props.id) {
    return active.handleId === port.id ? 'compatible' : 'neutral';
  }
  const compatible = isPortCompatibleWithActiveConnection(
    props.id,
    props.data.operatorType,
    port,
    direction,
    active
  );
  return compatible ? 'compatible' : 'incompatible';
}

function formatDurationBadge(ms?: number | null): string {
  if (ms === null || ms === undefined || !Number.isFinite(ms)) return '';
  if (ms < 100) return `${ms.toFixed(1)}ms`;
  return `${Math.round(ms)}ms`;
}

const flashTone = ref<'ok' | 'ng' | null>(null);
let flashTimer: number | null = null;

function clearFlashTimer(): void {
  if (flashTimer !== null) {
    window.clearTimeout(flashTimer);
    flashTimer = null;
  }
}

watch(
  () => runtimeStatus.value?.state,
  (next, prev) => {
    clearFlashTimer();
    if (prev === 'running' && (next === 'success' || next === 'error')) {
      flashTone.value = next === 'success' ? 'ok' : 'ng';
      flashTimer = window.setTimeout(() => {
        flashTone.value = null;
        flashTimer = null;
      }, 420);
      return;
    }
    flashTone.value = null;
  }
);

onBeforeUnmount(clearFlashTimer);

function handleCardMouseDown(event: MouseEvent): void {
  const target = event.target instanceof Element ? event.target : null;
  if (
    target?.closest(
      '.vue-flow__handle, button, input, select, textarea, [data-testid="node-quick-toolbar"]'
    )
  ) {
    return;
  }
  overlay?.onSelectNodeIntent?.(props.id, event);
}

const cardStateClass = computed(() => {
  if (props.selected) {
    return 'border-action ring-2 ring-action/25 cv-shadow-float';
  }
  if (runtimeStatus.value?.state === 'running') {
    return 'border-info ring-2 ring-info/25 cv-shadow-float';
  }
  if (runtimeStatus.value?.state === 'error') {
    return 'border-ng/80 ring-1 ring-ng/25 cv-shadow-card';
  }
  return 'border-border-strong/75 hover:border-border-strong cv-shadow-card';
});
</script>

<template>
  <!-- Keep cv-vf-node class as mainline E2E smoke selector hook -->
  <div
    class="cv-vf-node group relative w-[212px] rounded-[10px] border bg-surface text-fg transition-[border-color,box-shadow,opacity] duration-150 select-none"
    :class="[
      cardStateClass,
      data.disabled && 'opacity-60 border-dashed',
      runtimeStatus?.state === 'running' && 'cv-node-running',
      flashTone === 'ok' && 'cv-node-flash-ok',
      flashTone === 'ng' && 'cv-node-flash-ng',
    ]"
    :data-testid="`flow-node-${id}`"
    :data-operator-type="data.operatorType"
    :data-expanded="isExpanded ? 'true' : 'false'"
    :data-runtime-state="runtimeStatus?.state ?? 'idle'"
    @mousedown.left="handleCardMouseDown"
    @dblclick.stop="overlay?.onRunNode(id)"
  >
    <!-- n8n 风格悬停/选中快捷操作浮条（底部留透明热区，防鼠标移动闪烁） -->
    <div
      class="nodrag nopan absolute -top-9 left-1/2 z-30 -translate-x-1/2 pb-2 transition-all duration-150"
      :class="
        selected
          ? 'opacity-100 translate-y-0 pointer-events-auto'
          : 'opacity-0 translate-y-0.5 pointer-events-none group-hover:opacity-100 group-hover:translate-y-0 group-hover:pointer-events-auto'
      "
      data-testid="node-quick-toolbar"
      @mousedown.stop
      @click.stop
    >
      <div class="inline-flex items-center gap-0.5 rounded-lg border border-border bg-surface/95 p-0.5 cv-shadow-float backdrop-blur-xs">
        <button
          v-if="!isReadOnly"
          type="button"
          title="单步预览运行"
          :data-testid="`node-action-run-${id}`"
          class="inline-flex size-6 items-center justify-center rounded-md text-ok hover:bg-ok-soft transition-colors cursor-pointer"
          @click="overlay?.onRunNode(id)"
        >
          <Play class="size-3.5" />
        </button>
        <button
          v-if="!isReadOnly"
          type="button"
          :title="data.disabled ? '启用算子' : '禁用算子'"
          :data-testid="`node-action-toggle-${id}`"
          class="inline-flex size-6 items-center justify-center rounded-md text-fg-muted hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
          @click="overlay?.onToggleDisabled(id)"
        >
          <Power class="size-3.5" />
        </button>
        <button
          v-if="!isReadOnly"
          type="button"
          title="创建副本 (Ctrl+D)"
          :data-testid="`node-action-duplicate-${id}`"
          class="inline-flex size-6 items-center justify-center rounded-md text-fg-muted hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
          @click="overlay?.onDuplicateNode(id)"
        >
          <Copy class="size-3.5" />
        </button>
        <button
          type="button"
          title="查看算子说明"
          :data-testid="`node-action-help-${id}`"
          class="inline-flex size-6 items-center justify-center rounded-md text-fg-muted hover:bg-surface-2 hover:text-info transition-colors cursor-pointer"
          @click="overlay?.onOpenHelp(id)"
        >
          <HelpCircle class="size-3.5" />
        </button>
        <button
          v-if="!isReadOnly && !data.systemNode"
          type="button"
          title="删除节点 (Del)"
          :data-testid="`node-action-delete-${id}`"
          class="inline-flex size-6 items-center justify-center rounded-md text-fg-muted hover:bg-ng-soft hover:text-ng transition-colors cursor-pointer"
          @click="overlay?.onDeleteNode(id)"
        >
          <Trash2 class="size-3.5" />
        </button>
      </div>
    </div>

    <!-- 节点头部：精致线性图标徽章 + 标题 + 摘要 + 运行状态 -->
    <header
      class="flex items-center gap-2 px-2.5 py-2"
      :class="(portRows.length > 0 || canToggleExpand) && 'border-b border-border/70'"
    >
      <span
        class="inline-flex size-7 shrink-0 items-center justify-center rounded-lg border"
        :style="{
          color: data.disabled ? 'var(--cv-fg-subtle)' : visual.accent,
          backgroundColor: data.disabled ? 'var(--cv-surface-2)' : visual.softBg,
          borderColor: data.disabled
            ? 'var(--cv-border)'
            : `color-mix(in srgb, ${visual.accent} 24%, transparent)`,
        }"
        aria-hidden="true"
      >
        <component :is="visual.icon" class="size-3.5 stroke-[1.9]" />
      </span>

      <div class="min-w-0 flex-1">
        <div
          class="truncate text-[13px] font-semibold leading-tight text-fg"
          :title="`${data.title} (${data.operatorType})`"
        >
          {{ data.title }}
        </div>
        <div
          class="mt-0.5 truncate text-[11px] leading-tight text-fg-muted"
          :title="`${compactSummary} · ${data.operatorType}`"
        >
          {{ compactSummary }}
        </div>
      </div>

      <!-- 状态灯 / 耗时 / 语义角标（双行错位避免挤压标题） -->
      <div class="flex shrink-0 flex-col items-end gap-1">
        <span
          v-if="runtimeStatus?.state === 'running'"
          class="inline-flex items-center gap-1 rounded-full border border-info/35 bg-info-soft px-1.5 py-0.5 text-[10px] font-medium leading-none text-info-soft-fg"
          data-testid="node-runtime-badge"
        >
          <Loader2 class="size-2.5 animate-spin" />
          运行
        </span>
        <span
          v-else-if="runtimeStatus?.state === 'success'"
          class="inline-flex items-center gap-1 rounded-full border border-ok/30 bg-ok-soft px-1.5 py-0.5 font-mono text-[10px] font-medium leading-none tabular-nums text-ok-soft-fg"
          data-testid="node-runtime-badge"
          :title="`最近预览成功${runtimeStatus.executionTimeMs !== undefined ? ` (${runtimeStatus.executionTimeMs}ms)` : ''}`"
        >
          <span class="size-1.5 rounded-full bg-ok" />
          {{ formatDurationBadge(runtimeStatus.executionTimeMs) || 'OK' }}
        </span>
        <span
          v-else-if="runtimeStatus?.state === 'error'"
          class="inline-flex items-center gap-0.5 rounded-full border border-ng/35 bg-ng-soft px-1.5 py-0.5 text-[10px] font-medium leading-none text-ng-soft-fg"
          data-testid="node-runtime-badge"
          :title="runtimeStatus.errorMessage || '节点预览失败'"
        >
          <AlertCircle class="size-2.5" />
          异常
        </span>

        <div
          v-if="data.disabled || isDecisionSource || gvBadges?.writes.length || gvBadges?.reads.length"
          class="flex items-center gap-1"
        >
          <span
            v-if="data.disabled"
            class="rounded-full border border-border bg-toolbar px-1.5 py-0.5 text-[10px] font-medium leading-none text-fg-muted"
            title="该算子已禁用，运行时将跳过"
          >
            禁用
          </span>
          <span
            v-else-if="isDecisionSource"
            class="inline-flex items-center gap-0.5 rounded-full border border-ok/35 bg-ok-soft px-1.5 py-0.5 text-[10px] font-semibold leading-none text-ok-soft-fg"
            title="当前流程最终判定来源算子"
          >
            <ShieldCheck class="size-2.5" />
            判定
          </span>
          <span
            v-if="gvBadges?.writes.length"
            class="rounded border border-info/30 bg-info-soft px-1 py-0.5 font-mono text-[10px] font-medium leading-none text-info-soft-fg"
            :title="`写入全局变量：${gvBadges.writes.join('、')}`"
          >
            G↑{{ gvBadges.writes.length }}
          </span>
          <span
            v-if="gvBadges?.reads.length"
            class="rounded border border-warn/30 bg-warn-soft px-1 py-0.5 font-mono text-[10px] font-medium leading-none text-warn-soft-fg"
            :title="`读取全局变量：${gvBadges.reads.join('、')}`"
          >
            G↓{{ gvBadges.reads.length }}
          </span>
        </div>
      </div>
    </header>

    <!-- 端口行区（Handle 精准锚定卡片左右边线） -->
    <div
      v-if="isExpanded && baselineCollapsedPorts.totalHiddenCount > 0"
      class="nodrag nopan flex items-center justify-between border-b border-border/55 bg-toolbar/55 px-2.5 py-1 text-[10.5px] text-fg-muted"
      @mousedown.stop
      @click.stop
    >
      <span>已展开全部端口 ({{ (data.inputs?.length ?? 0) + (data.outputs?.length ?? 0) }})</span>
      <button
        type="button"
        :data-testid="`node-ports-collapse-top-${id}`"
        class="inline-flex items-center gap-0.5 rounded px-1 py-0.25 font-medium text-fg-muted hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
        @click="overlay?.onToggleExpand(id)"
      >
        <ChevronUp class="size-3" />
        <span>收起</span>
      </button>
    </div>

    <div v-if="portRows.length > 0" class="py-1.5 space-y-0.5">
      <div
        v-for="row in portRows"
        :key="row.idx"
        class="relative flex h-6 items-center justify-between gap-2 px-3 text-xs"
      >
        <!-- 输入端口 -->
        <div
          class="flex min-w-0 flex-1 items-center gap-1"
          :class="
            row.input && getPortConnectionState(row.input, 'input') === 'incompatible' && 'opacity-35'
          "
        >
          <template v-if="row.input">
            <Handle
              :id="row.input.id"
              type="target"
              :position="Position.Left"
              class="cv-vf-handle"
              :class="[
                isPortConnected(row.input.id, 'input') && 'cv-vf-handle-connected',
                getPortConnectionState(row.input, 'input') === 'compatible' && 'cv-vf-handle-compatible',
                getPortConnectionState(row.input, 'input') === 'incompatible' && 'cv-vf-handle-incompatible',
              ]"
              :style="{
                '--cv-port-color': portColor(row.input),
                left: '-0.5px',
              }"
              :title="portTitle(row.input, 'input')"
              :data-port-name="row.input.name"
            />
            <span
              class="truncate text-[11.5px] leading-none transition-colors"
              :class="
                getPortConnectionState(row.input, 'input') === 'compatible'
                  ? 'font-semibold text-fg'
                  : 'font-medium text-fg/85'
              "
              :title="portTitle(row.input, 'input')"
            >
              {{ row.input.displayName || row.input.name }}
              <span v-if="row.input.isRequired" class="text-ng">*</span>
            </span>
          </template>
        </div>

        <!-- 输出端口 -->
        <div
          class="flex min-w-0 flex-1 items-center justify-end gap-1"
          :class="
            row.output && getPortConnectionState(row.output, 'output') === 'incompatible' && 'opacity-35'
          "
        >
          <template v-if="row.output">
            <span
              class="truncate text-right text-[11.5px] leading-none transition-colors"
              :class="
                getPortConnectionState(row.output, 'output') === 'compatible'
                  ? 'font-semibold text-fg'
                  : 'font-medium text-fg/85'
              "
              :title="portTitle(row.output, 'output')"
            >
              {{ row.output.displayName || row.output.name }}
            </span>
            <Handle
              :id="row.output.id"
              type="source"
              :position="Position.Right"
              class="cv-vf-handle"
              :class="[
                isPortConnected(row.output.id, 'output') && 'cv-vf-handle-connected',
                getPortConnectionState(row.output, 'output') === 'compatible' && 'cv-vf-handle-compatible',
                getPortConnectionState(row.output, 'output') === 'incompatible' && 'cv-vf-handle-incompatible',
              ]"
              :style="{
                '--cv-port-color': portColor(row.output),
                right: '-0.5px',
              }"
              :title="portTitle(row.output, 'output')"
              :data-port-name="row.output.name"
            />
          </template>
        </div>
      </div>
    </div>

    <div v-else class="px-3 py-2 text-center text-[11px] text-fg-subtle">
      无连接端口
    </div>

    <!-- 次级端口折叠/展开底栏（状态仅保留在前端内存，不污染工程文件） -->
    <div
      v-if="canToggleExpand"
      class="nodrag nopan border-t border-border/65 px-2 py-1"
      @mousedown.stop
      @click.stop
    >
      <button
        type="button"
        :data-testid="`node-ports-expand-${id}`"
        class="flex w-full items-center justify-center gap-1 rounded-md py-0.5 text-[11px] font-medium text-fg-muted hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
        @click="overlay?.onToggleExpand(id)"
      >
        <template v-if="isExpanded">
          <ChevronUp class="size-3" />
          <span>收起次级端口</span>
        </template>
        <template v-else-if="resolvedPorts.isTemporarilyRevealing">
          <ChevronDown class="size-3 text-action" />
          <span class="text-action">已临时展示兼容端口</span>
        </template>
        <template v-else>
          <ChevronDown class="size-3" />
          <span>更多端口 (+{{ resolvedPorts.totalHiddenCount }})</span>
        </template>
      </button>
    </div>
  </div>
</template>
