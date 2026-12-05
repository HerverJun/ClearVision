<script setup lang="ts">
import { onMounted, onUnmounted, ref, useId, watch } from 'vue';
import { Minus, Plus, Maximize2 } from 'lucide-vue-next';
import {
  createHostedFlowCanvasAdapter,
  type HostedFlowCanvasAdapter,
} from '@legacy/core/canvas/flowCanvasAdapter.js';
import { buildOperatorNodeConfig } from '@legacy/shared/operatorVisuals.js';
import { OPERATOR_DRAG_MIME, screenClientPointToWorld } from '@/lib/canvasCoords';
import { pushToast } from '@/lib/toast';
import type { FlowOperatorNode, OperatorMetadata, ProjectFlowData } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    flow: ProjectFlowData | null;
    operatorMap: Map<string, OperatorMetadata>;
    globalVariables?: Record<string, unknown> | null;
    readOnly?: boolean;
  }>(),
  {
    globalVariables: null,
    readOnly: false,
  }
);

const emit = defineEmits<{
  'selection-change': [node: FlowOperatorNode | null];
  'structure-change': [flowRevision: number];
  'run-node': [nodeId: string];
  'operator-dropped': [operator: OperatorMetadata];
}>();

const rawId = useId();
const canvasId = `studio-flow-canvas-${rawId.replace(/[^a-zA-Z0-9_-]/g, '')}`;
const hostRef = ref<HTMLElement | null>(null);
const canvasRef = ref<HTMLCanvasElement | null>(null);
const zoomPercent = ref(100);
const isDragOver = ref(false);

let adapter: HostedFlowCanvasAdapter | null = null;
let unsubscribeSelection: (() => void) | null = null;
let unsubscribeStructure: (() => void) | null = null;
let unsubscribeViewState: (() => void) | null = null;
let hydratingFlow = false;

function toPlainData<T>(value: T): T {
  if (value === null || value === undefined || typeof value !== 'object') {
    return value;
  }
  return JSON.parse(JSON.stringify(value)) as T;
}

function syncZoomBadge(): void {
  const scale = adapter?.raw.scale ?? 1;
  zoomPercent.value = Math.round(scale * 100);
}

function handleThemeChanged(): void {
  adapter?.raw.refreshThemePalette({ invalidate: true });
}

function applyZoom(targetScale: number): void {
  if (!adapter) return;
  const clamped = Math.max(0.25, Math.min(2.5, targetScale));
  const rect = hostRef.value?.getBoundingClientRect();
  const viewW = Math.max(rect?.width ?? 800, 120);
  const viewH = Math.max(rect?.height ?? 500, 120);
  const prevScale = adapter.raw.scale || 1;
  const centerWorldX = adapter.raw.offset.x + viewW / (2 * prevScale);
  const centerWorldY = adapter.raw.offset.y + viewH / (2 * prevScale);

  adapter.raw.scale = clamped;
  adapter.raw.offset.x = centerWorldX - viewW / (2 * clamped);
  adapter.raw.offset.y = centerWorldY - viewH / (2 * clamped);
  adapter.raw.notifyViewStateChanged?.();
  adapter.raw.invalidate?.();
  syncZoomBadge();
}

function zoomIn(): void {
  applyZoom((adapter?.raw.scale ?? 1) * 1.15);
}

function zoomOut(): void {
  applyZoom((adapter?.raw.scale ?? 1) / 1.15);
}

function resetZoom(): void {
  applyZoom(1);
}

function setViewportTransform(scale: number, offset: { x: number; y: number }): void {
  if (!adapter) return;
  adapter.raw.scale = scale;
  adapter.raw.offset.x = offset.x;
  adapter.raw.offset.y = offset.y;
  adapter.raw.notifyViewStateChanged?.();
  adapter.raw.invalidate?.();
  syncZoomBadge();
}

