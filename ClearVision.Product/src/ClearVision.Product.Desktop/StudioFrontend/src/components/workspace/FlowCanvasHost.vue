<script setup lang="ts">
import { computed, nextTick, onMounted, onUnmounted, provide, ref, shallowRef, useId, watch } from 'vue';
import { VueFlow, useVueFlow, type Connection, type NodeMouseEvent } from '@vue-flow/core';
import { Background } from '@vue-flow/background';
import { MiniMap } from '@vue-flow/minimap';
import OperatorFlowNode from '@/components/workspace/OperatorFlowNode.vue';
import FlowCanvasOverlayControls, { type CanvasContextMenuState } from '@/components/workspace/FlowCanvasOverlayControls.vue';
import {
  buildNodeHelpText, clampCanvasMenuPos, clonePlain, computeGlobalVarBadgeMap, createOperatorFlowNode,
  deserializeFlowToGraph, duplicateSubgraph, extractFinalDecisionSourceNodeId,
  findIncompatibleFlowEdges, FlowHistoryStack, patchNodeParametersInGraph, serializeGraphToFlow,
  STUDIO_CANVAS_OVERLAY_KEY, toFlowOperatorNode, validateAndBuildEdge,
  type FlowClipboardPayload, type FlowGraphSnapshot, type StudioFlowEdge, type StudioFlowNode,
} from '@/lib/flowGraphBridge';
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
  { globalVariables: null, readOnly: false }
);

const emit = defineEmits<{
  'selection-change': [node: FlowOperatorNode | null];
  'structure-change': [flowRevision: number];
  'run-node': [nodeId: string];
  'operator-dropped': [operator: OperatorMetadata];
}>();

const flowId = `cv-flow-${useId().replace(/[^a-zA-Z0-9_-]/g, '')}`;
const hostRef = ref<HTMLElement | null>(null);
const nodes = shallowRef<StudioFlowNode[]>([]);
const edges = shallowRef<StudioFlowEdge[]>([]);
const decisionConfig = ref<Record<string, unknown> | null>(null);
const globalVarSchema = ref<Record<string, unknown> | null>(props.globalVariables ?? null);

const selectedNodeId = ref<string | null>(null);
const selectedEdgeId = ref<string | null>(null);
const flowRevision = ref(0);
const zoomPercent = ref(100);
const isDragOver = ref(false);
const boxSelectMode = ref(false);
const minimapOverride = ref<boolean | null>(null);
const hostWidth = ref(960);

const history = new FlowHistoryStack(40);
const canUndo = ref(false);
const canRedo = ref(false);
const clipboard = shallowRef<FlowClipboardPayload | null>(null);
let dragStartSnapshot: FlowGraphSnapshot | null = null;
let resizeObserver: ResizeObserver | null = null;
let pendingInitialFit = false;

const nodeHelp = ref({ open: false, title: '', subtitle: '', content: '' });
const contextMenu = ref<CanvasContextMenuState>({ open: false, kind: 'pane', x: 0, y: 0, nodeId: null });

const vueFlow = useVueFlow(flowId);
const showMinimap = computed(() => (minimapOverride.value !== null ? minimapOverride.value : hostWidth.value >= 560));
const decisionSourceNodeId = computed(() => extractFinalDecisionSourceNodeId(decisionConfig.value));
const globalVarBadges = computed(() => computeGlobalVarBadgeMap(globalVarSchema.value));
const incompatibleEdges = computed(() => findIncompatibleFlowEdges(nodes.value, edges.value));
const readOnlyRef = computed(() => Boolean(props.readOnly));
const contextNode = computed(() =>
  contextMenu.value.nodeId ? nodes.value.find((n) => n.id === contextMenu.value.nodeId) ?? null : null
);

provide(STUDIO_CANVAS_OVERLAY_KEY, {
  decisionSourceNodeId,
  globalVarBadges,
  readOnly: readOnlyRef,
  onDoubleClickNode: (nodeId: string) => {
    if (!props.readOnly) emit('run-node', nodeId);
  },
});

