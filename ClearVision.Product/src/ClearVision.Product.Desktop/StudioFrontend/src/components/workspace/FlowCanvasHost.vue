<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, provide, ref, shallowRef, useId, watch } from 'vue';
import {
  VueFlow,
  useVueFlow,
  type Connection,
  type NodeMouseEvent,
  type OnConnectStartParams,
} from '@vue-flow/core';
import { Background } from '@vue-flow/background';
import { MiniMap } from '@vue-flow/minimap';
import OperatorFlowNode from '@/components/workspace/OperatorFlowNode.vue';
import FlowEdge from '@/components/workspace/FlowEdge.vue';
import FlowCanvasOverlayControls, { type CanvasContextMenuState } from '@/components/workspace/FlowCanvasOverlayControls.vue';
import {
  buildNodeHelpText, clampCanvasMenuPos, clonePlain, computeGlobalVarBadgeMap,
  deserializeFlowToGraph, extractFinalDecisionSourceNodeId, findIncompatibleFlowEdges,
  resolveCanonicalPortType, serializeGraphToFlow, STUDIO_CANVAS_OVERLAY_KEY, toFlowOperatorNode,
  type StudioFlowEdge, type StudioFlowNode,
} from '@/lib/flowGraphBridge';
import { resolveNodeVisualPreset, type NodeRuntimeStatus } from '@/lib/flowNodeVisuals';
import { buildConnectedPortIndex, type ActiveConnectionContext } from '@/lib/flowPortVisibility';
import { useFlowCanvasMutations } from '@/lib/useFlowCanvasMutations';
import { OPERATOR_DRAG_MIME, screenClientPointToWorld } from '@/lib/canvasCoords';
import { pushToast } from '@/lib/toast';
import type { FlowOperatorNode, OperatorMetadata, ProjectFlowData } from '@/types/studio';

const props = withDefaults(
  defineProps<{
    flow: ProjectFlowData | null;
    operatorMap: Map<string, OperatorMetadata>;
    globalVariables?: Record<string, unknown> | null;
    nodeRuntimeStatuses?: ReadonlyMap<string, NodeRuntimeStatus> | null;
    readOnly?: boolean;
  }>(),
  { globalVariables: null, nodeRuntimeStatuses: null, readOnly: false }
);

const emit = defineEmits<{
  'selection-change': [node: FlowOperatorNode | null];
  'structure-change': [flowRevision: number];
  'run-node': [nodeId: string];
  'operator-dropped': [operator: OperatorMetadata];
}>();

const flowId = `cv-flow-${useId().replace(/[^a-zA-Z0-9_-]/g, '')}`;
const hostRef = ref<HTMLElement | null>(null);
const canvasWidth = ref(0);
let hostResizeObserver: ResizeObserver | null = null;
const nodes = shallowRef<StudioFlowNode[]>([]);
const edges = shallowRef<StudioFlowEdge[]>([]);
const decisionConfig = ref<Record<string, unknown> | null>(null);
const globalVarSchema = ref<Record<string, unknown> | null>(props.globalVariables ?? null);

// 展开态仅保留在前端内存，绝不写入工程序列化 DTO
const expandedNodeIds = shallowRef<Set<string>>(new Set());
const activeConnection = shallowRef<ActiveConnectionContext | null>(null);

const selectedNodeId = ref<string | null>(null);
const rawHoveredNodeId = ref<string | null>(null);
const flowRevision = ref(0);
const zoomPercent = ref(100);
const isDragOver = ref(false);
const boxSelectMode = ref(false);
const showMinimap = ref(false);
let pendingInitialFit = false;

const nodeHelp = ref({ open: false, title: '', subtitle: '', content: '' });
const contextMenu = ref<CanvasContextMenuState>({ open: false, kind: 'pane', x: 0, y: 0, nodeId: null });