function fitToView(): void {
  if (!adapter) return;
  adapter.resize();
  const bounds = adapter.raw.getNodesBounds?.();
  if (!bounds) {
    adapter.raw.scale = 1;
    adapter.raw.offset.x = 0;
    adapter.raw.offset.y = 0;
    adapter.raw.notifyViewStateChanged?.();
    adapter.raw.invalidate?.();
    syncZoomBadge();
    return;
  }

  const rect = hostRef.value?.getBoundingClientRect();
  const viewW = Math.max(rect?.width ?? 800, 120);
  const viewH = Math.max(rect?.height ?? 500, 120);
  const padding = 64;
  const availW = Math.max(viewW - padding * 2, 100);
  const availH = Math.max(viewH - padding * 2, 100);
  const rawScale = Math.min(
    availW / Math.max(bounds.width, 1),
    availH / Math.max(bounds.height, 1)
  );
  const nextScale = Math.max(0.45, Math.min(1.1, rawScale));
  const centerX = bounds.minX + bounds.width / 2;
  const centerY = bounds.minY + bounds.height / 2;

  adapter.raw.scale = nextScale;
  adapter.raw.offset.x = centerX - viewW / (2 * nextScale);
  adapter.raw.offset.y = centerY - viewH / (2 * nextScale);
  adapter.raw.notifyViewStateChanged?.();
  adapter.raw.invalidate?.();
  syncZoomBadge();
}

function setDecisionConfiguration(config: Record<string, unknown> | null): void {
  if (!adapter) return;
  adapter.raw.decisionConfiguration = config ? toPlainData(config) : null;
  adapter.raw.invalidate?.();
}

function setGlobalVariableSchema(schema: Record<string, unknown> | null): void {
  if (!adapter) return;
  adapter.raw.setGlobalVariableSchema?.(schema ? toPlainData(schema) : null);
}

function syncFlowIntoCanvas(flow: ProjectFlowData | null): void {
  if (!adapter) return;
  hydratingFlow = true;
  try {
    if (flow) {
      adapter.replaceFlow(toPlainData(flow));
      fitToView();
    } else {
      adapter.replaceFlow({ operators: [], connections: [] });
      syncZoomBadge();
    }
    setGlobalVariableSchema(props.globalVariables ?? null);
    const snapshot = adapter.getSnapshot();
    emit('selection-change', (snapshot.selectedNode as FlowOperatorNode | null) ?? null);
  } finally {
    hydratingFlow = false;
  }
}

onMounted(() => {
  adapter = createHostedFlowCanvasAdapter(canvasId, {
    canvasOptions: {
      readOnly: props.readOnly,
      onToast: (message, tone) => pushToast(message, tone ?? 'info'),
      onRunNode: (node) => {
        if (props.readOnly) return;
        const nodeId = String(node?.id ?? '');
        if (nodeId) emit('run-node', nodeId);
      },
      getOperatorMetadata: (type) => {
        const meta = props.operatorMap.get(type);
        return meta ? toPlainData(meta) : undefined;
      },
      onShowNodeHelp: ({ content }) => {
        pushToast(content.replace(/\n/g, ' · '), 'info', 6000);
      },
    },
  });

  unsubscribeSelection = adapter.subscribeSelection(() => {
    if (!adapter) return;
    const snapshot = adapter.getSnapshot();
    emit('selection-change', (snapshot.selectedNode as FlowOperatorNode | null) ?? null);
  });

  unsubscribeStructure = adapter.subscribeStructureState((state) => {
    const reason = (state as { reason?: string } | undefined)?.reason;
    if (reason === 'initial' || hydratingFlow || props.readOnly || !adapter) return;
    emit('structure-change', adapter.getRevision());
  });

  unsubscribeViewState =
    adapter.raw.subscribeViewState?.((state) => {
      if (state && typeof state.scale === 'number') {
        zoomPercent.value = Math.round(state.scale * 100);
      }
    }) ?? null;

  window.addEventListener('cv:theme-changed', handleThemeChanged);
  adapter.raw.refreshThemePalette({ invalidate: true });
  syncFlowIntoCanvas(props.flow);
});

watch(
  () => props.flow,
  (nextFlow) => {
    syncFlowIntoCanvas(nextFlow);
  }
);