const syncHistoryFlags = () => {
  canUndo.value = history.canUndo;
  canRedo.value = history.canRedo;
};
const captureSnapshot = (): FlowGraphSnapshot => ({ nodes: clonePlain(nodes.value), edges: clonePlain(edges.value) });
const closeContextMenu = () => {
  if (contextMenu.value.open) contextMenu.value = { ...contextMenu.value, open: false };
};
const syncZoomBadge = () => {
  const z = vueFlow.viewport.value.zoom;
  zoomPercent.value = Math.round((Number.isFinite(z) && z > 0 ? z : 1) * 100);
};
const markStructureChanged = () => {
  flowRevision.value += 1;
  emit('structure-change', flowRevision.value);
};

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

function syncFlowIntoCanvas(flow: ProjectFlowData | null): void {
  closeContextMenu();
  history.clear();
  syncHistoryFlags();
  selectedEdgeId.value = null;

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
  selectedEdgeId.value = edgeId;
  nodes.value = nodes.value.map((n) => (n.selected ? { ...n, selected: false } : n));
  edges.value = edges.value.map((e) => ({ ...e, selected: e.id === edgeId }));
  emitSelection(null);
  const diag = incompatibleEdges.value.find((d) => d.edgeId === edgeId);
  if (diag) pushToast(diag.message, 'warning', 4000);
}

function selectNode(nodeId: string | null): boolean {
  if (nodeId && !nodes.value.some((n) => n.id === nodeId)) return false;
  nodes.value = nodes.value.map((n) => ({ ...n, selected: nodeId !== null && n.id === nodeId }));
  edges.value = edges.value.map((e) => ({ ...e, selected: false }));
  selectedEdgeId.value = null;
  emitSelection(nodeId);
  return true;
}

function serializeFlow(): ProjectFlowData | null {
  return serializeGraphToFlow(nodes.value, edges.value, decisionConfig.value);
}

function patchNodeParameters(
  nodeId: string,
  patch: Record<string, unknown>,
  parameterDefinitions?: Record<string, unknown>[]
): boolean {
  if (props.readOnly) return false;
  const result = patchNodeParametersInGraph(nodes.value, nodeId, clonePlain(patch), parameterDefinitions);
  if (!result.updated) return false;
  history.push(captureSnapshot());
  nodes.value = result.nodes;
  syncHistoryFlags();
  if (selectedNodeId.value === nodeId) emit('selection-change', toFlowOperatorNode(result.updatedNode));
  markStructureChanged();
  return true;
}

function addOperatorAt(operator: OperatorMetadata, worldX: number, worldY: number): FlowOperatorNode | null {
  if (props.readOnly) return null;
  history.push(captureSnapshot());
  const created = createOperatorFlowNode(operator, worldX, worldY);
  nodes.value = [...nodes.value.map((n) => ({ ...n, selected: false })), { ...created, selected: true }];
  syncHistoryFlags();
  emitSelection(created.id);
  markStructureChanged();
  return toFlowOperatorNode(created);
}

function addOperator(operator: OperatorMetadata): FlowOperatorNode | null {
  if (props.readOnly) return null;
  const viewState = getViewState();
  const rect = hostRef.value?.getBoundingClientRect();
  let worldX = Math.round(viewState.offset.x + (rect?.width || 800) / (2 * viewState.scale) - 104);
  let worldY = Math.round(viewState.offset.y + (rect?.height || 500) / (2 * viewState.scale) - 48);
  for (let i = 0; i < 12; i += 1) {
    if (!nodes.value.some((n) => Math.abs(n.position.x - worldX) < 180 && Math.abs(n.position.y - worldY) < 110)) break;
    worldY += 130;
  }
  return addOperatorAt(operator, worldX, worldY);
}

function handleConnect(connection: Connection): void {
  if (props.readOnly) return;
  const result = validateAndBuildEdge(connection, nodes.value, edges.value);
  if (!result.ok) {
    pushToast(result.message, 'warning', 2600);
    return;
  }
  history.push(captureSnapshot());
  const replaced = new Set(result.replacedEdgeIds);
  edges.value = [...edges.value.filter((e) => !replaced.has(e.id)), result.edge];
  syncHistoryFlags();
  markStructureChanged();
}