const vueFlow = useVueFlow(flowId);
const selectedEdgeId = computed(() => vueFlow.getSelectedEdges.value[0]?.id ?? null);
const hoveredNodeId = computed(() =>
  rawHoveredNodeId.value && nodes.value.some((n) => n.id === rawHoveredNodeId.value)
    ? rawHoveredNodeId.value
    : null
);
const decisionSourceNodeId = computed(() => extractFinalDecisionSourceNodeId(decisionConfig.value));
const globalVarBadges = computed(() => computeGlobalVarBadgeMap(globalVarSchema.value));
const incompatibleEdges = computed(() => findIncompatibleFlowEdges(nodes.value, edges.value));
const connectedPortIndex = computed(() => buildConnectedPortIndex(edges.value));
const readOnlyRef = computed(() => Boolean(props.readOnly));
const runtimeStatusMap = computed<ReadonlyMap<string, NodeRuntimeStatus>>(
  () => props.nodeRuntimeStatuses ?? new Map()
);
const contextNode = computed(() =>
  contextMenu.value.nodeId ? nodes.value.find((n) => n.id === contextMenu.value.nodeId) ?? null : null
);

const closeContextMenu = () => { if (contextMenu.value.open) contextMenu.value = { ...contextMenu.value, open: false }; };
const syncZoomBadge = () => {
  const z = vueFlow.viewport.value.zoom;
  zoomPercent.value = Math.round((Number.isFinite(z) && z > 0 ? z : 1) * 100);
};
const markStructureChanged = () => { flowRevision.value += 1; emit('structure-change', flowRevision.value); };

function refreshNodeInternals(nodeIds: string | string[]): void {
  const list = Array.isArray(nodeIds) ? nodeIds : [nodeIds];
  if (list.length === 0) return;
  void nextTick(() => { vueFlow.updateNodeInternals(list); });
}

function emitSelection(nodeId: string | null): void {
  selectedNodeId.value = nodeId;
  const found = nodeId ? nodes.value.find((n) => n.id === nodeId) ?? null : null;
  emit('selection-change', toFlowOperatorNode(found));
}

function getSelectedNodeIds(): string[] {
  const fromVf = vueFlow.getSelectedNodes.value.map((n) => n.id);
  if (fromVf.length > 0) return fromVf;
  const marked = nodes.value.filter((n) => n.selected).map((n) => n.id);
  if (marked.length > 0) return marked;
  return selectedNodeId.value ? [selectedNodeId.value] : [];
}

function getViewState() {
  const vp = vueFlow.viewport.value;
  const scale = Number.isFinite(vp.zoom) && vp.zoom > 0 ? vp.zoom : 1;
  return {
    selectedNode: selectedNodeId.value,
    selectedConnection: selectedEdgeId.value,
    scale,
    offset: { x: Number.isFinite(vp.x) ? -vp.x / scale : 0, y: Number.isFinite(vp.y) ? -vp.y / scale : 0 },
    nodeCount: nodes.value.length,
    connectionCount: edges.value.length,
  };
}

function fitToView(): void {
  if (nodes.value.length === 0) {
    void vueFlow.setViewport({ x: 0, y: 0, zoom: 1 });
    zoomPercent.value = 100;
    return;
  }
  void vueFlow.fitView({ padding: 0.16, minZoom: 0.45, maxZoom: 1.1, duration: 150 });
  void nextTick(syncZoomBadge);
}

const mutations = useFlowCanvasMutations({
  nodes,
  edges,
  expandedNodeIds,
  selectedNodeId,
  readOnly: () => Boolean(props.readOnly),
  vueFlow,
  getSelectedNodeIds,
  getViewportInsertOrigin: () => {
    const viewState = getViewState();
    const rect = hostRef.value?.getBoundingClientRect();
    return {
      x: Math.round(viewState.offset.x + (rect?.width || 800) / (2 * viewState.scale) - 106),
      y: Math.round(viewState.offset.y + (rect?.height || 500) / (2 * viewState.scale) - 52),
    };
  },
  emitSelection,
  emitSelectedNodeUpdated: (node) => emit('selection-change', node),
  markStructureChanged,
  refreshNodeInternals,
  fitToView,
});

