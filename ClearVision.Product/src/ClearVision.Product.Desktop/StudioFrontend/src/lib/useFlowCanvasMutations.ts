import { nextTick, ref, shallowRef, type Ref, type ShallowRef } from 'vue';
import type { Connection, VueFlowStore } from '@vue-flow/core';
import {
  clonePlain,
  createOperatorFlowNode,
  duplicateSubgraph,
  FlowHistoryStack,
  patchNodeParametersInGraph,
  toFlowOperatorNode,
  validateAndBuildEdge,
  type FlowClipboardPayload,
  type FlowGraphSnapshot,
  type StudioFlowEdge,
  type StudioFlowNode,
} from '@/lib/flowGraphBridge';
import { computeAutoLayoutNodes } from '@/lib/flowAutoLayout';
import { pushToast } from '@/lib/toast';
import type { FlowOperatorNode, OperatorMetadata } from '@/types/studio';

export interface UseFlowCanvasMutationsOptions {
  nodes: ShallowRef<StudioFlowNode[]>;
  edges: ShallowRef<StudioFlowEdge[]>;
  expandedNodeIds: ShallowRef<Set<string>>;
  selectedNodeId: Ref<string | null>;
  readOnly: () => boolean;
  vueFlow: VueFlowStore;
  getSelectedNodeIds: () => string[];
  getViewportInsertOrigin: () => { x: number; y: number };
  emitSelection: (nodeId: string | null) => void;
  emitSelectedNodeUpdated: (node: FlowOperatorNode | null) => void;
  markStructureChanged: () => void;
  refreshNodeInternals: (nodeIds: string | string[]) => void;
  fitToView: () => void;
}