watch(
  () => props.globalVariables,
  (nextSchema) => {
    setGlobalVariableSchema(nextSchema ?? null);
  }
);

watch(
  () => props.readOnly,
  (nextReadOnly) => {
    adapter?.raw.setReadOnly?.(Boolean(nextReadOnly));
    if (nextReadOnly) {
      isDragOver.value = false;
    }
  }
);

onUnmounted(() => {
  window.removeEventListener('cv:theme-changed', handleThemeChanged);
  unsubscribeSelection?.();
  unsubscribeSelection = null;
  unsubscribeStructure?.();
  unsubscribeStructure = null;
  unsubscribeViewState?.();
  unsubscribeViewState = null;
  adapter?.dispose();
  adapter = null;
});

function serializeFlow(): ProjectFlowData | null {
  if (!adapter) return null;
  return adapter.serialize() as unknown as ProjectFlowData;
}

function patchNodeParameters(
  nodeId: string,
  patch: Record<string, unknown>,
  parameterDefinitions?: Record<string, unknown>[]
): boolean {
  if (!adapter || props.readOnly) return false;
  const result = adapter.patchNodeParameters(nodeId, toPlainData(patch), {
    allowCreateParameters: true,
    parameterDefinitions: parameterDefinitions ? toPlainData(parameterDefinitions) : undefined,
  });
  if (result.updated) {
    const snapshot = adapter.getSnapshot();
    emit('selection-change', (snapshot.selectedNode as FlowOperatorNode | null) ?? null);
    emit('structure-change', adapter.getRevision());
  }
  return result.updated;
}

function addOperatorAt(
  operator: OperatorMetadata,
  worldX: number,
  worldY: number
): FlowOperatorNode | null {
  if (!adapter || props.readOnly) return null;
  const plainOperator = toPlainData(operator) as Record<string, unknown>;
  const config = buildOperatorNodeConfig(operator.type, plainOperator);
  const created = adapter.addNode(operator.type, worldX, worldY, config) as FlowOperatorNode;
  if (created?.id) {
    adapter.selectNode(created.id);
    emit('structure-change', adapter.getRevision());
  }
  return created;
}

function addOperator(operator: OperatorMetadata): FlowOperatorNode | null {
  if (!adapter || props.readOnly) return null;
  const viewState = adapter.getViewState();
  const rect = hostRef.value?.getBoundingClientRect();
  const width = rect?.width || 800;
  const height = rect?.height || 500;
  let worldX = Math.round(viewState.offset.x + width / (2 * viewState.scale) - 70);
  let worldY = Math.round(viewState.offset.y + height / (2 * viewState.scale) - 36);
  const existing = (adapter.serialize()?.operators ?? []) as Array<{ x?: number; y?: number }>;
  for (let attempt = 0; attempt < 12; attempt += 1) {
    const overlaps = existing.some(
      (node) => Math.abs((node.x ?? 0) - worldX) < 160 && Math.abs((node.y ?? 0) - worldY) < 100
    );
    if (!overlaps) break;
    worldY += 130;
  }
  return addOperatorAt(operator, worldX, worldY);
}

function handleDragOver(event: DragEvent): void {
  if (props.readOnly) return;
  const types = event.dataTransfer?.types ? Array.from(event.dataTransfer.types) : [];
  if (types.includes(OPERATOR_DRAG_MIME) || types.includes('text/plain')) {
    event.preventDefault();
    if (event.dataTransfer) {
      event.dataTransfer.dropEffect = 'copy';
    }
    isDragOver.value = true;
  }
}

function handleDragLeave(event: DragEvent): void {
  const related = event.relatedTarget as Node | null;
  if (related && hostRef.value?.contains(related)) return;
  isDragOver.value = false;
}