provide(STUDIO_CANVAS_OVERLAY_KEY, {
  decisionSourceNodeId,
  globalVarBadges,
  readOnly: readOnlyRef,
  connectedPortIndex,
  expandedNodeIds,
  activeConnection,
  hoveredNodeId,
  nodeRuntimeStatuses: runtimeStatusMap,
  onToggleExpand: mutations.toggleNodeExpanded,
  onRefreshNodeInternals: (nodeId: string) => refreshNodeInternals(nodeId),
  onSelectNodeIntent: handleNodePointerSelect,
  onRunNode: runNode,
  onToggleDisabled: (nodeId: string) => { mutations.toggleNodeDisabled(nodeId); },
  onDuplicateNode: (nodeId: string) => { mutations.duplicateNodeOrSelection(nodeId); },
  onDeleteNode: (nodeId: string) => { mutations.deleteNodeById(nodeId); },
  onOpenHelp: (nodeId: string) => { openNodeHelp(nodeId); },
  onDeleteEdge: (edgeId: string) => { mutations.deleteEdgeById(edgeId); },
});

function syncFlowIntoCanvas(flow: ProjectFlowData | null): void {
  closeContextMenu();
  mutations.clearHistory();
  activeConnection.value = null;
  rawHoveredNodeId.value = null;
  expandedNodeIds.value = new Set();

  if (flow) {
    const parsed = deserializeFlowToGraph(clonePlain(flow), props.operatorMap);
    nodes.value = parsed.nodes;
    edges.value = parsed.edges;
    decisionConfig.value = parsed.decisionConfiguration;
  } else {
    nodes.value = [];
    edges.value = [];
    decisionConfig.value = null;
  }
  globalVarSchema.value = props.globalVariables ? clonePlain(props.globalVariables) : null;
  emitSelection(null);
  pendingInitialFit = nodes.value.length > 0;
  void nextTick(() => {
    if (nodes.value.length > 0) fitToView();
    else {
      pendingInitialFit = false;
      void vueFlow.setViewport({ x: 0, y: 0, zoom: 1 });
      syncZoomBadge();
    }
  });
}

function handleNodesInitialized(): void {
  if (!pendingInitialFit || nodes.value.length === 0) return;
  pendingInitialFit = false;
  fitToView();
}

function selectEdge(edgeId: string): void {
  closeContextMenu();
  const graphEdge = vueFlow.findEdge(edgeId);
  if (graphEdge) {
    vueFlow.addSelectedEdges([graphEdge]);
  } else {
    nodes.value = nodes.value.map((n) => (n.selected ? { ...n, selected: false } : n));
    edges.value = edges.value.map((e) => ({ ...e, selected: e.id === edgeId }));
  }
  emitSelection(null);
  const diag = incompatibleEdges.value.find((d) => d.edgeId === edgeId);
  if (diag) pushToast(diag.message, 'warning', 4000);
}

function selectNode(nodeId: string | null): boolean {
  if (nodeId && !nodes.value.some((n) => n.id === nodeId)) return false;
  if (nodeId === null) {
    vueFlow.removeSelectedElements();
    if (nodes.value.some((n) => n.selected)) {
      nodes.value = nodes.value.map((n) => (n.selected ? { ...n, selected: false } : n));
    }
    emitSelection(null);
    return true;
  }

  const graphNode = vueFlow.findNode(nodeId);
  if (graphNode) {
    const currentSelected = vueFlow.getSelectedNodes.value;
    const alreadySoleSelected = currentSelected.length === 1 && currentSelected[0]?.id === nodeId;
    if (!alreadySoleSelected) {
      if (vueFlow.multiSelectionActive.value) {
        vueFlow.removeSelectedElements();
      }
      vueFlow.addSelectedNodes([graphNode]);
    }
  } else {
    nodes.value = nodes.value.map((n) => ({ ...n, selected: n.id === nodeId }));
    edges.value = edges.value.map((e) => ({ ...e, selected: false }));
  }
  emitSelection(nodeId);
  return true;
}