export function useFlowCanvasMutations(opts: UseFlowCanvasMutationsOptions) {
  const history = new FlowHistoryStack(40);
  const canUndo = ref(false);
  const canRedo = ref(false);
  const clipboard = shallowRef<FlowClipboardPayload | null>(null);
  let dragStartSnapshot: FlowGraphSnapshot | null = null;

  const syncHistoryFlags = () => {
    canUndo.value = history.canUndo;
    canRedo.value = history.canRedo;
  };

  // History clones on entry. Dragging needs a copy before Vue Flow moves the nodes.
  const currentGraph = (): FlowGraphSnapshot => ({
    nodes: opts.nodes.value,
    edges: opts.edges.value,
  });

  const clearHistory = () => {
    history.clear();
    syncHistoryFlags();
  };

  function toggleNodeExpanded(nodeId: string): void {
    const next = new Set(opts.expandedNodeIds.value);
    if (next.has(nodeId)) next.delete(nodeId);
    else next.add(nodeId);
    opts.expandedNodeIds.value = next;
    opts.refreshNodeInternals(nodeId);
  }

  function preserveSelectedFlags(nextNodes: StudioFlowNode[]): StudioFlowNode[] {
    const selectedIds = new Set(opts.vueFlow.getSelectedNodes.value.map((n) => n.id));
    if (selectedIds.size === 0 && !nextNodes.some((n) => n.selected !== undefined)) {
      return nextNodes;
    }
    return nextNodes.map((n) => ({ ...n, selected: selectedIds.has(n.id) }));
  }

  function patchNodeParameters(
    nodeId: string,
    patch: Record<string, unknown>,
    parameterDefinitions?: Record<string, unknown>[]
  ): boolean {
    if (opts.readOnly()) return false;
    const result = patchNodeParametersInGraph(
      opts.nodes.value,
      nodeId,
      clonePlain(patch),
      parameterDefinitions
    );
    if (!result.updated) return false;
    history.push(currentGraph());
    opts.nodes.value = preserveSelectedFlags(result.nodes);
    syncHistoryFlags();
    if (opts.selectedNodeId.value === nodeId) {
      opts.emitSelectedNodeUpdated(toFlowOperatorNode(result.updatedNode));
    }
    opts.refreshNodeInternals(nodeId);
    opts.markStructureChanged();
    return true;
  }

  function addOperatorAt(
    operator: OperatorMetadata,
    worldX: number,
    worldY: number
  ): FlowOperatorNode | null {
    if (opts.readOnly()) return null;
    history.push(currentGraph());
    const created = createOperatorFlowNode(operator, worldX, worldY);
    opts.nodes.value = [
      ...opts.nodes.value.map((n) => ({ ...n, selected: false })),
      { ...created, selected: true },
    ];
    syncHistoryFlags();
    opts.emitSelection(created.id);
    opts.markStructureChanged();
    return toFlowOperatorNode(created);
  }

  function addOperator(operator: OperatorMetadata): FlowOperatorNode | null {
    if (opts.readOnly()) return null;
    const origin = opts.getViewportInsertOrigin();
    let worldX = origin.x;
    let worldY = origin.y;
    for (let i = 0; i < 12; i += 1) {
      if (
        !opts.nodes.value.some(
          (n) => Math.abs(n.position.x - worldX) < 190 && Math.abs(n.position.y - worldY) < 110
        )
      ) {
        break;
      }
      worldY += 130;
    }
    return addOperatorAt(operator, worldX, worldY);
  }

  function connectPorts(connection: Connection): void {
    if (opts.readOnly()) return;
    const result = validateAndBuildEdge(connection, opts.nodes.value, opts.edges.value);
    if (!result.ok) {
      pushToast(result.message, 'warning', 2600);
      return;
    }
    history.push(currentGraph());
    const replaced = new Set(result.replacedEdgeIds);
    opts.edges.value = [...opts.edges.value.filter((e) => !replaced.has(e.id)), result.edge];
    syncHistoryFlags();
    opts.refreshNodeInternals([connection.source, connection.target]);
    opts.markStructureChanged();
  }

  function deleteEdgeById(edgeId: string): boolean {
    if (opts.readOnly()) return false;
    if (!opts.edges.value.some((e) => e.id === edgeId)) return false;
    history.push(currentGraph());
    opts.edges.value = opts.edges.value.filter((e) => e.id !== edgeId);
    syncHistoryFlags();
    opts.markStructureChanged();
    return true;
  }

  function deleteNodeById(nodeId: string): boolean {
    if (opts.readOnly()) return false;
    const target = opts.nodes.value.find((n) => n.id === nodeId);
    if (!target || target.data?.systemNode) return false;
    history.push(currentGraph());
    opts.nodes.value = opts.nodes.value.filter((n) => n.id !== nodeId);
    opts.edges.value = opts.edges.value.filter((e) => e.source !== nodeId && e.target !== nodeId);
    if (opts.expandedNodeIds.value.has(nodeId)) {
      const next = new Set(opts.expandedNodeIds.value);
      next.delete(nodeId);
      opts.expandedNodeIds.value = next;
    }
    syncHistoryFlags();
    if (opts.selectedNodeId.value === nodeId) opts.emitSelection(null);
    opts.markStructureChanged();
    return true;
  }

  function deleteSelection(): boolean {
    if (opts.readOnly()) return false;
    const nodeIds = new Set(
      opts.getSelectedNodeIds().filter(
        (id) => !opts.nodes.value.find((n) => n.id === id)?.data?.systemNode
      )
    );
    const edgeIds = new Set(opts.vueFlow.getSelectedEdges.value.map((e) => e.id));
    if (nodeIds.size === 0 && edgeIds.size === 0) return false;

    history.push(currentGraph());
    opts.nodes.value = opts.nodes.value.filter((n) => !nodeIds.has(n.id));
    opts.edges.value = opts.edges.value.filter(
      (e) => !edgeIds.has(e.id) && !nodeIds.has(e.source) && !nodeIds.has(e.target)
    );
    syncHistoryFlags();
    if (opts.selectedNodeId.value && nodeIds.has(opts.selectedNodeId.value)) {
      opts.emitSelection(null);
    }
    opts.markStructureChanged();
    return true;
  }

  function toggleNodeDisabled(nodeId: string): boolean {
    if (opts.readOnly()) return false;
    const idx = opts.nodes.value.findIndex((n) => n.id === nodeId);
    if (idx === -1) return false;
    history.push(currentGraph());
    const target = opts.nodes.value[idx]!;
    const updated: StudioFlowNode = {
      ...target,
      data: { ...target.data!, disabled: !target.data!.disabled },
    };
    const next = opts.nodes.value.slice();
    next[idx] = updated;
    opts.nodes.value = preserveSelectedFlags(next);
    syncHistoryFlags();
    if (opts.selectedNodeId.value === nodeId) {
      opts.emitSelectedNodeUpdated(toFlowOperatorNode(updated));
    }
    opts.markStructureChanged();
    return true;
  }

  function autoLayout(): boolean {
    if (opts.readOnly() || opts.nodes.value.length <= 1) return false;
    const measuredDimensions = new Map<string, { width: number; height: number }>();
    for (const gn of opts.vueFlow.getNodes.value) {
      if (gn.dimensions?.width && gn.dimensions?.height) {
        measuredDimensions.set(gn.id, {
          width: gn.dimensions.width,
          height: gn.dimensions.height,
        });
      }
    }
    const laidOut = computeAutoLayoutNodes(opts.nodes.value, opts.edges.value, {
      direction: 'LR',
      expandedNodeIds: opts.expandedNodeIds.value,
      measuredDimensions,
    });
    const changed = laidOut.some((next, idx) => {
      const prev = opts.nodes.value[idx];
      return prev && (prev.position.x !== next.position.x || prev.position.y !== next.position.y);
    });
    if (!changed) {
      opts.fitToView();
      return false;
    }
    history.push(currentGraph());
    opts.nodes.value = laidOut;
    syncHistoryFlags();
    opts.markStructureChanged();
    void nextTick(() => opts.fitToView());
    return true;
  }

  function copySelectedNodes(): boolean {
    const ids = new Set(opts.getSelectedNodeIds());
    if (ids.size === 0) return false;
    const pickedNodes = opts.nodes.value.filter((n) => ids.has(n.id));
    const pickedEdges = opts.edges.value.filter((e) => ids.has(e.source) && ids.has(e.target));
    clipboard.value = { nodes: clonePlain(pickedNodes), edges: clonePlain(pickedEdges) };
    pushToast(`已复制 ${pickedNodes.length} 个算子节点`, 'info', 1800);
    return true;
  }

  function pasteClipboardNodes(): boolean {
    if (opts.readOnly() || !clipboard.value || clipboard.value.nodes.length === 0) return false;
    history.push(currentGraph());
    const dup = duplicateSubgraph(clipboard.value.nodes, clipboard.value.edges, 48, 128);
    opts.nodes.value = [...opts.nodes.value.map((n) => ({ ...n, selected: false })), ...dup.nodes];
    opts.edges.value = [...opts.edges.value.map((e) => ({ ...e, selected: false })), ...dup.edges];
    clipboard.value = { nodes: clonePlain(dup.nodes), edges: clonePlain(dup.edges) };
    syncHistoryFlags();
    opts.emitSelection(dup.nodes[0]?.id ?? null);
    opts.markStructureChanged();
    return true;
  }

  function duplicateNodeOrSelection(targetNodeId?: string): boolean {
    if (opts.readOnly()) return false;
    const ids = targetNodeId ? new Set([targetNodeId]) : new Set(opts.getSelectedNodeIds());
    const pickedNodes = opts.nodes.value.filter((n) => ids.has(n.id));
    if (pickedNodes.length === 0) return false;
    const pickedEdges = opts.edges.value.filter((e) => ids.has(e.source) && ids.has(e.target));
    history.push(currentGraph());
    const dup = duplicateSubgraph(pickedNodes, pickedEdges, 48, 128);
    opts.nodes.value = [...opts.nodes.value.map((n) => ({ ...n, selected: false })), ...dup.nodes];
    opts.edges.value = [...opts.edges.value.map((e) => ({ ...e, selected: false })), ...dup.edges];
    syncHistoryFlags();
    opts.emitSelection(dup.nodes[0]?.id ?? null);
    opts.markStructureChanged();
    return true;
  }

  function undo(): boolean {
    if (opts.readOnly()) return false;
    const prev = history.undo(currentGraph());
    if (!prev) return false;
    opts.nodes.value = prev.nodes;
    opts.edges.value = prev.edges;
    syncHistoryFlags();
    opts.emitSelection(
      opts.selectedNodeId.value && opts.nodes.value.some((n) => n.id === opts.selectedNodeId.value)
        ? opts.selectedNodeId.value
        : null
    );
    opts.refreshNodeInternals(opts.nodes.value.map((n) => n.id));
    opts.markStructureChanged();
    return true;
  }

  function redo(): boolean {
    if (opts.readOnly()) return false;
    const next = history.redo(currentGraph());
    if (!next) return false;
    opts.nodes.value = next.nodes;
    opts.edges.value = next.edges;
    syncHistoryFlags();
    opts.emitSelection(
      opts.selectedNodeId.value && opts.nodes.value.some((n) => n.id === opts.selectedNodeId.value)
        ? opts.selectedNodeId.value
        : null
    );
    opts.refreshNodeInternals(opts.nodes.value.map((n) => n.id));
    opts.markStructureChanged();
    return true;
  }

  function beginNodeDrag(): void {
    if (!opts.readOnly()) dragStartSnapshot = clonePlain(currentGraph());
  }

  function endNodeDrag(): void {
    if (opts.readOnly() || !dragStartSnapshot) {
      dragStartSnapshot = null;
      return;
    }
    const before = dragStartSnapshot;
    dragStartSnapshot = null;
    const moved = before.nodes.some((prev) => {
      const curr = opts.nodes.value.find((n) => n.id === prev.id);
      return (
        curr &&
        (Math.round(curr.position.x) !== Math.round(prev.position.x) ||
          Math.round(curr.position.y) !== Math.round(prev.position.y))
      );
    });
    if (moved) {
      history.push(before);
      syncHistoryFlags();
      opts.markStructureChanged();
    }
  }

  return {
    canUndo,
    canRedo,
    clipboard,
    clearHistory,
    toggleNodeExpanded,
    patchNodeParameters,
    addOperator,
    addOperatorAt,
    connectPorts,
    deleteEdgeById,
    deleteNodeById,
    deleteSelection,
    toggleNodeDisabled,
    autoLayout,
    copySelectedNodes,
    pasteClipboardNodes,
    duplicateNodeOrSelection,
    undo,
    redo,
    beginNodeDrag,
    endNodeDrag,
  };
}