function deleteSelection(): boolean {
  if (props.readOnly) return false;
  const nodeIds = new Set(getSelectedNodeIds().filter((id) => !nodes.value.find((n) => n.id === id)?.data?.systemNode));
  const edgeIds = new Set<string>([
    ...vueFlow.getSelectedEdges.value.map((e) => e.id),
    ...edges.value.filter((e) => e.selected).map((e) => e.id),
  ]);
  if (selectedEdgeId.value) edgeIds.add(selectedEdgeId.value);
  if (nodeIds.size === 0 && edgeIds.size === 0) return false;

  history.push(captureSnapshot());
  nodes.value = nodes.value.filter((n) => !nodeIds.has(n.id));
  edges.value = edges.value.filter((e) => !edgeIds.has(e.id) && !nodeIds.has(e.source) && !nodeIds.has(e.target));
  syncHistoryFlags();
  selectedEdgeId.value = null;
  if (selectedNodeId.value && nodeIds.has(selectedNodeId.value)) emitSelection(null);
  markStructureChanged();
  return true;
}

function toggleNodeDisabled(nodeId: string): boolean {
  if (props.readOnly) return false;
  const idx = nodes.value.findIndex((n) => n.id === nodeId);
  if (idx === -1) return false;
  history.push(captureSnapshot());
  const target = nodes.value[idx]!;
  const updated: StudioFlowNode = { ...target, data: { ...target.data!, disabled: !target.data!.disabled } };
  const next = nodes.value.slice();
  next[idx] = updated;
  nodes.value = next;
  syncHistoryFlags();
  if (selectedNodeId.value === nodeId) emit('selection-change', toFlowOperatorNode(updated));
  markStructureChanged();
  return true;
}

function copySelectedNodes(): boolean {
  const ids = new Set(getSelectedNodeIds());
  if (ids.size === 0) return false;
  const pickedNodes = nodes.value.filter((n) => ids.has(n.id));
  const pickedEdges = edges.value.filter((e) => ids.has(e.source) && ids.has(e.target));
  clipboard.value = { nodes: clonePlain(pickedNodes), edges: clonePlain(pickedEdges) };
  pushToast(`已复制 ${pickedNodes.length} 个算子节点`, 'info', 1800);
  return true;
}

function pasteClipboardNodes(): boolean {
  if (props.readOnly || !clipboard.value || clipboard.value.nodes.length === 0) return false;
  history.push(captureSnapshot());
  const dup = duplicateSubgraph(clipboard.value.nodes, clipboard.value.edges, 48, 128);
  nodes.value = [...nodes.value.map((n) => ({ ...n, selected: false })), ...dup.nodes];
  edges.value = [...edges.value.map((e) => ({ ...e, selected: false })), ...dup.edges];
  clipboard.value = { nodes: clonePlain(dup.nodes), edges: clonePlain(dup.edges) };
  syncHistoryFlags();
  emitSelection(dup.nodes[0]?.id ?? null);
  markStructureChanged();
  return true;
}

function duplicateNodeOrSelection(targetNodeId?: string): boolean {
  if (props.readOnly) return false;
  const ids = targetNodeId ? new Set([targetNodeId]) : new Set(getSelectedNodeIds());
  const pickedNodes = nodes.value.filter((n) => ids.has(n.id));
  if (pickedNodes.length === 0) return false;
  const pickedEdges = edges.value.filter((e) => ids.has(e.source) && ids.has(e.target));
  history.push(captureSnapshot());
  const dup = duplicateSubgraph(pickedNodes, pickedEdges, 48, 128);
  nodes.value = [...nodes.value.map((n) => ({ ...n, selected: false })), ...dup.nodes];
  edges.value = [...edges.value.map((e) => ({ ...e, selected: false })), ...dup.edges];
  syncHistoryFlags();
  emitSelection(dup.nodes[0]?.id ?? null);
  markStructureChanged();
  return true;
}