function handleNodePointerSelect(nodeId: string, event: MouseEvent): void {
  closeContextMenu();
  if (event.shiftKey || event.ctrlKey || event.metaKey) return;
  const currentSelected = vueFlow.getSelectedNodes.value;
  if (currentSelected.length > 1 && currentSelected.some((n) => n.id === nodeId)) {
    if (selectedNodeId.value !== nodeId) emitSelection(nodeId);
    return;
  }
  selectNode(nodeId);
}

function runNode(nodeId: string): void {
  if (props.readOnly) return;
  closeContextMenu();
  if (!selectNode(nodeId)) return;
  emit('run-node', nodeId);
}

function serializeFlow(): ProjectFlowData | null {
  return serializeGraphToFlow(nodes.value, edges.value, decisionConfig.value);
}

function handleConnectStart(params: OnConnectStartParams): void {
  if (props.readOnly || !params.nodeId || !params.handleType) return;
  const node = nodes.value.find((n) => n.id === params.nodeId);
  if (!node?.data) return;
  const direction = params.handleType === 'source' ? 'output' : 'input';
  const ports = direction === 'output' ? node.data.outputs : node.data.inputs;
  const port = ports.find((p) => p.id === params.handleId) ?? ports[0];
  if (!port) return;
  const dataType = resolveCanonicalPortType(node.data.operatorType, port.name, direction, port.dataType || port.type);
  activeConnection.value = { nodeId: params.nodeId, handleId: port.id, handleType: params.handleType, dataType };
}

function handleConnectEnd(): void {
  if (activeConnection.value) activeConnection.value = null;
}

function handleConnect(connection: Connection): void {
  activeConnection.value = null;
  mutations.connectPorts(connection);
}

function openNodeHelp(nodeId: string): void {
  const node = nodes.value.find((n) => n.id === nodeId);
  if (!node?.data) return;
  const meta = props.operatorMap.get(node.data.operatorType) ?? null;
  nodeHelp.value = {
    open: true,
    title: node.data.title || meta?.displayName || node.data.operatorType,
    subtitle: `算子类型：${node.data.operatorType}`,
    content: buildNodeHelpText(node, meta),
  };
}

async function copyNodeHelp(): Promise<void> {
  if (!nodeHelp.value.content) return;
  try {
    await navigator.clipboard.writeText(nodeHelp.value.content);
    pushToast('已复制算子说明', 'success', 2000);
  } catch {
    pushToast('当前环境不支持自动复制', 'warning', 2500);
  }
}

function handleNodeContextMenu(evt: NodeMouseEvent): void {
  evt.event.preventDefault();
  selectNode(evt.node.id);
  const mouse = evt.event as MouseEvent;
  const pos = clampCanvasMenuPos(mouse.clientX, mouse.clientY, hostRef.value?.getBoundingClientRect());
  contextMenu.value = { open: true, kind: 'node', x: pos.x, y: pos.y, nodeId: evt.node.id };
}

function handlePaneContextMenu(event: MouseEvent): void {
  event.preventDefault();
  const pos = clampCanvasMenuPos(event.clientX, event.clientY, hostRef.value?.getBoundingClientRect());
  contextMenu.value = { open: true, kind: 'pane', x: pos.x, y: pos.y, nodeId: null };
}

function setViewportTransform(scale: number, offset: { x: number; y: number }): void {
  const clamped = Math.max(0.25, Math.min(2.5, scale));
  void vueFlow.setViewport({ x: -offset.x * clamped, y: -offset.y * clamped, zoom: clamped });
  zoomPercent.value = Math.round(clamped * 100);
}

