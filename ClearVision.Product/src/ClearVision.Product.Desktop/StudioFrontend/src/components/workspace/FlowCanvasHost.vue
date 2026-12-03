<script setup lang="ts">
import { onMounted, onUnmounted, ref, useId, watch } from 'vue';
import {
  createHostedFlowCanvasAdapter,
  type HostedFlowCanvasAdapter,
} from '@legacy/core/canvas/flowCanvasAdapter.js';
import { buildOperatorNodeConfig } from '@legacy/shared/operatorVisuals.js';
import { pushToast } from '@/lib/toast';
import type { FlowOperatorNode, OperatorMetadata, ProjectFlowData } from '@/types/studio';

const props = defineProps<{
  flow: ProjectFlowData | null;
  operatorMap: Map<string, OperatorMetadata>;
}>();

const emit = defineEmits<{
  'selection-change': [node: FlowOperatorNode | null];
  'structure-change': [flowRevision: number];
  'run-node': [nodeId: string];
}>();

const rawId = useId();
const canvasId = `studio-flow-canvas-${rawId.replace(/[^a-zA-Z0-9_-]/g, '')}`;
const hostRef = ref<HTMLElement | null>(null);

let adapter: HostedFlowCanvasAdapter | null = null;
let unsubscribeSelection: (() => void) | null = null;
let unsubscribeStructure: (() => void) | null = null;
let hydratingFlow = false;

function toPlainData<T>(value: T): T {
  if (value === null || value === undefined || typeof value !== 'object') {
    return value;
  }
  return JSON.parse(JSON.stringify(value)) as T;
}

function handleThemeChanged(): void {
  adapter?.raw.refreshThemePalette({ invalidate: true });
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
    }
    const snapshot = adapter.getSnapshot();
    emit('selection-change', (snapshot.selectedNode as FlowOperatorNode | null) ?? null);
  } finally {
    hydratingFlow = false;
  }
}

onMounted(() => {
  adapter = createHostedFlowCanvasAdapter(canvasId, {
    canvasOptions: {
      onToast: (message, tone) => pushToast(message, tone ?? 'info'),
      onRunNode: (node) => {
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

  unsubscribeStructure = adapter.subscribeStructureState(() => {
    if (hydratingFlow || !adapter) return;
    emit('structure-change', adapter.getRevision());
  });

  window.addEventListener('cv:theme-changed', handleThemeChanged);
  syncFlowIntoCanvas(props.flow);
});

watch(
  () => props.flow,
  (nextFlow) => {
    syncFlowIntoCanvas(nextFlow);
  }
);

onUnmounted(() => {
  window.removeEventListener('cv:theme-changed', handleThemeChanged);
  unsubscribeSelection?.();
  unsubscribeSelection = null;
  unsubscribeStructure?.();
  unsubscribeStructure = null;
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
  if (!adapter) return false;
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

function addOperator(operator: OperatorMetadata): FlowOperatorNode | null {
  if (!adapter) return null;
  const viewState = adapter.getViewState();
  const rect = hostRef.value?.getBoundingClientRect();
  const width = rect?.width || 800;
  const height = rect?.height || 500;
  const worldX = Math.round(viewState.offset.x + width / (2 * viewState.scale) - 70);
  const worldY = Math.round(viewState.offset.y + height / (2 * viewState.scale) - 40);
  const plainOperator = toPlainData(operator) as Record<string, unknown>;
  const config = buildOperatorNodeConfig(plainOperator);
  const created = adapter.addNode(operator.type, worldX, worldY, config) as FlowOperatorNode;
  if (created?.id) {
    adapter.selectNode(created.id);
    emit('structure-change', adapter.getRevision());
  }
  return created;
}

function selectNode(nodeId: string | null): boolean {
  return adapter?.selectNode(nodeId) ?? false;
}

function resizeCanvas(): void {
  adapter?.resize();
}

defineExpose({
  serializeFlow,
  patchNodeParameters,
  addOperator,
  selectNode,
  fitToView,
  resizeCanvas,
});
</script>

<template>
  <div ref="hostRef" class="relative h-full w-full overflow-hidden bg-bg">
    <canvas :id="canvasId" class="block h-full w-full" />
  </div>
</template>