function undo(): boolean {
  if (props.readOnly) return false;
  const prev = history.undo(captureSnapshot());
  if (!prev) return false;
  nodes.value = prev.nodes;
  edges.value = prev.edges;
  syncHistoryFlags();
  emitSelection(selectedNodeId.value && nodes.value.some((n) => n.id === selectedNodeId.value) ? selectedNodeId.value : null);
  markStructureChanged();
  return true;
}

function redo(): boolean {
  if (props.readOnly) return false;
  const next = history.redo(captureSnapshot());
  if (!next) return false;
  nodes.value = next.nodes;
  edges.value = next.edges;
  syncHistoryFlags();
  emitSelection(selectedNodeId.value && nodes.value.some((n) => n.id === selectedNodeId.value) ? selectedNodeId.value : null);
  markStructureChanged();
  return true;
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

function handleNodeDragStop(): void {
  if (props.readOnly || !dragStartSnapshot) {
    dragStartSnapshot = null;
    return;
  }
  const before = dragStartSnapshot;
  dragStartSnapshot = null;
  const moved = before.nodes.some((prev) => {
    const curr = nodes.value.find((n) => n.id === prev.id);
    return curr && (Math.round(curr.position.x) !== Math.round(prev.position.x) || Math.round(curr.position.y) !== Math.round(prev.position.y));
  });
  if (moved) {
    history.push(before);
    syncHistoryFlags();
    markStructureChanged();
  }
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

function resetZoom(): void {
  void vueFlow.zoomTo(1, { duration: 120 });
  zoomPercent.value = 100;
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

const resizeCanvas = () => { hostWidth.value = hostRef.value?.clientWidth || hostWidth.value; };
const setDecisionConfiguration = (c: Record<string, unknown> | null) => { decisionConfig.value = c ? clonePlain(c) : null; };
const setGlobalVariableSchema = (s: Record<string, unknown> | null) => { globalVarSchema.value = s ? clonePlain(s) : null; };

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
  const world = screenClientPointToWorld(event.clientX, event.clientY, rect, vs.offset, vs.scale, { width: 104, height: 42 });
  if (addOperatorAt(operator, world.x, world.y)) emit('operator-dropped', operator);
}

function handleWindowKeyDown(event: KeyboardEvent): void {
  if (event.key === 'Escape') { closeContextMenu(); return; }
  const el = event.target instanceof Element ? event.target : null;
  const tag = el?.tagName?.toLowerCase();
  if (props.readOnly || tag === 'input' || tag === 'textarea' || tag === 'select' ||
      (el instanceof HTMLElement && el.isContentEditable) ||
      document.querySelector('[role="dialog"], [role="alertdialog"], [aria-modal="true"]')) return;

  const mod = event.ctrlKey || event.metaKey;
  const key = event.key.toLowerCase();
  if (mod && key === 'z' && !event.shiftKey && canUndo.value) { event.preventDefault(); undo(); }
  else if (((mod && key === 'y') || (mod && event.shiftKey && key === 'z')) && canRedo.value) { event.preventDefault(); redo(); }
  else if (mod && key === 'c' && getSelectedNodeIds().length > 0) { event.preventDefault(); copySelectedNodes(); }
  else if (mod && key === 'v' && clipboard.value?.nodes.length) { event.preventDefault(); pasteClipboardNodes(); }
  else if (mod && key === 'd' && getSelectedNodeIds().length > 0) { event.preventDefault(); duplicateNodeOrSelection(); }
  else if ((event.key === 'Delete' || event.key === 'Backspace') && (getSelectedNodeIds().length > 0 || selectedEdgeId.value)) {
    event.preventDefault();
    deleteSelection();
  }
}

function handleDocumentMouseDown(event: MouseEvent): void {
  if (!contextMenu.value.open) return;
  if ((event.target as HTMLElement | null)?.closest('[data-testid="canvas-context-menu"]')) return;
  closeContextMenu();
}

watch(() => props.flow, (nextFlow) => syncFlowIntoCanvas(nextFlow));
watch(() => props.globalVariables, (nextSchema) => setGlobalVariableSchema(nextSchema ?? null));
watch(() => props.readOnly, (ro) => { if (ro) { isDragOver.value = false; closeContextMenu(); } });
watch(() => vueFlow.viewport.value.zoom, syncZoomBadge);

onMounted(() => {
  window.addEventListener('keydown', handleWindowKeyDown);
  document.addEventListener('mousedown', handleDocumentMouseDown);
  if (hostRef.value) {
    hostWidth.value = hostRef.value.clientWidth || 960;
    if (typeof ResizeObserver !== 'undefined') {
      resizeObserver = new ResizeObserver((entries) => {
        const w = entries[0]?.contentRect.width;
        if (w) hostWidth.value = w;
      });
      resizeObserver.observe(hostRef.value);
    }
  }
  syncFlowIntoCanvas(props.flow);
});

onUnmounted(() => {
  pendingInitialFit = false;
  window.removeEventListener('keydown', handleWindowKeyDown);
  document.removeEventListener('mousedown', handleDocumentMouseDown);
  resizeObserver?.disconnect();
  resizeObserver = null;
  closeContextMenu();
});

defineExpose({
  serializeFlow, patchNodeParameters, addOperator, addOperatorAt, selectNode,
  setDecisionConfiguration, setGlobalVariableSchema, fitToView, resizeCanvas,
  setViewportTransform, getViewState, undo, redo, duplicateNodeOrSelection,
  deleteSelection, toggleNodeDisabled,
});
</script>

<template>
  <div
    ref="hostRef"
    class="cv-flow-canvas-surface relative h-full w-full overflow-hidden rounded-lg border transition-shadow duration-100"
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
      :nodes-draggable="!readOnly"
      :nodes-connectable="!readOnly"
      :elements-selectable="true"
      :pan-on-drag="!boxSelectMode"
      :selection-on-drag="boxSelectMode"
      :selection-key-code="true"
      :delete-key-code="null"
      class="h-full w-full cv-vue-flow"
      @connect="handleConnect"
      @node-click="(evt) => { closeContextMenu(); selectedEdgeId = null; emitSelection(evt.node.id); }"
      @edge-click="(evt) => selectEdge(evt.edge.id)"
      @pane-click="() => { closeContextMenu(); selectedEdgeId = null; if (selectedNodeId !== null) emitSelection(null); }"
      @node-context-menu="handleNodeContextMenu"
      @pane-context-menu="handlePaneContextMenu"
      @node-drag-start="() => { closeContextMenu(); if (!readOnly) dragStartSnapshot = captureSnapshot(); }"
      @node-drag-stop="handleNodeDragStop"
      @nodes-initialized="handleNodesInitialized"
    >
      <template #node-operator="nodeProps">
        <OperatorFlowNode v-bind="nodeProps" />
      </template>

      <Background variant="dots" :gap="20" :size="1.25" pattern-color="var(--flow-canvas-grid)" />

      <MiniMap
        v-if="showMinimap"
        pannable
        zoomable
        position="bottom-right"
        class="cv-vf-minimap"
        :node-color="(n) => (n.selected ? 'var(--cv-action)' : (n.data?.disabled ? 'var(--cv-fg-subtle)' : (n.data?.color || '#3b82f6')))"
      />
    </VueFlow>

    <FlowCanvasOverlayControls
      :read-only="readOnly"
      :can-undo="canUndo"
      :can-redo="canRedo"
      :can-paste="Boolean(clipboard && clipboard.nodes.length > 0)"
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
      @undo="undo"
      @redo="redo"
      @toggle-box-select="boxSelectMode = !boxSelectMode"
      @zoom-in="zoomBy(1.15)"
      @zoom-out="zoomBy(1 / 1.15)"
      @reset-zoom="resetZoom"
      @fit-view="fitToView"
      @toggle-minimap="minimapOverride = !showMinimap"
      @close-menu="closeContextMenu"
      @run-node="(id) => emit('run-node', id)"
      @toggle-disabled="toggleNodeDisabled"
      @duplicate-node="duplicateNodeOrSelection"
      @open-help="openNodeHelp"
      @delete-selection="deleteSelection"
      @paste-nodes="pasteClipboardNodes"
      @update:help-open="(v) => (nodeHelp.open = v)"
      @copy-help="copyNodeHelp"
      @select-incompatible-edge="selectEdge"
    />
  </div>
</template>