function zoomBy(factor: number): void {
  const next = Math.max(0.25, Math.min(2.5, (vueFlow.viewport.value.zoom || 1) * factor));
  void vueFlow.zoomTo(next, { duration: 120 });
  zoomPercent.value = Math.round(next * 100);
}

function resetZoom(): void { void vueFlow.zoomTo(1, { duration: 120 }); zoomPercent.value = 100; }
const setDecisionConfiguration = (c: Record<string, unknown> | null) => { decisionConfig.value = c ? clonePlain(c) : null; };
const setGlobalVariableSchema = (s: Record<string, unknown> | null) => { globalVarSchema.value = s ? clonePlain(s) : null; };

function handleDragOver(event: DragEvent): void {
  if (props.readOnly) return;
  const types = event.dataTransfer?.types ? Array.from(event.dataTransfer.types) : [];
  if (types.includes(OPERATOR_DRAG_MIME) || types.includes('text/plain')) {
    event.preventDefault();
    if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy';
    isDragOver.value = true;
  }
}

function handleDrop(event: DragEvent): void {
  isDragOver.value = false;
  if (props.readOnly || !event.dataTransfer) return;
  const rawJson = event.dataTransfer.getData(OPERATOR_DRAG_MIME);
  const rawType = event.dataTransfer.getData('text/plain');
  let operator: OperatorMetadata | undefined;
  if (rawJson) {
    try { operator = JSON.parse(rawJson) as OperatorMetadata; } catch { operator = undefined; }
  }
  if (!operator && rawType) operator = props.operatorMap.get(rawType.trim());
  if (!operator) return;
  event.preventDefault();
  const rect = hostRef.value?.getBoundingClientRect() ?? { left: 0, top: 0 };
  const vs = getViewState();
  const world = screenClientPointToWorld(event.clientX, event.clientY, rect, vs.offset, vs.scale, { width: 106, height: 48 });
  if (mutations.addOperatorAt(operator, world.x, world.y)) emit('operator-dropped', operator);
}

function handleWindowKeyDown(event: KeyboardEvent): void {
  if (event.key === 'Escape') { closeContextMenu(); activeConnection.value = null; return; }
  const el = event.target instanceof Element ? event.target : null;
  const tag = el?.tagName?.toLowerCase();
  if (props.readOnly || tag === 'input' || tag === 'textarea' || tag === 'select' ||
      (el instanceof HTMLElement && el.isContentEditable) ||
      document.querySelector(':is([role="dialog"], [role="alertdialog"], [aria-modal="true"]):not([data-state="closed"])')) return;

  const mod = event.ctrlKey || event.metaKey;
  const key = event.key.toLowerCase();
  if (mod && key === 'z' && !event.shiftKey && mutations.canUndo.value) { event.preventDefault(); mutations.undo(); }
  else if (((mod && key === 'y') || (mod && event.shiftKey && key === 'z')) && mutations.canRedo.value) { event.preventDefault(); mutations.redo(); }
  else if (mod && key === 'c' && getSelectedNodeIds().length > 0) { event.preventDefault(); mutations.copySelectedNodes(); }
  else if (mod && key === 'v' && mutations.clipboard.value?.nodes.length) { event.preventDefault(); mutations.pasteClipboardNodes(); }
  else if (mod && key === 'd' && getSelectedNodeIds().length > 0) { event.preventDefault(); mutations.duplicateNodeOrSelection(); }
  else if ((event.key === 'Delete' || event.key === 'Backspace') && (getSelectedNodeIds().length > 0 || selectedEdgeId.value)) {
    event.preventDefault();
    mutations.deleteSelection();
  }
}

function handleDocumentMouseDown(event: MouseEvent): void {
  if (!contextMenu.value.open) return;
  if ((event.target as HTMLElement | null)?.closest('[data-testid="canvas-context-menu"]')) return;
  closeContextMenu();
}