function handleDrop(event: DragEvent): void {
  isDragOver.value = false;
  if (props.readOnly || !adapter || !event.dataTransfer) return;

  const rawJson = event.dataTransfer.getData(OPERATOR_DRAG_MIME);
  const rawType = event.dataTransfer.getData('text/plain');
  let operator: OperatorMetadata | undefined;
  if (rawJson) {
    try {
      operator = JSON.parse(rawJson) as OperatorMetadata;
    } catch {
      operator = undefined;
    }
  }
  if (!operator && rawType) {
    operator = props.operatorMap.get(rawType.trim());
  }
  if (!operator) return;

  event.preventDefault();
  const rect = (canvasRef.value ?? hostRef.value)?.getBoundingClientRect() ?? { left: 0, top: 0 };
  const viewState = adapter.getViewState();
  const world = screenClientPointToWorld(
    event.clientX,
    event.clientY,
    rect,
    viewState.offset,
    viewState.scale,
    { width: 70, height: 36 }
  );
  const created = addOperatorAt(operator, world.x, world.y);
  if (created) {
    emit('operator-dropped', operator);
  }
}

function selectNode(nodeId: string | null): boolean {
  return adapter?.selectNode(nodeId) ?? false;
}

function resizeCanvas(): void {
  adapter?.resize();
}

function getViewState() {
  return adapter?.getViewState() ?? null;
}

defineExpose({
  serializeFlow,
  patchNodeParameters,
  addOperator,
  addOperatorAt,
  selectNode,
  setDecisionConfiguration,
  setGlobalVariableSchema,
  fitToView,
  resizeCanvas,
  setViewportTransform,
  getViewState,
});
</script>

<template>
  <div
    ref="hostRef"
    class="cv-flow-canvas-surface relative h-full w-full overflow-hidden rounded-lg border transition-shadow duration-100"
    :class="isDragOver && 'ring-2 ring-info/70'"
    data-testid="flow-canvas-host"
    @dragover="handleDragOver"
    @dragleave="handleDragLeave"
    @drop="handleDrop"
  >
    <canvas ref="canvasRef" :id="canvasId" class="block h-full w-full" />

    <!-- Subtle Read-Only Badge (top-left, clear of minimap & zoom pill) -->
    <div
      v-if="readOnly"
      class="pointer-events-none absolute top-3 left-3 z-20 inline-flex items-center gap-1.5 rounded-full border border-info/35 bg-surface/95 px-2.5 py-1 text-[11px] font-medium text-info-soft-fg cv-shadow-card backdrop-blur-xs"
      data-testid="canvas-readonly-badge"
    >
      <span class="size-1.5 rounded-full bg-info" />
      <span>只读浏览模式</span>
    </div>

    <!-- Bottom-Left Floating Zoom Control Pill (Deliberately separated from bottom-right native FlowCanvas minimap) -->
    <div
      class="absolute left-3.5 bottom-3.5 z-[110] inline-flex items-center gap-0.5 rounded-lg border border-border bg-surface/95 p-1 backdrop-blur-xs cv-shadow-float"
      data-testid="canvas-zoom-controls"
    >
      <button
        type="button"
        title="缩小视图"
        class="inline-flex size-6.5 items-center justify-center rounded-md text-fg-muted hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
        @click="zoomOut"
      >
        <Minus class="size-3.5" />
      </button>
      <button
        type="button"
        title="重置为 100%"
        class="inline-flex h-6.5 min-w-12 items-center justify-center rounded-md px-1.5 font-mono text-[11px] font-medium tabular-nums text-fg hover:bg-surface-2 transition-colors cursor-pointer"
        data-testid="canvas-zoom-value"
        @click="resetZoom"
      >
        {{ zoomPercent }}%
      </button>
      <button
        type="button"
        title="放大视图"
        class="inline-flex size-6.5 items-center justify-center rounded-md text-fg-muted hover:bg-surface-2 hover:text-fg transition-colors cursor-pointer"
        @click="zoomIn"
      >
        <Plus class="size-3.5" />
      </button>
      <span class="mx-0.5 h-4 w-px bg-border" aria-hidden="true" />
      <button
        type="button"
        title="适应视口"
        class="inline-flex size-6.5 items-center justify-center rounded-md text-fg-muted hover:bg-action-soft hover:text-action transition-colors cursor-pointer"
        @click="fitToView"
      >
        <Maximize2 class="size-3.5" />
      </button>
    </div>
  </div>
</template>