function resolveMiniMapNodeColor(node: { selected?: boolean; data?: { disabled?: boolean; operatorType?: string; category?: string } }): string {
  if (node.selected) return 'var(--cv-action)';
  if (node.data?.disabled) return 'var(--cv-fg-subtle)';
  return resolveNodeVisualPreset(node.data?.operatorType ?? '', node.data?.category).accent;
}

watch(() => props.flow, (nextFlow) => syncFlowIntoCanvas(nextFlow));
watch(() => props.globalVariables, (nextSchema) => setGlobalVariableSchema(nextSchema ?? null));
watch(() => props.readOnly, (ro) => { if (ro) { isDragOver.value = false; activeConnection.value = null; closeContextMenu(); } });
watch(() => vueFlow.viewport.value.zoom, syncZoomBadge);
watch(
  () => vueFlow.getSelectedNodes.value.map((n) => n.id),
  (selectedIds) => {
    if (selectedIds.length === 0) {
      if (selectedNodeId.value !== null && vueFlow.getNodes.value.length > 0) {
        emitSelection(null);
      }
      return;
    }
    const nextId =
      selectedNodeId.value && selectedIds.includes(selectedNodeId.value)
        ? selectedNodeId.value
        : selectedIds[selectedIds.length - 1]!;
    if (nextId !== selectedNodeId.value) {
      emitSelection(nextId);
    }
  }
);

onMounted(() => {
  window.addEventListener('keydown', handleWindowKeyDown);
  document.addEventListener('mousedown', handleDocumentMouseDown);
  const syncHostWidth = () => {
    canvasWidth.value = hostRef.value?.clientWidth ?? 0;
  };
  syncHostWidth();
  if (typeof ResizeObserver !== 'undefined' && hostRef.value) {
    hostResizeObserver = new ResizeObserver((entries) => {
      const width = entries[0]?.contentRect?.width;
      canvasWidth.value = typeof width === 'number' ? Math.round(width) : (hostRef.value?.clientWidth ?? 0);
    });
    hostResizeObserver.observe(hostRef.value);
  }
  syncFlowIntoCanvas(props.flow);
});

onUnmounted(() => {
  pendingInitialFit = false;
  hostResizeObserver?.disconnect();
  hostResizeObserver = null;
  window.removeEventListener('keydown', handleWindowKeyDown);
  document.removeEventListener('mousedown', handleDocumentMouseDown);
  closeContextMenu();
});

defineExpose({
  serializeFlow,
  patchNodeParameters: mutations.patchNodeParameters,
  addOperator: mutations.addOperator,
  addOperatorAt: mutations.addOperatorAt,
  selectNode,
  setDecisionConfiguration,
  setGlobalVariableSchema,
  fitToView,
  setViewportTransform,
  getViewState,
  undo: mutations.undo,
  redo: mutations.redo,
  duplicateNodeOrSelection: mutations.duplicateNodeOrSelection,
  deleteSelection: mutations.deleteSelection,
  toggleNodeDisabled: mutations.toggleNodeDisabled,
  toggleNodeExpanded: mutations.toggleNodeExpanded,
  autoLayout: mutations.autoLayout,
  deleteEdgeById: mutations.deleteEdgeById,
});
</script>

<template>
  <div
    ref="hostRef"
    class="cv-flow-canvas-surface relative h-full w-full overflow-hidden rounded-xl border transition-shadow duration-100"
    :class="isDragOver && 'ring-2 ring-info/70'"
    data-testid="flow-canvas-host"
    @dragover="handleDragOver"
    @dragleave="(e) => { if (!(e.relatedTarget && hostRef?.contains(e.relatedTarget as Node))) isDragOver = false; }"
    @drop="handleDrop"
  >
    <VueFlow
      :id="flowId"
      v-model:nodes="nodes"
      v-model:edges="edges"
      :min-zoom="0.25"
      :max-zoom="2.5"
      :snap-to-grid="true"
      :snap-grid="[16, 16]"
      :connection-radius="24"
      :nodes-draggable="!readOnly"
      :nodes-connectable="!readOnly"
      :elements-selectable="true"
      :pan-on-drag="!boxSelectMode"
      :selection-on-drag="boxSelectMode"
      :selection-key-code="true"
      :delete-key-code="null"
      class="h-full w-full cv-vue-flow"
      @connect="handleConnect"
      @connect-start="handleConnectStart"
      @connect-end="handleConnectEnd"
      @node-click="(evt) => { closeContextMenu(); if (selectedNodeId !== evt.node.id) emitSelection(evt.node.id); }"
      @node-mouse-enter="(evt) => { rawHoveredNodeId = evt.node.id; }"
      @node-mouse-leave="(evt) => { if (rawHoveredNodeId === evt.node.id) rawHoveredNodeId = null; }"
      @edge-click="(evt) => selectEdge(evt.edge.id)"
      @pane-click="() => { closeContextMenu(); if (selectedNodeId !== null) emitSelection(null); }"
      @node-context-menu="handleNodeContextMenu"
      @pane-context-menu="handlePaneContextMenu"
      @node-drag-start="(evt) => { closeContextMenu(); if (evt.node?.id && selectedNodeId !== evt.node.id) emitSelection(evt.node.id); mutations.beginNodeDrag(); }"
      @node-drag-stop="mutations.endNodeDrag"
      @nodes-initialized="handleNodesInitialized"
    >
      <template #node-operator="nodeProps">
        <OperatorFlowNode v-bind="nodeProps" />
      </template>

      <template #edge-studio="edgeProps">
        <FlowEdge v-bind="edgeProps" />
      </template>

      <Background variant="dots" :gap="20" :size="1.2" pattern-color="var(--flow-canvas-grid)" />

      <MiniMap
        v-if="showMinimap"
        pannable
        zoomable
        position="bottom-right"
        class="cv-vf-minimap"
        :node-color="resolveMiniMapNodeColor"
      />
    </VueFlow>

    <FlowCanvasOverlayControls
      :read-only="readOnly"
      :canvas-width="canvasWidth"
      :can-undo="mutations.canUndo.value"
      :can-redo="mutations.canRedo.value"
      :can-paste="Boolean(mutations.clipboard.value && mutations.clipboard.value.nodes.length > 0)"
      :can-auto-layout="!readOnly && nodes.length > 1"
      :box-select-mode="boxSelectMode"
      :zoom-percent="zoomPercent"
      :show-minimap="showMinimap"
      :minimap-user-visible="showMinimap"
      :context-menu="contextMenu"
      :context-node="contextNode"
      :help-open="nodeHelp.open"
      :help-title="nodeHelp.title"
      :help-subtitle="nodeHelp.subtitle"
      :help-content="nodeHelp.content"
      :incompatible-edges="incompatibleEdges"
      :selected-edge-id="selectedEdgeId"
      @undo="mutations.undo"
      @redo="mutations.redo"
      @auto-layout="mutations.autoLayout"
      @toggle-box-select="boxSelectMode = !boxSelectMode"
      @zoom-in="zoomBy(1.15)"
      @zoom-out="zoomBy(1 / 1.15)"
      @reset-zoom="resetZoom"
      @fit-view="fitToView"
      @toggle-minimap="showMinimap = !showMinimap"
      @close-menu="closeContextMenu"
      @run-node="runNode"
      @toggle-disabled="mutations.toggleNodeDisabled"
      @duplicate-node="mutations.duplicateNodeOrSelection"
      @open-help="openNodeHelp"
      @delete-selection="mutations.deleteSelection"
      @paste-nodes="mutations.pasteClipboardNodes"
      @update:help-open="(v) => (nodeHelp.open = v)"
      @copy-help="copyNodeHelp"
      @select-incompatible-edge="selectEdge"
    />
  </div>
</template>
